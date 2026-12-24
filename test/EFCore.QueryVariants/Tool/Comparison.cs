// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public enum Category
{
    NewlyBroken,
    StillBroken,
    Known,
    SqlChanged,

    /// <summary>No build can translate it.</summary>
    NotSupported,
    Fixed,
    Fine,

    /// <summary>The right result isn't known, so it can't be judged.</summary>
    LeftOut,

    /// <summary>It took too long after the change. That can be the machine's fault, so it can't be judged either.</summary>
    TooSlow
}

/// <summary>What one build did with every query, on one database and model.</summary>
public record RunResult(string Database, string Model, IReadOnlyList<RunLine> Lines);

/// <summary>One query on the three builds.</summary>
public record Compared(
    string Database, string Model, RunLine Before, RunLine After, RunLine EF10, Outcome Outcome, Category Category, KnownIssue? KnownIssue)
{
    public bool WorksOnEF10
        => EF10.Outcome is Outcome.Ok or Outcome.Unchecked;

    public bool IsBecauseOf(KnownIssue issue, RunLine line)
        => issue.Matches(line, Database, Model, WorksOnEF10);
}

/// <summary>Failures that probably have one cause.</summary>
public record FailureGroup(Category Category, string Database, string Cause, IReadOnlyList<Compared> Items)
{
    /// <summary>A smaller query that fails in the same way, if one was found.</summary>
    public Compared? Shrunk { get; init; }

    public Compared Smallest
        => Items.MinBy(i => i.After.CSharp.Length)!;
}

public static class Comparison
{
    public static IReadOnlyList<Compared> Compare(
        IReadOnlyList<RunResult> before,
        IReadOnlyList<RunResult> after,
        IReadOnlyList<RunResult> ef10,
        IReadOnlyList<KnownIssue> knownIssues)
    {
        EnsureSameQueries(before, after);
        EnsureSameQueries(before, ef10);

        var compared = before.Zip(after, ef10).SelectMany(
            run => run.First.Lines.Zip(run.Second.Lines, run.Third.Lines).Select(
                line =>
                {
                    var (database, model) = (run.First.Database, run.First.Model);
                    var (b, a, e) = (Judge(line.First, line), Judge(line.Second, line), Judge(line.Third, line));
                    var category = GetCategory(line.First, line.Second, b, a, e);
                    var result = new Compared(database, model, line.First, line.Second, line.Third, a, category, KnownIssue: null);
                    return category == Category.StillBroken && knownIssues.FirstOrDefault(k => result.IsBecauseOf(k, line.Second)) is { } issue
                        ? result with { Category = Category.Known, KnownIssue = issue }
                        : result;
                })).ToList();

        // When the change fixes some queries of a known issue, the others mean that the fix is incomplete. So they aren't known any more.
        var fixedIssues = compared.Where(c => c.Category == Category.Fixed)
            .Select(c => knownIssues.FirstOrDefault(k => c.IsBecauseOf(k, c.Before))?.Issue).ToHashSet();
        return compared.Select(
            c => c.Category == Category.Known && fixedIssues.Contains(c.KnownIssue!.Issue) ? c with { Category = Category.StillBroken } : c).ToList();
    }

    public static IReadOnlyList<FailureGroup> GroupFailures(IReadOnlyList<Compared> compared)
        => compared.Where(c => c.Category is Category.NewlyBroken or Category.StillBroken)
            .GroupBy(c => (c.Category, c.Database, Cause: GetCause(c), IsWrong: c.Outcome == Outcome.Wrong))
            .OrderBy(g => g.Key.Category).ThenByDescending(g => g.Count()).ThenBy(g => g.Min(c => c.After.CSharp.Length))
            .Select(g => new FailureGroup(g.Key.Category, g.Key.Database, g.Key.Cause, g.ToList())).ToList();

    /// <summary>Puts groups together that were shrunk to the same query.</summary>
    public static IReadOnlyList<FailureGroup> Merge(IReadOnlyList<FailureGroup> groups)
        => groups.Select((group, i) => (Group: group, Key: group.Shrunk?.After.CSharp ?? $"{i}"))
            .GroupBy(g => (g.Group.Category, g.Group.Database, g.Key), g => g.Group)
            .Select(g => g.First() with { Items = g.SelectMany(group => group.Items).ToList() }).ToList();

    /// <summary>Whether any query behaves differently after the change. If not, the run says nothing about the change.</summary>
    public static bool HasDifferences(IReadOnlyList<Compared> compared)
        => compared.Any(
            c => (c.Before.Outcome, c.Before.Result, c.Before.Error, c.Before.Sql) != (c.After.Outcome, c.After.Result, c.After.Error, c.After.Sql));

    // Without an expected result, EF Core 10 decides what is right. If it fails too, then a result that isn't the same as before is reported,
    // and one that is the same can't be judged.
    private static Outcome Judge(RunLine line, (RunLine Before, RunLine After, RunLine EF10) all)
        => line.Outcome != Outcome.Unchecked ? line.Outcome
            : all.EF10.Outcome == Outcome.Unchecked ? line.Result == all.EF10.Result ? Outcome.Ok : Outcome.Wrong
            : all.Before.Outcome != Outcome.Unchecked ? Outcome.NoExpected
            : all.After.Outcome == Outcome.Unchecked && all.After.Result == all.Before.Result ? Outcome.NoExpected
            : line == all.Before ? Outcome.Ok
            : Outcome.Wrong;

    private static Category GetCategory(RunLine beforeLine, RunLine afterLine, Outcome before, Outcome after, Outcome ef10)
    {
        if (ErrorText.IsTimeout(afterLine.Error))
        {
            return Category.TooSlow;
        }

        if (before == Outcome.NoExpected || after == Outcome.NoExpected)
        {
            return Category.LeftOut;
        }

        if (before == Outcome.NotTranslated && after == Outcome.NotTranslated && ef10 == Outcome.NotTranslated)
        {
            return Category.NotSupported;
        }

        // A query that was too slow before the change can have worked. If it fails now, that must not go unnoticed.
        var severityBefore = ErrorText.IsTimeout(beforeLine.Error) ? 0 : Severity(before);
        return Severity(after) > severityBefore ? Category.NewlyBroken
            : Severity(after) > 0 ? Category.StillBroken
            : severityBefore > 0 ? Category.Fixed
            : beforeLine.Sql != afterLine.Sql ? Category.SqlChanged
            : Category.Fine;
    }

    private static int Severity(Outcome outcome)
        => outcome switch
        {
            Outcome.Ok => 0,
            Outcome.NotTranslated => 1,
            Outcome.Throws or Outcome.SqlError => 2,
            Outcome.Wrong => 3,
            _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null)
        };

    // A wrong result has no error, so what the queries have in common is how they were made.
    private static string GetCause(Compared compared)
        => compared.Outcome == Outcome.Wrong
            ? string.Join(", ", compared.After.Mutations.Distinct().Order(StringComparer.Ordinal))
            : ErrorText.Generalize(compared.After.Error);

    private static void EnsureSameQueries(IReadOnlyList<RunResult> first, IReadOnlyList<RunResult> second)
    {
        if (!first.Select(r => (r.Database, r.Model)).SequenceEqual(second.Select(r => (r.Database, r.Model)))
            || first.Zip(second).Any(r => !r.First.Lines.Select(l => l.Id).SequenceEqual(r.Second.Lines.Select(l => l.Id))))
        {
            throw new InvalidOperationException(
                "The builds didn't run the same queries, so their results can't be compared. The queries must not depend on the version of EF Core.");
        }
    }
}
