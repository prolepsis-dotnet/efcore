// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class GroupShrinkerTests
{
    [Fact]
    public async Task Smallest_query_is_taken_when_all_show_the_same()
        => Assert.Equal("1/0/0", await ShrinkAsync(Category.StillBroken, ["1/0", "1/0/0"]));

    [Fact]
    public async Task Nothing_smaller_gives_null()
        => Assert.Null(await ShrinkAsync(Category.StillBroken, []));

    [Fact]
    public async Task Query_that_fails_on_ef_core_10_too_is_a_dead_end()
    {
        var runs = new Runs { FailsOnEF10 = ["1/0/0", "1/0/0/0"] };
        runs.Shrinks["1"] = [["1/0", "1/0/0", "1/0/0/0"]];
        runs.Shrinks["1/0"] = [["1/0/1", "1/0/1/0"]];

        Assert.Equal("1/0/1/0", (await runs.ShrinkAsync(Category.StillBroken))?.After.Id);
        Assert.Equal(["1 without ", "1/0 without 1/0/0"], runs.Log);
    }

    [Fact]
    public async Task First_step_can_be_a_dead_end()
    {
        var runs = new Runs { FailsOnEF10 = ["1/0", "1/1"] };
        runs.Shrinks["1"] = [["1/0"], ["1/1"], ["1/2"]];

        Assert.Equal("1/2", (await runs.ShrinkAsync(Category.StillBroken))?.After.Id);
        Assert.Equal(["1 without ", "1 without 1/0", "1 without 1/0 1/1"], runs.Log);
    }

    [Fact]
    public async Task Query_that_failed_before_does_not_show_what_is_newly_broken()
    {
        var runs = new Runs { FailsBefore = ["1/0"] };
        runs.Shrinks["1"] = [["1/0"], ["1/1"]];
        Assert.Equal("1/1", (await runs.ShrinkAsync(Category.NewlyBroken))?.After.Id);

        runs.Shrinks["1"] = [["1/0"], ["1/1"]];
        Assert.Equal("1/0", (await runs.ShrinkAsync(Category.StillBroken))?.After.Id);
    }

    [Fact]
    public async Task Query_that_worked_before_does_not_show_what_is_still_broken()
    {
        var runs = new Runs { WorksBefore = ["1/0"] };
        runs.Shrinks["1"] = [["1/0"], ["1/1"]];

        Assert.Equal("1/1", (await runs.ShrinkAsync(Category.StillBroken))?.After.Id);
    }

    [Fact]
    public async Task Query_that_is_judged_by_ef_core_10_works_there()
    {
        var runs = new Runs { UncheckedOnEF10 = ["1/0", "1/0/0"] };
        runs.Shrinks["1"] = [["1/0", "1/0/0"]];

        Assert.Equal("1/0/0", (await runs.ShrinkAsync(Category.NewlyBroken))?.After.Id);
    }

    [Fact]
    public async Task Only_dead_ends_give_up_after_some_rounds()
    {
        var paths = Enumerable.Range(0, 100).Select(i => $"1/{i}").ToArray();
        var runs = new Runs { FailsOnEF10 = paths };
        runs.Shrinks["1"] = [.. paths.Select(p => new[] { p })];

        Assert.Null(await runs.ShrinkAsync(Category.StillBroken));
        Assert.Equal(GroupShrinker.MaxRounds, runs.Log.Count);
    }

    private static async Task<string?> ShrinkAsync(Category category, string[] paths)
    {
        var runs = new Runs();
        runs.Shrinks["1"] = [paths];
        return (await runs.ShrinkAsync(category))?.After.Id;
    }

    private sealed class Runs
    {
        // What each shrink from a query returns: the first time, the second time...
        public Dictionary<string, List<string[]>> Shrinks { get; } = [];
        public string[] FailsBefore { get; init; } = [];
        public string[] WorksBefore { get; init; } = [];
        public string[] UncheckedOnEF10 { get; init; } = [];
        public string[] FailsOnEF10 { get; init; } = [];
        public List<string> Log { get; } = [];

        public Task<Compared?> ShrinkAsync(Category category)
            => GroupShrinker.ShrinkAsync(
                new Compared("sqlite", "Plain", Line("1", category == Category.StillBroken), Line("1", true), Line("1", false), Outcome.Wrong, category, null),
                (start, excluded) =>
                {
                    Log.Add($"{start} without {string.Join(' ', excluded)}");
                    var next = Shrinks[start];
                    var paths = next.Count > 0 ? next[0] : [];
                    next.RemoveRange(0, Math.Min(1, next.Count));
                    return Task.FromResult<IReadOnlyList<RunLine>>(paths.Select(p => Line(p, true)).ToList());
                },
                paths => Task.FromResult<(IReadOnlyList<RunLine>, IReadOnlyList<RunLine>)>(
                    (
                        paths.Select(p => Line(p, FailsBefore.Contains(p) || category == Category.StillBroken && !WorksBefore.Contains(p))).ToList(),
                        paths.Select(
                            p => UncheckedOnEF10.Contains(p) ? Line(p, false) with { Outcome = Outcome.Unchecked } : Line(p, FailsOnEF10.Contains(p)))
                            .ToList())));

        private static RunLine Line(string id, bool fails)
            => new(id, [], id, fails ? Outcome.Wrong : Outcome.Ok);
    }
}
