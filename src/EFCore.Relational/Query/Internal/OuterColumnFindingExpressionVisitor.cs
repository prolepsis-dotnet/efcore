// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace Microsoft.EntityFrameworkCore.Query.Internal;

/// <summary>
///     Finds out whether an expression uses columns, but only those of outer queries.
/// </summary>
/// <remarks>
///     In SQL, an aggregate function belongs to the innermost query whose columns its argument uses, and not to the query in which it's
///     written. So with such an argument it's computed over the rows of an outer query.
/// </remarks>
internal sealed class OuterColumnFindingExpressionVisitor : ExpressionVisitor
{
    private readonly HashSet<string> _usedAliases = [];
    private readonly HashSet<string> _subqueryAliases = [];

    /// <summary>
    ///     Whether the expression uses columns, but none of the given tables.
    /// </summary>
    public static bool UsesOnlyOuterColumns(IReadOnlyList<TableExpressionBase> tables, SqlExpression expression)
    {
        var usedAliases = GetUsedAliases(expression);

        return usedAliases.Count > 0
            && !tables.Any(t => t.UnwrapJoin().Alias is { } alias && usedAliases.Contains(alias));
    }

    /// <summary>
    ///     Whether the expression contains an aggregate function that uses no columns, such as COUNT(*). In SQL, it belongs to the query in
    ///     which it's written, so its meaning changes when the expression is moved to a subquery.
    /// </summary>
    public static bool ContainsAggregateWithoutColumns(SqlExpression expression)
    {
        var visitor = new ColumnlessAggregateFindingExpressionVisitor();
        visitor.Visit(expression);

        return visitor.Found;
    }

    private static HashSet<string> GetUsedAliases(SqlExpression expression)
    {
        var visitor = new OuterColumnFindingExpressionVisitor();
        visitor.Visit(expression);

        // The columns of subqueries inside the expression are neither outer columns nor columns of the tables.
        visitor._usedAliases.ExceptWith(visitor._subqueryAliases);

        return visitor._usedAliases;
    }

    /// <inheritdoc />
    protected override Expression VisitExtension(Expression node)
    {
        switch (node)
        {
            case ColumnExpression column:
                _usedAliases.Add(column.TableAlias);
                return column;

            case TableExpressionBase { Alias: { } alias }:
                _subqueryAliases.Add(alias);
                break;
        }

        return base.VisitExtension(node);
    }

    private sealed class ColumnlessAggregateFindingExpressionVisitor : ExpressionVisitor
    {
        public bool Found { get; private set; }

        protected override Expression VisitExtension(Expression node)
        {
            switch (node)
            {
                // The aggregate functions of a subquery belong there.
                case SelectExpression:
                    return node;

                // We don't represent the fact that a function is an aggregate, so this matches the functions that aggregate operators are
                // translated to. With two arguments, MIN and MAX are scalar functions on SQLite.
                case SqlFunctionExpression { IsBuiltIn: true, Arguments: [var argument] } function
                    when function.Name.ToLowerInvariant() is "count" or "count_big" or "sum" or "avg" or "min" or "max"
                        or "ef_sum" or "ef_avg" or "ef_min" or "ef_max"
                    && GetUsedAliases(argument).Count == 0:
                    Found = true;
                    return node;

                default:
                    return base.VisitExtension(node);
            }
        }
    }
}
