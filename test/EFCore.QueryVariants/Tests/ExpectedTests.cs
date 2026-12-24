// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class ExpectedTests
{
    private static readonly Graph Graph = Data.Graph(ModelKind.Plain);
    private static readonly List<Ticket> Tickets = Graph.Tickets;

    [Fact]
    public void Reading_through_a_null_reference_gives_null()
        => Assert.Equal(
            Tickets.Count(t => t.Order == null),
            Run<int?>(tickets => tickets.Select(t => (int?)t.Order!.Total)).Count(total => total == null));

    [Fact]
    public void Null_is_not_equal_to_a_value()
        => Assert.Equal(
            Ids(Tickets.Where(t => t.Order == null || t.Order.Status == Status.Shipped)),
            Ids(Run<Ticket>(tickets => tickets.Where(t => t.Order!.Status != Status.Open))));

    [Fact]
    public void Null_does_not_equal_a_value()
        => Assert.Equal(
            Ids(Tickets.Where(t => t.Order != null && t.Order.Status == Status.Open)),
            Ids(Run<Ticket>(tickets => tickets.Where(t => t.Order!.Status.Equals(Status.Open)))));

    [Fact]
    public void Null_is_not_in_a_list()
        => Assert.Equal(
            Ids(Tickets.Where(t => t.Order != null && t.Order.Status == Status.Open)),
            Ids(Run<Ticket>(tickets => tickets.Where(t => new[] { Status.Open }.Contains(t.Order!.Status)))));

    [Fact]
    public void Collection_of_a_null_reference_is_empty()
        => Assert.Equal(
            Ids(Tickets.Where(t => t.Order != null && t.Order.Lines.Count > 0)),
            Ids(Run<Ticket>(tickets => tickets.Where(t => t.Order!.Lines.Any()))));

    [Fact]
    public void Sum_over_no_rows_is_zero()
        => Assert.Contains(0, Run<int>(tickets => tickets.Where(t => t.Comments.Count == 0).Select(t => t.Comments.Sum(c => c.Length))));

    [Fact]
    public void Max_over_no_rows_is_null()
        => Assert.All(
            Run<int?>(tickets => tickets.Where(t => t.Comments.Count == 0).Select(t => t.Comments.Max(c => (int?)c.Length))),
            Assert.Null);

    [Fact]
    public void Aggregates_ignore_values_of_a_null_reference()
    {
        var totals = Tickets.Where(t => t.Order != null).Select(t => t.Order!.Total).ToList();

        Assert.Equal(
            [new Row<double, int, int>(totals.Average(), totals.Min() + 5, totals.Max())],
            Run<Row<double, int, int>>(
                tickets => tickets.GroupBy(t => 1).Select(
                    g => new Row<double, int, int>(
                        g.Average(t => t.Order!.Total), g.Min(t => t.Order!.Total + 5), g.Max(t => t.Order!.Total)))));
    }

    [Fact]
    public void Null_keys_are_ordered_first()
        => Assert.Null(Run<Ticket>(tickets => tickets.OrderBy(t => t.Order!.Total)).First().Order);

    private static int[] Ids(IEnumerable<Ticket> tickets)
        => tickets.Select(t => t.Id).ToArray();

    private static List<T> Run<T>(Expression<Func<IQueryable<Ticket>, IQueryable<T>>> query)
    {
        var body = new Expected(query.Parameters[0], Graph).Visit(query.Body);
        return Tickets.AsQueryable().Provider.CreateQuery<T>(body).ToList();
    }
}
