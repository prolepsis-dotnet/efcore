// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>A small change to a query. The function returns null when the change doesn't apply to it.</summary>
public record Mutator(string Name, Func<QueryChain, Expressions, QueryChain?> TryApply);

public static class Mutators
{
    public static IReadOnlyList<Mutator> All { get; } =
    [
        new("where", AddWhere),
        new("bool", ChangePredicate),
        new("scalar", ChangeScalar),
        new("variable", ConstantToVariable),
        new("order", AddOrdering),
        new("page", AddPaging),
        new("distinct", AddDistinct),
        new("project", ChangeProjection),
        new("key", ChangeKey),
        new("aggregate", ChangeAggregate),
        new("reproject", AddProjection)
    ];

    private static QueryChain? AddWhere(QueryChain chain, Expressions expressions)
    {
        var index = PickIndex(chain, expressions);
        var type = chain.ElementTypes[index];
        if (!Expressions.Supports(type))
        {
            return null;
        }

        var element = expressions.Parameter(type);
        return chain.Insert(index, new Step("Where", [Expression.Lambda(expressions.Bool(element, 1), element)]));
    }

    private static QueryChain? ChangePredicate(QueryChain chain, Expressions expressions)
        => ReplaceNode(
            chain, expressions, (node, _) => node.Type == typeof(bool), (node, element) =>
            {
                // Bugs hide in how two conditions on one member are combined, so often test the same member again.
                var members = expressions.OneIn(3) ? FindMembers(node, element) : [];
                var other = members.Count > 0 ? expressions.Compare(expressions.Pick(members)) : expressions.Bool(element, 1);
                return expressions.Pick(0, 1, 2, 3, 4, 5) switch
                {
                    0 or 1 => Expression.AndAlso(node, other),
                    2 => Expression.AndAlso(other, node),
                    3 => Expression.OrElse(node, other),
                    4 => Expression.Not(node),
                    _ => other
                };
            });

    private static QueryChain? ChangeScalar(QueryChain chain, Expressions expressions)
        => ReplaceNode(
            chain, expressions,
            (node, _) => node is MemberExpression { Expression: { } instance } && node.Type == typeof(int) && HelpDesk.IsEntity(instance.Type),
            (_, element) => expressions.Int(element, 1));

    private static QueryChain? ConstantToVariable(QueryChain chain, Expressions expressions)
        => ReplaceNode(
            chain, expressions, (node, _) => node is ConstantExpression { Value: int or string or Enum },
            (node, _) => Expressions.Variable(((ConstantExpression)node).Value!, node.Type),
            new EnumVariableFixer());

    private static QueryChain? AddOrdering(QueryChain chain, Expressions expressions)
    {
        var index = PickIndex(chain, expressions);
        var type = chain.ElementTypes[index];
        var element = expressions.Parameter(type);
        if (Expressions.IsGrouping(type) || !Expressions.Supports(type) || !Expressions.Scalars(element).Any())
        {
            return null;
        }

        var method = index > 0 && chain.Steps[index - 1].IsOrdering
            ? expressions.Pick("ThenBy", "ThenByDescending")
            : expressions.Pick("OrderBy", "OrderByDescending");
        return chain.Insert(index, new Step(method, [Expression.Lambda(expressions.Scalar(element), element)]));
    }

    private static QueryChain? AddPaging(QueryChain chain, Expressions expressions)
    {
        var index = PickIndex(chain, expressions);
        var element = expressions.Parameter(chain.ElementTypes[index]);
        var keys = Expressions.Supports(element.Type) ? chain.GetUniqueValues(index, element).ToList() : [];
        return keys.Count == 0
            ? null
            : chain.Insert(
                index,
                new Step(expressions.Pick("OrderBy", "OrderByDescending"), [Expression.Lambda(expressions.Pick(keys), element)]),
                new Step(expressions.Pick("Skip", "Take"), [Expression.Constant(expressions.Pick(1, 2, 9))]));
    }

    private static QueryChain? AddDistinct(QueryChain chain, Expressions expressions)
    {
        // No version of EF Core translates Distinct on groups.
        var index = PickIndex(chain, expressions);
        return Expressions.IsGrouping(chain.ElementTypes[index]) ? null : chain.Insert(index, new Step("Distinct", []));
    }

    private static QueryChain? ChangeProjection(QueryChain chain, Expressions expressions)
    {
        if (!FindProjection(chain, out var index, out var element, out var values))
        {
            return null;
        }

        switch (expressions.Pick("add", "add", "swap", "replace"))
        {
            case "add" when values.Count < 4:
                values.Insert(expressions.Pick(0, values.Count), NewValue(element, expressions));
                break;
            case "swap" when values.Count > 1:
                var first = values[0];
                values.RemoveAt(0);
                values.Insert(expressions.Pick(Enumerable.Range(1, values.Count).ToList()), first);
                break;
            default:
                values[expressions.Pick(Enumerable.Range(0, values.Count).ToList())] = NewValue(element, expressions);
                break;
        }

        return chain.With(index, new Step("Select", [Expression.Lambda(Seeds.NewRow(values), element)]));
    }

    private static QueryChain? ChangeKey(QueryChain chain, Expressions expressions)
    {
        var index = chain.Steps.ToList().FindIndex(s => s.Method == "GroupBy");
        if (index < 0 || !HelpDesk.IsEntity(chain.ElementTypes[index]))
        {
            return null;
        }

        var element = expressions.Parameter(chain.ElementTypes[index]);
        var key = expressions.Pick(0, 1, 2, 3, 4, 5) switch
        {
            0 => Seeds.NewRow([expressions.Scalar(element), expressions.Scalar(element)]),
            1 => expressions.Int(element, 1),
            2 => expressions.Bool(element, 1),
            3 => Expression.Constant(1),
            _ => expressions.Scalar(element)
        };
        return chain.With(index, new Step("GroupBy", [Expression.Lambda(key, element)]));
    }

    private static QueryChain? ChangeAggregate(QueryChain chain, Expressions expressions)
    {
        if (chain.Steps.All(s => s.Method != "GroupBy"))
        {
            if (chain.ElementTypes[^1] != typeof(Ticket))
            {
                return null;
            }

            var element = expressions.Parameter(typeof(Ticket));
            var key = Expression.Lambda(expressions.Scalar(element), element);
            var grouping = expressions.Parameter(typeof(IGrouping<,>).MakeGenericType(key.ReturnType, typeof(Ticket)));
            Expression[] values = [Expression.Property(grouping, "Key"), expressions.Aggregate(grouping)];
            return chain.Add(
                new Step("GroupBy", [key]), new Step("Select", [Expression.Lambda(Seeds.NewRow(values), grouping)]));
        }

        if (!FindProjection(chain, out var index, out var group, out var aggregates) || !Expressions.IsGrouping(group.Type))
        {
            return null;
        }

        aggregates[expressions.Pick(Enumerable.Range(0, aggregates.Count).ToList())] = expressions.Aggregate(group);
        return chain.With(index, new Step("Select", [Expression.Lambda(Seeds.NewRow(aggregates), group)]));
    }

    private static QueryChain? AddProjection(QueryChain chain, Expressions expressions)
    {
        var element = expressions.Parameter(chain.ElementTypes[^1]);
        if (HelpDesk.IsEntity(element.Type))
        {
            return chain.Add(
                new Step(
                    "Select",
                    [Expression.Lambda(Seeds.NewRow([expressions.Scalar(element), NewValue(element, expressions)]), element)]));
        }

        var members = typeof(IRow).IsAssignableFrom(element.Type) ? Expressions.Scalars(element).Reverse().ToList() : [];
        if (members.Count > 1 && expressions.OneIn(3))
        {
            members.RemoveAt(0);
        }

        return members.Count == 0 ? null : chain.Add(new Step("Select", [Expression.Lambda(Seeds.NewRow(members), element)]));
    }

    private static Expression NewValue(ParameterExpression element, Expressions expressions)
        => Expressions.IsGrouping(element.Type) ? expressions.Aggregate(element)
            : typeof(IRow).IsAssignableFrom(element.Type) ? expressions.Scalar(element)
            : expressions.Pick(0, 1, 2, 3) switch
            {
                0 => expressions.Int(element, 1),
                1 => expressions.NullableInt(element),
                2 => expressions.Bool(element, 1),
                _ => expressions.Scalar(element)
            };

    // Any place in the query, the start and the end included.
    private static int PickIndex(QueryChain chain, Expressions expressions)
        => expressions.Pick(Enumerable.Range(0, chain.Steps.Count + 1).ToList());

    private static bool FindProjection(QueryChain chain, out int index, out ParameterExpression element, out List<Expression> values)
    {
        index = chain.Steps.ToList().FindLastIndex(s => s.Method == "Select" && s.Lambda!.Body is NewExpression);
        element = index < 0 ? null! : chain.Steps[index].Lambda!.Parameters[0];
        values = index < 0 ? [] : [.. ((NewExpression)chain.Steps[index].Lambda!.Body).Arguments];
        return index >= 0;
    }

    private static List<Expression> FindMembers(Expression node, ParameterExpression element)
    {
        var finder = new NodeFinder(
            (n, _) => n is MemberExpression { Expression: ParameterExpression p } && p == element && Expressions.IsScalar(n.Type));
        finder.VisitWithin(node, element);
        return finder.Found.Select(f => f.Node).ToList();
    }

    private static QueryChain? ReplaceNode(
        QueryChain chain,
        Expressions expressions,
        Func<Expression, ParameterExpression, bool> isMatch,
        Func<Expression, ParameterExpression, Expression> replace,
        ExpressionVisitor? fix = null)
    {
        var sites = chain.Steps.SelectMany(
            (step, i) =>
            {
                var finder = new NodeFinder(isMatch);
                finder.Visit(step.Lambda);
                return finder.Found.Select(f => (Step: i, f.Node, f.Element));
            }).ToList();
        if (sites.Count == 0)
        {
            return null;
        }

        var (index, node, element) = expressions.Pick(sites);
        var lambda = (LambdaExpression)new NodeReplacer(node, replace(node, element)).Visit(chain.Steps[index].Lambda!)!;
        lambda = fix?.VisitAndConvert(lambda, null) ?? lambda;
        if (chain.Steps[index].Method is "Select" && lambda.Body is NewExpression row)
        {
            lambda = Expression.Lambda(Seeds.NewRow(row.Arguments), lambda.Parameters);
        }

        return chain.With(index, chain.Steps[index] with { Arguments = [lambda] });
    }

    /// <summary>Finds nodes inside lambdas over an entity or a row, together with the parameter of the innermost one.</summary>
    private sealed class NodeFinder(Func<Expression, ParameterExpression, bool> isMatch) : ExpressionVisitor
    {
        private readonly Stack<ParameterExpression> _elements = new();

        public List<(Expression Node, ParameterExpression Element)> Found { get; } = [];

        public void VisitWithin(Expression node, ParameterExpression element)
        {
            _elements.Push(element);
            Visit(node);
            _elements.Pop();
        }

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            VisitWithin(node.Body, node.Parameters[0]);
            return node;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType == typeof(Enumerable) && node.Method.Name == nameof(Enumerable.OrderBy))
            {
                // It decides which element comes first, so it must stay unique.
                Visit(node.Arguments[0]);
                return node;
            }

            return base.VisitMethodCall(node);
        }

        public override Expression? Visit(Expression? node)
        {
            if (node != null
                && _elements.TryPeek(out var element)
                && !Expressions.IsGrouping(element.Type)
                && Expressions.Supports(element.Type)
                && isMatch(node, element))
            {
                Found.Add((node, element));
            }

            return base.Visit(node);
        }
    }

    /// <summary>In a comparison, the compiler folds an enum constant to an integer, but it converts an enum variable.</summary>
    private sealed class EnumVariableFixer : ExpressionVisitor
    {
        protected override Expression VisitBinary(BinaryExpression node)
        {
            if (node.Left is UnaryExpression { NodeType: ExpressionType.Convert } convert
                && (Nullable.GetUnderlyingType(convert.Operand.Type) ?? convert.Operand.Type) is { IsEnum: true } type
                && (node.Right is UnaryExpression { NodeType: ExpressionType.Convert } c ? c.Operand : node.Right)
                is MemberExpression { Expression: ConstantExpression { Value: Box<int> box } })
            {
                return node.Update(
                    Visit(node.Left), node.Conversion,
                    Expression.Convert(Expressions.Variable(Enum.ToObject(type, box.Value), type), node.Right.Type));
            }

            return base.VisitBinary(node);
        }
    }

    private sealed class NodeReplacer(Expression oldNode, Expression newNode) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node)
            => node == oldNode ? newNode : base.Visit(node);
    }
}
