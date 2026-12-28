// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>What happened when one build of EF Core ran one query.</summary>
public enum Outcome
{
    Ok,
    NotTranslated,
    Throws,
    SqlError,
    Wrong,

    /// <summary>It returned a result that LINQ to Objects can't check, so it is compared with another build instead.</summary>
    Unchecked,

    /// <summary>LINQ to Objects itself failed, so nothing can be said about the query.</summary>
    NoExpected
}

/// <summary>One line of a results file: one variant, on one build and database.</summary>
public record RunLine(
    string Id,
    string[] Mutations,
    string CSharp,
    Outcome Outcome,
    string? Result = null,
    string? Expected = null,
    string? Error = null,
    string? Sql = null)
{
    /// <summary>
    ///     Whether the query uses a required reference to rows that a filter hides. Nothing in memory says what is right then, not even whether
    ///     a missing value is an error.
    /// </summary>
    public bool ReadsHiddenRows { get; init; }

    /// <summary>
    ///     Which tests for a type make the result wrong: it is right when those are written with <c>is</c>. "as" is for <c>x as T != null</c>,
    ///     "GetType" for <c>x.GetType() == typeof(T)</c>, and "as, GetType" when it takes both.
    /// </summary>
    public string? RightWithIs { get; init; }
}
