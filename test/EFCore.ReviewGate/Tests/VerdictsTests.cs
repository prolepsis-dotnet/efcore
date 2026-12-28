// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json;

namespace Microsoft.EntityFrameworkCore.ReviewGate;

public class VerdictsTests
{
    [Theory]
    [InlineData("right 1", "right 1", Verdict.Unchanged)]
    [InlineData("right 1", "wrong 2", Verdict.CausedByChange)]
    [InlineData("right 1", "throws A", Verdict.CausedByChange)]
    [InlineData("right 1", "crashes A", Verdict.CausedByChange)]
    [InlineData("wrong 2", "wrong 2", Verdict.AlreadyThere)]
    [InlineData("wrong 2", "wrong 2.0", Verdict.AlreadyThere)]
    [InlineData("wrong 2", "wrong 3", Verdict.NeedsJudgment)]
    [InlineData("wrong 2", "throws A", Verdict.Better)]
    [InlineData("wrong 2", "right 1", Verdict.Fixed)]
    [InlineData("throws A", "wrong 2", Verdict.MadeWorse)]
    [InlineData("throws A", "crashes A", Verdict.MadeWorse)]
    [InlineData("throws A", "throws A", Verdict.AlreadyThere)]
    [InlineData("throws A", "throws B", Verdict.AlreadyThere)]
    [InlineData("throws A", "right 1", Verdict.Fixed)]
    [InlineData("crashes A", "wrong 2", Verdict.MadeWorse)]
    [InlineData("crashes A", "throws A", Verdict.Better)]
    [InlineData("crashes A", "crashes A", Verdict.AlreadyThere)]
    [InlineData("crashes A", "right 1", Verdict.Fixed)]
    [InlineData("wrong 2", "crashes A", Verdict.NeedsJudgment)]
    [InlineData("unjudged 1", "unjudged 1", Verdict.Unchanged)]
    [InlineData("unjudged 1", "unjudged 2", Verdict.NeedsJudgment)]
    [InlineData("unjudged 1", "throws A", Verdict.NeedsJudgment)]
    [InlineData("throws A", "unjudged 1", Verdict.NeedsJudgment)]
    public void Verdict_follows_from_the_two_outcomes(string before, string after, Verdict expected)
        => Assert.Equal(expected, Verdicts.Compare(Line(before), Line(after)));

    [Fact]
    public void Only_what_the_change_broke_or_made_worse_blocks()
        => Assert.Equal([Verdict.CausedByChange, Verdict.MadeWorse], Enum.GetValues<Verdict>().Where(Verdicts.Blocks));

    [Fact]
    public void Lines_of_different_cases_are_refused()
        => Assert.Throws<ArgumentException>(() => Verdicts.Compare(Line("right 1"), Line("right 1") with { Case = "Other" }));

    private static CaseLine Line(string text)
    {
        var (outcome, detail) = (text.Split(' ')[0], text.Split(' ')[1]);
        return outcome is "throws" or "crashes"
            ? new CaseLine("C", outcome, Error: detail)
            : new CaseLine("C", outcome, JsonDocument.Parse(detail).RootElement);
    }
}
