// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>
///     A bug that is tracked somewhere. The error, the C# and the SQL are regular expressions; a null matches anything. All must match, so
///     that the issue doesn't hide other bugs.
/// </summary>
public record KnownIssue(string Issue, string? Error, string? CSharp, string? Sql, string? Database)
{
    /// <summary>A regular expression for the model.</summary>
    public string? Model { get; init; }

    /// <summary>
    ///     A regular expression for a wrong result: the expected one, a line break, and the actual one. It can say in which way the result is
    ///     wrong.
    /// </summary>
    public string? Results { get; init; }

    /// <summary>What the bug changes in a row of a wrong result. The rest of the result must be right.</summary>
    public Difference? Difference { get; init; }

    /// <summary>
    ///     For a bug that gives fewer rows when an entity of this type is there more than once, or mixes the lists of those rows. The rest of
    ///     the result must be right.
    /// </summary>
    public string? MergedRows { get; init; }

    /// <summary>
    ///     For a bug in a test for a type: which kind of test it is in. The result must be right when all tests of that kind are written with
    ///     <c>is</c>. See <see cref="RunLine.RightWithIs" />.
    /// </summary>
    public string? RightWithIs { get; init; }

    /// <summary>Whether the query works on EF Core 10. Null when that doesn't matter.</summary>
    public bool? WorksOnEF10 { get; init; }

    /// <param name="line">The query on the build to look at.</param>
    /// <param name="database">The database it ran on.</param>
    /// <param name="model">The model it ran on.</param>
    /// <param name="worksOnEF10">Whether the query works on EF Core 10, or null if that isn't known. Then only the rest must match.</param>
    public bool Matches(RunLine line, string database, string model, bool? worksOnEF10)
        => (Database == null || Database == database)
            && (WorksOnEF10 == null || worksOnEF10 == null || WorksOnEF10 == worksOnEF10)
            && (RightWithIs == null || RightWithIs == line.RightWithIs)
            && IsMatch(Model, model)
            && IsMatch(Results, $"{line.Expected}\n{line.Result}")
            && IsMatch(CSharp, line.CSharp)
            && IsMatch(Error, line.Error)
            && IsMatch(Sql, line.Sql)
            && (Difference == null || ResultRows.DifferOnlyIn(line.Expected, line.Result, Difference))
            && (MergedRows == null || ResultRows.AreMerged(line.Expected, line.Result, MergedRows));

    private static bool IsMatch(string? pattern, string? text)
        => pattern == null || Regex.IsMatch(text ?? "", pattern);
}

/// <summary>A part of a row that is wrong: regular expressions for the expected part, and for what is there instead.</summary>
public record Difference(string Expected, string Actual);
