// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class JoinChainTests
{
    private static readonly Graph Graph = Data.Graph(ModelKind.Plain);

    private static readonly Dictionary<string, Expression<Func<IQueryable<Ticket>, IQueryable>>> Joins = new()
    {
        ["SelectMany"] = tickets => tickets.SelectMany(t => t.Comments, (t, c) => new Row<Ticket, Comment>(t, c)),
        ["SelectMany with DefaultIfEmpty"]
            = tickets => tickets.SelectMany(t => t.Comments.DefaultIfEmpty(), (t, c) => new Row<Ticket, Comment?>(t, c)),
        ["SelectMany on a table"] = tickets => tickets.SelectMany(
            t => Tables.All<Agent>().Where(a => a.Level == t.Priority), (t, a) => new Row<Ticket, Agent>(t, a)),
        ["SelectMany of values"] = tickets => tickets.SelectMany(
            t => t.Comments.Select(c => c.Length).DefaultIfEmpty(), (t, i) => new Row<Ticket, int>(t, i)),
        ["Join"] = tickets => tickets.Join(Tables.All<Agent>(), t => t.AgentId, a => a.Id, (t, a) => new Row<Ticket, Agent>(t, a)),
        ["LeftJoin"] = tickets => tickets.LeftJoin(
            Tables.All<Order>(), t => t.OrderId, o => (int?)o.Id, (t, o) => new Row<Ticket, Order?>(t, o)),
        ["GroupJoin"] = tickets => tickets
            .GroupJoin(Tables.All<Comment>(), t => t.Id, c => c.TicketId, (t, matches) => new Row<Ticket, IEnumerable<Comment>>(t, matches))
            .SelectMany(x => x.B.DefaultIfEmpty(), (x, c) => new Row<Ticket, Comment?>(x.A, c))
    };

    public static TheoryData<string, int> Kinds
        => new()
        {
            { "SelectMany", 21 }, { "SelectMany with DefaultIfEmpty", 24 }, { "SelectMany on a table", 11 }, { "SelectMany of values", 24 },
            { "Join", 14 }, { "LeftJoin", 14 }, { "GroupJoin", 24 }
        };

    [Theory, MemberData(nameof(Kinds))]
    public void Join_round_trips(string kind, int count)
    {
        var query = Joins[kind];

        var chain = QueryChain.Parse(query.Body);

        Assert.Single(chain.Steps);
        Assert.Equal(CSharpPrinter.Print(query.Body), CSharpPrinter.Print(chain.ToExpression()));
        Assert.Equal(count, InMemory.Run(chain.ToExpression(), chain.Root, Graph).Count);
    }

    [Theory, MemberData(nameof(Kinds))]
    public void Join_works_on_ef_core(string kind, int count)
    {
        using var database = new TestDatabase();
        var chain = QueryChain.Parse(Joins[kind].Body);

        var line = database.Run(chain.ToExpression(), chain.Root);

        Assert.Equal((Outcome.Ok, null), (line.Outcome, line.Error));
        Assert.Equal(count, line.Expected!.Split("} {").Length);
    }

    [Theory, InlineData("Join", false), InlineData("SelectMany", false), InlineData("LeftJoin", true), InlineData("GroupJoin", true),
     InlineData("SelectMany with DefaultIfEmpty", true)]
    public void Optional_side_is_known(string kind, bool isOptional)
    {
        var chain = QueryChain.Parse(Joins[kind].Body);
        var row = Expression.Parameter(chain.ElementTypes[^1], "r");

        Assert.Equal(isOptional, Expressions.IsOptional(Expression.Property(row, "B")));
        Assert.False(Expressions.IsOptional(Expression.Property(row, "A")));
        Assert.Contains(
            Expressions.Scalars(row), s => s.ToString() == (isOptional ? "Convert(r.B.Id, Nullable`1)" : "r.B.Id"));
    }

    [Fact]
    public void Optional_value_must_be_cast()
    {
        Assert.Null(TryParse(Then(r => new Row<int>(r.B!.Length))));
        Assert.NotNull(TryParse(Then(r => new Row<int?>((int?)r.B!.Length))));
        Assert.NotNull(TryParse(Then(r => new Row<bool>(r.B!.Length == 3))));

        static Expression Then<T>(Expression<Func<Row<Ticket, Comment?>, T>> selector)
        {
            var source = (Expression<Func<IQueryable<Ticket>, IQueryable<Row<Ticket, Comment?>>>>)(
                tickets => tickets.SelectMany(t => t.Comments.DefaultIfEmpty(), (t, c) => new Row<Ticket, Comment?>(t, c)));
            return Expression.Call(typeof(Queryable), "Select", [typeof(Row<Ticket, Comment?>), typeof(T)], source.Body, selector);
        }
    }

    [Fact]
    public void Paging_after_a_join_needs_both_ids()
    {
        Assert.Null(TryParse(Page(rows => rows.OrderBy(r => r.A.Id))));
        Assert.Null(TryParse(Page(rows => rows.OrderBy(r => r.B.Id))));
        Assert.NotNull(TryParse(Page(rows => rows.OrderBy(r => r.B.Id).ThenBy(r => r.A.Id))));

        static Expression Page(Expression<Func<IQueryable<Row<Ticket, Comment>>, IOrderedQueryable<Row<Ticket, Comment>>>> order)
            => Expression.Call(
                typeof(Queryable), "Take", [typeof(Row<Ticket, Comment>)],
                new NodeReplacer(order.Parameters[0], Joins["SelectMany"].Body).Visit(order.Body)!, Expression.Constant(3));
    }

    [Fact]
    public void Paging_before_a_join_is_allowed()
        => Assert.NotNull(
            TryParse(
                ((Expression<Func<IQueryable<Ticket>, IQueryable>>)(tickets => tickets.OrderBy(t => t.Id).Take(3)
                    .SelectMany(t => t.Comments, (t, c) => new Row<Ticket, Comment>(t, c)))).Body));

    [Fact]
    public void Keys_of_a_join_have_both_ids()
    {
        var chain = QueryChain.Parse(Joins["LeftJoin"].Body);
        var row = Expression.Parameter(chain.ElementTypes[^1], "r");

        Assert.Equal(["r.A.Id, Convert(r.B.Id, Nullable`1)"], chain.GetKeys(1, row).Select(k => string.Join(", ", k)));
    }

    [Fact]
    public void Inserting_a_join_updates_later_steps()
    {
        var chain = QueryChain.Parse(
            ((Expression<Func<IQueryable<Ticket>, IQueryable>>)(tickets => tickets.Where(t => t.Comments.Any(c => c.Length > t.Priority))
                .GroupBy(t => t.Channel).Select(g => new Row<Channel, int>(g.Key, g.Count(t => t.Order!.Status == Status.Shipped))))).Body);

        var changed = chain.Insert(0, QueryChain.Parse(Joins["Join"].Body).Steps[0])!;

        Assert.Equal(
            "db.Tickets.Join(db.Agents, t => t.AgentId, a => a.Id, (t, a) => new { A = t, B = a })"
            + ".Where(t => t.A.Comments.Any(c => c.Length > t.A.Priority)).GroupBy(t => t.A.Channel)"
            + ".Select(g => new { A = g.Key, B = g.Count(t => t.A.Order.Status == Status.Shipped) })",
            CSharpPrinter.Print(changed.ToExpression()));
        Assert.Equal(
            InMemory.Run(chain.ToExpression(), chain.Root, Graph), InMemory.Run(changed.ToExpression(), changed.Root, Graph));
        Assert.Equal(CSharpPrinter.Print(chain.ToExpression()), CSharpPrinter.Print(changed.Without(0)!.ToExpression()));
    }

    [Fact]
    public void Dropping_a_join_reads_the_outer_element()
    {
        var outer = QueryChain.Parse(Where(r => r.A.Id == 3));
        var inner = QueryChain.Parse(Where(r => r.B.Id == 3));

        Assert.Equal("db.Tickets.Where(r => r.Id == 3)", CSharpPrinter.Print(outer.Without(0)!.ToExpression()));
        Assert.Null(inner.Without(0));

        static Expression Where(Expression<Func<Row<Ticket, Comment>, bool>> predicate)
            => Expression.Call(typeof(Queryable), "Where", [typeof(Row<Ticket, Comment>)], Joins["SelectMany"].Body, predicate);
    }

    [Fact]
    public void Joins_can_follow_each_other()
    {
        var agents = QueryChain.Parse(Joins["Join"].Body).Steps[0];
        var chain = QueryChain.Parse(Joins["SelectMany"].Body).Add(agents)!;

        Assert.Equal(
            "db.Tickets.SelectMany(t => t.Comments, (t, c) => new { A = t, B = c })"
            + ".Join(db.Agents, t => t.A.AgentId, a => a.Id, (t, a) => new { A = t, B = a })",
            CSharpPrinter.Print(chain.ToExpression()));
        Assert.Equal(["r.A.A.Id, r.A.B.Id, r.B.Id"],
            chain.GetKeys(2, Expression.Parameter(chain.ElementTypes[^1], "r")).Select(k => string.Join(", ", k)));
        Assert.Equal(CSharpPrinter.Print(QueryChain.Parse(Joins["Join"].Body).ToExpression()), CSharpPrinter.Print(chain.Without(0)!.ToExpression()));
        Assert.Equal(CSharpPrinter.Print(Joins["SelectMany"].Body), CSharpPrinter.Print(chain.Without(1)!.ToExpression()));
    }

    [Fact]
    public void Other_join_results_are_refused()
        => Assert.Contains(
            "SelectMany",
            Assert.Throws<NotSupportedException>(
                () => QueryChain.Parse(
                    ((Expression<Func<IQueryable<Ticket>, IQueryable>>)(tickets => tickets.SelectMany(
                        t => t.Comments, (t, c) => new Row<int, int>(t.Id, c.Id)))).Body)).Message);

    private static QueryChain? TryParse(Expression body)
    {
        try
        {
            return QueryChain.Parse(body);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
