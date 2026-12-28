// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>Runs queries on this build of EF Core and compares the results with the same query on objects in memory.</summary>
public class Executor(ModelKind kind, Action<DbContextOptionsBuilder> configure, int commandTimeout = Executor.DefaultCommandTimeout)
{
    public const int DefaultCommandTimeout = 10;

    private readonly Graph _graph = Data.Graph(kind);

    public RunLine Run(Variant variant)
    {
        var line = RunOnce(variant);
        return line.Outcome == Outcome.Wrong ? line with { RightWithIs = FindRightWithIs(variant) } : line;
    }

    private string? FindRightWithIs(Variant variant)
        => TypeTestRewriter.Kinds
            .Where(
                kinds => TypeTestRewriter.Rewrite(variant.Body, kinds) is { } other
                    && RunOnce(variant with { Body = other }).Outcome == Outcome.Ok)
            .Select(kinds => string.Join(", ", kinds)).FirstOrDefault();

    private RunLine RunOnce(Variant variant)
    {
        var line = new RunLine(variant.Id, variant.Mutations.ToArray(), CSharpPrinter.Print(variant.Body), Outcome.Ok);
        var includes = Includes.Find(variant.Body);
        var orderedLists = Orderings.FindLists(variant.Body);
        var isChecked = kind != ModelKind.RequiredFiltered || !UsesHiddenAgents(variant.Body);
        line = line with { ReadsHiddenRows = !isChecked };

        List<string> expectedRows = [];
        List<string>? expectedKeys = null;
        if (isChecked)
        {
            try
            {
                var expected = ExecuteInMemory(variant.Body, variant.Root, _graph);
                var loaded = new LoadedFormatter(includes, orderedLists, variant.Root, _graph);
                expectedRows = expected.Select(e => Format(e, null, loaded)).ToList();
                expectedKeys = Orderings.GetKeys(variant.Body, variant.Root, _graph);
            }
            catch (Exception)
            {
                // For example a member of a null string, which is null in SQL. The tool compares the result with EF Core 10's instead.
                isChecked = false;
            }
        }

        using var db = new HelpDesk(kind, configure);
        db.Database.SetCommandTimeout(commandTimeout);
        if (Tracking.IsNeeded(variant.Body))
        {
            db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        }

        var set = (IQueryable)db.Tickets;
        var query = new QueryPreparer(variant.Root, db).Visit(HasLeftJoin ? variant.Body : ReplaceLeftJoins(variant.Body));
        string? sql = null, sqlError = null;
        try
        {
            sql = set.Provider.CreateQuery(query).ToQueryString();
        }
        catch (Exception exception)
        {
            // If the query is at fault, running it fails too, and that is what counts.
            sqlError = "ToQueryString failed: " + Describe(Innermost(exception));
        }

        try
        {
            var actual = Execute(set.Provider, query);
            var actualLoaded = new LoadedFormatter(includes, orderedLists, variant.Root, null);
            var rows = actual.Select(a => Format(a, _graph, actualLoaded)).ToList();
            line = line with { Sql = sql ?? sqlError };
            if (!isChecked)
            {
                return line with { Outcome = Outcome.Unchecked, Result = Join(rows, isOrdered: false) };
            }

            return line with
            {
                Outcome = Compare(rows, expectedRows, expectedKeys),
                Result = Join(rows, expectedKeys != null),
                Expected = Join(expectedRows, expectedKeys != null)
            };
        }
        catch (Exception exception)
        {
            var inner = Innermost(exception);
            return line with { Outcome = Classify(inner), Error = Describe(inner), Sql = sql };
        }
    }

    private static bool HasLeftJoin
        => typeof(DbContext).Assembly.GetName().Version!.Major >= 10;

    // Older versions don't know the operator, but they know the long form of the same join.
    internal static Expression ReplaceLeftJoins(Expression body)
    {
        var chain = QueryChain.Parse(body);
        for (var i = 0; i < chain.Steps.Count; i++)
        {
            if (chain.Steps[i].Method == "LeftJoin")
            {
                chain = chain.With(i, chain.Steps[i] with { Method = "GroupJoin" })!;
            }
        }

        return chain.ToExpression();
    }

    /// <summary>
    ///     Rows must be the same, duplicates included. Their order matters only as far as the ordering keys say: rows with equal keys can
    ///     come in any order.
    /// </summary>
    /// <param name="rows">The rows of the database.</param>
    /// <param name="expectedRows">The rows in memory.</param>
    /// <param name="expectedKeys">What each of the expected rows is ordered by, or null when they have no order.</param>
    internal static Outcome Compare(IReadOnlyList<string> rows, IReadOnlyList<string> expectedRows, IReadOnlyList<string>? expectedKeys)
    {
        if (rows.Count != expectedRows.Count)
        {
            return Outcome.Wrong;
        }

        for (var (start, end) = (0, 0); start < rows.Count; start = end)
        {
            // Up to the next key: these rows can come in any order.
            end = expectedKeys == null ? rows.Count : start + 1;
            while (end < rows.Count && expectedKeys![end] == expectedKeys[start])
            {
                end++;
            }

            if (!Sorted(rows, start, end).SequenceEqual(Sorted(expectedRows, start, end)))
            {
                return Outcome.Wrong;
            }
        }

        return Outcome.Ok;

        static IEnumerable<string> Sorted(IReadOnlyList<string> rows, int start, int end)
            => rows.Skip(start).Take(end - start).Order(StringComparer.Ordinal);
    }

    private static Outcome Classify(Exception exception)
        => exception switch
        {
            SqlException or SqliteException => Outcome.SqlError,
            InvalidOperationException e when e.Message.Contains("could not be translated")
                || e.Message.Contains("Translation of")
                || e.Message.Contains("Unable to translate")
                || e.Message.Contains("requires the SQL APPLY operation")
                => Outcome.NotTranslated,
            _ => Outcome.Throws
        };

    /// <summary>Runs the query on the objects of the graph.</summary>
    internal static List<object?> ExecuteInMemory(Expression query, ParameterExpression root, Graph graph)
    {
        // A query on another table than the tickets has no provider in memory, so the whole of it is compiled.
        var result = Expression.Lambda(new Expected(root, graph).Visit(query)).Compile().DynamicInvoke();
        return ((IEnumerable)result!).Cast<object?>().ToList();
    }

    private static List<object?> Execute(IQueryProvider provider, Expression query)
    {
        // Not with Cast, because that becomes part of the query.
        var items = new List<object?>();
        foreach (var item in (IEnumerable)provider.CreateQuery(query))
        {
            items.Add(item);
        }

        return items;
    }

    private static string Join(List<string> rows, bool isOrdered)
        => string.Join(" ", isOrdered ? rows : rows.Order(StringComparer.Ordinal));

    /// <param name="value">A row of a result, or a part of one.</param>
    /// <param name="data">For a result of the database: entities are compared with these, and a value that differs is written.</param>
    /// <param name="loaded">What the query includes, to write with the entities.</param>
    /// <param name="path">Where the value is in its row.</param>
    internal static string Format(object? value, Graph? data = null, LoadedFormatter? loaded = null, string path = "")
        => value switch
        {
            null => "null",
            string s => $"\"{s}\"",
            double d => Math.Round(d, 6).ToString("R", CultureInfo.InvariantCulture),
            IEnumerable list when !Expressions.IsGrouping(GetGrouping(list)) => FormatList(list, data, loaded?.IsOrdered(path) ?? false),
            IRow row => "{" + string.Join(
                ", ", row.Values.Select((v, i) => Format(v, data, loaded, (path == "" ? "" : path + ".") + "ABCD"[i]))) + "}",
            IEnumerable group when Expressions.IsGrouping(GetGrouping(group)) => FormatGroup(group, data, loaded, path),
            _ when HelpDesk.IsEntity(value.GetType()) => FormatEntity(value, data)
                + (loaded?.Loaded(path, value, e => FormatEntity(e, data)) ?? ""),
            _ when HelpDesk.HasMembers(value.GetType()) => FormatValue(value),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString()!
        };

    // The elements have no order, but the test for a wrong order must see the group as a whole.
    private static string FormatGroup(IEnumerable group, Graph? data, LoadedFormatter? loaded, string path)
        => Format(GetGrouping(group).GetProperty("Key")!.GetValue(group), data)
            + $": [{string.Join(' ', group.Cast<object?>().Select(v => Format(v, data, loaded, (path == "" ? "" : path + ".") + "[]")).Order(StringComparer.Ordinal))}]";

    // Only the type and the id, except when a value isn't the one that was saved.
    private static string FormatEntity(object entity, Graph? data)
    {
        var type = entity.GetType();
        var id = Graph.GetId(entity);
        var name = $"{type.Name}#{id}";
        if (data?.Get(type, id) is not { } saved || saved == entity)
        {
            return name;
        }

        var differences = type.GetProperties().Where(IsContent)
            .Select(p => (p.Name, Actual: FormatContent(p.GetValue(entity)), Saved: FormatContent(p.GetValue(saved))))
            .Where(p => p.Actual != p.Saved)
            .Select(p => $"{p.Name}={p.Actual}").ToList();
        return differences.Count == 0 ? name : $"{name}({string.Join(", ", differences)})";
    }

    // What is loaded with an entity or a value, without any navigation: scalars, and owned and complex values.
    private static bool IsContent(PropertyInfo property)
        => Expressions.IsScalar(property.PropertyType)
            || HelpDesk.IsOwned(property.PropertyType)
            || HelpDesk.IsComplex(property.PropertyType)
            || Expressions.IsJsonCollection(property.PropertyType)
            || property.PropertyType == typeof(List<Note>);

    private static string FormatContent(object? value)
        => value is IEnumerable values and not string ? FormatList(values, null) : Format(value);

    // Entities and notes come from tables, in any order unless the query has one. Other items come from JSON, which keeps theirs.
    private static string FormatList(IEnumerable list, Graph? data, bool isOrdered = false)
    {
        var items = list.Cast<object?>().ToList();
        var texts = items.Select(v => Format(v, data));
        return $"[{string.Join(' ', !isOrdered && items.Any(v => v is Note || v != null && HelpDesk.IsEntity(v.GetType())) ? texts.Order(StringComparer.Ordinal) : texts)}]";
    }

    private static string FormatValue(object value)
        => "{" + string.Join(
            ", ", value.GetType().GetProperties().Where(IsContent).Select(p => $"{p.Name}={FormatContent(p.GetValue(value))}")) + "}";

    private static Type GetGrouping(IEnumerable group)
        => group.GetType().GetInterfaces().FirstOrDefault(Expressions.IsGrouping) ?? typeof(object);

    private static string Describe(Exception exception)
        => $"{exception.GetType().Name}: {exception.Message}";

    private static Exception Innermost(Exception exception)
        => exception.InnerException is { } inner ? Innermost(inner) : exception;

    private static bool UsesHiddenAgents(Expression query)
    {
        var finder = new AgentFinder();
        finder.Visit(query);
        return finder.Found;
    }

    private sealed class AgentFinder : ExpressionVisitor
    {
        public bool Found { get; private set; }

        protected override Expression VisitMember(MemberExpression node)
        {
            // Not in a row: that is an agent from a join, which has no such problem.
            Found |= node.Member is PropertyInfo { PropertyType: var type, DeclaringType: var owner }
                && type == typeof(Agent)
                && HelpDesk.IsEntity(owner!);
            return base.VisitMember(node);
        }
    }

    /// <summary>Replaces what stands for a part of EF Core by the real one.</summary>
    private sealed class QueryPreparer(ParameterExpression root, HelpDesk db) : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType == typeof(Tables))
            {
                var set = typeof(HelpDesk).GetMethod(nameof(DbContext.Set), [])!.MakeGenericMethod(node.Method.GetGenericArguments());
                return ((IQueryable)set.Invoke(db, null)!).Expression;
            }

            if (node.Method.DeclaringType != typeof(Values))
            {
                return base.VisitMethodCall(node);
            }

            var value = Visit(node.Arguments[0]);
            var method = typeof(EF).GetMethod(node.Method.Name == nameof(Values.AsConstant) ? "Constant" : "Parameter");
            return method == null ? value : Expression.Call(method.MakeGenericMethod(value.Type), value);
        }

        protected override Expression VisitParameter(ParameterExpression node)
            => node == root ? ((IQueryable)db.Tickets).Expression : node;
    }
}
