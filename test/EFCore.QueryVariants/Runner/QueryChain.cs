// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>One LINQ operator. The arguments are the ones after the source.</summary>
public record Step(string Method, IReadOnlyList<Expression> Arguments)
{
    public LambdaExpression? Lambda
        => Arguments is [LambdaExpression lambda] ? lambda : null;

    public bool IsOrdering
        => Method is "OrderBy" or "OrderByDescending" or "ThenBy" or "ThenByDescending";
}

/// <summary>
///     A query as a list of operators on the tickets. It is never changed: the methods that change something return a new chain, or null when
///     the result wouldn't be a valid query.
/// </summary>
public class QueryChain
{
    private static readonly string[] SupportedMethods =
    [
        "Where", "Select", "GroupBy", "OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending", "Skip", "Take", "Distinct"
    ];

    private QueryChain(ParameterExpression root, IReadOnlyList<Step> steps)
    {
        Root = root;
        Steps = steps;

        // The type of the elements before each step, and after the last one.
        var types = new List<Type> { typeof(Ticket) };
        foreach (var step in steps)
        {
            types.Add(
                step.Method switch
                {
                    "Select" => step.Lambda!.ReturnType,
                    "GroupBy" => typeof(IGrouping<,>).MakeGenericType(step.Lambda!.ReturnType, types[^1]),
                    _ => types[^1]
                });
        }

        ElementTypes = types;
    }

    public ParameterExpression Root { get; }
    public IReadOnlyList<Step> Steps { get; }
    public IReadOnlyList<Type> ElementTypes { get; }

    public static QueryChain Parse(Expression body)
    {
        body = Seeds.NameRowMembers(body);
        var steps = new List<Step>();
        while (body is not ParameterExpression)
        {
            if (body is not MethodCallExpression { Method: var method } call
                || method.DeclaringType != typeof(Queryable)
                || !SupportedMethods.Contains(method.Name)
                || call.Arguments.Count > 2)
            {
                throw new NotSupportedException(
                    $"Can't vary '{(body as MethodCallExpression)?.Method.Name ?? body.ToString()}'. A starting query can use these operators, "
                    + $"each with one argument at most: {string.Join(", ", SupportedMethods)}.");
            }

            steps.Insert(
                0,
                new Step(
                    method.Name,
                    call.Arguments.Skip(1).Select(a => a is UnaryExpression { NodeType: ExpressionType.Quote } q ? q.Operand : a).ToList()));
            body = call.Arguments[0];
        }

        return new QueryChain((ParameterExpression)body, steps);
    }

    public Expression ToExpression()
    {
        Expression query = Root;
        for (var i = 0; i < Steps.Count; i++)
        {
            var (step, type) = (Steps[i], ElementTypes[i]);
            Type[] types = step.Method is "Select" or "GroupBy" || step.IsOrdering ? [type, step.Lambda!.ReturnType] : [type];
            query = Expression.Call(typeof(Queryable), step.Method, types, [query, .. step.Arguments]);
        }

        return query;
    }

    public QueryChain? With(int index, Step step)
        => Create([.. Steps.Take(index), step, .. Steps.Skip(index + 1)]);

    /// <summary>Replaces one node, wherever it is.</summary>
    public QueryChain? Replace(Expression node, Expression replacement)
        => Create(
            Steps.Select(s => s with { Arguments = s.Arguments.Select(a => new NodeReplacer(node, replacement).Visit(a)!).ToList() }).ToList());

    public QueryChain? Insert(int index, params Step[] steps)
        => Create([.. Steps.Take(index), .. steps, .. Steps.Skip(index)]);

    public QueryChain? Add(params Step[] steps)
        => Insert(Steps.Count, steps);

    public QueryChain? Without(int index)
        => Create([.. Steps.Take(index), .. Steps.Skip(index + 1)]);

    private QueryChain? Create(List<Step> steps)
    {
        try
        {
            // Changing a step can change the type of what later steps work on, so their lambdas are rewritten for the new type.
            var type = typeof(Ticket);
            for (var i = 0; i < steps.Count; i++)
            {
                if (steps[i].Lambda is { } lambda)
                {
                    if (lambda.Parameters[0].Type != type)
                    {
                        steps[i] = steps[i] with { Arguments = [Retype(lambda, type)] };
                    }

                    type = steps[i].Method switch
                    {
                        "Select" => steps[i].Lambda!.ReturnType,
                        "GroupBy" => typeof(IGrouping<,>).MakeGenericType(steps[i].Lambda!.ReturnType, type),
                        _ => type
                    };
                }
            }

            var chain = new QueryChain(Root, steps);
            chain.ToExpression();
            return chain.IsRepeatable() ? chain : null;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            // Expression factory methods throw these when types don't fit together.
            return null;
        }
    }

    // Paging needs an ordering on a unique value. Without one, a database is free to return other rows than LINQ to Objects.
    private bool IsRepeatable()
    {
        var isOrdered = false;
        HashSet<string> uniqueMembers = [nameof(Ticket.Id)];
        for (var i = 0; i < Steps.Count; i++)
        {
            var step = Steps[i];
            switch (step.Method)
            {
                case "OrderBy" or "OrderByDescending":
                    isOrdered = IsUnique(step.Lambda!.Body, step.Lambda.Parameters[0]);
                    break;
                case "ThenBy" or "ThenByDescending":
                    isOrdered |= IsUnique(step.Lambda!.Body, step.Lambda.Parameters[0]);
                    break;
                case "Skip" or "Take" when !isOrdered:
                    return false;
                case "Distinct":
                    isOrdered = false;
                    break;
                case "GroupBy":
                    isOrdered = false;
                    uniqueMembers = [nameof(IGrouping<,>.Key)];
                    break;
                case "Select":
                    uniqueMembers = step.Lambda!.Body is NewExpression { Members: { } members } row
                        ? members.Where((_, m) => IsUnique(row.Arguments[m], step.Lambda.Parameters[0])).Select(m => m.Name).ToHashSet()
                        : [];
                    break;
            }
        }

        return true;

        bool IsUnique(Expression value, ParameterExpression element)
            => value is MemberExpression member
                && member.Expression == element
                && uniqueMembers.Contains(member.Member.Name)
                && !typeof(IRow).IsAssignableFrom(member.Type);
    }

    /// <summary>The members of the elements before step <paramref name="index" /> whose values are all different.</summary>
    public IEnumerable<Expression> GetUniqueValues(int index, ParameterExpression element)
        => element.Type.GetProperties()
            .Where(p => p.Name != nameof(IRow.Values))
            .Select(p => (Expression)Expression.Property(element, p))
            .Where(value => new QueryChain(Root, Steps.Take(index).ToList())
                .Append("OrderBy", Expression.Lambda(value, element)).Append("Take", Expression.Constant(1)).IsRepeatable());

    private QueryChain Append(string method, Expression argument)
        => new(Root, [.. Steps, new Step(method, [argument])]);

    private static LambdaExpression Retype(LambdaExpression lambda, Type type)
    {
        var parameter = Expression.Parameter(type, lambda.Parameters[0].Name);
        return Expression.Lambda(new Retyper(lambda.Parameters[0], parameter).Visit(lambda.Body), parameter);
    }

    private sealed class Retyper(ParameterExpression oldParameter, ParameterExpression newParameter) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
            => node == oldParameter ? newParameter : node;

        protected override Expression VisitMember(MemberExpression node)
        {
            var instance = Visit(node.Expression);
            if (instance == null || instance.Type == node.Expression!.Type)
            {
                return node.Update(instance);
            }

            if (instance is MemberExpression { Member.Name: nameof(IGrouping<,>.Key) } && !typeof(IRow).IsAssignableFrom(instance.Type))
            {
                // A composite key became a simple one.
                return instance;
            }

            var member = Expression.Property(instance, node.Member.Name);
            return node.Member.Name == nameof(IGrouping<,>.Key)
                && typeof(IRow).IsAssignableFrom(member.Type)
                && !typeof(IRow).IsAssignableFrom(node.Type)
                    ? Expression.Property(member, "A")
                    : member;
        }

        protected override Expression VisitNew(NewExpression node)
            => typeof(IRow).IsAssignableFrom(node.Type) ? Seeds.NewRow(Visit(node.Arguments)) : base.VisitNew(node);

        protected override Expression VisitBinary(BinaryExpression node)
            => Expression.MakeBinary(node.NodeType, Visit(node.Left), Visit(node.Right), node.IsLiftedToNull, node.Method);

        protected override Expression VisitUnary(UnaryExpression node)
            => Expression.MakeUnary(node.NodeType, Visit(node.Operand), node.Type, node.Method);
    }
}
