// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>
///     Looks for a smaller query that fails in the same way. A smaller query is named by its path: the id of the variant, and which candidate
///     was taken at each step. That way another build can create the same query.
/// </summary>
public static class Shrinker
{
    /// <summary>Returns the smaller queries that fail in the same way, each made from the one before it.</summary>
    /// <param name="start">The query to start from.</param>
    /// <param name="run">Runs a query.</param>
    /// <param name="isKnown">Tells whether a failure is a known issue. Those are skipped, so that one bug doesn't shrink to another.</param>
    /// <param name="excluded">Paths of queries not to use.</param>
    /// <param name="limit">How many smaller queries to run at most.</param>
    public static IEnumerable<RunLine> Shrink(
        Variant start, Func<Variant, RunLine> run, Func<RunLine, bool> isKnown, IReadOnlyCollection<string> excluded, int limit = 200)
    {
        var failure = run(start);
        if (failure.Outcome is Outcome.Ok or Outcome.Unchecked or Outcome.NoExpected)
        {
            yield break;
        }

        var cause = ErrorText.Generalize(failure.Error);
        var current = start;
        while (true)
        {
            var found = false;
            foreach (var candidate in GetSmaller(current).Where(c => !excluded.Contains(c.Id)))
            {
                if (limit-- == 0)
                {
                    yield break;
                }

                var line = run(candidate);
                if (line.Outcome == failure.Outcome && ErrorText.Generalize(line.Error) == cause && !isKnown(line))
                {
                    yield return line;
                    (current, found) = (candidate, true);
                    break;
                }
            }

            if (!found)
            {
                yield break;
            }
        }
    }

    /// <summary>Returns the query with the given path.</summary>
    public static Variant Find(IReadOnlyList<Variant> variants, string path)
    {
        var parts = path.Split('/');
        var variant = variants.SingleOrDefault(v => v.Id == parts[0])
            ?? throw new ArgumentException($"There is no query '{parts[0]}'. The starting query and the count must be the same as in the run.");
        return parts.Skip(1).Aggregate(variant, (v, index) => GetSmaller(v).ElementAt(int.Parse(index)));
    }

    /// <summary>Returns queries with one thing less, the biggest changes first.</summary>
    public static IEnumerable<Expression> Candidates(Expression body)
    {
        var chain = QueryChain.Parse(body);
        return DropSteps().Concat(DropRowMembers()).Concat(SimplifyNodes()).OfType<QueryChain>().Select(c => c.ToExpression());

        IEnumerable<QueryChain?> DropSteps()
            => Enumerable.Range(0, chain.Steps.Count).Select(chain.Without);

        IEnumerable<QueryChain?> DropRowMembers()
        {
            for (var i = 0; i < chain.Steps.Count; i++)
            {
                if (chain.Steps[i].Lambda is not { Body: NewExpression { Arguments: { Count: > 1 } values } } lambda)
                {
                    continue;
                }

                for (var j = 0; j < values.Count; j++)
                {
                    var rest = values.Where((_, index) => index != j).ToList();
                    yield return Change(
                        i, Expression.Lambda(rest is [var key] && chain.Steps[i].Method == "GroupBy" ? key : Seeds.NewRow(rest), lambda.Parameters));
                }
            }
        }

        IEnumerable<QueryChain?> SimplifyNodes()
        {
            for (var i = 0; i < chain.Steps.Count; i++)
            {
                if (chain.Steps[i].Lambda is { } lambda)
                {
                    var finder = new ReplacementFinder();
                    finder.Visit(lambda.Body);
                    foreach (var (node, replacement) in finder.Found)
                    {
                        yield return Change(i, Expression.Lambda(new NodeReplacer(node, replacement).Visit(lambda.Body)!, lambda.Parameters));
                    }
                }
            }
        }

        QueryChain? Change(int index, LambdaExpression lambda)
            => chain.With(index, chain.Steps[index] with { Arguments = [lambda] });
    }

    private static IEnumerable<Variant> GetSmaller(Variant variant)
        => Candidates(variant.Body).Select((body, i) => variant with { Id = $"{variant.Id}/{i}", Body = body });

    private sealed class ReplacementFinder : ExpressionVisitor
    {
        public List<(Expression Node, Expression Replacement)> Found { get; } = [];

        protected override Expression VisitBinary(BinaryExpression node)
        {
            if (node.NodeType is ExpressionType.AndAlso or ExpressionType.OrElse)
            {
                Found.Add((node, node.Left));
                Found.Add((node, node.Right));
            }

            return base.VisitBinary(node);
        }

        protected override Expression VisitUnary(UnaryExpression node)
        {
            if (node.NodeType == ExpressionType.Not)
            {
                Found.Add((node, node.Operand));
            }

            return base.VisitUnary(node);
        }

        protected override Expression VisitConditional(ConditionalExpression node)
        {
            Found.Add((node, node.IfTrue));
            Found.Add((node, node.IfFalse));
            return base.VisitConditional(node);
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Expression is ConstantExpression && Expressions.IsScalar(node.Type))
            {
                Found.Add((node, Expression.Constant(Expression.Lambda(node).Compile().DynamicInvoke(), node.Type)));
            }

            return base.VisitMember(node);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType == typeof(Enumerable) && node.Arguments is [var source, LambdaExpression])
            {
                switch (node.Method.Name)
                {
                    case "Where":
                        Found.Add((node, source));
                        break;
                    case "Count" or "Any":
                        Found.Add((node, Expression.Call(typeof(Enumerable), node.Method.Name, node.Method.GetGenericArguments(), source)));
                        break;
                }
            }

            return base.VisitMethodCall(node);
        }
    }

    private sealed class NodeReplacer(Expression oldNode, Expression newNode) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node)
            => node == oldNode ? newNode : base.Visit(node);
    }
}
