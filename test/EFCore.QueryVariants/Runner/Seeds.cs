// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;
using System.Reflection;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>The queries to start from. To work on a bug, add its query here, projecting into <see cref="Row{TA}" /> and its siblings.</summary>
public static class Seeds
{
    public static IReadOnlyDictionary<string, Expression<Func<IQueryable<Ticket>, IQueryable>>> All { get; }
        = new Dictionary<string, Expression<Func<IQueryable<Ticket>, IQueryable>>>
        {
            // A test that shipped with https://redirect.github.com/dotnet/efcore/pull/38668, the change that caused #40074.
            ["GroupByCountOverNavigation"] = Seed(
                tickets => tickets.GroupBy(t => t.Channel)
                    .Select(g => new Row<Channel, int>(g.Key, g.Count(t => t.Order!.Status == Status.Shipped)))),

            // https://redirect.github.com/dotnet/efcore/issues/40074
            ["Issue40074"] = Seed(
                tickets => tickets.GroupBy(t => t.Channel)
                    .Select(
                        g => new Row<Channel, int, int>(
                            g.Key, g.Count(t => t.Comments.Any()), g.Count(t => t.Order!.Status == Status.Shipped)))),

            ["WhereEnum"] = Seed(tickets => tickets.Where(t => t.Channel == Channel.Web)),

            ["WhereContainsVariable"] = WhereContains([1, 2, 3]),

            ["WhereOrderedPage"] = Seed(tickets => tickets.Where(t => t.Priority > 1).OrderBy(t => t.Id).Skip(1).Take(5)),

            ["SelectManyComments"] = Seed(
                tickets => tickets.SelectMany(t => t.Comments, (t, c) => new Row<Ticket, Comment>(t, c))
                    .Select(r => new Row<int, int>(r.A.Id, r.B.Length))),

            ["SelectManyDefaultIfEmpty"] = Seed(
                tickets => tickets.SelectMany(t => t.Comments.DefaultIfEmpty(), (t, c) => new OptionalRow<Ticket, Comment>(t, c))
                    .Select(r => new Row<int, int?>(r.A.Id, (int?)r.B!.Length))),

            ["JoinAgents"] = Seed(
                tickets => tickets.Join(Tables.All<Agent>(), t => t.AgentId, a => a.Id, (t, a) => new Row<Ticket, Agent>(t, a))
                    .Select(r => new Row<int, string>(r.A.Id, r.B.Name))),

            // https://github.com/prolepsis-dotnet/efcore/issues/119
            ["GroupByDistinctJoinedEntity"] = Seed(
                tickets => tickets.Join(Tables.All<Agent>(), t => t.AgentId, a => a.Id, (t, a) => new Row<Ticket, Agent>(t, a))
                    .GroupBy(r => r.A.Channel)
                    .Select(
                        g => new Row<Channel, int, int>(
                            g.Key, g.Select(r => r.B).Distinct().Count(), g.Select(r => r.B).Distinct().Sum(a => a.Level)))),

            ["GroupByDistinctUnrepeatedEntity"] = Seed(
                tickets => tickets.GroupBy(t => t.Channel)
                    .Select(g => new Row<Channel, int, int>(g.Key, g.Distinct().Count(), g.Distinct().Sum(t => t.Priority)))),

            // https://github.com/prolepsis-dotnet/efcore/issues/120
            ["SumOverOuterColumn"] = Seed(
                tickets => tickets.Select(t => new Row<int, int>(t.Id, t.Comments.Sum(int (c) => t.Priority)))),

            ["GroupBySumOverOuterColumn"] = Seed(
                tickets => tickets.Select(
                    t => new Row<int, int?>(
                        t.Id, t.Comments.GroupBy(c => c.AuthorId).Select(int? (g) => g.Sum(int (c) => t.Priority)).Max()))),

            ["SumOverOuterGroup"] = Seed(
                tickets => tickets.GroupBy(t => t.Channel)
                    .Select(
                        g => new Row<Channel, int, int>(
                            g.Key, Tables.All<Order>().Sum(int (o) => g.Max(int (t) => t.Priority)),
                            Tables.All<Order>().Count(o => o.Total > g.Max(int (t) => t.Priority))))),

            ["LeftJoinOrders"] = Seed(
                tickets => tickets.LeftJoin(Tables.All<Order>(), t => t.OrderId, o => (int?)o.Id, (t, o) => new OptionalRow<Ticket, Order>(t, o))
                    .Select(r => new Row<int, int?>(r.A.Id, (int?)r.B!.Total))),

            ["GroupJoinComments"] = Seed(
                tickets => tickets
                    .GroupJoin(Tables.All<Comment>(), t => t.Id, c => c.TicketId, (t, matches) => new Row<Ticket, IEnumerable<Comment>>(t, matches))
                    .SelectMany(x => x.B.DefaultIfEmpty(), (x, c) => new OptionalRow<Ticket, Comment>(x.A, c))
                    .Select(r => new Row<int, int?>(r.A.Id, (int?)r.B!.Length))),

            ["SelectScalars"] = Seed(tickets => tickets.Select(t => new Row<int, string?>(t.Id, t.Title))),

            // https://redirect.github.com/dotnet/efcore/issues/11881
            ["StartsWithVariable"] = WhereStartsWith("b"),

            // https://redirect.github.com/dotnet/efcore/issues/35950
            ["DefaultIfEmptyValues"] = Seed(
                tickets => tickets
                    .SelectMany(
                        t => t.Comments.Where(c => c.TicketId > 500).OrderBy(c => c.Id).Take(1).Select(c => c.Length).DefaultIfEmpty(),
                        (t, i) => new Row<Ticket, int>(t, i))
                    .Select(r => new Row<int>(r.B))),

            // https://redirect.github.com/dotnet/efcore/issues/37204
            ["NullableListParameter"] = WhereParameterContains(["10", "a", "aa"]),

            // https://redirect.github.com/dotnet/efcore/issues/25566
            ["MinBy"] = Seed(tickets => tickets.Select(t => new Row<int, int?>(t.Id, (int?)t.Comments.MinBy(c => c.Id)!.Length))),

            // https://redirect.github.com/dotnet/efcore/issues/36247
            ["ConvertedEnumCast"] = Seed(tickets => tickets.Where(t => ((string)(object)t.Source).StartsWith("W"))),

            // https://redirect.github.com/dotnet/efcore/issues/7776
            ["SharedSubquery"] = Seed(
                tickets => tickets
                    .Select(
                        t => new OptionalRow<Ticket, Comment>(
                            t, Tables.All<Comment>().OrderByDescending(c => c.Id).FirstOrDefault(c => c.TicketId == t.Id)))
                    .Select(r => new Row<int, int?, int?>(r.A.Id, (int?)r.B!.Length, r.B!.AuthorId))),

            // https://redirect.github.com/dotnet/efcore/issues/37081
            ["ReadOnlyListContains"] = WhereSetContains(new HashSet<int> { 1, 2 }),

            // Hierarchies.
            ["TphCast"] = Seed(
                tickets => tickets.Where(t => t.Asset is Device)
                    .Select(t => new Row<int, int?>(t.Id, (int?)((Device)t.Asset!).Memory))),

            ["TphTable"] = Seed(
                tickets => Tables.All<Asset>().OfType<Device>().Where(d => d.Cost > 0).OrderBy(d => d.Id)
                    .Select(d => new Row<int, string?>(d.Id, d.Serial))),

            ["TphEntities"] = Seed(
                tickets => tickets.OrderBy(t => t.Id).Select(t => new OptionalRow<int, Asset>(t.Id, t.Asset!))),

            ["TptNavigation"] = Seed(
                tickets => tickets.Select(t => new Row<int, string?>(t.Id, (t.Customer as Person)!.Nickname))),

            ["TptEntities"] = Seed(tickets => Tables.All<Party>().Where(a => a.Rating > 1)),

            ["TpcCollection"] = Seed(
                tickets => tickets.Select(t => new Row<int, int>(t.Id, t.Payments.OfType<Card>().Count()))),

            ["TpcGroupByType"] = Seed(
                tickets => Tables.All<Payment>().GroupBy(a => a is Card)
                    .Select(g => new Row<bool, int>(g.Key, g.Sum(a => a.Amount)))),

            ["JoinDerived"] = Seed(
                tickets => tickets.Join(Tables.All<Licence>(), t => t.AssetId, l => (int?)l.Id, (t, l) => new Row<Ticket, Licence>(t, l))
                    .Select(r => new Row<int, int?>(r.A.Id, (int?)r.B.Vendor!.Employees))),

            ["DerivedCollection"] = Seed(
                tickets => tickets.SelectMany(t => (t.Customer as Company)!.Staff, (t, pe) => new Row<Ticket, Person>(t, pe))
                    .Select(r => new Row<int, int>(r.A.Id, r.B.Age))),

            // Complex and owned types.
            ["ComplexWhere"] = Seed(tickets => tickets.Where(t => t.Address.Zip > 1 && t.Billing!.City == "b")),

            ["ComplexEquality"] = Seed(tickets => tickets.Where(t => t.Address == t.Billing)),

            ["ComplexProjection"] = Seed(
                tickets => tickets.OrderBy(t => t.Id).Select(t => new OptionalRow<int, Address>(t.Id, t.Billing!))),

            ["ComplexDistinct"] = Seed(tickets => tickets.Select(t => new Row<Address>(t.Address)).Distinct()),

            ["OwnedWhere"] = Seed(tickets => tickets.Where(t => t.Caller != null && (int?)t.Caller.Visit!.Day == 1)),

            ["OwnedProjection"] = Seed(tickets => tickets.Select(t => new OptionalRow<int, Caller>(t.Id, t.Caller!))),

            ["OwnedCollection"] = Seed(
                tickets => tickets.Where(t => t.Notes.Any(n => n.IsPinned))
                    .Select(t => new Row<int, int>(t.Id, t.Notes.Sum(n => n.Size)))),

            ["OwnedSelectMany"] = Seed(
                tickets => tickets.SelectMany(t => t.Notes, (t, n) => new Row<Ticket, Note>(t, n))
                    .GroupBy(r => r.A.Channel).Select(g => new Row<Channel, int>(g.Key, g.Max(r => r.B.Size)))),

            // JSON columns and primitive collections.
            ["JsonComplex"] = Seed(tickets => tickets.Where(t => t.Profile.Size > 1 && t.Profile.Theme == "a")),

            ["JsonComplexProjection"] = Seed(
                tickets => tickets.OrderBy(t => t.Id).Select(t => new OptionalRow<int, Profile>(t.Id, t.Draft!))),

            ["JsonComplexCollection"] = Seed(
                tickets => tickets.SelectMany(t => t.Profile.Entries, (t, e) => new Row<Ticket, Entry>(t, e))
                    .Where(r => r.B.Value > 0).Select(r => new Row<int, int>(r.A.Id, r.B.Value))),

            ["JsonOwned"] = Seed(
                tickets => tickets.Where(t => t.Agent.Meta != null && t.Agent.Meta.Tags.Any(x => x.Weight > 0))
                    .Select(t => new Row<int, int>(t.Id, t.Agent.Alerts.Count(a => a.Severity > 0)))),

            ["PrimitiveCollection"] = Seed(
                tickets => tickets.Where(t => t.Codes.Contains(t.Priority)).Select(t => new Row<int, int>(t.Id, t.Codes.Sum(c => c)))),

            ["PrimitiveIndex"] = Seed(
                tickets => tickets.Where(t => (int?)t.Profile.Marks[0] == 1).Select(t => new Row<int, int?>(t.Id, (int?)t.Draft!.Marks[1]))),

            ["JsonOwnedProjection"] = Seed(tickets => tickets.Select(t => new Row<int, List<Alert>>(t.Id, t.Agent.Alerts))),

            ["CollectionProjection"] = Seed(tickets => tickets.Select(t => new Row<int, List<int>>(t.Id, t.Codes))),

            // Set operations, loading and split queries.
            ["Union"] = Seed(tickets => tickets.Where(t => t.Priority > 1).Union(Tables.All<Ticket>().Where(t => t.IsOpen))),

            ["ConcatRows"] = Seed(
                tickets => tickets.Where(t => t.IsOpen).Select(t => new Row<Channel, int?>(t.Channel, t.Score))
                    .Concat(Tables.All<Ticket>().Where(t => t.Priority > 2).Select(t => new Row<Channel, int?>(t.Channel, t.Score)))),

            ["ExceptPaged"] = Seed(
                tickets => tickets.Where(t => t.Priority > 0).Except(Tables.All<Ticket>().OrderBy(t => t.Id).Take(3))
                    .OrderBy(t => t.Id).Skip(1).Take(4)),

            ["IntersectAssets"] = Seed(
                tickets => Tables.All<Asset>().Where(a => a.Cost > 0).Intersect(Tables.All<Asset>().Where(a => a.Label != null))),

            ["Include"] = Seed(tickets => tickets.Where(t => t.Priority > 0).Include(t => t.Comments).ThenInclude(c => c.Author)),

            ["IncludeFiltered"] = Seed(
                tickets => tickets.Include(t => t.Comments.Where(c => c.Length > 2).OrderByDescending(c => c.Id).Take(2))
                    .Include(t => t.Order).ThenInclude(o => o!.Lines).OrderBy(t => t.Id).Skip(1).Take(5).AsSplitQuery()),

            ["IncludeHierarchy"] = Seed(
                tickets => tickets.Where(t => t.IsOpen).Include(t => t.Asset).Include(t => t.Customer)
                    .ThenInclude(c => ((Person)c).Employer).Include(t => t.Payments)),

            ["SplitProjection"] = Seed(
                tickets => tickets.Where(t => t.Priority > 0).OrderBy(t => t.Id).Take(6)
                    .Select(t => new Row<int, List<Comment>>(t.Id, t.Comments.OrderBy(c => c.Id).ToList())).AsSplitQuery()),

            // Many-to-many, and lists.
            ["ManyToMany"] = Seed(
                tickets => tickets.Where(t => t.Labels.Any(l => l.Weight > 0))
                    .Select(t => new Row<int, int>(t.Id, t.Labels.Count(l => l.Tickets.Count() > 2)))),

            ["IncludeManyToMany"] = Seed(tickets => tickets.Include(t => t.Labels).Where(t => t.Priority > 1).AsSplitQuery()),

            ["SharedList"] = SharedList([1, 2, 3]),

            ["AllOverList"] = AllOverList([1, 2]),

            ["MaxOverInlineArray"] = Seed(
                tickets => tickets.Where(t => new[] { t.Priority, 2, t.Id }.Max() > 2)
                    .Select(t => new Row<int, int>(t.Id, new[] { t.Priority, t.AgentId }.Min()))),

            ["HierarchyValues"] = Seed(tickets => Tables.All<Asset>().Select(a => new Row<int, int?>(a.Id, (int?)a.Place!.Lat)))
        };

    private static Expression<Func<IQueryable<Ticket>, IQueryable>> WhereSetContains(IReadOnlySet<int> ids)
        => Seed(tickets => tickets.Where(t => ids.Contains(t.Id)));

    // The parameter must not be a list. That is why there is a Select.
    private static Expression<Func<IQueryable<Ticket>, IQueryable>> WhereParameterContains(List<string?> titles)
        => Seed(tickets => tickets.Where(t => Values.AsParameter(titles.Select(x => x)).Contains(t.Title)));

    private static Expression<Func<IQueryable<Ticket>, IQueryable>> WhereStartsWith(string prefix)
        => Seed(tickets => tickets.Where(t => t.Title!.StartsWith(prefix)));

    private static Expression<Func<IQueryable<Ticket>, IQueryable>> SharedList(HashSet<int> ids)
        => Seed(tickets => tickets.Where(t => ids.Contains(t.Id) || ids.Contains(t.Priority)));

    private static Expression<Func<IQueryable<Ticket>, IQueryable>> AllOverList(IReadOnlyList<int> values)
        => Seed(tickets => tickets.Where(t => values.All(v => v != t.Priority) || values.Any(v => v > t.Id)));

    private static Expression<Func<IQueryable<Ticket>, IQueryable>> WhereContains(List<int> ids)
        => Seed(tickets => tickets.Where(t => ids.Contains(t.Id)));

    /// <summary>Creates a row the way the compiler creates an anonymous type, so that EF Core knows which value each member has.</summary>
    public static NewExpression NewRow(IReadOnlyList<Expression> values)
    {
        var definition = values.Count switch
        {
            1 => typeof(Row<>),
            // An entity from a subquery can be missing.
            2 when HelpDesk.HasMembers(values[1].Type) && (values[1] is MethodCallExpression || Expressions.IsOptional(values[1]))
                => typeof(OptionalRow<,>),
            2 => typeof(Row<,>),
            3 => typeof(Row<,,>),
            4 => typeof(Row<,,,>),
            _ => throw new ArgumentException($"A row can't have {values.Count} values.")
        };
        return NewRow(definition.MakeGenericType(values.Select(v => v.Type).ToArray()), values);
    }

    public static NewExpression NewRow(Type type, IReadOnlyList<Expression> values)
        => Expression.New(
            type.GetConstructors().Single(c => c.GetParameters().Length == values.Count),
            values,
            "ABCD"[..values.Count].Select(name => (MemberInfo)type.GetProperty(name.ToString())!));

    private static Expression<Func<IQueryable<Ticket>, IQueryable>> Seed(Expression<Func<IQueryable<Ticket>, IQueryable>> query)
        => (Expression<Func<IQueryable<Ticket>, IQueryable>>)NameRowMembers(query);

    /// <summary>The compiler does this only for anonymous types.</summary>
    public static Expression NameRowMembers(Expression expression)
        => new RowMemberAdder().Visit(expression);

    private sealed class RowMemberAdder : ExpressionVisitor
    {
        protected override Expression VisitNew(NewExpression node)
            => node.Members == null && typeof(IRow).IsAssignableFrom(node.Type)
                ? NewRow(node.Type, Visit(node.Arguments))
                : base.VisitNew(node);
    }
}
