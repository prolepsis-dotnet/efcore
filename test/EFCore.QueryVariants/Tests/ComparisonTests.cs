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

    // A missing value where a filter hides rows. It isn't judged with one build, but here the query worked before.
    [Fact]
    public void New_exception_behind_a_hidden_row_is_newly_broken()
    {
        var failure = Line(Outcome.Throws) with { Error = "InvalidOperationException: Nullable object must have a value.", ReadsHiddenRows = true };

        var compared = Compare(Unchecked("a"), failure, failure);

        Assert.Equal((Category.NewlyBroken, false), (compared.Category, compared.WorksOnEF10));
    }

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

    [Theory]
    [InlineData("x", null, "as", true)]
    [InlineData("^a b\n0$", null, "as", true)]
    [InlineData("^a b\n1$", null, "as", false)]
    [InlineData(null, "as", "as", true)]
    [InlineData(null, "as", "GetType", false)]
    [InlineData(null, "as", "as, GetType", false)]
    [InlineData(null, "as", null, false)]
    [InlineData(null, null, null, true)]
    public void Known_issue_can_say_how_a_result_is_wrong(string? results, string? needsIs, string? rightWithIs, bool isKnown)
    {
        var line = Line(Outcome.Wrong) with { Expected = "a b", Result = results == "x" ? "x" : "0", RightWithIs = rightWithIs };

        var compared = Compare(line, line, line, new KnownIssue("#1", null, null, null, null) { Results = results, RightWithIs = needsIs });

        Assert.Equal(isKnown ? "#1" : null, compared.KnownIssue?.Issue);
    }

    [Theory]
    [InlineData("{1, 2} {1, 2}", "{1, 2}", true, false)]
    [InlineData("{1, 2} {3, 2}", "{1, 0} {3, 2}", false, true)]
    [InlineData("{1, 2} {3, 2}", "{1, 5} {3, 2}", false, false)]
    // The result can't be judged in memory.
    [InlineData(null, "{1, 0}", false, false)]
    public void Known_issue_can_say_what_is_wrong_in_the_rows(string? expected, string result, bool isMerged, bool isDifferent)
    {
        var line = Line(Outcome.Wrong) with { Expected = expected, Result = result };
        var issue = new KnownIssue("#1", null, null, null, null);

        Assert.Equal(isMerged, issue with { MergedRows = "Ticket" } is var merged && merged.Matches(line, "sqlite", "Plain", null));
        Assert.Equal(isDifferent, issue with { Difference = new(@"\d+", "0") } is var different && different.Matches(line, "sqlite", "Plain", null));
    }

    [Fact]
    public void Known_issue_never_hides_a_newly_broken_query()
        => Assert.Equal(
            Category.NewlyBroken,
            Compare(Line(Outcome.Ok), Line(Outcome.Wrong), Line(Outcome.Ok), new KnownIssue("#1", null, "Tickets", null, null)).Category);

    [Fact]
    public void Known_issue_that_the_change_fixes_only_in_part_is_still_broken()
    {
        KnownIssue[] all = [new("#1", "^$", "Half", null, null), new("#1", "Oops", "Half", null, null), new("#2", null, "Never", null, null)];
        RunLine[] before =
        [
            Line(Outcome.Wrong) with { CSharp = "Half" }, Line(Outcome.Wrong) with { Id = "2", CSharp = "Half" },
            Line(Outcome.Throws) with { Id = "3", CSharp = "Half", Error = "Oops" }, Line(Outcome.Wrong) with { Id = "4", CSharp = "Never" }
        ];
        RunLine[] after = [before[0] with { Outcome = Outcome.Ok }, before[1], before[2], before[3]];

        var compared = Comparison.Compare([Run(before)], [Run(after)], [Run(before)], all);

        Assert.Equal(
            [(Category.Fixed, null), (Category.StillBroken, "#1"), (Category.StillBroken, "#1"), (Category.Known, "#2")],
            compared.Select(c => (c.Category, c.KnownIssue?.Issue)));
        Assert.Empty(KnownIssues.FindFixed(compared, all));
    }

    [Fact]
    public void Known_issue_can_be_turned_off()
    {
        KnownIssue[] all = [new("https://a/issues/77", null, null, null, null), new("https://a/issues/177", null, null, null, null)];

        Assert.Equal(["https://a/issues/177"], KnownIssues.Without(all, "77").Select(k => k.Issue));
        Assert.Empty(KnownIssues.Without(all, "77,https://a/issues/177"));
        Assert.Contains("'7'", Assert.Throws<ArgumentException>(() => KnownIssues.Without(all, "7")).Message);
    }

    [Theory]
    [InlineData("Filtered", true, Outcome.Ok, true)]
    [InlineData("^Filtered", true, Outcome.Unchecked, true)]
    [InlineData("Plain", true, Outcome.Ok, false)]
    [InlineData("Filtered", true, Outcome.Throws, false)]
    [InlineData("Filtered", false, Outcome.Throws, true)]
    [InlineData(null, false, Outcome.Ok, false)]
    [InlineData(null, null, Outcome.Ok, true)]
    public void Known_issue_can_need_a_model_and_an_outcome_on_ef_core_10(string? model, bool? worksOnEF10, Outcome ef10, bool isKnown)
    {
        var line = Line(Outcome.Throws) with { Error = "Oops" };
        var issue = new KnownIssue("#1", null, null, null, null) { Model = model, WorksOnEF10 = worksOnEF10 };

        var compared = Comparison.Compare(
            [new("sqlite", "Filtered", [line])], [new("sqlite", "Filtered", [line])], [new("sqlite", "Filtered", [Line(ef10)])], [issue]).Single();

        Assert.Equal(isKnown ? Category.Known : Category.StillBroken, compared.Category);
    }

    [Theory]
    [InlineData(null, "Execution Timeout Expired", Category.TooSlow)]
    [InlineData(null, "The process stopped responding", Category.TooSlow)]
    [InlineData("The wait operation timed out", "The wait operation timed out", Category.TooSlow)]
    [InlineData("The wait operation timed out", null, Category.Fine)]
    [InlineData("The wait operation timed out", "Invalid column name", Category.NewlyBroken)]
    public void Slow_query_is_not_broken(string? before, string? after, Category expected)
    {
        Assert.Equal(expected, Compare(Create(before), Create(after), Line(Outcome.Ok)).Category);

        static RunLine Create(string? error) => Line(error == null ? Outcome.Ok : Outcome.SqlError) with { Error = error };
    }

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
        Assert.Equal(
            "https://github.com/prolepsis-dotnet/efcore/issues/74",
            Find(
                "db.Tickets.GroupBy(t => 1).Select(g => new { A = g.Where(t => t.Id == 1 && t.Id == 2).Min(t => t.Id) })", "SELECT MIN(NULL) AS [A]", "sqlserver",
                "SqlException: Operand data type NULL is invalid for min operator."));
        Assert.Equal(
            "https://github.com/prolepsis-dotnet/efcore/issues/77",
            Find(
                "db.Tickets.SelectMany(t1 => db.Comments.Where(c2 => c2.AuthorId == t1.OrderId), (t1, c) => new { A = t1, B = c })",
                "SELECT 1\nFROM [Tickets] AS [t]\nINNER JOIN [Comments] AS [c] ON [t].[OrderId] = [c].[AuthorId]", "sqlserver"));
        Assert.Equal(
            "https://github.com/prolepsis-dotnet/efcore/issues/79",
            Find(
                "var p0 = Enumerable.Range(0, 2500);\ndb.Tickets.GroupBy(t => 1).Select(g => new { A = g.Count(t => p0.Contains(t.Id)) })",
                "SELECT COUNT(CASE WHEN [t].[Id] IN (SELECT [p0].[value] FROM OPENJSON(@p0)", "sqlserver",
                "SqlException: Cannot perform an aggregate function on an expression containing an aggregate or a subquery."));
        Assert.Equal(
            "https://github.com/prolepsis-dotnet/efcore/issues/203",
            Find(
                "db.Tickets.Join(db.Comments, t => t.Id, c => c.TicketId, (t, c) => new { A = t, B = c }).Distinct().Select(r => new { A = r.A.Order.RegionId ?? -1 })",
                "SELECT DISTINCT", "sqlite", results: "{2} {-1}\n{-1} {-1}"));
        Assert.Equal(
            "https://redirect.github.com/dotnet/efcore/issues/30915",
            Find(
                "db.Tickets.SelectMany(t1 => t1.Order.Lines.Select(l3 => l3.Id).DefaultIfEmpty(), (t1, i) => new { A = t1, B = i })",
                "LEFT JOIN", "sqlite",
                "InvalidOperationException: Cannot read the Value property of a Nullable object that has no value. Check HasValue before reading Value."));
        Assert.Equal(
            "https://redirect.github.com/dotnet/efcore/issues/30915",
            Find(
                "db.Tickets.SelectMany(t => t.Comments.OrderBy(c => c.Id).Take(1).Select(c => c.Length).DefaultIfEmpty(), (t, i) => new { A = t, B = i }).Select(r => new { A = r.B }).Where(r1 => r1.A < 3)",
                "SELECT 1\nLEFT JOIN", "sqlite"));
        Assert.Equal(
            "https://redirect.github.com/dotnet/efcore/issues/40032",
            Find("db.Tickets.SelectMany(t1 => t1.Order.Lines.Select(l2 => 2).DefaultIfEmpty(), (t1, i) => new { A = t1, B = i })", "LEFT JOIN", "sqlite"));
        Assert.Equal(
            "https://redirect.github.com/dotnet/efcore/issues/39690",
            Find(
                "db.Tickets.GroupBy(t => t.Channel).Select(g => new { A = db.Lines.Count(), B = g.Count(t => t.Order.Status == Status.Shipped) })",
                "SELECT COUNT(*)", "sqlite", model: "Filtered", worksOnEF10: true));
        Assert.Equal(
            "https://redirect.github.com/dotnet/efcore/issues/39690",
            Find(
                "db.Tickets.GroupBy(t => t.Channel).Select(g => new { A = db.Orders.Where(o7 => (int?)o7.Region.Id != 0).Max(o8 => o8.Discount), B = g.Count(t => t.Order.Status == Status.Shipped) })",
                "", "sqlite", "InvalidOperationException: The LINQ expression 'DbSet<Order>() .Where(o => (int?)o.Region.Id != 0)' could not be translated.",
                worksOnEF10: true));
        Assert.Equal(
            "https://redirect.github.com/dotnet/efcore/pull/39952",
            Find(
                "db.Tickets.Select(t => new { A = t, B = db.Comments.OrderByDescending(c => c.Id).FirstOrDefault(c => !(c.TicketId == t.Id)) }).Select(r => new { A = (int?)r.B.Length, B = r.B.AuthorId })",
                "", "sqlite", "InvalidOperationException: Translating this query requires the SQL APPLY operation, which is not supported on SQLite.",
                worksOnEF10: true));

        Assert.Equal(
            "https://github.com/prolepsis-dotnet/efcore/issues/77",
            Find(
                "db.Tickets.SelectMany(t1 => db.Orders.Where(o2 => o2.RegionId == t1.OrderId), (t1, o) => new { A = t1, B = o }).Distinct()",
                "    ) AS [o0] ON [t].[OrderId] = [o0].[Id]\n    INNER JOIN (\n        SELECT 1\n    ) AS [o2] ON [o0].[Total] = [o2].[RegionId]\n) AS [s]",
                "sqlserver"));
        Assert.Equal(
            "https://redirect.github.com/dotnet/efcore/issues/40032",
            Find(
                "db.Tickets.SelectMany(t1 => t1.Order.Lines.Select(l2 => l2.Quantity != 2 ? l2.OrderId : 2).DefaultIfEmpty(), (t1, i) => new { A = t1, B = i })",
                "LEFT JOIN", "sqlite"));

        // Close to a known issue, but not the same bug.
        const string notLifted =
            "db.Tickets.GroupBy(t => t.Channel).Select(g => new { A = db.Orders.Count(o1 => o1.Total > 2), B = g.Count(t => t.Comments.Any()), C = g.Count(t => t.Order.Status == Status.Shipped) })";
        Assert.Null(
            Find(notLifted, "", "sqlite", "InvalidOperationException: The LINQ expression 'e' could not be translated.", worksOnEF10: true));
        Assert.Null(Find(notLifted, "SELECT COUNT(*)", "sqlite", worksOnEF10: true));
        Assert.Null(
            Find(
                "db.Tickets.SelectMany(t1 => db.Skills.Where(s2 => s2.Rank == t1.AgentId), (t1, s) => new { A = t1, B = s })",
                "INNER JOIN [Skills] AS [s] ON [t].[AgentId] = [s].[Rank]", "sqlserver"));
        Assert.Null(
            Find(
                "db.Tickets.Select(t => t.Comments.Select(c => c.Length).Distinct().Count())", "SELECT COUNT(DISTINCT 1) OUTER APPLY (\n SELECT DISTINCT 1",
                "sqlserver", "InvalidOperationException: Nullable object must have a value."));
        Assert.Null(
            Find(
                "db.Tickets.SelectMany(t1 => db.Comments.Where(c2 => c2.AuthorId == t1.OrderId), (t1, c) => new { A = t1, B = c })",
                "INNER JOIN [Comments] AS [c] ON [t].[OrderId] = [c].[AuthorId] OR ([t].[OrderId] IS NULL AND [c].[AuthorId] IS NULL)", "sqlserver"));
        Assert.Null(Find("db.Tickets.Distinct().Select(t => new { A = t.Order.Total }).Select(r => new { A = r.A })", "SELECT DISTINCT", "sqlite"));
        Assert.Null(
            Find(
                "db.Tickets.SelectMany(t1 => t1.Order.Lines.Select(l2 => l2.Id).DefaultIfEmpty(), (t1, i) => new { A = t1, B = i })", "LEFT JOIN", "sqlite",
                worksOnEF10: true));
        Assert.Null(Find("db.Tickets.GroupBy(t => t.Channel).Select(g => new { A = g.Count(t => db.Agents.Any()) })", "SELECT COUNT(*)", "sqlite"));

        // Null join keys need a null on both sides. A required column of the joined row, or of the element itself, never is one.
        const string joined = "INNER JOIN [Parties] AS [p] ON [t].[Score] = [p].[Employees]";
        Assert.Null(
            Find(
                "db.Tickets.SelectMany(t1 => db.Companies.Where(c2 => (int?)c2.Employees == (int?)t1.Contact.Employer.Employees), (t1, c) => new { A = t1, B = c })",
                joined, "sqlserver"));
        Assert.Null(
            Find("db.Tickets.SelectMany(t1 => db.People.Where(p2 => (int?)p2.Age == t1.Score), (t1, p) => new { A = t1, B = p })", joined, "sqlserver"));
        Assert.Null(
            Find("db.Tickets.SelectMany(t1 => db.Comments.Where(c2 => c2.AuthorId == (int?)t1.Id), (t1, c) => new { A = t1, B = c })", joined, "sqlserver"));
        Assert.Null(
            Find("db.Tickets.SelectMany(t1 => db.Companies.Where(c2 => c2.Name == t1.Title), (t1, c) => new { A = t1, B = c })", joined, "sqlserver"));
        Assert.Equal(
            "https://github.com/prolepsis-dotnet/efcore/issues/77",
            Find("db.Tickets.SelectMany(t1 => db.Devices.Where(d2 => (int?)d2.Owner.Level == t1.Score), (t1, d) => new { A = t1, B = d })", joined, "sqlserver"));

        // One side is never null: a required column, read through required members only.
        foreach (var outer in (string[])["t1.Agent.Level", "t1.Address.Zip", "r1.A.Id", "((t1.Agent.Level))", "t1.Customer.Rating"])
        {
            var parameter = outer.Contains("r1") ? "r1" : "t1";
            Assert.Null(
                Find(
                    $"db.Tickets.SelectMany({parameter} => db.Comments.Where(c2 => c2.AuthorId == (int?){outer}), ({parameter}, c) => new {{ A = {parameter}, B = c }})",
                    joined, "sqlserver"));
        }

        Assert.Null(
            Find("db.Tickets.SelectMany(t1 => db.Lines.Where(l2 => l2.OrderId == t1.OrderId), (t1, l) => new { A = t1, B = l })", joined, "sqlserver"));
        Assert.Equal(
            "https://github.com/prolepsis-dotnet/efcore/issues/77",
            Find(
                "db.Tickets.SelectMany(t1 => db.Cards.Where(c2 => c2.Fee == (int?)(t1.Customer as Person).Home.Zip).DefaultIfEmpty(), (t1, c) => new { A = t1, B = c })",
                joined, "sqlserver"));
        Assert.Equal(
            "https://github.com/prolepsis-dotnet/efcore/issues/77",
            Find(
                "db.Tickets.Select(t => new { A = t.Id, B = t.Billing }).SelectMany(r5 => db.Payments.Where(pa6 => (int?)((pa6 as Transfer).Payer as Person).Home.Zip == (int?)r5.B.Zip), (r5, pa) => new { A = r5, B = pa })",
                joined, "sqlserver"));

        // The bugs that the newer ingredients found: for each, a query that shows it, and one that is close but fails for another reason.
        Is("203", "db.Tickets.Select(t => new { A = t, B = 1 }).Distinct().Select(r => (int?)r.A.Contact.Employer.Id).Select(x => new { A = x })",
            null, "db.Tickets.Select(t => new { A = t, B = t.Comments.Select(c => c.Length).Distinct().Count() }).Select(r => (int?)r.A.Order.Total)", null,
            sql: "SELECT DISTINCT", results: "{1}\n{null}");
        Is("203", "db.Tickets.Select(t => new { A = t, B = 1 }).Where(r => p0.Contains(r.B)).Distinct().Select(r => r.A.Caller.Phone)",
            "NullReferenceException: Object reference not set to an instance of an object.",
            "db.Tickets.Select(t => t.Comments.Distinct()).Select(r => r.A.Caller.Phone)", null);
        Is("203", "db.Tickets.Select(t => new { A = t, B = 1 }).Union(db.Tickets.Select(t => new { A = t, B = 1 })).Select(r => new { A = r.A.Comments.Count() })",
            null, "db.Tickets.Union(db.Tickets).Select(t => new { A = t.Comments.Count() })", null, sql: "SELECT 1\nUNION\nSELECT 2", results: "{1}\n{0}");
        const string distinct = "db.Tickets.Select(t => new { A = t, B = 1 }).Distinct()";
        Is("203", $"{distinct}.Select(r => new {{ A = r.A.Id, B = r.A.Labels.Count() }})", null,
            $"{distinct}.Select(r => new {{ A = r.A.Id, B = r.A.Codes.Count }})", null, sql: "SELECT DISTINCT", results: "{1, 2} {2, 0}\n{1, 0} {2, 0}");
        Is("203", $"{distinct}.Select(r => r.A).Select(x => (int?)x.Order.Total)", null, $"{distinct}.Select(r => r.A).Select(x => x.Priority)", null,
            sql: "SELECT DISTINCT", results: "1 2\nnull null");
        // The navigation is of what is joined after the Distinct.
        Is("203", $"{distinct}.Select(r => (int?)r.A.Order.Total)", null,
            $"{distinct}.Join(db.Licences, r => r.B, l => l.Id, (r, l) => new {{ A = r, B = l }}).Select(r => new {{ A = r.B.Vendor }})", null,
            sql: "SELECT DISTINCT", results: "1\nnull");
        // The value next to the navigation is wrong, or a row is missing.
        const string count = $"{distinct}.Select(r => new {{ A = r.A.Priority, B = r.A.Labels.Count() }})";
        Assert.EndsWith("/203", Find(count, "SELECT DISTINCT", "sqlite", results: "{1, 2} {2, 3}\n{1, 0} {2, 0}"));
        Assert.Null(Find(count, "SELECT DISTINCT", "sqlite", results: "{1, 2} {2, 3}\n{7, 2} {2, 3}"));
        Assert.Null(Find(count, "SELECT DISTINCT", "sqlite", results: "{1, 2} {2, 3}\n{1, 0}"));
        // What it chooses when the navigation is empty can be anything.
        Assert.EndsWith(
            "/203",
            Find(
                $"{distinct}.Select(r => new {{ A = r.A.Id, B = r.A.Labels.Any() ? r.A.Priority : 2 }})", "SELECT DISTINCT", "sqlite",
                results: "{1, 3}\n{1, 2}"));
        const string nullReference = "NullReferenceException: Object reference not set to an instance of an object.";
        const string rows = "db.Tickets.Join(db.Licences, t => t.AssetId, l => (int?)l.Id, (t, l) => new { A = t, B = l })";
        foreach (var operation in (string[])["Union", "Concat", "Except", "Intersect"])
        {
            Is("203", $"{rows}.{operation}({rows}.Where(r1 => r1.A.Id > (3))).Select(r => new {{ A = r.A.Id, B = (int?)r.B.Vendor.Employees }})", nullReference,
                $"{rows}.{operation}({rows}.Select(r1 => new {{ A = r1.A, B = r1.B }})).Select(r => new {{ A = r.A.Id, B = r.B.Seats }})", nullReference);
        }

        Is("203", "db.Tickets.Select(t => new { A = t.Id, B = t.Caller }).Distinct().Select(r2 => new { A = r2.B.Phone, B = r2.B.Visit })", nullReference,
            "db.Tickets.Select(t => new { A = t.Id, B = t.Caller }).Select(r2 => new { A = r2.B.Phone, B = r2.B.Visit })", nullReference);

        const string asTest = "db.Tickets.Select(t => new { A = t.Asset as Device != null, B = t.Comments.Count() })";
        Assert.EndsWith("/257", Find(asTest, "SELECT 1", "sqlite", rightWithIs: "as"));
        Assert.EndsWith("/257", Find("db.Tickets.Where(t => (Company)t.Customer == null)", "SELECT 1", "sqlite", rightWithIs: "as"));
        // Something else is wrong too, such as the count.
        Assert.Null(Find(asTest, "SELECT 1", "sqlite"));
        // The other kind of test in the query is wrong.
        const string bothTests = "db.Tickets.Where(t => t.Asset as Device != null && t.Asset.GetType() == typeof(Laptop))";
        Assert.EndsWith("/257", Find(bothTests, "SELECT 1", "sqlite", rightWithIs: "as"));
        Assert.Null(Find(bothTests, "SELECT 1", "sqlite", rightWithIs: "GetType"));
        Assert.Null(Find(bothTests, "SELECT 1", "sqlite", rightWithIs: "as, GetType"));
        Assert.EndsWith(
            "/401",
            Find(
                bothTests.Replace("Asset.GetType() == typeof(Laptop)", "Customer.GetType() == typeof(Party)"), "SELECT 1", "sqlite",
                rightWithIs: "as, GetType"));
        const string typeTest = "db.Tickets.Where(t => t.Customer.GetType() == typeof(Party))";
        Assert.EndsWith("/401", Find(typeTest, "SELECT 1", "sqlite", rightWithIs: "GetType"));
        Assert.Null(Find(typeTest, "SELECT 1", "sqlite"));
        Is("402", "db.Tickets.Where(t => new int?[] { t.Score, t.OrderId }.Contains(t.AssetId))", "SqlException: Incorrect syntax near ')'.",
            "db.Tickets.Where(t => p0.Contains(t.Id))", "SqlException: Incorrect syntax near ')'.", "sqlserver", "WHERE [t].[AssetId] IN ()",
            otherSql: "SELECT 1");
        Is("187", "var p0 = Enumerable.Range(0, 2500);\ndb.Tickets.Join(p0, t => t.Id, i => i, (t, i) => new { A = t, B = i })",
            "SqlException: Invalid column name '_ord'.", "db.Tickets.Join(db.Orders, t => t.Id, o => o.Id, (t, o) => new { A = t, B = o })",
            "SqlException: Invalid column name '_ord'.", "sqlserver");
        Is("403", "db.Tickets.Select(t => new { A = t.Customer.GetType() == typeof(Company) })",
            "InvalidOperationException: The client projection contains a reference to a constant expression of 'System.RuntimeType'.",
            "db.Tickets.Select(t => new { A = t.Customer.GetType() == typeof(Company) })",
            "InvalidOperationException: The client projection contains a reference to a constant expression of 'System.Object'.");
        const string key = "InvalidOperationException: The grouping key '[x]' is of type 'RelationalStructuralTypeShaperExpression' which is not valid key.";
        Is("404", "db.Tickets.Select(t => t.Address).Distinct().GroupBy(a => a)", key, "db.Tickets.GroupBy(t => t.Address)", key);
        const string tracked = "InvalidOperationException: A tracking query is attempting to project an owned entity without a corresponding owner.";
        Is("405", "db.Tickets.Select(t => t.Caller).Distinct().Select(c => c.Rank)", tracked, "db.Tickets.Select(t => t.Caller).Distinct().Select(c => c.Rank)",
            nullReference);
        const string nullData = "SqlNullValueException: Data is Null. This method or property cannot be called on Null values.";
        Is("406", "db.Tickets.GroupBy(t => (int?)t.Draft.Marks[0])", nullData, "db.Tickets.GroupBy(t => (int?)t.Profile.Size)", nullData);
        Is("406", "db.Tickets.Select(t => new { A = t.Id, B = (int?)t.Draft.Marks[1] }).Distinct().OrderBy(r => r.B)", nullData,
            "db.Tickets.Select(t => new { A = t.Id, B = (int?)t.Draft.Marks[1] }).Distinct()", nullData);
        const string max = "SqliteException: SQLite Error 1: 'misuse of aggregate function max()'.";
        const string maxOfOne = "SELECT max(\"t\".\"Priority\")\nFROM \"Tickets\" AS \"t\"";
        Is("408", "db.Tickets.Where(t => new int[] { t.Priority }.Max() > 0)", max, "db.Tickets.Where(t => new int[] { t.Priority, 1 }.Max() > 0)", max,
            sql: maxOfOne, otherSql: "SELECT 1\nWHERE max(\"t\".\"Priority\", 1) > 0");
        Is("408", "db.Tickets.OrderBy(t => new int[] { t.Priority }.Max())", max.Replace(" function max()", ": max()"),
            "db.Tickets.OrderBy(t => t.Comments.Max(c => c.Length))", max.Replace(" function max()", ": MAX()"), sql: maxOfOne);
        const string single = "db.Tickets.Select(t => new { A = t.Id, B = new int[] { t.Priority }.Max() })";
        Assert.EndsWith("/408", Find(single, maxOfOne, "sqlite", results: "{1, 2} {2, 2}\n{2, 2}"));
        Assert.EndsWith("/408", Find(single, maxOfOne, "sqlite", results: "{1, {X=1, Y={Z=2}}} {2, null}\n{2, {X=1, Y={Z=2}}}"));
        Assert.EndsWith("/408", Find(single, maxOfOne, "sqlite", results: "\n{null, null}"));
        // Not one row for the whole table.
        Assert.Null(Find(single, maxOfOne, "sqlite", results: "{1, 2} {2, 2}\n{1, 0} {2, 2}"));
        Assert.Null(Find(single, maxOfOne, "sqlite", results: "{1, 1}\n{1, 7}"));
        Assert.Null(Find(single, maxOfOne, "sqlite", results: "{1, {X=1}}\n{1, {X=7}}"));
        Assert.Null(Find(single, maxOfOne, "sqlite", results: "{1, 2} {2, 2}\n"));
        // SQL with two arguments has no aggregate.
        Assert.Null(Find(single, "SELECT max(COALESCE(\"t\".\"Score\", 1), 2)\nFROM \"Tickets\" AS \"t\"", "sqlite", results: "{1, 2} {2, 2}\n{2, 2}"));
        // The aggregate is over the rows of a subquery, so all rows are there.
        const string nested = "SELECT \"t\".\"Id\", COALESCE((\n    SELECT max(\"c\".\"Length\")\n    FROM \"Comments\" AS \"c\"), 0)\nFROM \"Tickets\" AS \"t\"";
        Assert.EndsWith("/408", Find(single, nested, "sqlite", results: "{1, 2} {2, 2}\n{1, 2} {2, 9}"));
        Assert.Null(Find(single, nested, "sqlite", results: "{1, 2} {2, 2} {3, 1}\n{1, 2} {2, 9}"));
        Assert.Null(Find(single, nested.Replace("max(", "MAX("), "sqlite", results: "{1, 2} {2, 2}\n{1, 2} {2, 9}"));
        const string unbound = "SqliteException: SQLite Error 1: 'no such column: c0.Employees'.";
        Is("409", "db.Tickets.Where(t => new int[] { (int?)t.Customer.Employer.Employees ?? -1 }.Any())", unbound,
            "db.Tickets.Where(t => new int[] { t.Priority }.Any() && (int?)t.Customer.Employer.Employees == 1)", unbound, worksOnEF10: true);
        // The column can also come from a subquery. That fails on EF Core 10 too.
        const string paged = "db.Tickets.OrderBy(t => t.Id).Take(9).Select(t => new { A = t.Profile.Marks.Sum(i => i), B = t.Caller })";
        const string lost = "SqliteException: SQLite Error 1: 'no such column: t0.Profile'.";
        Is("409", $"{paged}.Where(r => new int[] {{ (int?)r.B.Rank ?? -1, r.A }}.All(i => i == 1))", lost, $"{paged}.Where(r => r.A == 1)", lost);
        // Take and a set operation on rows with an owned value, where the key has another name. The array has nothing to do with it.
        const string missingKey = "SqliteException: SQLite Error 1: 'no such column: i.Id'.";
        const string owned = "db.Tickets.Select(t => new { A = t.Id, B = t.Caller })";
        Is("33539", $"{owned}.OrderBy(r => r.A).Take(1).Intersect({owned})", missingKey, $"{owned}.OrderBy(r => r.A).Take(1).Where(r => r.A > 0)", missingKey);
        Is("33539", $"{owned}.OrderBy(r => r.A).Take(1).Intersect({owned}).Where(r => new int[] {{ r.A, 1 }}.Max() > 0)", missingKey,
            $"{owned}.Where(r => new int[] {{ r.A, 1 }}.Max() > 0)", missingKey);
        const string missing = "KeyNotFoundException: The given key 'Inner' was not present in the dictionary.";
        Is("410", "db.Tickets.GroupBy(t => 1).Select(g => new { A = g.Count(t => db.Companies.Any(c => (int?)c.Employees == (int?)t.Agent.Meta.Version)) })",
            missing, "db.Tickets.GroupBy(t => 1).Select(g => new { A = g.Count(t => db.Companies.Any(c => c.Id == t.Id)) })", missing);
        const string binding =
            "InvalidCastException: Unable to cast object of type 'Microsoft.EntityFrameworkCore.Query.SqlExpressions.ColumnExpression' to type 'Microsoft.EntityFrameworkCore.Query.StructuralTypeProjectionExpression'.";
        Is("410", "var p0 = 1;\ndb.Tickets.GroupBy(t => t.Title).Select(g => new { A = g.Count(t => p0.Any(i => i == t.Notes.Count())) })", binding,
            "var p0 = 1;\ndb.Tickets.GroupBy(t => t.Title).Select(g => new { A = g.Count(t => p0.Any(i => i == t.Comments.Count())) })", binding);
        Is("282", "db.Tickets.Select(t => new { A = EF.Constant(p0).Min() ?? -1, B = t.Caller })", nullReference,
            "db.Tickets.Select(t => new { A = EF.Parameter(p0).Min() ?? -1, B = t.Caller })", nullReference);
        const string unreachable = "UnreachableException: Unexpected complex property binding in set operation over structural types.";
        Is("411", "db.Tickets.Union(db.Tickets).Union(db.Tickets)", unreachable, "db.Tickets.Union(db.Tickets).Union(db.Tickets)", nullReference);

        // The owned values are joined on the first Id, which is the one of the other entity in the row.
        const string pairs = "db.Tickets.Select(t => new { A = t.Customer, B = t }).Union(db.Tickets.Select(t => new { A = t.Customer, B = t }))";
        const string ownedJoin =
            "SELECT 1\nFROM (\n    SELECT [s].[Id], [t].[Id] AS [Id0]\n    UNION\n    SELECT 1\n) AS [u]\nLEFT JOIN [Tickets] AS [t1] ON [u].[Id] = [t1].[Id]";
        const string pair = "{Party#1, Ticket#2}\n";
        Assert.EndsWith("/412", Find(pairs, ownedJoin, "sqlserver", results: pair + "{Party#1, Ticket#2(Caller=null, Stamp={By=0, Reason=null})}"));
        Assert.EndsWith(
            "/412", Find(pairs, ownedJoin, "sqlserver", results: pair + "{Party#1, Ticket#2(Caller={Name=\"a\", Visit={Day=1, Purpose=null}})}"));
        // Something else is wrong, or the owned values are joined on the right key.
        Assert.Null(Find(pairs, ownedJoin, "sqlserver", results: pair + "{Party#1, Ticket#3}"));
        Assert.Null(Find(pairs, ownedJoin, "sqlserver", results: "{Party#1, Ticket#2} " + pair + "{Party#1, Ticket#2(Caller=null)}"));
        Assert.Null(Find(pairs, ownedJoin, "sqlserver", results: pair + "{Party#3, Ticket#2(Caller=null)}"));
        Assert.Null(Find(pairs, ownedJoin, "sqlserver", results: pair + "{Party#1, Ticket#2(Stamp={By=0, Reason=null}, Title=null)}"));
        Assert.Null(
            Find(pairs, ownedJoin.Replace("[u].[Id]", "[u].[Id0]"), "sqlserver", results: pair + "{Party#1, Ticket#2(Caller=null)}"));

        const string defaults = "{1, null}\n{1, {City=null, Zip=0, Street=null, Geo=null}}";
        const string combined = "db.Tickets.Union(db.Tickets.Where(t => t.Id > (1)))";
        Assert.EndsWith("/180", Find($"{combined}.Select(t => new {{ A = t.Id, B = t.Billing }})", "SELECT 1", "sqlite", results: defaults));
        Assert.EndsWith(
            "/180", Find($"{combined}.OrderBy(t => t.Id).Select(t => t.Address.Geo)", "SELECT 1", "sqlite", results: "null\n{Lat=0, Lon=null}"));
        // The count is wrong too, or a row is missing. What is expected can have an object that looks like a default one.
        const string counted = $"{combined}.Select(t => new {{ A = t.Comments.Count(), B = t.Address.Geo }})";
        Assert.Null(Find(counted, "SELECT 1", "sqlite", results: "{1, null} {2, {Lat=0, Lon=null}}\n{7, null} {2, {Lat=0, Lon=null}}"));
        Assert.Null(Find(counted, "SELECT 1", "sqlite", results: "{1, null} {2, null}\n{7, {Lat=0, Lon=null}} {2, {Lat=0, Lon=null}}"));
        Assert.Null(Find(counted, "SELECT 1", "sqlite", results: "{1, null} {2, null}\n{1, {Lat=0, Lon=null}}"));
        // Another value is wrong; only a member is read; and the value doesn't come from the set operation.
        Assert.Null(Find($"{combined}.Select(t => new {{ A = t.Id, B = t.Billing }})", "SELECT 1", "sqlite", results: "{1, null}\n{2, null}"));
        Assert.Null(Find($"{combined}.Select(t => new {{ A = t.Comments.Count(), B = t.Billing.City }})", "SELECT 1", "sqlite", results: defaults));
        Assert.Null(
            Find("db.Tickets.Select(t => new { A = t.Comments.Union(t.Comments).Count(), B = t.Billing })", "SELECT 1", "sqlite", results: defaults));
        const string concatSql = "SELECT 1\nUNION ALL\nSELECT 2\nLEFT JOIN [Tickets_Notes] AS [t0] ON [u].[Id] = [t0].[TicketId]";
        Assert.EndsWith("/255", Find("db.Tickets.Concat(db.Tickets)", concatSql, "sqlite", results: "Ticket#1 Ticket#1\nTicket#1"));
        Assert.EndsWith("/255", Find("db.Tickets.Concat(db.Tickets).Select(t => new { A = t.Id })", concatSql, "sqlite", results: "{1} {1} {2}\n{1} {2}"));
        Assert.EndsWith(
            "/255",
            Find("db.Tickets.Concat(db.Tickets).Select(r => new { A = r.B.Id, B = r.A.Id })", concatSql, "sqlite", results: "{1, 7} {2, 7}\n{1, 7}"));
        // No ticket is there twice, or a ticket is missing altogether.
        Assert.Null(Find("db.Tickets.Concat(db.Tickets)", concatSql, "sqlite", results: "Ticket#1 Ticket#2\nTicket#1"));
        Assert.Null(Find("db.Tickets.Concat(db.Tickets)", concatSql, "sqlite", results: "Ticket#1 Ticket#1\n"));
        Assert.Null(Find("db.Tickets.Concat(db.Tickets)", concatSql, "sqlite", results: "Ticket#1 Ticket#1 Ticket#2 Ticket#2\nTicket#1"));
        // There are no rows because of 257. With "is", the result is still wrong, because of 255.
        const string noCompanies = "db.Tickets.Where(t => t.Customer as Company == null).Concat(db.Tickets.Where(t => t.Customer as Company == null))";
        var noRows = concatSql.Replace("SELECT 1", "SELECT 1\n    WHERE 0").Replace("SELECT 2", "SELECT 2\n    WHERE 0 = 1");
        Assert.EndsWith("/257", Find(noCompanies, noRows, "sqlite", results: "Ticket#1 Ticket#1\n"));
        Assert.Null(Find(noCompanies, noRows, "sqlite", results: "Ticket#1 Ticket#1 Ticket#2\nTicket#2"));
        Assert.Null(Find(noCompanies, concatSql, "sqlite", results: "Ticket#1 Ticket#1\n"));
        Assert.Null(Find("db.Tickets.Concat(db.Tickets)", noRows, "sqlite", results: "Ticket#1 Ticket#1\n"));
        Assert.Null(Find("db.Companies.Concat(db.Companies)", concatSql, "sqlite", results: "Company#1 Company#1\nCompany#1"));
        Is("407", "db.Tickets.Join(db.Agents, t => t.AgentId, a => a.Id, (t, a) => new { A = t, B = a }).Except(db.Tickets.Join(db.Agents, t => t.AgentId, a => a.Id, (t, a) => new { A = t, B = a }))",
            nullReference, "db.Tickets.Union(db.Tickets).Where(x => db.Agents.Any(a => a.Id == x.Id))", nullReference);
        Is("407", "db.Agents.Union(db.Agents)", nullReference, "db.Tickets.Where(t => t.Agent.Level > 1).Concat(db.Tickets)", nullReference);
        // The agent must still be in the rows of the set operation.
        const string withAgent = "db.Tickets.Join(db.Agents, t => t.AgentId, a => a.Id, (t, a) => new { A = t, B = a })";
        const string names = $"{withAgent}.Where(r => r.A.Id > (1)).Select(r => new {{ A = r.A.Id, B = r.B.Name }})";
        const string agents = $"{withAgent}.Where(r => r.A.Id > (1)).Select(r => new {{ A = r.A.Id, B = r.B }})";
        Is("407", $"{agents}.Union({agents})", nullReference, $"{names}.Union({names})", nullReference);
        Is("407", "db.Tickets.Select(t => t.Agent).Union(db.Agents)", nullReference, "db.Tickets.Select(t => t.Agent.Name).Union(db.Agents.Select(a => a.Name))",
            nullReference);
        Is("407", "db.Tickets.Select(t => new { A = t.Id, B = t.Agent }).Distinct().Except(db.Tickets.Select(t => new { A = t.Id, B = t.Agent }))", nullReference,
            "db.Agents.Select(a => new { A = a.Id }).Except(db.Agents.Select(a => new { A = a.Id }))", nullReference);
        Assert.EndsWith(
            "/255",
            Find(
                "db.Tickets.Concat(db.Tickets).AsSplitQuery()",
                "SELECT 1\nUNION ALL\nSELECT 2\nLEFT JOIN [Tickets] AS [t1] ON [u].[Id] = [t1].[Id]\nThis LINQ query is being executed in split-query mode",
                "sqlite", results: "Ticket#1 Ticket#1\nTicket#1(Notes=[]) Ticket#1"));
        Is("39294", "db.Tickets.Select(t => new { A = t.Profile.Words.ToList() })", nullReference,
            "db.Tickets.Select(t => new { A = t.Codes.ToList() })", nullReference, "sqlserver");
        Is("39294", "db.Tickets.Union(db.Tickets).Where(x => db.Agents.Any(a => a.Id == x.Id)).Select(x => new { A = x.Id, B = x.Words.ToList() })",
            nullReference, "db.Tickets.Union(db.Tickets).Where(x => db.Agents.Any(a => a.Id == x.Id)).Select(x => new { A = x.Id })", nullReference, "sqlserver");
        const string cast = "InvalidCastException: Unable to cast object of type 'Microsoft.EntityFrameworkCore.Query.JsonQueryExpression' to type 'Microsoft.EntityFrameworkCore.Query.SqlExpressions.SqlExpression'.";
        Is("33378", "db.Tickets.Select(t => new { A = t.Draft }).Intersect(db.Tickets.Select(t => new { A = t.Draft }))", cast,
            "db.Tickets.Select(t => new { A = t.Draft }).Intersect(db.Tickets.Select(t => new { A = t.Draft }))", nullReference);
        const string column = "SqliteException: SQLite Error 1: 'no such column: b.Kind'.";
        Is("39801", "db.Tickets.GroupBy(t => t.Channel).OrderBy(g => g.Key).Skip(1).Skip(0).Select(g => new { A = g.Key })", column,
            "db.Tickets.GroupBy(t => t.Channel).OrderBy(g => g.Key).Skip(1).Select(g => new { A = g.Key })", column);

        void Is(
            string number, string csharp, string? error, string other, string? otherError, string database = "sqlite", string sql = "SELECT 1",
            bool worksOnEF10 = false, string results = "a\nb", string? otherSql = null)
        {
            Assert.Equal(number, Find(csharp, sql, database, error, worksOnEF10: worksOnEF10, results: results)?.Split('/')[^1]);
            Assert.Null(Find(other, otherSql ?? sql, database, otherError, worksOnEF10: worksOnEF10, results: results));
        }

        // The results are the expected and the actual one, with a line break between them.
        string? Find(
            string csharp, string sql, string database, string? error = null, string model = "Plain", bool worksOnEF10 = false, string results = "a\nb",
            string? rightWithIs = null)
        {
            var line = Line(error == null ? Outcome.Wrong : Outcome.SqlError) with
            {
                CSharp = csharp, Sql = sql, Error = error, RightWithIs = rightWithIs,
                Expected = error == null ? results.Split('\n')[0] : null, Result = error == null ? results.Split('\n')[1] : null
            };
            var ef10 = worksOnEF10 ? line with { Outcome = Outcome.Ok, Error = null } : line;
            return Comparison.Compare(
                [new(database, model, [line])], [new(database, model, [line])], [new(database, model, [ef10])], issues).Single().KnownIssue?.Issue;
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
