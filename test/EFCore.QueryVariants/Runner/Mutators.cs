// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;
using System.Reflection;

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
        new("share", ShareVariable),
        new("sharelist", ShareList),
        new("list", ChangeList),
        new("mark", MarkValue),
        new("order", AddOrdering),
        new("page", AddPaging),
        new("distinct", AddDistinct),
        new("project", ChangeProjection),
        new("key", ChangeKey),
        new("aggregate", ChangeAggregate),
        new("reproject", AddProjection),
        new("join", AddJoin),
        new("optional", ChangeJoin),
        new("oftype", AddOfType),
        new("setop", AddSetOperation),
        new("include", AddInclude),
        new("split", AddSplitQuery),
        new("collection", AddCollection)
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
            (node, _) => node is MemberExpression { Expression: { } instance } && node.Type == typeof(int) && HelpDesk.HasMembers(instance.Type),
            (_, element) => expressions.Int(element, 1));

    private static QueryChain? ConstantToVariable(QueryChain chain, Expressions expressions)
        => ReplaceNode(
            chain, expressions, (node, _) => node is ConstantExpression { Value: int or string or Enum },
            (node, _) => Expressions.Variable(((ConstantExpression)node).Value!, node.Type),
            new EnumVariableFixer());

    /// <summary>Uses one variable twice: for two values that the query has, or for one of them and in a new condition.</summary>
    private static QueryChain? ShareVariable(QueryChain chain, Expressions expressions)
    {
        var finder = new ValueFinder(chain);
        var values = finder.Values.Where(v => Expressions.IsScalar(v.Type)).ToList();
        if (values.Count == 0)
        {
            return null;
        }

        var value = expressions.Pick(values);
        var variable = value is ConstantExpression constant ? Expressions.Variable(constant.Value, value.Type) : value;
        var others = values.Where(v => v != value && v.Type == value.Type).ToList();
        if (others.Count > 0 && expressions.OneIn(2))
        {
            return Replace(value, variable)?.Replace(expressions.Pick(others), variable);
        }

        return Replace(value, variable) is { } changed
            ? ReplaceNode(
                changed, expressions, (node, element) => node.Type == typeof(bool) && Comparable(element).Count > 0,
                (node, element) => Expression.MakeBinary(
                    expressions.Pick(ExpressionType.AndAlso, ExpressionType.OrElse), node,
                    Expressions.AreEqual(expressions.Pick(Comparable(element)), variable)))
            : null;

        QueryChain? Replace(Expression node, Expression replacement)
            => chain.Replace(node, replacement);

        List<Expression> Comparable(ParameterExpression element)
            => Expressions.Scalars(element)
                .Where(s => (Nullable.GetUnderlyingType(s.Type) ?? s.Type) == (Nullable.GetUnderlyingType(variable.Type) ?? variable.Type)).ToList();
    }

    /// <summary>Uses one variable with a list twice: instead of another list, or in a new condition.</summary>
    private static QueryChain? ShareList(QueryChain chain, Expressions expressions)
    {
        var finder = new ValueFinder(chain);
        var lists = finder.Values.Where(v => Expressions.IsVariable(v) && Expressions.GetListKind(v.Type) != null).ToList();
        if (lists.Count == 0)
        {
            return null;
        }

        var list = expressions.Pick(lists);
        var others = lists.Where(l => l != list && l.Type == list.Type).ToList();
        if (others.Count > 0)
        {
            return chain.Replace(expressions.Pick(others), list);
        }

        var type = Expressions.Element(list);
        return ReplaceNode(
            chain, expressions, (node, element) => node.Type == typeof(bool) && Comparable(element).Count > 0,
            (node, element) => Expression.MakeBinary(
                expressions.Pick(ExpressionType.AndAlso, ExpressionType.OrElse), node,
                Expressions.Contains(
                    list,
                    Expressions.GetListKind(list.Type) is { } && expressions.Pick(Comparable(element)) is var value && value.Type == type
                        ? value
                        : Expressions.MakeNullable(expressions.Pick(Comparable(element))))));

        List<Expression> Comparable(ParameterExpression element)
            => Expressions.Scalars(element).Where(s => s.Type == type || Nullable.GetUnderlyingType(type) == s.Type).ToList();
    }

    private static QueryChain? ChangeList(QueryChain chain, Expressions expressions)
        => ReplaceNode(
            chain, expressions, (node, _) => node is MethodCallExpression { Method.Name: "Contains" },
            (node, _) => expressions.InList(((MethodCallExpression)node).Arguments[((MethodCallExpression)node).Object == null ? 1 : 0]));

    /// <summary>Asks for a value to be sent as a constant or as a parameter.</summary>
    private static QueryChain? MarkValue(QueryChain chain, Expressions expressions)
    {
        var finder = new ValueFinder(chain);
        return ReplaceNode(
            chain, expressions, (node, _) => finder.CanReplace(node) && node is not ConstantExpression { Value: Enum },
            (node, _) => expressions.Mark(node));
    }

    /// <summary>Takes only the elements of a derived type.</summary>
    private static QueryChain? AddOfType(QueryChain chain, Expressions expressions)
    {
        var places = Enumerable.Range(0, chain.ElementTypes.Count)
            .Where(i => HelpDesk.GetDerivedTypes(chain.ElementTypes[i]).Count > 0).ToList();
        if (places.Count == 0)
        {
            return null;
        }

        var index = expressions.Pick(places);
        return chain.Insert(index, new Step("OfType", [], expressions.Pick(HelpDesk.GetDerivedTypes(chain.ElementTypes[index]))));
    }

    /// <summary>Combines the query up to some place with a variant of it.</summary>
    private static QueryChain? AddSetOperation(QueryChain chain, Expressions expressions)
    {
        var index = PickIndex(chain, expressions);
        var type = chain.ElementTypes[index];
        if (Expressions.IsGrouping(type) || chain.Steps.Count(s => s.IsSetOperation) >= 2 || chain.First(index) is not { } other)
        {
            return null;
        }

        // Another condition on the other side, and sometimes paging.
        if (Expressions.Supports(type))
        {
            var element = expressions.Parameter(type);
            other = other.Add(new Step("Where", [Expression.Lambda(expressions.Bool(element, 1), element)]));
        }

        if (other != null && expressions.OneIn(4))
        {
            var element = expressions.Parameter(type);
            if (HelpDesk.IsEntity(type) && type.GetProperty("Id") != null)
            {
                other = other.Add(
                    new Step("OrderBy", [Expression.Lambda(Expression.Property(element, "Id"), element)]),
                    new Step(expressions.Pick("Skip", "Take"), [Expression.Constant(expressions.Pick(1, 2, 9))]));
            }
        }

        return other == null
            ? null
            : chain.Insert(index, new Step(expressions.Pick("Union", "Concat", "Except", "Intersect"), [other.ToExpression()]));
    }

    /// <summary>Loads a navigation of the entities at some place, and sometimes more from there.</summary>
    private static QueryChain? AddInclude(QueryChain chain, Expressions expressions)
    {
        var places = Enumerable.Range(0, chain.ElementTypes.Count).Where(i => HelpDesk.IsEntity(chain.ElementTypes[i])).ToList();
        if (places.Count == 0 || chain.Steps.Count(s => s.IsInclude) >= 4)
        {
            return null;
        }

        var index = expressions.Pick(places);
        var steps = expressions.Include(chain.ElementTypes[index]);
        return steps.Count == 0 ? null : chain.Insert(index, steps);
    }

    private static QueryChain? AddSplitQuery(QueryChain chain, Expressions expressions)
        => chain.Steps.Any(s => s.Method == "AsSplitQuery")
            ? null
            : chain.Insert(expressions.OneIn(2) ? 0 : chain.Steps.Count, new Step("AsSplitQuery", []));

    /// <summary>Projects a collection, next to what is projected already.</summary>
    private static QueryChain? AddCollection(QueryChain chain, Expressions expressions)
    {
        var type = chain.ElementTypes[^1];
        if (!Expressions.HasEntities(type))
        {
            return null;
        }

        var element = expressions.Parameter(type);
        if (expressions.ProjectedCollection(element) is not { } collection)
        {
            return null;
        }

        if (FindProjection(chain, out var index, out var parameter, out var values) && index == chain.Steps.Count - 1)
        {
            return null;
        }

        return chain.Add(new Step("Select", [Expression.Lambda(Seeds.NewRow([expressions.Scalar(element), collection]), element)]));
    }

    private static QueryChain? AddJoin(QueryChain chain, Expressions expressions)
    {
        // More joins would only make the results large.
        if (chain.Steps.Count(s => s.InnerType != null) >= 3)
        {
            return null;
        }

        var index = expressions.Pick(
            Enumerable.Range(0, chain.ElementTypes.Count).Where(i => CanBeJoined(chain.ElementTypes[i])).ToList());
        return chain.Insert(index, expressions.Join(chain.ElementTypes[index]));
    }

    // A join needs a number for its key.
    private static bool CanBeJoined(Type type)
        => Expressions.HasEntities(type)
            && Expressions.Scalars(Expression.Parameter(type)).Any(s => (Nullable.GetUnderlyingType(s.Type) ?? s.Type) == typeof(int));

    /// <summary>Makes an inner join from a left join, or the other way around.</summary>
    private static QueryChain? ChangeJoin(QueryChain chain, Expressions expressions)
    {
        var joins = Enumerable.Range(0, chain.Steps.Count).Where(i => chain.Steps[i].InnerType is { } type && (HelpDesk.IsEntity(type) || !chain.Steps[i].IsKeyJoin))
            .ToList();
        if (joins.Count == 0)
        {
            return null;
        }

        var index = expressions.Pick(joins);
        var step = chain.Steps[index];
        if (step.IsKeyJoin)
        {
            return chain.With(index, step with { Method = expressions.Pick(new[] { "Join", "LeftJoin", "GroupJoin" }.Where(m => m != step.Method).ToList()) });
        }

        var body = step.IsLeftJoin ? ((MethodCallExpression)step.Lambda!.Body).Arguments[0] : Expressions.DefaultIfEmpty(step.Lambda!.Body);
        return chain.With(index, step with { Arguments = [Expression.Lambda(body, step.Lambda.Parameters)] });
    }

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
        var keys = Expressions.Supports(element.Type) ? chain.GetKeys(index, element).ToList() : [];
        if (keys.Count == 0)
        {
            return null;
        }

        var orderings = expressions.Pick(keys).Select(
            (value, i) => new Step(
                i == 0 ? expressions.Pick("OrderBy", "OrderByDescending") : expressions.Pick("ThenBy", "ThenByDescending"),
                [Expression.Lambda(value, element)]));
        return chain.Insert(
            index, [.. orderings, new Step(expressions.Pick("Skip", "Take"), [Expression.Constant(expressions.Pick(1, 2, 9))])]);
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
        if (index < 0 || !Expressions.HasEntities(chain.ElementTypes[index]))
        {
            return null;
        }

        var element = expressions.Parameter(chain.ElementTypes[index]);
        var key = expressions.Pick(0, 1, 2, 3, 4, 5, 6) switch
        {
            6 when expressions.Complex(element) is { } complex => complex,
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
            // Values can't be grouped in an interesting way, so what comes after the last entities makes place for the group.
            var count = chain.ElementTypes.ToList().FindLastIndex(Expressions.HasEntities);
            var type = chain.ElementTypes[count];
            var element = expressions.Parameter(type);
            var key = Expression.Lambda(expressions.Scalar(element), element);
            var grouping = expressions.Parameter(typeof(IGrouping<,>).MakeGenericType(key.ReturnType, type));
            Expression[] values = [Expression.Property(grouping, "Key"), expressions.Aggregate(grouping)];
            return chain.First(count)?.Add(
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
        if (Expressions.HasEntities(element.Type))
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

        // A row has four values at most, but the rows inside of it can have more.
        members = members.Take(4).ToList();

        return members.Count == 0 ? null : chain.Add(new Step("Select", [Expression.Lambda(Seeds.NewRow(members), element)]));
    }

    private static Expression NewValue(ParameterExpression element, Expressions expressions)
        => Expressions.IsGrouping(element.Type) ? expressions.Aggregate(element)
            : !Expressions.HasEntities(element.Type) ? expressions.Scalar(element)
            : expressions.Pick(0, 1, 2, 3, 4) switch
            {
                0 => expressions.Int(element, 1),
                1 => expressions.NullableInt(element),
                2 => expressions.Bool(element, 1),
                3 => expressions.Entity(element),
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
            (step, i) => step.Arguments.SelectMany(
                (argument, j) =>
                {
                    var finder = new NodeFinder(isMatch);
                    finder.Visit(argument);
                    return finder.Found.Select(f => (Step: i, Argument: j, f.Node, f.Element));
                })).ToList();
        if (sites.Count == 0)
        {
            return null;
        }

        var (index, argument, node, element) = expressions.Pick(sites);
        var arguments = chain.Steps[index].Arguments.ToList();
        var changed = new NodeReplacer(node, replace(node, element)).Visit(arguments[argument])!;
        changed = fix?.Visit(changed) ?? changed;
        if (chain.Steps[index].Method is "Select" && changed is LambdaExpression { Body: NewExpression row } lambda)
        {
            changed = Expression.Lambda(Seeds.NewRow(row.Arguments), lambda.Parameters);
        }

        arguments[argument] = changed;
        return chain.With(index, chain.Steps[index] with { Arguments = arguments });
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
            if (node.Method.DeclaringType == typeof(Values))
            {
                return node;
            }

            if (node.Method.Name is nameof(Enumerable.OrderBy) or nameof(Enumerable.OrderByDescending)
                or nameof(Enumerable.MinBy) or nameof(Enumerable.MaxBy))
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

    /// <summary>Finds the values that a query gets from outside: constants and variables.</summary>
    private sealed class ValueFinder : ExpressionVisitor
    {
        // The compiler folds an enum constant to an integer in a comparison. No C# has an integer variable there.
        private readonly HashSet<Expression> _foldedEnums = [];
        private readonly List<Expression> _values = [];

        public ValueFinder(QueryChain chain)
        {
            foreach (var argument in chain.Steps.SelectMany(s => s.Arguments))
            {
                Visit(argument);
            }
        }

        /// <summary>The constants and variables that can be replaced.</summary>
        public IEnumerable<Expression> Values
            => _values.Where(CanReplace);

        public bool CanReplace(Expression node)
            => Expressions.IsVariable(node) || node is ConstantExpression { Value: int or string or Enum } && !_foldedEnums.Contains(node);

        protected override Expression VisitMember(MemberExpression node)
        {
            if (!Expressions.IsVariable(node))
            {
                return base.VisitMember(node);
            }

            _values.Add(node);
            return node;
        }

        protected override Expression VisitConstant(ConstantExpression node)
        {
            _values.Add(node);
            return node;
        }

        // An index that is changed can be out of range, where C# throws. What is inside EF.Parameter is a parameter already.
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType == typeof(Values))
            {
                return node;
            }

            if (node is { Method.Name: "get_Item", Object: { } list })
            {
                Visit(list);
                return node;
            }

            return base.VisitMethodCall(node);
        }

        protected override Expression VisitBinary(BinaryExpression node)
        {
            if (node.NodeType == ExpressionType.ArrayIndex)
            {
                Visit(node.Left);
                return node;
            }

            if (IsConvertedEnum(node.Left))
            {
                _foldedEnums.Add(node.Right is UnaryExpression { NodeType: ExpressionType.Convert } convert ? convert.Operand : node.Right);
            }

            return base.VisitBinary(node);
        }

        private static bool IsConvertedEnum(Expression node)
            => node is UnaryExpression { NodeType: ExpressionType.Convert } convert
                && (Nullable.GetUnderlyingType(convert.Operand.Type) ?? convert.Operand.Type).IsEnum;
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
}
