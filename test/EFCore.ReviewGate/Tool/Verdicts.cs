// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json;

namespace Microsoft.EntityFrameworkCore.ReviewGate;

/// <summary>What one case did on one build, as the program wrote it. See Kit/Case.cs.</summary>
/// <param name="Outcome">right, wrong, throws, crashes (the process went down or hung), or unjudged (the case has no expected value).</param>
public record CaseLine(string Case, string Outcome, JsonElement? Value = null, JsonElement? Expected = null, string? Error = null);

public enum Verdict
{
    CausedByChange,
    MadeWorse,
    NeedsJudgment,
    Unstable,
    AlreadyThere,
    Better,
    Fixed,
    Unchanged
}

public static class Verdicts
{
    /// <summary>A case can only get worse in this order. A wrong result without an error is the worst, because nobody notices it.</summary>
    private static readonly string[] FromBestToWorst = ["right", "throws", "crashes", "wrong"];

    public static Verdict Compare(CaseLine before, CaseLine after)
    {
        if (before.Case != after.Case)
        {
            throw new ArgumentException($"'{before.Case}' and '{after.Case}' are different cases.");
        }

        var sameOutcome = before.Outcome == after.Outcome;
        return (before.Outcome, after.Outcome) switch
        {
            ("unjudged", _) or (_, "unjudged") => sameOutcome && SameValue(before, after) ? Verdict.Unchanged : Verdict.NeedsJudgment,
            ("right", "right") => Verdict.Unchanged,
            ("right", _) => Verdict.CausedByChange,
            (_, "right") => Verdict.Fixed,
            ("wrong", "wrong") => SameValue(before, after) ? Verdict.AlreadyThere : Verdict.NeedsJudgment,
            ("wrong", "crashes") => Verdict.NeedsJudgment,
            _ when sameOutcome => Verdict.AlreadyThere,
            _ => Array.IndexOf(FromBestToWorst, after.Outcome) > Array.IndexOf(FromBestToWorst, before.Outcome)
                ? Verdict.MadeWorse
                : Verdict.Better
        };
    }

    public static bool Blocks(Verdict verdict)
        => verdict is Verdict.CausedByChange or Verdict.MadeWorse;

    internal static bool SameValue(CaseLine one, CaseLine other)
        => one.Value is { } a && other.Value is { } b ? JsonElement.DeepEquals(a, b) : one.Value is null && other.Value is null;
}
