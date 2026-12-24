// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public static class KnownIssues
{
    public static string FilePath { get; } = Path.Combine(Builds.RepoRoot, "test", "EFCore.QueryVariants", "known-issues.json");

    public static IReadOnlyList<KnownIssue> Load()
        => JsonSerializer.Deserialize<List<KnownIssue>>(File.ReadAllText(FilePath))!;

    /// <summary>Issues that made queries fail before, and none after.</summary>
    public static IReadOnlyList<KnownIssue> FindFixed(IReadOnlyList<Compared> compared, IReadOnlyList<KnownIssue> issues)
        => issues.Where(
            issue => compared.All(c => c.KnownIssue != issue)
                && compared.Any(c => c.Category == Category.Fixed && issue.Matches(c.Before, c.Database))).ToList();
}
