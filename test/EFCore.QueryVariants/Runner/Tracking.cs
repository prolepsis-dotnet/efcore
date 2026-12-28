// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>
///     Queries track what they return, as they do by default, with two exceptions. EF Core refuses to track an owned value without its owner.
///     And with tracking, a navigation can be filled from what the query read anyway, so an <c>Include</c> could not be judged.
/// </summary>
internal static class Tracking
{
    public static bool IsNeeded(Expression query)
        => Includes.Any(query) || HasOwned(Expressions.Element(query)) || query is MethodCallExpression { Arguments: [var source, ..], Method: var method }
            && method.DeclaringType != typeof(Tables) && IsNeeded(source);

    /// <summary>The table that the query starts with.</summary>
    public static Expression GetSource(Expression query)
        => query is MethodCallExpression { Arguments: [var source, ..], Method: var method } && method.DeclaringType != typeof(Tables)
            ? GetSource(source)
            : query;

    private static bool HasOwned(Type type)
        => HelpDesk.IsOwned(type)
            || (type.IsGenericType && !HelpDesk.HasMembers(type) && type.GetGenericArguments().Any(HasOwned));
}
