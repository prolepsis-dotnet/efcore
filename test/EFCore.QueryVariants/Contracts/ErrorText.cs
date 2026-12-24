// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public static class ErrorText
{
    /// <summary>The error without the advice that comes with every failed translation.</summary>
    public static string Shorten(string? error)
        => error == null ? ""
            : error.IndexOf(" Either rewrite the query in a form", StringComparison.Ordinal) is > 0 and var end ? error[..end]
            : error;

    /// <summary>The error without names and numbers. Failures with the same text probably have the same cause.</summary>
    public static string Generalize(string? error)
        => Regex.Replace(Regex.Replace(Shorten(error), "'[^']*'", "'…'"), @"\d+", "N");

    /// <summary>Whether the command took too long on SQL Server. The innermost error depends on the operating system.</summary>
    public static bool IsTimeout(string? error)
        => error != null && Regex.IsMatch(error, "wait operation timed out|Execution Timeout Expired|Unknown error 258");
}
