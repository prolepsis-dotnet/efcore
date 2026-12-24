// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public static class Tables
{
    /// <summary>Stands for a table in a starting query, which has no context to get it from.</summary>
    public static IQueryable<T> All<T>()
        => throw new InvalidOperationException("Only for use in a query.");
}
