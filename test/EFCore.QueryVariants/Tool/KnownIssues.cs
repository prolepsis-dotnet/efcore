// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public static class KnownIssues
{
    public static string FilePath { get; } = Path.Combine(Builds.RepoRoot, "test", "EFCore.QueryVariants", "known-issues.json");

    public static IReadOnlyList<KnownIssue> Load()
        => JsonSerializer.Deserialize<List<KnownIssue>>(File.ReadAllText(FilePath))!;

    /// <summary>Leaves out the issues with these numbers or links, which are separated by commas.</summary>
    public static IReadOnlyList<KnownIssue> Without(IReadOnlyList<KnownIssue> issues, string numbers)
    {
        foreach (var number in numbers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var others = issues.Where(i => i.Issue != number && !i.Issue.EndsWith("/" + number, StringComparison.Ordinal)).ToList();
            issues = others.Count < issues.Count
                ? others
                : throw new ArgumentException($"There is no known issue '{number}' in known-issues.json, so there is nothing to turn off.");
        }

        return issues;
    }

    /// <summary>Issues that made queries fail before, and none after. An issue can have several entries.</summary>
    public static IReadOnlyList<KnownIssue> FindFixed(IReadOnlyList<Compared> compared, IReadOnlyList<KnownIssue> issues)
        => issues.Where(
                issue => compared.All(c => c.KnownIssue?.Issue != issue.Issue)
                    && compared.Any(c => c.Category == Category.Fixed && c.IsBecauseOf(issue, c.Before)))
            .DistinctBy(i => i.Issue).ToList();

    /// <summary>Issues that the change fixes for some queries, but not for all.</summary>
    public static IReadOnlySet<string> FindFixedInPart(IReadOnlyList<Compared> compared)
        => compared.Where(c => c.Category == Category.StillBroken && c.KnownIssue != null).Select(c => c.KnownIssue!.Issue).ToHashSet();
}
