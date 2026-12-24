// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>
///     Finds a smaller query for a group of failures. The runner shrinks on the "after" build alone, so a smaller query can turn out to fail
///     for another reason: it doesn't work on any build, or it was broken before. That is a dead end, and the search goes on without it.
/// </summary>
public static class GroupShrinker
{
    public const int MaxRounds = 6;

    /// <param name="original">The query to start from.</param>
    /// <param name="shrink">Shrinks the query with a path, without using the excluded paths, and returns the smaller queries.</param>
    /// <param name="replay">Runs the queries with these paths before the change and on EF Core 10.</param>
    public static async Task<Compared?> ShrinkAsync(
        Compared original,
        Func<string, IReadOnlyList<string>, Task<IReadOnlyList<RunLine>>> shrink,
        Func<IReadOnlyList<string>, Task<(IReadOnlyList<RunLine> Before, IReadOnlyList<RunLine> EF10)>> replay)
    {
        Compared? best = null;
        var excluded = new List<string>();
        for (var round = 0; round < MaxRounds; round++)
        {
            var after = await shrink(best?.After.Id ?? original.After.Id, excluded);
            if (after.Count == 0)
            {
                break;
            }

            var (before, ef10) = await replay(after.Select(l => l.Id).ToList());
            var smaller = before.Zip(after, ef10)
                .Select(l => original with { Before = l.First, After = l.Second, EF10 = l.Third }).ToList();
            var last = smaller.FindLastIndex(c => ShowsTheSame(original, c));
            if (last >= 0)
            {
                best = smaller[last];
            }

            if (last == smaller.Count - 1)
            {
                break;
            }

            excluded.Add(smaller[last + 1].After.Id);
        }

        return best;
    }

    private static bool ShowsTheSame(Compared original, Compared smaller)
        => (original.Category == Category.StillBroken
                ? !Works(smaller.Before)
                : Works(smaller.Before) || smaller.Before.Outcome == original.Before.Outcome)
            && Works(smaller.EF10) == Works(original.EF10);

    // When the right result isn't known, the one of EF Core 10 counts as right.
    private static bool Works(RunLine line)
        => line.Outcome is Outcome.Ok or Outcome.Unchecked;
}
