// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class QueryChainTests
{
    private static readonly Graph Graph = Data.Graph(ModelKind.Plain);
    private static readonly List<Ticket> Tickets = Graph.Tickets;

    [Fact]
    public void Parse_and_ToExpression_round_trip()
        => Assert.All(
            Seeds.All.Values, seed => Assert.Equal(seed.Body.ToString(), QueryChain.Parse(seed.Body).ToExpression().ToString()));

    [Fact]
    public void Unsupported_operator_is_refused()
    {
        var exception = Assert.Throws<NotSupportedException>(() => Parse(tickets => tickets.Concat(tickets)));

        Assert.Contains("Concat", exception.Message);
        Assert.Contains("GroupBy", exception.Message);
    }

    [Fact]
    public void Changing_a_key_type_updates_later_steps()
    {
        var chain = Parse(
            tickets => tickets.GroupBy(t => t.Channel).Select(g => new Row<Channel, int>(g.Key, g.Count())).OrderBy(r => r.A));

        var changed = chain.With(0, chain.Steps[0] with { Arguments = [Lambda<string?>(t => t.Title)] })!;

        Assert.Equal(
            Tickets.GroupBy(t => t.Title).Select(g => new Row<string?, int>(g.Key, g.Count())).OrderBy(r => r.A),
            InMemory.Run(changed.ToExpression(), changed.Root, Graph));
    }

    [Fact]
    public void Composite_key_is_read_through_its_first_member()
    {
        var chain = Parse(tickets => tickets.GroupBy(t => t.Channel).Select(g => new Row<Channel, int>(g.Key, g.Count())));

        var composite = chain.With(
            0, chain.Steps[0] with { Arguments = [Lambda(t => new Row<string?, bool>(t.Title, t.IsOpen))] })!;
        Assert.Contains("A = g.Key.A", composite.ToExpression().ToString());

        var simple = composite.With(0, chain.Steps[0])!;
        Assert.Equal(chain.ToExpression().ToString(), simple.ToExpression().ToString());
    }

    [Fact]
    public void Removing_a_member_that_is_used_later_returns_null()
    {
        var chain = Parse(tickets => tickets.Select(t => new Row<int, string?>(t.Id, t.Title)).OrderBy(r => r.B));

        Assert.Null(chain.With(0, chain.Steps[0] with { Arguments = [Lambda(t => new Row<int>(t.Id))] }));
    }

    [Fact]
    public void Type_that_does_not_fit_a_later_operator_returns_null()
    {
        var chain = Parse(tickets => tickets.Select(t => new Row<int>(t.Id)).Where(r => r.A > 3));

        Assert.Null(chain.With(0, chain.Steps[0] with { Arguments = [Lambda(t => new Row<string?>(t.Title))] }));
    }

    private static LambdaExpression Lambda<T>(Expression<Func<Ticket, T>> lambda)
        => lambda;

    private static QueryChain Parse(Expression<Func<IQueryable<Ticket>, IQueryable>> query)
        => QueryChain.Parse(query.Body);
}
