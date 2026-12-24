// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class ComparisonTests
{
    [Theory]
    [InlineData(Outcome.NotTranslated, Outcome.NotTranslated, Outcome.NotTranslated, Category.NotSupported)]
    [InlineData(Outcome.Ok, Outcome.NotTranslated, Outcome.Ok, Category.NewlyBroken)]
    [InlineData(Outcome.Ok, Outcome.SqlError, Outcome.Ok, Category.NewlyBroken)]
    [InlineData(Outcome.Throws, Outcome.Wrong, Outcome.Ok, Category.NewlyBroken)]
    [InlineData(Outcome.NotTranslated, Outcome.Wrong, Outcome.NotTranslated, Category.NewlyBroken)]
    [InlineData(Outcome.NotTranslated, Outcome.NotTranslated, Outcome.Ok, Category.StillBroken)]
    [InlineData(Outcome.Wrong, Outcome.NotTranslated, Outcome.Ok, Category.StillBroken)]
    [InlineData(Outcome.Wrong, Outcome.Wrong, Outcome.Wrong, Category.StillBroken)]
    [InlineData(Outcome.Throws, Outcome.SqlError, Outcome.Ok, Category.StillBroken)]
    [InlineData(Outcome.NotTranslated, Outcome.Ok, Outcome.Ok, Category.Fixed)]
    [InlineData(Outcome.Ok, Outcome.Ok, Outcome.Wrong, Category.Fine)]
    [InlineData(Outcome.NoExpected, Outcome.NoExpected, Outcome.NoExpected, Category.LeftOut)]
    public void Category_follows_from_the_outcomes(Outcome before, Outcome after, Outcome ef10, Category expected)
        => Assert.Equal(expected, Compare(Line(before), Line(after), Line(ef10)).Category);

    [Fact]
    public void Other_sql_with_the_same_result_is_reported()
        => Assert.Equal(
            Category.SqlChanged, Compare(Line(Outcome.Ok), Line(Outcome.Ok) with { Sql = "SELECT 2" }, Line(Outcome.Ok)).Category);

    [Theory]
    [InlineData("a", "a", "a", Category.Fine)]
    [InlineData("a", "b", "a", Category.NewlyBroken)]
    [InlineData("b", "a", "a", Category.Fixed)]
    [InlineData("b", "b", "a", Category.StillBroken)]
    [InlineData("a", "a", null, Category.LeftOut)]
    public void Unchecked_result_is_compared_with_ef_core_10(string before, string after, string? ef10, Category expected)
        => Assert.Equal(expected, Compare(Unchecked(before), Unchecked(after), Unchecked(ef10)).Category);

    [Theory]
    [InlineData(Outcome.NotTranslated)]
    [InlineData(Outcome.Throws)]
    [InlineData(Outcome.SqlError)]
    public void Without_ef_core_10_a_new_failure_is_still_newly_broken(Outcome after)
        => Assert.Equal(Category.NewlyBroken, Compare(Unchecked("a"), Line(after), Line(Outcome.NotTranslated)).Category);

    [Fact]
    public void Without_ef_core_10_a_changed_result_is_newly_broken()
        => Assert.Equal(Category.NewlyBroken, Compare(Unchecked("a"), Unchecked("b"), Line(Outcome.NotTranslated)).Category);

    [Fact]
    public void Result_that_nothing_can_judge_is_left_out()
        => Assert.Equal(Category.LeftOut, Compare(Line(Outcome.Throws), Unchecked("b"), Line(Outcome.NotTranslated)).Category);

    [Fact]
    public void Query_that_was_unchecked_and_now_fails_is_newly_broken()
        => Assert.Equal(Category.NewlyBroken, Compare(Unchecked("a"), Line(Outcome.Throws), Unchecked("a")).Category);

    [Theory]
    [InlineData("could not", null, null, null, true)]
    [InlineData("could not", @"\.Any\(", "SELECT 1", "sqlite", true)]
    [InlineData("other", null, null, null, false)]
    [InlineData("could not", @"\.All\(", null, null, false)]
    [InlineData("could not", null, "SELECT 2", null, false)]
    [InlineData("could not", null, null, "sqlserver", false)]
    public void Known_issue_needs_every_pattern_to_match(string? error, string? csharp, string? sql, string? database, bool isKnown)
    {
        var line = Line(Outcome.NotTranslated) with { Error = "The expression could not be translated", CSharp = "db.Tickets.Any()" };

        var compared = Compare(line, line, Line(Outcome.Ok), new KnownIssue("#1", error, csharp, sql, database));

        Assert.Equal(isKnown ? Category.Known : Category.StillBroken, compared.Category);
        Assert.Equal(isKnown ? "#1" : null, compared.KnownIssue?.Issue);
    }

    [Fact]
    public void Known_issue_never_hides_a_newly_broken_query()
        => Assert.Equal(
            Category.NewlyBroken,
            Compare(Line(Outcome.Ok), Line(Outcome.Wrong), Line(Outcome.Ok), new KnownIssue("#1", null, "Tickets", null, null)).Category);

    [Fact]
    public void Known_issue_that_no_longer_fails_is_reported()
    {
        KnownIssue[] all =
        [
            new("#1", null, "Fixed", null, null), new("#2", null, "Half", null, null), new("#3", null, "Never", null, null),
            new("#4", null, "Fixed", null, "sqlserver")
        ];
        RunLine[] before =
        [
            Line(Outcome.Wrong) with { CSharp = "Fixed" }, Line(Outcome.Wrong) with { Id = "2", CSharp = "Half" },
            Line(Outcome.Wrong) with { Id = "3", CSharp = "Half" }, Line(Outcome.Ok) with { Id = "4", CSharp = "Never" }
        ];
        RunLine[] after = [before[0] with { Outcome = Outcome.Ok }, before[1] with { Outcome = Outcome.Ok }, before[2], before[3]];

        var compared = Comparison.Compare([Run(before)], [Run(after)], [Run(before)], all);

        Assert.Equal(["#1"], KnownIssues.FindFixed(compared, all).Select(k => k.Issue));
    }

    [Fact]
    public void Different_variant_lists_are_an_error()
    {
        RunLine[] one = [Line(Outcome.Ok)];
        RunLine[] two = [Line(Outcome.Ok), Line(Outcome.Ok) with { Id = "2" }];

        Assert.Contains(
            "didn't run the same queries",
            Assert.Throws<InvalidOperationException>(() => Comparison.Compare([Run(one)], [Run(two)], [Run(one)], [])).Message);
        Assert.Throws<InvalidOperationException>(() => Comparison.Compare([Run(one)], [Run(one)], [Run(two)], []));
        Assert.Throws<InvalidOperationException>(() => Comparison.Compare([Run(one)], [], [Run(one)], []));
    }

    [Fact]
    public void Failures_with_the_same_cause_are_one_group()
    {
        RunLine[] before = [.. Enumerable.Range(1, 6).Select(i => Line(Outcome.Ok) with { Id = $"{i}" })];
        RunLine[] after =
        [
            before[0] with { Outcome = Outcome.Throws, Error = "No column 'a.b' in 12", CSharp = "longer query" },
            before[1] with { Outcome = Outcome.Throws, Error = "No column 'c' in 3", CSharp = "query" },
            before[2] with { Outcome = Outcome.Throws, Error = "Something else" },
            before[3] with { Outcome = Outcome.Wrong, Mutations = ["where", "bool", "where"] },
            before[4] with { Outcome = Outcome.Wrong, Mutations = ["bool", "where"] },
            before[5]
        ];

        var groups = Comparison.GroupFailures(Comparison.Compare([Run(before)], [Run(after)], [Run(before)], []));

        Assert.Equal(
            [("No column '…' in N", 2, "2"), ("bool, where", 2, "4"), ("Something else", 1, "3")],
            groups.Select(g => (g.Cause, g.Items.Count, g.Smallest.After.Id)));
        Assert.All(groups, g => Assert.Equal(Category.NewlyBroken, g.Category));
    }

    [Fact]
    public void Groups_that_shrink_to_the_same_query_are_merged()
    {
        RunLine[] ok = [.. Enumerable.Range(1, 3).Select(i => Line(Outcome.Ok) with { Id = $"{i}" })];
        RunLine[] wrong = [.. ok.Select((l, i) => l with { Outcome = Outcome.Wrong, Mutations = [$"m{i}"] })];
        var groups = Comparison.GroupFailures(Comparison.Compare([Run(ok)], [Run(wrong)], [Run(ok)], []));

        var merged = Comparison.Merge(
            [WithShrunk(groups[0], "a"), WithShrunk(groups[1], "b"), WithShrunk(groups[2], "a"), groups[0] with { Database = "sqlserver" }]);

        Assert.Equal([("m0", 2), ("m1", 1), ("m0", 1)], merged.Select(g => (g.Cause, g.Items.Count)));

        static FailureGroup WithShrunk(FailureGroup group, string csharp)
            => group with { Shrunk = group.Smallest with { After = group.Smallest.After with { CSharp = csharp } } };
    }

    [Fact]
    public void Shipped_known_issues_match_their_bugs()
    {
        var issues = KnownIssues.Load();

        Assert.Equal(
            "https://github.com/prolepsis-dotnet/efcore/issues/73",
            Find("db.Tickets.Where(t => t.Channel == Channel.Web && t.Channel.Equals(Channel.Web))", "WHERE 0 = 1", "sqlserver"));
        Assert.Equal(
            "https://github.com/prolepsis-dotnet/efcore/issues/74",
            Find(
                "db.Tickets.GroupBy(t => 1).Select(g => new { A = g.Count(t => t.Id == 1 && t.Id == 2) })", "SELECT COUNT(NULL) AS [A]", "sqlserver",
                "SqlException: Operand data type NULL is invalid for count operator."));
        Assert.Equal(
            "https://redirect.github.com/dotnet/efcore/issues/39801",
            Find(
                "db.Tickets.GroupBy(t => t.Channel).OrderBy(g => g.Key).Skip(9).Where(g => g.Count() == 1).Select(g => new { A = g.Count() })",
                "WHERE COUNT(*) = 1", "sqlite", "SqliteException: SQLite Error 1: 'misuse of aggregate: COUNT()'."));
        Assert.Equal(
            "https://redirect.github.com/dotnet/efcore/issues/39759",
            Find("db.Tickets.GroupBy(t => 1).Select(g => new { A = g.Select(t => t.Score).Distinct().Count() })", "COUNT(DISTINCT \"t\".\"Score\")", "sqlite"));
        Assert.Equal(
            "https://redirect.github.com/dotnet/efcore/issues/40117",
            Find(
                "db.Tickets.GroupBy(t => 1).Select(g => new { A = g.Where(t => t.Comments.Any()).Select(t => t.Title).Distinct().Count() })",
                "SELECT COUNT([s].[value]) AS [A]\nFROM [Tickets] AS [t]\nOUTER APPLY (\n    SELECT DISTINCT (CASE", "sqlserver"));
        Assert.Null(
            Find("db.Tickets.GroupBy(t => 1).Select(g => new { A = g.Select(t => t.Score).Distinct().Count() })", "COUNT([s].[value])", "sqlserver"));

        string? Find(string csharp, string sql, string database, string? error = null)
        {
            var line = Line(error == null ? Outcome.Wrong : Outcome.SqlError) with { CSharp = csharp, Sql = sql, Error = error };
            return Comparison.Compare([Run([line], database)], [Run([line], database)], [Run([line], database)], issues).Single().KnownIssue?.Issue;
        }
    }

    private static Compared Compare(RunLine before, RunLine after, RunLine ef10, params KnownIssue[] knownIssues)
        => Comparison.Compare([Run([before])], [Run([after])], [Run([ef10])], knownIssues).Single();

    private static RunResult Run(RunLine[] lines, string database = "sqlite")
        => new(database, "Plain", lines);

    private static RunLine Line(Outcome outcome)
        => new("1", [], "db.Tickets", outcome, Result: "a", Expected: "a", Sql: "SELECT 1");

    private static RunLine Unchecked(string? result)
        => result == null ? Line(Outcome.Throws) : new("1", [], "db.Tickets", Outcome.Unchecked, Result: result, Sql: "SELECT 1");
}
