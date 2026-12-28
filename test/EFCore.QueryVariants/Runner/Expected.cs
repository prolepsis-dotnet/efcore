// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>
///     Rewrites a query to run on objects in memory. Reading through a null reference gives null, as it does in SQL, and a collection of a
///     null reference is empty.
/// </summary>
public class Expected(ParameterExpression root, Graph data) : ExpressionVisitor
{
    // Values read through a reference have the nullable type here, so the type of a visited expression can differ from the original one.
    // Every method below either handles that or converts back.

    protected override Expression VisitParameter(ParameterExpression node)
        => node == root ? Expression.Constant(data.Tickets.AsQueryable()) : node;

    protected override Expression VisitMember(MemberExpression node)
    {
        // A parameter can be null too: the missing side of a left join, projected and then used in a lambda.
        if (node.Expression is null || !HelpDesk.HasMembers(node.Expression.Type))
        {
            return base.VisitMember(node);
        }

        var instance = Visit(node.Expression);
        var isNull = Expression.Equal(instance, Expression.Constant(null, instance.Type));
        Expression value = Expression.MakeMemberAccess(instance, node.Member);
        if (Expressions.IsCollection(node.Type))
        {
            var empty = node.Type.IsArray
                ? (Expression)Expression.NewArrayBounds(node.Type.GetElementType()!, Expression.Constant(0))
                : Expression.New(node.Type);
            return Expression.Condition(isNull, empty, value);
        }

        var lifted = Lift(node.Type);
        return Expression.Condition(isNull, Expression.Default(lifted), value.Type == lifted ? value : Expression.Convert(value, lifted));
    }

    protected override Expression VisitBinary(BinaryExpression node)
    {
        var left = Visit(node.Left);
        var right = Visit(node.Right);
        if (node.NodeType is ExpressionType.AndAlso or ExpressionType.OrElse)
        {
            return Expression.MakeBinary(node.NodeType, Coerce(left, typeof(bool)), Coerce(right, typeof(bool)));
        }

        if (node.NodeType is ExpressionType.Equal or ExpressionType.NotEqual
            && (HelpDesk.IsComplex(node.Left.Type) || HelpDesk.IsComplex(node.Right.Type)))
        {
            // Two complex values are equal when their content is, but the == of their classes compares references.
            var equals = Expression.Call(typeof(object), nameof(Equals), null, left, right);
            return node.NodeType == ExpressionType.Equal ? equals : Expression.Not(equals);
        }

        if (node.NodeType == ExpressionType.ArrayIndex)
        {
            return ItemAt(left, right);
        }

        if (node.NodeType == ExpressionType.Coalesce)
        {
            return IsNullable(left.Type) && !IsNullable(node.Left.Type)
                ? Expression.Coalesce(left, Coerce(right, node.Right.Type))
                : Expression.Coalesce(Coerce(left, node.Left.Type), Coerce(right, node.Right.Type));
        }

        if (left.Type.IsValueType && right.Type.IsValueType)
        {
            if (IsNullable(left.Type) && !IsNullable(right.Type))
            {
                right = Expression.Convert(right, left.Type);
            }
            else if (IsNullable(right.Type) && !IsNullable(left.Type))
            {
                left = Expression.Convert(left, right.Type);
            }
        }

        return Expression.MakeBinary(node.NodeType, left, right, liftToNull: false, node.Method);
    }

    protected override Expression VisitUnary(UnaryExpression node)
    {
        if (node.NodeType == ExpressionType.Quote)
        {
            return base.VisitUnary(node);
        }

        if (node is { NodeType: ExpressionType.Convert, Operand: UnaryExpression { NodeType: ExpressionType.Convert, Operand: var value } }
            && node.Type == typeof(string)
            && value.Type.IsEnum)
        {
            // (string)(object)t.Source reads the text that is stored for the value.
            var boxed = Expression.Convert(Visit(value), typeof(object));
            return Expression.Condition(
                Expression.Equal(boxed, Expression.Constant(null)), Expression.Constant(null, typeof(string)),
                Expression.Call(boxed, nameof(ToString), null));
        }

        var operand = Visit(node.Operand);
        if (node.NodeType == ExpressionType.Convert && HelpDesk.IsEntity(node.Operand.Type) && node.Type.IsSubclassOf(node.Operand.Type))
        {
            // In SQL, a cast to another type of the hierarchy gives no value. In C#, it throws.
            return Expression.TypeAs(operand, node.Type);
        }

        return node.NodeType switch
        {
            ExpressionType.TypeAs => Expression.TypeAs(operand, node.Type),
            ExpressionType.Not when node.Type == typeof(bool) => Expression.Not(Coerce(operand, typeof(bool))),
            ExpressionType.Convert => Expression.Convert(operand, IsNullable(operand.Type) ? Lift(node.Type) : node.Type),
            _ => Expression.MakeUnary(node.NodeType, operand, operand.Type)
        };
    }

    protected override Expression VisitConditional(ConditionalExpression node)
        => Expression.Condition(
            Coerce(Visit(node.Test), typeof(bool)), Coerce(Visit(node.IfTrue), node.Type), Coerce(Visit(node.IfFalse), node.Type));

    protected override Expression VisitLambda<T>(Expression<T> node)
        => Expression.Lambda<T>(Coerce(Visit(node.Body), node.ReturnType), node.Parameters);

    protected override Expression VisitNew(NewExpression node)
        => node.Update(node.Arguments.Select(a => Coerce(Visit(a), a.Type)));

    protected override Expression VisitNewArray(NewArrayExpression node)
        => node.Update(node.Expressions.Select(e => Coerce(Visit(e), e.Type)));

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (node.Method.DeclaringType == typeof(Values))
        {
            return Visit(node.Arguments[0]);
        }

        if (node is { Method.Name: "get_Item", Object: { } list })
        {
            return ItemAt(Visit(list), Visit(node.Arguments[0]));
        }

        if (node.Method.Name != "Contains"
            && node.Arguments is [MethodCallExpression { Method: { Name: "op_Implicit" } conversion, Arguments: [var array] }, ..]
            && conversion.ReturnType.IsByRefLike)
        {
            // Max of a span, for example, can't be evaluated from a tree. Enumerable has the same method.
            return Visit(
                Expression.Call(
                    typeof(Enumerable), node.Method.Name, node.Method.GetGenericArguments().Length == 0 ? null : node.Method.GetGenericArguments(),
                    [array, .. node.Arguments.Skip(1)]));
        }

        if (Includes.IsInclude(node.Method) || Includes.IsSplitQuery(node.Method))
        {
            // The objects in memory have everything loaded. What should be loaded is written from the include itself.
            return Visit(node.Arguments[0]);
        }

        if (node.Method.DeclaringType == typeof(Tables))
        {
            var type = node.Method.GetGenericArguments()[0];
            return Expression.Constant(data.All(type), typeof(IEnumerable<>).MakeGenericType(type));
        }

        if (node.Method.DeclaringType == typeof(Queryable) && IsOnTable(node))
        {
            // A subquery on a table. As a query of its own, it would be compiled again for each row of the outer query.
            return Visit(
                Expression.Call(
                    typeof(Enumerable), node.Method.Name, node.Method.GetGenericArguments(),
                    [Visit(node.Arguments[0]), .. node.Arguments.Skip(1).Select(a => a is UnaryExpression { NodeType: ExpressionType.Quote } ? Unquote(a) : a)]));
        }

        if (node.Method.Name is "OrderBy" or "OrderByDescending" or "ThenBy" or "ThenByDescending")
        {
            // Order by the nullable value. Converting it back would order null as zero.
            var selector = Unquote(node.Arguments[1]);
            var body = Visit(selector.Body);
            var lambda = Expression.Lambda(body, selector.Parameters);
            return Expression.Call(
                node.Method.DeclaringType!, node.Method.Name, [selector.Parameters[0].Type, body.Type], Visit(node.Arguments[0]), lambda);
        }

        if (node.Method.Name is "Min" or "Max" or "Average"
            && node.Arguments is [var source, LambdaExpression value]
            && Visit(value.Body) is var lifted
            && lifted.Type != value.ReturnType)
        {
            // SQL ignores null here, and so does LINQ to Objects when the value is nullable.
            Type[] types = node.Method.GetGenericArguments().Length == 1
                ? [value.Parameters[0].Type]
                : [value.Parameters[0].Type, lifted.Type];
            return Expression.Call(
                node.Method.DeclaringType!, node.Method.Name, types, Visit(source), Expression.Lambda(lifted, value.Parameters));
        }

        if (node.Method.DeclaringType == typeof(string) && node.Method.Name == nameof(string.StartsWith))
        {
            // Without a text or a prefix there is no match. In memory, that would fail.
            var (text, prefix) = (Visit(node.Object)!, Visit(node.Arguments[0]));
            var none = Expression.Constant(null, typeof(string));
            return Expression.AndAlso(
                Expression.AndAlso(Expression.NotEqual(text, none), Expression.NotEqual(prefix, none)), node.Update(text, [prefix]));
        }

        if (node.Method is { Name: "Equals", IsStatic: false })
        {
            return Expression.Call(
                typeof(object), nameof(Equals), null,
                Expression.Convert(Visit(node.Object)!, typeof(object)), Expression.Convert(Visit(node.Arguments[0]), typeof(object)));
        }

        if (node.Method.Name == "Contains")
        {
            // The list is the instance, or the first argument: a sequence or a span. The overload for spans has a comparer as its third argument.
            var index = node.Object == null ? 1 : 0;
            var item = Visit(node.Arguments[index]);
            if (item.Type != node.Arguments[index].Type)
            {
                return Expression.AndAlso(
                    Expression.NotEqual(item, Expression.Constant(null, item.Type)),
                    node.Update(
                        Visit(node.Object),
                        [.. node.Arguments.Take(index).Select(Visit)!, Coerce(item, node.Arguments[index].Type), .. node.Arguments.Skip(index + 1)]));
            }
        }

        return node.Update(
            node.Object == null ? null : Coerce(Visit(node.Object), node.Object.Type),
            node.Arguments.Select(
                a => a is LambdaExpression or { NodeType: ExpressionType.Quote } || IsOnTable(a) ? Visit(a) : Coerce(Visit(a), a.Type)));
    }

    public static LambdaExpression Unquote(Expression expression)
        => (LambdaExpression)(expression is UnaryExpression { NodeType: ExpressionType.Quote } quote ? quote.Operand : expression);

    private static bool IsOnTable(Expression query)
        => query is MethodCallExpression call
            && (call.Method.DeclaringType == typeof(Tables)
                || (call.Method.DeclaringType == typeof(Queryable) || Includes.IsInclude(call.Method) || Includes.IsSplitQuery(call.Method))
                && IsOnTable(call.Arguments[0]));

    // Where there is no item at a position, SQL has no value.
    private Expression ItemAt(Expression list, Expression index)
    {
        var element = Expressions.Element(list);
        var lifted = Lift(element);
        var source = lifted == element ? list : Expression.Call(typeof(Enumerable), nameof(Enumerable.Cast), [lifted], list);
        return Expression.Call(typeof(Enumerable), nameof(Enumerable.ElementAtOrDefault), [lifted], source, index);
    }

    private static bool IsNullable(Type type)
        => Nullable.GetUnderlyingType(type) != null;

    private static Type Lift(Type type)
        => type.IsValueType && !IsNullable(type) ? typeof(Nullable<>).MakeGenericType(type) : type;

    private static Expression Coerce(Expression expression, Type type)
        // The query after an Include is stripped is only a query.
        => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IIncludableQueryable<,>)
            || type.IsAssignableFrom(expression.Type) && type.IsValueType == expression.Type.IsValueType
            ? expression
            : Nullable.GetUnderlyingType(expression.Type) == type
                ? Expression.Call(expression, nameof(Nullable<>.GetValueOrDefault), null)
                : Expression.Convert(expression, type);
}
