// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>What one query did on one build, and where.</summary>
public record Observed(string Seed, string Database, string Model, RunLine Line, KnownIssue? KnownIssue = null);

/// <summary>Failures of one build that probably have one cause.</summary>
public record ObservedGroup(string Database, Outcome Outcome, string Cause, IReadOnlyList<Observed> Items)
{
    /// <summary>A smaller query that fails in the same way, if one was found.</summary>
    public RunLine? Shrunk { get; init; }

    public Observed Smallest
        => Items.MinBy(i => i.Line.CSharp.Length)!;
}

/// <summary>
///     Runs one build against the query on objects in memory. Without a second build, nothing says whether a failure is new, so every failure
///     is one, except for the known issues.
/// </summary>
public static class SingleBuild
{
    private const int MaxResultLength = 600;

    /// <summary>How many groups get a shrunk query. Groups with the most queries come first.</summary>
    private const int MaxShrunk = 80;

    public static async Task<int> RunAsync(
        string seed,
        string source,
        int count,
        IReadOnlyList<string> databases,
        IReadOnlyList<string> models,
        IReadOnlyList<KnownIssue> knownIssues)
    {
        Console.WriteLine("Building...");
        var build = await Builds.PrepareAsync(source);
        var seeds = seed == "all"
            ? await GetSeedsAsync(build)
            : seed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var folder = Builds.NewResultsFolder(seeds.Count == 1 ? seeds[0] : "only");
        var requests = (from name in seeds
                        from database in databases
                        from model in models
                        select new RunRequest(name, model, database, count, Path.Combine(folder, $"{name}-{database}-{model}.jsonl"))).ToList();

        Console.WriteLine($"Running {count} variants for {seeds.Count} starting queries, {requests.Count} runs...");
        var process = new RunnerProcess();
        var done = 0;
        var lines = await Task.WhenAll(
            requests.Select(
                async r =>
                {
                    var result = await process.RunAsync(build, r);
                    Console.WriteLine($"{Interlocked.Increment(ref done),5}/{requests.Count} {r.Seed} {r.Database} {r.Model}");
                    return result;
                }));
        lines = [.. await process.RunSlowAgainAsync(requests.Zip(lines, (r, l) => (build, r, l)).ToList())];

        var observed = requests.Zip(lines, (r, l) => l.Select(line => new Observed(r.Seed, r.Database, r.Model, line))).SelectMany(o => o)
            .Select(
                o => IsFailure(o.Line) || o.Line.Outcome == Outcome.NotTranslated
                    ? o with { KnownIssue = knownIssues.FirstOrDefault(k => k.Matches(o.Line, o.Database, o.Model, worksOnEF10: null)) }
                    : o)
            .ToList();

        var groups = Group(observed.Where(o => o.KnownIssue == null && IsFailure(o.Line)));
        var knownIssuesFile = Path.Combine(folder, "known-issues.json");
        File.WriteAllText(knownIssuesFile, JsonSerializer.Serialize(knownIssues));
        if (groups.Count > 0)
        {
            Console.WriteLine($"Shrinking a query for each of {Math.Min(groups.Count, MaxShrunk)} groups of failures (of {groups.Count})...");
            var shrunk = await Task.WhenAll(groups.Take(MaxShrunk).Select(ShrinkAsync));
            groups = Merge([.. shrunk, .. groups.Skip(MaxShrunk)]);
        }

        var path = Path.Combine(folder, "report.md");
        File.WriteAllText(path, Write(source, seeds, count, observed, groups));
        File.WriteAllLines(
            Path.Combine(folder, "failures.jsonl"),
            observed.Where(o => IsFailure(o.Line)).Select(o => JsonSerializer.Serialize(o)));

        foreach (var (outcome, number) in observed.CountBy(Describe).OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            Console.WriteLine($"{number,7} {outcome}");
        }

        Console.WriteLine(path);
        return groups.Count > 0 ? 1 : 0;

        async Task<ObservedGroup> ShrinkAsync(ObservedGroup group, int index)
        {
            var original = group.Smallest;
            var request = new RunRequest(
                original.Seed, original.Model, original.Database, count, Path.Combine(folder, $"shrink-{index}.jsonl"))
            {
                KnownIssuesFile = knownIssuesFile
            };
            var smaller = await process.ShrinkAsync(build, request, original.Line.Id, []);
            return smaller.Count == 0 ? group : group with { Shrunk = smaller[^1] };
        }
    }

    private static async Task<IReadOnlyList<string>> GetSeedsAsync(Build build)
    {
        var (exitCode, output) = await CommandLine.RunDotnetAsync(
            [Path.Combine(build.RunnerFolder, "EFCore.QueryVariants.Runner.dll"), "seeds"], build.RunnerFolder);
        return exitCode == 0
            ? output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : throw new InvalidOperationException($"The runner couldn't list the starting queries:\n{output}");
    }

    internal static bool IsFailure(RunLine line)
        => line.Outcome is Outcome.Wrong or Outcome.Throws or Outcome.SqlError && !ErrorText.IsTimeout(line.Error) && !IsMissingBehindFilter(line);

    // Where a filter hides required rows, a value that can't be missing can be, and the exception for that isn't a bug.
    private static bool IsMissingBehindFilter(RunLine line)
        => line is { Outcome: Outcome.Throws, ReadsHiddenRows: true } && ErrorText.IsMissingValue(line.Error);

    private static string Describe(Observed observed)
        => ErrorText.IsTimeout(observed.Line.Error) ? "TooSlow"
            : observed.KnownIssue != null ? "Known"
            : observed.Line.Outcome == Outcome.Unchecked || IsMissingBehindFilter(observed.Line) ? "NotJudged"
            : observed.Line.Outcome.ToString();

    // A wrong result has no error, so what the queries have in common is how they were made. Many bugs have the same error, such as a null
    // reference, and only one query of a group is shown, so for errors the operators count too.
    internal static IReadOnlyList<ObservedGroup> Group(IEnumerable<Observed> failures)
        => failures
            .GroupBy(
                o => (o.Database, o.Line.Outcome, Cause: o.Line.Outcome == Outcome.Wrong
                    ? $"{o.Seed}: {string.Join(", ", o.Line.Mutations.Distinct().Order(StringComparer.Ordinal))}"
                    : ErrorText.Generalize(o.Line.Error),
                    Operators: o.Line.Outcome == Outcome.Wrong ? "" : Operators(o.Line.CSharp)))
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Min(o => o.Line.CSharp.Length))
            .Select(g => new ObservedGroup(g.Key.Database, g.Key.Outcome, g.Key.Cause, g.ToList())).ToList();

    /// <summary>Puts groups together when their smallest queries use the same operators and members.</summary>
    internal static IReadOnlyList<ObservedGroup> Merge(IReadOnlyList<ObservedGroup> groups)
        => groups.GroupBy(
                g => (g.Outcome, Signature(g.Shrunk?.CSharp ?? g.Smallest.Line.CSharp),
                    g.Outcome == Outcome.Wrong ? "" : ErrorText.Generalize(g.Smallest.Line.Error)))
            .Select(
                merged => merged.MinBy(g => (g.Shrunk?.CSharp ?? g.Smallest.Line.CSharp).Length)! with
                {
                    Database = string.Join(", ", merged.Select(g => g.Database).Distinct().Order(StringComparer.Ordinal)),
                    Items = merged.SelectMany(g => g.Items).ToList()
                })
            .OrderByDescending(g => g.Items.Count).ToList();

    /// <summary>The names of the operators, members and types in a query, without the values and the names of parameters.</summary>
    internal static string Signature(string csharp)
        => string.Join(
            ' ', Regex.Matches(csharp.Split('\n')[^1], @"\.[A-Za-z]+\b|\b(db|is|as)\b|\b[A-Z][a-z]\w*|==|!=|&&|\|\||\?\?|!|<|>").Select(m => m.Value));

    // The names of the operators in a query, each one once.
    private static string Operators(string csharp)
        => string.Join(
            ' ', Regex.Matches(csharp.Split('\n')[^1], @"\.(\w+)[(<]").Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));

    internal static string Write(
        string source, IReadOnlyList<string> seeds, int count, IReadOnlyList<Observed> observed, IReadOnlyList<ObservedGroup> groups)
    {
        var text = new StringBuilder();
        Line($"# Query variants: {source} against the query in memory");
        Line();
        Line("| | |");
        Line("|---|---|");
        Line($"| Starting queries | {seeds.Count} |");
        Line($"| Variants | {count} for each starting query, database and model |");
        Line($"| Databases | {string.Join(", ", observed.Select(o => o.Database).Distinct())} |");
        Line($"| Runs of a query | {observed.Count} |");
        foreach (var (outcome, number) in observed.CountBy(Describe).OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            Line($"| {outcome} | {number} |");
        }

        Line();

        var number0 = 0;
        foreach (var group in groups)
        {
            var smallest = group.Shrunk ?? group.Smallest.Line;
            var origin = group.Smallest;
            Line($"## {++number0}. {group.Outcome}: {OneLine(group.Cause, 160)}");
            Line();
            Line(
                $"{group.Items.Count} on {group.Database}; {string.Join(", ", group.Items.Select(i => i.Seed).Distinct().Take(6))}. "
                + (group.Shrunk != null ? "Shrunk:" : "Smallest:"));
            Line();
            Block("csharp", smallest.CSharp);
            Line($"- Id `{origin.Line.Id}`, seed {origin.Seed}, model {origin.Model}");
            Line($"- Models: {string.Join(", ", group.Items.Select(i => i.Model).Distinct())}");
            if (group.Outcome == Outcome.Wrong)
            {
                var (expected, actual) = Around(smallest.Expected ?? "", smallest.Result ?? "");
                Line($"- Expected: `{expected}`");
                Line($"- Actual: `{actual}`");
            }
            else
            {
                Line($"- Error: {OneLine(ErrorText.Shorten(smallest.Error), MaxResultLength)}");
            }

            Line();
            if (smallest.Sql != null)
            {
                Block("sql", string.Join('\n', smallest.Sql.ReplaceLineEndings("\n").Split('\n').Take(80).Select(l => OneLine(l, 300))));
            }
        }

        var known = observed.Where(o => o.KnownIssue != null).CountBy(o => o.KnownIssue!.Issue).ToList();
        if (known.Count > 0)
        {
            Line("## Known issues");
            Line();
            foreach (var (issue, number) in known)
            {
                Line($"- {issue}: {number}");
            }

            Line();
        }

        var slow = observed.Where(o => ErrorText.IsTimeout(o.Line.Error)).ToList();
        if (slow.Count > 0)
        {
            Line("## Too slow to judge");
            Line();
            foreach (var query in slow)
            {
                Line($"- {query.Database}, {query.Model}, seed {query.Seed}, id `{query.Line.Id}`");
            }

            Line();
        }

        var notTranslated = observed.Where(o => o.KnownIssue == null && o.Line.Outcome == Outcome.NotTranslated)
            .GroupBy(o => ErrorText.Generalize(o.Line.Error)).OrderByDescending(g => g.Count()).ToList();
        if (notTranslated.Count > 0)
        {
            Line("## Not translated");
            Line();
            Line("No result is wrong here, but some of these can be limitations worth a look.");
            Line();
            foreach (var group in notTranslated)
            {
                var smallest = group.MinBy(o => o.Line.CSharp.Length)!;
                Line($"### {group.Count()}: {OneLine(group.Key, 300)}");
                Line();
                Block("csharp", smallest.Line.CSharp);
                Line($"- {smallest.Database}, {smallest.Model}, seed {smallest.Seed}, id `{smallest.Line.Id}`");
                Line();
            }
        }

        return text.ToString();

        void Block(string language, string content)
        {
            Line("```" + language);
            Line(content.ReplaceLineEndings("\n"));
            Line("```");
            Line();
        }

        void Line(string line = "")
            => text.Append(line).Append('\n');
    }

    /// <summary>The parts of two results around the first place where they differ.</summary>
    internal static (string, string) Around(string expected, string actual)
    {
        var same = 0;
        while (same < expected.Length && same < actual.Length && expected[same] == actual[same])
        {
            same++;
        }

        var start = Math.Max(0, same - MaxResultLength / 3);
        return (Part(expected), Part(actual));

        string Part(string result)
            => result.Length == 0
                ? "(nothing)"
                : (start > 0 ? "…" : "") + OneLine(result[Math.Min(start, result.Length)..], MaxResultLength);
    }

    private static string OneLine(string line, int length)
        => line.ReplaceLineEndings(" ") is var single && single.Length > length ? single[..length] + "…" : single;
}
