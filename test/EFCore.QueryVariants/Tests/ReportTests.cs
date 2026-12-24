// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class ReportTests
{
    [Fact]
    public void Report_shows_what_broke()
    {
        RunLine[] before =
        [
            Line("1", Outcome.Ok, "db.Tickets.Where(t => t.Id == 1)"),
            Line("2", Outcome.NotTranslated, "db.Tickets.Any()", error: "Could not translate"),
            Line("3", Outcome.Ok, "db.Tickets.Take(1)"),
            Line("4", Outcome.Wrong, "var p0 = 1;\ndb.Tickets.Skip(p0)"),
            Line("5", Outcome.NotTranslated, "db.Tickets.Last()", error: "No"),
            Line("6", Outcome.Throws, "db.Tickets.First()", error: "Oops"),
            Line("7", Outcome.Ok, "db.Tickets"),
            Line("8", Outcome.NoExpected, "db.Tickets.Select(t => 1 / 0)")
        ];
        RunLine[] after =
        [
            before[0] with { Outcome = Outcome.Wrong, Result = "", Expected = "Ticket#1", Sql = "SELECT 1\nWHERE 0" },
            before[1],
            before[2] with { Sql = "SELECT 3 AS x" },
            before[3],
            before[4],
            before[5] with { Outcome = Outcome.Ok, Error = null },
            before[6],
            before[7]
        ];
        RunLine[] ef10 = [.. before.Select(l => l.Id == "2" ? l with { Outcome = Outcome.Ok } : l)];
        KnownIssue[] issues = [new("https://example.com/1", null, "Skip", null, null), new("https://example.com/2", null, "First", null, null)];
        var compared = Comparison.Compare([Run(before)], [Run(after)], [Run(ef10)], issues);

        var report = Report.Write(
            new ReportData("Issue1", "11.0.1", "D:/fix", 8, compared, Comparison.GroupFailures(compared), KnownIssues.FindFixed(compared, issues),
                ListUnsupported: false));

        Assert.Equal(
            """
            # Query variants: Issue1

            ## Summary

            **SQL Server was not run.** Set `QUERY_VARIANTS_SQLSERVER` to a connection string to run on it too.

            | | |
            |---|---|
            | Before | `11.0.1` |
            | After | `D:/fix` |
            | Databases | sqlite |
            | Models | Plain |
            | Queries | 8 on each database and model |
            | **Newly broken** | **1** |
            | **Still broken** | **1** |
            | Fixed | 1 |
            | SQL changed | 1 |
            | Known issues | 1 |
            | Not supported by any build | 1 |
            | Fine | 1 |
            | Left out, because the right result isn't known | 1 |
            | Too slow to judge | 0 |
            | Judged by EF Core 10, not by the query on objects in memory | 0 |

            ## Newly broken

            ### 1. Wrong result after: where

            1 query on sqlite. It works on EF Core 10. Smallest:

            ```csharp
            db.Tickets.Where(t => t.Id == 1)
            ```

            - Id: `1`, model Plain
            - Expected: `Ticket#1`
            - Actual: `(nothing)`

            SQL before:

            ```sql
            SELECT 1
            ```

            SQL after:

            ```sql
            SELECT 1
            WHERE 0
            ```

            ## Still broken

            ### 1. Could not translate

            1 query on sqlite. It works on EF Core 10. Smallest:

            ```csharp
            db.Tickets.Any()
            ```

            - Id: `2`, model Plain
            - Error: Could not translate

            SQL, the same before and after:

            ```sql
            SELECT 1
            ```

            ## SQL changed

            1 query gives the same result with other SQL. The smallest 1:

            ### 1. On sqlite

            ```csharp
            db.Tickets.Take(1)
            ```

            - Id: `3`, model Plain

            SQL before:

            ```sql
            SELECT 1
            ```

            SQL after:

            ```sql
            SELECT 3 AS x
            ```

            ## Known issues

            - https://example.com/1: 1 query
            - https://example.com/2: all queries that failed because of it before now work. If it is fixed, remove it from `known-issues.json`.

            """.ReplaceLineEndings("\n"),
            report);
    }

    [Fact]
    public void Clean_report_is_short()
    {
        RunLine[] lines = [Line("1", Outcome.Ok, "db.Tickets")];
        RunResult[] runs = [Run(lines), new("sqlserver", "Plain", lines)];

        var report = Report.Write(new ReportData("S", "a", "b", 1, Comparison.Compare(runs, runs, runs, []), [], [], ListUnsupported: true));

        Assert.DoesNotContain("SQL Server was not run", report);
        Assert.Contains("Nothing is newly or still broken.", report);
        Assert.DoesNotContain("## Newly", report);
        Assert.DoesNotContain("## Known", report);
    }

    [Fact]
    public void Unsupported_queries_are_listed_when_asked()
    {
        RunLine[] lines = [Line("1", Outcome.NotTranslated, "db.Tickets.Last()", error: "No")];
        var compared = Comparison.Compare([Run(lines)], [Run(lines)], [Run(lines)], []);

        Assert.Contains("db.Tickets.Last()", Report.Write(new ReportData("S", "a", "b", 1, compared, [], [], ListUnsupported: true)));
        Assert.DoesNotContain("db.Tickets.Last()", Report.Write(new ReportData("S", "a", "b", 1, compared, [], [], ListUnsupported: false)));
    }

    [Fact]
    public void Left_out_queries_are_never_called_fine()
    {
        RunLine[] lines = [Line("1", Outcome.Ok, "db.Tickets"), Line("2", Outcome.Unchecked, "db.Tickets.Any()") with { Result = "a" }];
        RunLine[] ef10 = [lines[0], lines[1] with { Outcome = Outcome.Throws }];
        var compared = Comparison.Compare([Run(lines)], [Run(lines)], [Run(ef10)], []);

        var report = Report.Write(new ReportData("S", "a", "b", 2, compared, [], [], ListUnsupported: false));

        Assert.Contains("Nothing is newly or still broken, but the right result of 1 query isn't known. The smallest:\n\n```csharp\ndb.Tickets.Any()\n```\n", report);
    }

    [Fact]
    public void Clean_report_says_what_it_leaves_out()
    {
        RunLine[] before =
        [
            Line("1", Outcome.Wrong, "db.Tickets.Any()"), Line("2", Outcome.Ok, "db.Tickets.First()"), Line("3", Outcome.Ok, "db.Tickets.Last()")
        ];
        RunLine[] after = [before[0], before[1] with { Outcome = Outcome.SqlError, Error = "Execution Timeout Expired" }, before[2]];
        KnownIssue[] issues = [new("https://example.com/1", null, "Any", null, null)];
        var compared = Comparison.Compare([Run(before)], [Run(after)], [Run(before)], issues);

        var report = Report.Write(new ReportData("S", "a", "b", 3, compared, Comparison.GroupFailures(compared), [], ListUnsupported: false));

        Assert.Contains("Nothing is newly or still broken, but 1 query matches a known issue and 1 query was too slow to judge.\n", report);
        Assert.Contains("## Too slow to judge\n", report);
        Assert.Contains("```csharp\ndb.Tickets.First()\n```\n\n- Id: `2`, model Plain\n- Too slow after the change, on sqlite. The SQL is the same.\n", report);
    }

    [Fact]
    public void Known_issue_that_is_fixed_in_part_is_named()
    {
        RunLine[] before = [Line("1", Outcome.Wrong, "db.Tickets.Any()"), Line("2", Outcome.Wrong, "db.Tickets.Any()")];
        RunLine[] after = [before[0] with { Outcome = Outcome.Ok }, before[1]];
        KnownIssue[] issues = [new("https://example.com/1", null, "Any", null, null)];
        var compared = Comparison.Compare([Run(before)], [Run(after)], [Run(before)], issues);

        var report = Report.Write(new ReportData("S", "a", "b", 2, compared, Comparison.GroupFailures(compared), [], ListUnsupported: false));

        Assert.Contains("- The change fixes other queries of https://example.com/1, but not this one.\n", report);
    }

    [Fact]
    public void Starting_query_is_always_shown()
    {
        RunLine[] before = [Line("1", Outcome.NotTranslated, "db.Tickets", "No") with { Mutations = [] }, Line("2", Outcome.Ok, "db.Tickets.Any()")];
        RunLine[] after = [before[0], before[1] with { Sql = "SELECT 2" }];
        RunResult[] Runs(RunLine[] lines) => [Run(lines), new("sqlserver", "Plain", lines)];
        var compared = Comparison.Compare(Runs(before), Runs(after), Runs(before), []);

        var report = Report.Write(new ReportData("S", "a", "b", 2, compared, [], [], ListUnsupported: false));

        Assert.Contains(
            """
            ## Starting query

            ```csharp
            db.Tickets
            ```

            | On | Before | After | EF Core 10 |
            |---|---|---|---|
            | sqlite, Plain | not translated | not translated | not translated |
            | sqlserver, Plain | not translated | not translated | not translated |

            """.ReplaceLineEndings("\n"), report);
        Assert.DoesNotContain("no difference", report);
    }

    [Fact]
    public void Change_that_makes_no_difference_is_reported()
    {
        RunLine[] lines = [Line("1", Outcome.Ok, "db.Tickets")];

        var report = Report.Write(
            new ReportData("S", "a", "b", 1, Comparison.Compare([Run(lines)], [Run(lines)], [Run(lines)], []), [], [], ListUnsupported: false));

        Assert.Contains("**The change makes no difference to any of these queries**", report);
    }

    [Fact]
    public void Changed_result_without_a_right_one_shows_both()
    {
        RunLine[] before = [Line("1", Outcome.Unchecked, "db.Tickets") with { Result = "a" }];
        RunLine[] ef10 = [before[0] with { Outcome = Outcome.Throws, Result = null }];
        var compared = Comparison.Compare([Run(before)], [Run([before[0] with { Result = "b" }])], [Run(ef10)], []);

        var report = Report.Write(new ReportData("S", "a", "b", 1, compared, Comparison.GroupFailures(compared), [], ListUnsupported: false));

        Assert.Contains("- Expected: not known. Before the change: `a`\n- Actual: `b`\n", report);
    }

    [Fact]
    public void Result_that_only_ef_core_10_judges_says_so()
    {
        RunLine[] before = [Line("1", Outcome.Unchecked, "db.Tickets") with { Result = "a" }];
        var compared = Comparison.Compare([Run(before)], [Run([before[0] with { Result = "b" }])], [Run(before)], []);

        var report = Report.Write(new ReportData("S", "a", "b", 1, compared, Comparison.GroupFailures(compared), [], ListUnsupported: false));

        Assert.Contains(
            "- Expected: `a`\n- Actual: `b`\n- EF Core 10 decided what is expected here. If it has the bug that the change fixes, the actual result can be right.\n",
            report);
    }

    [Fact]
    public void Shrunk_query_is_shown_instead_of_the_smallest_variant()
    {
        RunLine[] ok = [Line("1", Outcome.Ok, "db.Tickets.Where(t => t.IsOpen)")];
        RunLine[] wrong = [ok[0] with { Outcome = Outcome.Wrong }];
        var compared = Comparison.Compare([Run(ok)], [Run(wrong)], [Run(ok)], []);
        var group = Comparison.GroupFailures(compared).Single();
        group = group with { Shrunk = group.Smallest with { After = wrong[0] with { Id = "1/0", CSharp = "db.Tickets" } } };

        var report = Report.Write(new ReportData("S", "a", "b", 1, compared, [group], [], ListUnsupported: false));

        Assert.Contains("1 query on sqlite. It works on EF Core 10. Shrunk:\n\n```csharp\ndb.Tickets\n```\n\n- Id: `1/0`, model Plain\n", report);
        Assert.DoesNotContain("t.IsOpen", report);
    }

    [Fact]
    public void Failed_translation_is_shown_once()
    {
        const string error = "InvalidOperationException: The LINQ expression 'e0' could not be translated. Either rewrite the query in a form.";
        RunLine[] ok = [Line("1", Outcome.Ok, "db.Tickets")];
        RunLine[] failed = [Line("1", Outcome.NotTranslated, "db.Tickets", error) with { Sql = null }];

        var compared = Comparison.Compare([Run(ok)], [Run(failed)], [Run(ok)], []);

        var report = Report.Write(
            new ReportData("S", "a", "b", 1, compared, Comparison.GroupFailures(compared), [], ListUnsupported: false));

        Assert.Contains("### 1. InvalidOperationException: The LINQ expression '…' could not be translated.\n", report);
        Assert.Contains("- Error: InvalidOperationException: The LINQ expression 'e0' could not be translated.\n", report);
        Assert.Contains("SQL before:\n\n```sql\nSELECT 1\n```\n", report);
        Assert.DoesNotContain("SQL after", report);
    }

    [Fact]
    public void Long_sql_is_shortened()
    {
        var parameters = string.Join('\n', Enumerable.Range(0, 2500).Select(i => $".param set @p{i} {i}"));
        var sql = $"{parameters}\n\nSELECT 1\nWHERE x IN ({new string('1', 5000)})";
        RunLine[] failed = [Line("1", Outcome.Wrong, "db.Tickets") with { Sql = sql, Result = "", Expected = "Ticket#1" }];
        RunLine[] works = [Line("1", Outcome.Ok, "db.Tickets")];

        var compared = Comparison.Compare([Run(works)], [Run(failed)], [Run(works)], []);

        var report = Report.Write(
            new ReportData("S", "a", "b", 1, compared, Comparison.GroupFailures(compared), [], ListUnsupported: false));

        Assert.True(report.Split('\n').Length < 200);
        Assert.True(report.Split('\n').Max(l => l.Length) < 1000);
        Assert.Contains(".param set @p0 0\n", report);
        Assert.Contains("lines left out", report);
        Assert.Contains("SELECT 1\nWHERE x IN (1", report);
    }

    private static RunResult Run(RunLine[] lines)
        => new("sqlite", "Plain", lines);

    private static RunLine Line(string id, Outcome outcome, string csharp, string? error = null)
        => new(id, ["where"], csharp, outcome, Sql: "SELECT 1", Error: error);
}
