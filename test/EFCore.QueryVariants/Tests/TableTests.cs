// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class TableTests
{
    private static readonly IReadOnlyList<string> Generated
        = Generator.Generate("GroupByCountOverNavigation", 8000).Select(v => CSharpPrinter.Print(v.Body)).ToList();

    [Fact]
    public void Subquery_on_another_table()
    {
        using var database = new TestDatabase();

        var line = database.Run(
            tickets => tickets.Select(t => new Row<int, int>(t.Id, Tables.All<Agent>().Count(a => a.Level == t.Priority))));

        Assert.Equal((Outcome.Ok, null), (line.Outcome, line.Error));
        Assert.StartsWith("{1, 1} {10, 1}", line.Result);
        Assert.Equal("db.Tickets.Select(t => new { A = t.Id, B = db.Agents.Count(a => a.Level == t.Priority) })", line.CSharp);
    }

    [Theory, InlineData(ModelKind.Plain), InlineData(ModelKind.Filtered)]
    public void Subqueries_of_each_kind_run(ModelKind kind)
    {
        using var database = new TestDatabase(kind);

        var line = database.Run(
            tickets => tickets.Select(
                t => new Row<bool, int?, int?>(
                    Tables.All<Order>().Any(o => o.Discount == t.Score),
                    Tables.All<Comment>().Where(c => c.Author!.Level == t.Priority).Max(c => (int?)c.Length),
                    Tables.All<Line>().Where(l => l.Quantity > t.Priority).OrderBy(l => l.Id).Select(l => (int?)l.Quantity).FirstOrDefault())));

        Assert.Equal((Outcome.Ok, null), (line.Outcome, line.Error));
    }

    [Fact]
    public void Filters_apply_to_other_tables()
    {
        var plain = Data.Graph(ModelKind.Plain);
        var filtered = Data.Graph(ModelKind.Filtered);

        Assert.All(filtered.All<Order>(), o => Assert.False(o.Hidden));
        Assert.All(filtered.All<Line>(), l => Assert.NotEqual(Data.HiddenQuantity, l.Quantity));
        Assert.All(filtered.All<Comment>(), c => Assert.False(c.Hidden));
        Assert.True(filtered.All<Order>().Count < plain.All<Order>().Count);
        Assert.Equal(2, Data.Graph(ModelKind.RequiredFiltered).All<Agent>().Count);
        // The order of this line is hidden, but the line isn't.
        Assert.Contains(filtered.All<Line>(), l => l.OrderId == 4);
    }

    [Theory, InlineData(ModelKind.Plain), InlineData(ModelKind.Filtered), InlineData(ModelKind.RequiredFiltered)]
    public void Tables_and_graph_hold_the_same_rows(ModelKind kind)
    {
        using var database = new TestDatabase(kind);

        var line = database.Run(
            tickets => tickets.Where(t => t.Id == 1).Select(
                t => new Row<int, int, int, int>(
                    Tables.All<Order>().Count(), Tables.All<Line>().Count(), Tables.All<Agent>().Count(), Tables.All<Comment>().Count())));

        Assert.Equal((Outcome.Ok, null), (line.Outcome, line.Error));
    }

    [Fact]
    public void Subquery_in_a_group_uses_the_key()
    {
        // Most of the keys in the other seed have a type that columns have too.
        var others = Generator.Generate("WhereContainsVariable", 3000).Select(v => CSharpPrinter.Print(v.Body));
        Assert.True(others.Count(text => Regex.IsMatch(text, @"db\.(?!Tickets)\w+\..*== g\w*\.Key")) >= 5);

        // What https://redirect.github.com/dotnet/efcore/issues/39690 needs: an aggregate through a reference, and a filtered table.
        Assert.True(Generated.Count(text => Regex.IsMatch(text, @"g\w*\.\w+\(\w+ => .*\.(Order|Agent)\.\w+.*db\.(Orders|Lines|Comments)\.")) >= 5);
    }

    [Theory, InlineData("Count"), InlineData("Any"), InlineData("Max"), InlineData("FirstOrDefault")]
    public void Every_kind_of_subquery_is_generated(string method)
        => Assert.True(Generated.Count(text => Regex.IsMatch(text, $@"db\.(?!Tickets)\w+\.(\w+\(.*\)\.)?{method}\(")) >= 3);
}
