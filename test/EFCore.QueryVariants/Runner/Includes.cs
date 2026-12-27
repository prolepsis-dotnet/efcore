// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections;
using System.Linq.Expressions;
using System.Reflection;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>A navigation that a query loads, with what it loads from there.</summary>
public sealed class IncludeNode(LambdaExpression lambda)
{
    public LambdaExpression Lambda { get; } = lambda;

    /// <summary>The navigation that the lambda starts with, after its filters and orderings.</summary>
    public PropertyInfo Navigation { get; } = (PropertyInfo)GetMember(lambda.Body).Member;

    /// <summary>Whether the lambda orders the collection, so that the order of what is loaded counts.</summary>
    public bool IsOrdered { get; } = Ordered(lambda.Body);

    public List<IncludeNode> Children { get; } = [];

    public static MemberExpression GetMember(Expression body)
        => body is MethodCallExpression call ? GetMember(call.Arguments[0]) : (MemberExpression)body;

    private static bool Ordered(Expression body)
        => body is MethodCallExpression call && (call.Method.Name.StartsWith("OrderBy", StringComparison.Ordinal) || Ordered(call.Arguments[0]));
}

/// <summary>
///     What the <c>Include</c> calls of a query load, by where the included entity is in a row of the result: "" for the row itself, "A.B" for
///     a part of it, and "[]" for the elements of a group.
/// </summary>
public static class Includes
{
    public static bool IsInclude(MethodInfo method)
        => method.DeclaringType == typeof(EntityFrameworkQueryableExtensions)
            && method.Name is nameof(EntityFrameworkQueryableExtensions.Include) or nameof(EntityFrameworkQueryableExtensions.ThenInclude);

    public static bool IsSplitQuery(MethodInfo method)
        => method.DeclaringType == typeof(RelationalQueryableExtensions)
            && method.Name == nameof(RelationalQueryableExtensions.AsSplitQuery);

    public static bool Any(Expression query)
    {
        var finder = new Finder();
        finder.Visit(query);
        return finder.Found;
    }

    public static IReadOnlyDictionary<string, List<IncludeNode>> Find(Expression query)
    {
        if (query is not MethodCallExpression { Method: var method, Arguments: var arguments } || method.DeclaringType == typeof(Tables))
        {
            return new Dictionary<string, List<IncludeNode>>();
        }

        var includes = Find(arguments[0]).ToDictionary();
        if (IsInclude(method))
        {
            var node = new IncludeNode(Expected.Unquote(arguments[1]));
            var roots = includes.TryGetValue("", out var list) ? list.ToList() : [];
            if (method.Name == nameof(EntityFrameworkQueryableExtensions.Include))
            {
                roots.Add(node);
            }
            else
            {
                // It goes on from the navigation that was included last.
                var parent = roots[^1];
                while (parent.Children.Count > 0 && Continues(parent.Children[^1], node))
                {
                    parent = parent.Children[^1];
                }

                parent.Children.Add(node);
            }

            includes[""] = roots;
            return includes;

            static bool Continues(IncludeNode parent, IncludeNode child)
                => child.Lambda.Parameters[0].Type.IsAssignableFrom(GetTarget(parent));
        }

        if (method.DeclaringType != typeof(Queryable))
        {
            return includes;
        }

        switch (method.Name)
        {
            case "Join" or "SelectMany" or "LeftJoin":
                return includes.ToDictionary(i => Combine("A", i.Key), i => i.Value);
            case "GroupBy":
                return includes.ToDictionary(i => Combine("[]", i.Key), i => i.Value);
            case "GroupJoin":
                return includes.ToDictionary(i => Combine("A", i.Key), i => i.Value);
            case "Select":
                var lambda = Expected.Unquote(arguments[1]);
                var result = new Dictionary<string, List<IncludeNode>>();
                var values = lambda.Body is NewExpression { Members: { } members } row
                    ? row.Arguments.Select((a, i) => (Name: members[i].Name, Value: a))
                    : [(Name: "", Value: lambda.Body)];
                foreach (var (name, value) in values)
                {
                    if (GetPath(value, lambda.Parameters[0]) is not { } path)
                    {
                        continue;
                    }

                    foreach (var (key, nodes) in includes)
                    {
                        if (path == "" || key == path || key.StartsWith(path + ".", StringComparison.Ordinal))
                        {
                            result[Combine(name, key[path.Length..].TrimStart('.'))] = nodes;
                        }
                    }
                }

                return result;
            default:
                return includes;
        }

        static string Combine(string first, string rest)
            => first == "" ? rest : rest == "" ? first : first + "." + rest;

        static string? GetPath(Expression value, ParameterExpression element)
            => value == element ? ""
                : value is MemberExpression { Expression: { } instance, Member.Name: var name } && GetPath(instance, element) is { } path
                    ? Combine(path, name)
                    : null;
    }

    private static Type GetTarget(IncludeNode node)
        => node.Navigation.PropertyType is { IsGenericType: true } list ? list.GetGenericArguments()[0] : node.Navigation.PropertyType;

    private sealed class Finder : ExpressionVisitor
    {
        public bool Found { get; private set; }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            Found |= IsInclude(node.Method);
            return base.VisitMethodCall(node);
        }
    }
}

/// <summary>Writes what was loaded into the entities of a result, or what should have been.</summary>
public sealed class LoadedFormatter
{
    private readonly IReadOnlyDictionary<string, List<IncludeNode>> _includes;
    private readonly Dictionary<IncludeNode, Func<object, object?>> _expected = [];

    /// <param name="includes">What the query includes.</param>
    /// <param name="root">The parameter that stands for the tickets.</param>
    /// <param name="graph">
    ///     The objects in memory when the expected result is written: the filters and orderings of an include are applied to them. Null for a
    ///     result of the database, which has them applied already.
    /// </param>
    public LoadedFormatter(IReadOnlyDictionary<string, List<IncludeNode>> includes, ParameterExpression root, Graph? graph)
    {
        _includes = includes;
        if (graph != null)
        {
            foreach (var node in includes.Values.SelectMany(Flatten))
            {
                var lambda = (LambdaExpression)new Expected(root, graph).Visit(node.Lambda);
                var load = lambda.Compile();
                _expected[node] = e => load.DynamicInvoke(e);
            }
        }

        static IEnumerable<IncludeNode> Flatten(IEnumerable<IncludeNode> nodes)
            => nodes.SelectMany(n => Flatten(n.Children).Prepend(n));
    }

    public bool IsEmpty
        => _includes.Count == 0;

    /// <summary>What is loaded into an entity that is at this place of a row, or "" when nothing is.</summary>
    public string Loaded(string path, object entity, Func<object, string> format)
        => _includes.TryGetValue(path, out var nodes) ? Loaded(nodes, entity, format) : "";

    private string Loaded(IReadOnlyList<IncludeNode> nodes, object entity, Func<object, string> format)
    {
        // The same navigation can be included more than once, to go on in different directions.
        var parts = nodes
            .Where(n => n.Navigation.DeclaringType!.IsInstanceOfType(entity))
            .GroupBy(n => n.Navigation.Name)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(
                g =>
                {
                    var node = g.First();
                    var children = g.SelectMany(n => n.Children).ToList();
                    var value = _expected.TryGetValue(node, out var load) ? load(entity) : node.Navigation.GetValue(entity);
                    var text = value switch
                    {
                        null => "null",
                        IEnumerable list => Join(list.Cast<object>().Select(One), node.IsOrdered),
                        _ => One(value)
                    };
                    return $"{g.Key}={text}";

                    string One(object target)
                        => format(target) + Loaded(children, target, format);
                })
            .ToList();
        return parts.Count == 0 ? "" : $"<{string.Join("; ", parts)}>";

        static string Join(IEnumerable<string> items, bool isOrdered)
            => $"[{string.Join(' ', isOrdered ? items : items.Order(StringComparer.Ordinal))}]";
    }
}
