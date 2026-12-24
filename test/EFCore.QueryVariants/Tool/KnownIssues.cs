// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json;
using System.Text.RegularExpressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>
///     A bug that is tracked somewhere. The error, the C# and the SQL are regular expressions; a null matches anything. All must match, so
///     that the issue doesn't hide other bugs.
/// </summary>
public record KnownIssue(string Issue, string? Error, string? CSharp, string? Sql, string? Database)
{
    public bool Matches(RunLine line, string database)
        => MatchesQuery(line, database) && IsMatch(Error, line.Error) && IsMatch(Sql, line.Sql);

    public bool MatchesQuery(RunLine line, string database)
        => (Database == null || Database == database) && IsMatch(CSharp, line.CSharp);

    private static bool IsMatch(string? pattern, string? text)
        => pattern == null || Regex.IsMatch(text ?? "", pattern);
}

public static class KnownIssues
{
    public static IReadOnlyList<KnownIssue> Load()
        => JsonSerializer.Deserialize<List<KnownIssue>>(
            File.ReadAllText(Path.Combine(Builds.RepoRoot, "test", "EFCore.QueryVariants", "known-issues.json")))!;

    /// <summary>Issues whose kind of query was run, but never failed because of it. They may be fixed.</summary>
    public static IReadOnlyList<KnownIssue> FindStale(IReadOnlyList<Compared> compared, IReadOnlyList<KnownIssue> issues)
        => issues.Where(
            issue => issue.CSharp != null
                && compared.All(c => c.KnownIssue != issue)
                && compared.Any(c => issue.MatchesQuery(c.After, c.Database))).ToList();
}
