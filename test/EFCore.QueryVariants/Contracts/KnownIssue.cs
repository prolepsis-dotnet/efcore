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
    public bool Matches(RunLine line, string database)
        => MatchesQuery(line, database) && IsMatch(Error, line.Error) && IsMatch(Sql, line.Sql);

    public bool MatchesQuery(RunLine line, string database)
        => (Database == null || Database == database) && IsMatch(CSharp, line.CSharp);

    private static bool IsMatch(string? pattern, string? text)
        => pattern == null || Regex.IsMatch(text ?? "", pattern);
}
