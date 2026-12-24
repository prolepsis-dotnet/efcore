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
