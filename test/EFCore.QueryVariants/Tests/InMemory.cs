// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

internal static class InMemory
{
    public static List<object?> Run(Expression body, ParameterExpression root, Graph graph)
        => Executor.ExecuteInMemory(body, root, graph);
}
