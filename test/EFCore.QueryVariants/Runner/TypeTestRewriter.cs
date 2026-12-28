// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>
///     Writes tests for the type of an entity with <c>is</c>: <c>x as T != null</c>, and <c>x.GetType() == typeof(T)</c>. EF Core has bugs in
///     those that it doesn't have in <c>is</c>, so this shows whether a wrong result comes from them.
/// </summary>
public sealed class TypeTestRewriter : ExpressionVisitor
{
    private const string As = "as";

    /// <summary>The kinds of tests that can be written with <c>is</c>. First each kind alone, so that a bug in one doesn't excuse the other.</summary>
    public static readonly IReadOnlyList<string[]> Kinds = [[As], [nameof(GetType)], [As, nameof(GetType)]];

    private readonly string[] _kinds;
    private readonly HashSet<string> _found = [];

    private TypeTestRewriter(string[] kinds)
        => _kinds = kinds;

    /// <summary>Returns null when the query doesn't have tests of all these kinds.</summary>
    public static Expression? Rewrite(Expression query, string[] kinds)
    {
        var rewriter = new TypeTestRewriter(kinds);
        var rewritten = rewriter.Visit(query);
        return rewriter._found.SetEquals(kinds) ? rewritten : null;
    }

    protected override Expression VisitBinary(BinaryExpression node)
    {
        if (node.NodeType is not (ExpressionType.Equal or ExpressionType.NotEqual))
        {
            return base.VisitBinary(node);
        }

        var isEqual = node.NodeType == ExpressionType.Equal;
        switch (node.Left, node.Right)
        {
            case (UnaryExpression { NodeType: ExpressionType.TypeAs or ExpressionType.Convert } cast, ConstantExpression { Value: null })
                when _kinds.Contains(As) && HelpDesk.IsEntity(cast.Operand.Type) && cast.Type.IsSubclassOf(cast.Operand.Type):
                _found.Add(As);
                var hasType = Expression.TypeIs(Visit(cast.Operand), cast.Type);
                return isEqual ? Expression.Not(hasType) : hasType;

            case (MethodCallExpression { Method.Name: nameof(GetType), Object: { } instance }, ConstantExpression { Value: Type type })
                when _kinds.Contains(nameof(GetType)):
                _found.Add(nameof(GetType));
                var entity = Visit(instance);
                var test = HelpDesk.GetDerivedTypes(type).Aggregate(
                    type == instance.Type ? Expression.Constant(true) : (Expression)Expression.TypeIs(entity, type),
                    (t, derived) => Expression.AndAlso(t, Expression.Not(Expression.TypeIs(entity, derived))));
                return isEqual ? test : Expression.Not(test);

            default:
                return base.VisitBinary(node);
        }
    }
}
