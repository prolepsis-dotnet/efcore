// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>A query over <paramref name="Root" />, and the mutations that made it.</summary>
public record Variant(string Id, IReadOnlyList<string> Mutations, Expression Body, ParameterExpression Root);
