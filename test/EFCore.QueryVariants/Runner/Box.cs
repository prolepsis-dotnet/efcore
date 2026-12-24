// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>Reading <see cref="Value" /> stands for reading a variable, which EF Core turns into a query parameter.</summary>
public class Box<T>(T value)
{
    public T Value { get; } = value;

    public override string ToString()
        => Value is IEnumerable values and not string ? $"@[{string.Join(", ", values.Cast<object?>().Select(v => v ?? "null"))}]" : $"@{Value}";
}

/// <summary>
///     Stand for <c>EF.Constant</c> and <c>EF.Parameter</c>, which don't exist in every version of EF Core. In a version without them, a query
///     has the value itself.
/// </summary>
public static class Values
{
    public static T AsConstant<T>(T value)
        => throw new InvalidOperationException("Only for use in a query.");

    public static T AsParameter<T>(T value)
        => throw new InvalidOperationException("Only for use in a query.");
}
