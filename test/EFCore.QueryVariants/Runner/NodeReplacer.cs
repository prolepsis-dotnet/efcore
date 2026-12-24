// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public sealed class NodeReplacer(Expression oldNode, Expression newNode) : ExpressionVisitor
{
    public override Expression? Visit(Expression? node)
        => node == oldNode ? newNode : base.Visit(node);
}
