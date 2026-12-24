// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public record ReportData(
    string Seed,
    string Before,
    string After,
    int Count,
    IReadOnlyList<Compared> Compared,
    IReadOnlyList<FailureGroup> Groups,
    IReadOnlyList<KnownIssue> FixedIssues,
    bool ListUnsupported);

public static class Report
{
    public const string NoDifference =
        "The change makes no difference to any of these queries, so this run doesn't show whether it works. "
        + "Check the two sources, the names of their switches, and that the starting query needs the code that changed.";

    private const int MaxResultLength = 600;

    public static string Write(ReportData data)
    {
        var text = new StringBuilder();
        var counts = data.Compared.CountBy(c => c.Category).ToDictionary();
        var databases = data.Compared.Select(c => c.Database).Distinct().ToList();

        Line($"# Query variants: {data.Seed}");
        Line();
        Line("## Summary");
        Line();
        if (!databases.Contains("sqlserver"))
        {
            Line($"**SQL Server was not run.** Set `{SqlServerInstance.Variable}` to a connection string to run on it too.");
            Line();
        }

        Line("| | |");
        Line("|---|---|");
        Line($"| Before | `{data.Before}` |");
        Line($"| After | `{data.After}` |");
        Line($"| Databases | {string.Join(", ", databases)} |");
        Line($"| Models | {string.Join(", ", data.Compared.Select(c => c.Model).Distinct())} |");
        Line($"| Queries | {data.Count} on each database and model |");
        Line($"| **Newly broken** | **{Count(Category.NewlyBroken)}** |");
        Line($"| **Still broken** | **{Count(Category.StillBroken)}** |");
        Line($"| Fixed | {Count(Category.Fixed)} |");
        Line($"| SQL changed | {Count(Category.SqlChanged)} |");
        Line($"| Known issues | {Count(Category.Known)} |");
        Line($"| Not supported by any build | {Count(Category.NotSupported)} |");
        Line($"| Fine | {Count(Category.Fine)} |");
        Line($"| Left out, because the right result isn't known | {Count(Category.LeftOut)} |");
        Line($"| Too slow to judge | {Count(Category.TooSlow)} |");
        Line(
            "| Judged by EF Core 10, not by the query on objects in memory | "
            + $"{data.Compared.Count(c => c.EF10.Outcome == Outcome.Unchecked)} |");
        Line();

        if (!Comparison.HasDifferences(data.Compared))
        {
            Line($"**{NoDifference.Replace(", so", "**, so")}");
            Line();
        }

        if (data.Groups.Count == 0)
        {
            WriteClean();
        }

        WriteStartingQuery();
        WriteGroups("Newly broken", Category.NewlyBroken);
        WriteGroups("Still broken", Category.StillBroken);
        WriteTooSlow();
        WriteChangedSql();
        WriteKnownIssues();
        if (data.ListUnsupported && Count(Category.NotSupported) > 0)
        {
            Line("## Not supported by any build");
            Line();
            foreach (var csharp in Find(Category.NotSupported).Select(c => c.After.CSharp).Distinct().OrderBy(c => c.Length))
            {
                Block("csharp", csharp);
            }
        }

        return text.ToString().TrimEnd('\n') + "\n";

        void WriteClean()
        {
            var (known, leftOut, tooSlow) = (Count(Category.Known), Count(Category.LeftOut), Count(Category.TooSlow));
            var exceptions = new List<string>();
            if (known > 0)
            {
                exceptions.Add(known == 1 ? "1 query matches a known issue" : $"{known} queries match known issues");
            }

            if (tooSlow > 0)
            {
                exceptions.Add($"{Queries(tooSlow)} {(tooSlow == 1 ? "was" : "were")} too slow to judge");
            }

            if (leftOut > 0)
            {
                exceptions.Add($"the right result of {Queries(leftOut)} isn't known");
            }

            var text = exceptions.Count == 0 ? "" : ", but " + string.Join(" and ", exceptions);
            Line($"Nothing is newly or still broken{text}.{(leftOut > 0 ? " The smallest:" : "")}");
            Line();
            if (leftOut > 0)
            {
                Block("csharp", Find(Category.LeftOut).MinBy(c => c.After.CSharp.Length)!.After.CSharp);
            }
        }

        // Without it, nobody would notice that the query of the bug itself doesn't work yet, when that isn't a failure for the tool.
        void WriteStartingQuery()
        {
            var starting = data.Compared.Where(c => c.After.Mutations.Length == 0).ToList();
            if (starting.Count == 0)
            {
                return;
            }

            Line("## Starting query");
            Line();
            Block("csharp", starting[0].After.CSharp);
            Line("| On | Before | After | EF Core 10 |");
            Line("|---|---|---|---|");
            foreach (var query in starting)
            {
                Line($"| {query.Database}, {query.Model} | {Describe(query.Before)} | {Describe(query.After)} | {Describe(query.EF10)} |");
            }

            Line();

            static string Describe(RunLine line)
                => ErrorText.IsTimeout(line.Error) ? "too slow"
                    : line.Outcome switch
                    {
                        Outcome.Ok => "works",
                        Outcome.NotTranslated => "not translated",
                        Outcome.Throws or Outcome.SqlError => "fails",
                        Outcome.Wrong => "wrong result",
                        _ => "runs, the right result isn't known"
                    };
        }

        void WriteTooSlow()
        {
            var slow = Find(Category.TooSlow).OrderBy(c => c.After.CSharp.Length).DistinctBy(c => (c.Database, c.After.CSharp)).Take(5).ToList();
            if (slow.Count == 0)
            {
                return;
            }

            Line("## Too slow to judge");
            Line();
            Line("They took too long, even alone. That can be the machine's fault, or the change made them slow. The smallest:");
            Line();
            foreach (var query in slow)
            {
                WriteQuery(query);
                var when = ErrorText.IsTimeout(query.Before.Error) ? "before and after the change" : "after the change";
                Line($"- Too slow {when}, on {query.Database}. The SQL is {(query.Before.Sql == query.After.Sql ? "the same" : "different")}.");
                Line();
            }
        }

        void WriteGroups(string title, Category category)
        {
            var number = 0;
            foreach (var group in data.Groups.Where(g => g.Category == category))
            {
                if (number++ == 0)
                {
                    Line($"## {title}");
                    Line();
                }

                var smallest = group.Shrunk ?? group.Smallest;
                var isWrong = smallest.Outcome == Outcome.Wrong;
                Line($"### {number}. {(isWrong ? "Wrong result after: " : "")}{(group.Cause.Length > 0 ? OneLine(group.Cause, 150) : "no change")}");
                Line();
                Line(
                    $"{Queries(group.Items.Count)} on {group.Database}. "
                    + (smallest.EF10.Outcome is Outcome.Ok or Outcome.Unchecked ? "It works on EF Core 10." : "It fails on EF Core 10 too.")
                    + (group.Shrunk != null ? " Shrunk:" : " Smallest:"));
                Line();
                WriteQuery(smallest);
                if (isWrong)
                {
                    Line(
                        smallest.After.Expected == null && smallest.EF10.Outcome != Outcome.Unchecked
                            ? $"- Expected: not known. Before the change: {Result(smallest.Before.Result)}"
                            : $"- Expected: {Result(smallest.After.Expected ?? smallest.EF10.Result)}");
                    Line($"- Actual: {Result(smallest.After.Result)}");
                    if (smallest.After.Outcome == Outcome.Unchecked && smallest.EF10.Outcome == Outcome.Unchecked)
                    {
                        Line(
                            "- EF Core 10 decided what is expected here. If it has the bug that the change fixes, the actual result can be right.");
                    }
                }
                else
                {
                    Line($"- Error: {OneLine(ErrorText.Shorten(smallest.After.Error), MaxResultLength)}");
                }

                if (ErrorText.IsTimeout(smallest.Before.Error))
                {
                    Line("- Before the change, it was too slow to tell whether it works.");
                }

                foreach (var issue in group.Items.Where(i => i.KnownIssue != null).Select(i => i.KnownIssue!.Issue).Distinct())
                {
                    Line($"- The change fixes other queries of {issue}, but not this one.");
                }

                Line();
                WriteSql(smallest);
            }
        }

        void WriteChangedSql()
        {
            var changed = Find(Category.SqlChanged).ToList();
            if (changed.Count == 0)
            {
                return;
            }

            var examples = changed.OrderBy(c => c.After.CSharp.Length).DistinctBy(c => (c.Database, c.After.CSharp)).Take(5).ToList();
            Line("## SQL changed");
            Line();
            Line($"{Queries(changed.Count)} {(changed.Count == 1 ? "gives" : "give")} the same result with other SQL. The smallest {examples.Count}:");
            Line();
            for (var i = 0; i < examples.Count; i++)
            {
                Line($"### {i + 1}. On {examples[i].Database}");
                Line();
                WriteQuery(examples[i]);
                Line();
                WriteSql(examples[i]);
            }
        }

        void WriteKnownIssues()
        {
            var known = Find(Category.Known).CountBy(c => c.KnownIssue!.Issue).ToList();
            if (known.Count + data.FixedIssues.Count == 0)
            {
                return;
            }

            Line("## Known issues");
            Line();
            foreach (var (issue, count) in known)
            {
                Line($"- {issue}: {Queries(count)}");
            }

            foreach (var issue in data.FixedIssues)
            {
                Line($"- {issue.Issue}: all queries that failed because of it before now work. If it is fixed, remove it from `known-issues.json`.");
            }

            Line();
        }

        void WriteQuery(Compared query)
        {
            Block("csharp", query.After.CSharp);
            Line($"- Id: `{query.After.Id}`, model {query.Model}");
        }

        void WriteSql(Compared query)
        {
            // There is no SQL when translation failed.
            var isSame = query.Before.Sql == query.After.Sql;
            WriteOne(isSame ? "SQL, the same before and after:" : "SQL before:", query.Before.Sql);
            WriteOne("SQL after:", isSame ? null : query.After.Sql);

            void WriteOne(string title, string? sql)
            {
                if (sql != null)
                {
                    Line(title);
                    Line();
                    Block("sql", ShortenSql(sql));
                }
            }
        }

        void Block(string language, string content)
        {
            Line("```" + language);
            Line(content.ReplaceLineEndings("\n"));
            Line("```");
            Line();
        }

        void Line(string line = "")
            => text.Append(line).Append('\n');

        IEnumerable<Compared> Find(Category category)
            => data.Compared.Where(c => c.Category == category);

        int Count(Category category)
            => counts.GetValueOrDefault(category);

        static string Queries(int count)
            => count == 1 ? "1 query" : $"{count} queries";

        static string Result(string? result)
            => $"`{(string.IsNullOrEmpty(result) ? "(nothing)" : OneLine(result, MaxResultLength))}`";

        // A query with a list of thousands of values can have a line for each of them, or one very long line.
        static string ShortenSql(string sql)
        {
            var lines = sql.ReplaceLineEndings("\n").Split('\n').Select(l => l.Length > 500 ? l[..500] + "…" : l).ToList();
            return string.Join(
                '\n', lines.Count <= 100 ? lines : [.. lines.Take(10), $"-- … {lines.Count - 70} lines left out", .. lines.TakeLast(60)]);
        }

        static string OneLine(string line, int length)
            => line.ReplaceLineEndings(" ") is var single && single.Length > length ? single[..length] + "…" : single;
    }
}
