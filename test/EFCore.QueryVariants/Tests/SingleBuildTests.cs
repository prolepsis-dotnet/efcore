// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class SingleBuildTests
{
    private const string NullReference = "NullReferenceException: Object reference not set to an instance of an object.";

    [Fact]
    public void Failures_with_the_same_error_and_other_operators_are_different_groups()
    {
        var groups = SingleBuild.Group(
        [
            Failure("1", "db.Tickets.Select(t => new { A = t.Words.ToList() })"),
            Failure("2", "db.Tickets.Where(t => t.Id == 3).Concat(db.Tickets).Select(r => r.B.Vendor.Employees)"),
            Failure("3", "var p0 = 3;\ndb.Tickets.Where(t => t.Id == p0).Concat(db.Tickets).Select(r => r.B.Vendor.Employees)"),
            Failure("4", "db.Tickets.Select(t => new { A = t.Words.ToList() })", database: "sqlserver")
        ]);

        Assert.Equal(["2", "1", "4"], groups.Select(g => g.Smallest.Line.Id));
        Assert.Equal([2, 1, 1], groups.Select(g => g.Items.Count));
        Assert.All(groups, g => Assert.Equal(NullReference, g.Cause));
    }

    [Fact]
    public void Wrong_results_are_grouped_by_how_they_were_made()
    {
        var wrong = Failure("1", "db.Tickets") with { Line = new RunLine("1", ["where", "bool", "where"], "db.Tickets", Outcome.Wrong) };

        var groups = SingleBuild.Group([wrong, wrong with { Line = wrong.Line with { Mutations = ["bool", "where"] } }, wrong with { Seed = "Other" }]);

        Assert.Equal([("Seed: bool, where", 2), ("Other: bool, where", 1)], groups.Select(g => (g.Cause, g.Items.Count)));
    }

    [Fact]
    public void Groups_with_the_same_operators_and_types_are_merged()
    {
        var groups = SingleBuild.Merge(
        [
            Group(Failure("1", "db.Tickets.Where(t => t.Customer.GetType() == typeof(Party))")),
            Group(Failure("2", "db.Tickets.Where(t1 => t1.Customer.GetType() == typeof(Party))", database: "sqlserver")),
            Group(Failure("3", "db.Tickets.Where(t => t.Customer.GetType() == typeof(Company))")),
            Group(Failure("4", "db.Tickets.Where(t => t.Customer.GetType() == typeof(Party))", error: "KeyNotFoundException: No"))
        ]);

        Assert.Equal([("1", 2, "sqlite, sqlserver"), ("3", 1, "sqlite"), ("4", 1, "sqlite")], groups.Select(g => (g.Smallest.Line.Id, g.Items.Count, g.Database)));

        static ObservedGroup Group(Observed failure)
            => new(failure.Database, failure.Line.Outcome, "cause", [failure]);
    }

    [Theory]
    [InlineData("db.Tickets.Where(t => t.Id == 1)", "db.Tickets.Where(x => x.Id == 22)", true)]
    [InlineData("var p0 = 1;\ndb.Tickets.Where(t => t.Id == p0)", "db.Tickets.Where(t => t.Id == 1)", true)]
    [InlineData("db.Tickets.Where(t => t.Id == 1)", "db.Tickets.Where(t => t.Id != 1)", false)]
    [InlineData("db.Tickets.Where(t => t.Asset is Device)", "db.Tickets.Where(t => t.Asset is Laptop)", false)]
    [InlineData("db.Tickets.Select(t => (Device)t.Asset)", "db.Tickets.Select(t => (Laptop)t.Asset)", false)]
    [InlineData("db.Tickets.Select(t => t.Payments.OfType<Card>())", "db.Tickets.Select(t => t.Payments.OfType<Transfer>())", false)]
    public void Signature_has_operators_members_and_types(string first, string second, bool isSame)
        => Assert.Equal(isSame, SingleBuild.Signature(first) == SingleBuild.Signature(second));

    [Theory]
    [InlineData(Outcome.Ok, null, false, false)]
    [InlineData(Outcome.Unchecked, null, false, false)]
    [InlineData(Outcome.NotTranslated, "could not be translated", false, false)]
    [InlineData(Outcome.Wrong, null, false, true)]
    [InlineData(Outcome.SqlError, "Invalid column name", false, true)]
    [InlineData(Outcome.SqlError, "Execution Timeout Expired", false, false)]
    [InlineData(Outcome.Throws, NullReference, true, true)]
    [InlineData(Outcome.Throws, "InvalidOperationException: Nullable object must have a value.", false, true)]
    // Where a filter hides required rows, this can be right.
    [InlineData(Outcome.Throws, "InvalidOperationException: Nullable object must have a value.", true, false)]
    public void Failures(Outcome outcome, string? error, bool readsHiddenRows, bool isFailure)
        => Assert.Equal(isFailure, SingleBuild.IsFailure(new RunLine("1", [], "", outcome, Error: error) { ReadsHiddenRows = readsHiddenRows }));

    [Fact]
    public void Results_are_shown_from_where_they_differ()
    {
        Assert.Equal(("a b", "a c"), SingleBuild.Around("a b", "a c"));
        Assert.Equal(("a", "(nothing)"), SingleBuild.Around("a", ""));

        var (expected, actual) = SingleBuild.Around(new string('x', 1000) + "b", new string('x', 1000) + "c");

        Assert.Equal($"…{new string('x', 200)}b", expected);
        Assert.Equal($"…{new string('x', 200)}c", actual);
    }

    [Fact]
    public void Report_lists_what_was_not_judged()
    {
        var failure = Failure("1", "db.Tickets.First()");
        var known = failure with { KnownIssue = new KnownIssue("https://example.com/1", null, null, null, null) };
        var missing = failure with
        {
            Line = failure.Line with { Error = "InvalidOperationException: Nullable object must have a value.", ReadsHiddenRows = true }
        };

        var report = SingleBuild.Write(
            ".", ["Seed"], 4, [failure, known, missing, Failure("slow-7", "db.Tickets", error: "Execution Timeout Expired")], SingleBuild.Group([failure]));

        Assert.Contains("| Known | 1 |\n| NotJudged | 1 |\n| Throws | 1 |\n| TooSlow | 1 |\n", report);
        Assert.Contains($"## 1. Throws: {NullReference}\n", report);
        Assert.Contains("- https://example.com/1: 1\n", report);
        Assert.Contains("## Too slow to judge\n\n- sqlite, Plain, seed Seed, id `slow-7`\n", report);
    }

    private static Observed Failure(string id, string csharp, string error = NullReference, string database = "sqlite")
        => new("Seed", database, "Plain", new RunLine(id, [], csharp, Outcome.Throws, Error: error));
}
