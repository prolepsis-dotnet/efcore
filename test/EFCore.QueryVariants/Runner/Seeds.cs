// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;
using System.Reflection;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>The queries to start from. To work on a bug, add its query here, projecting into <see cref="Row{TA}" /> and its siblings.</summary>
public static class Seeds
{
    public static IReadOnlyDictionary<string, Expression<Func<IQueryable<Ticket>, IQueryable>>> All { get; }
        = new Dictionary<string, Expression<Func<IQueryable<Ticket>, IQueryable>>>
        {
            // A test that shipped with https://redirect.github.com/dotnet/efcore/pull/38668, the change that caused #40074.
            ["GroupByCountOverNavigation"] = Seed(
                tickets => tickets.GroupBy(t => t.Channel)
                    .Select(g => new Row<Channel, int>(g.Key, g.Count(t => t.Order!.Status == Status.Shipped)))),

            // https://redirect.github.com/dotnet/efcore/issues/40074
            ["Issue40074"] = Seed(
                tickets => tickets.GroupBy(t => t.Channel)
                    .Select(
                        g => new Row<Channel, int, int>(
                            g.Key, g.Count(t => t.Comments.Any()), g.Count(t => t.Order!.Status == Status.Shipped)))),

            ["WhereEnum"] = Seed(tickets => tickets.Where(t => t.Channel == Channel.Web)),

            ["WhereContainsVariable"] = WhereContains([1, 2, 3]),

            ["WhereOrderedPage"] = Seed(tickets => tickets.Where(t => t.Priority > 1).OrderBy(t => t.Id).Skip(1).Take(5)),

            ["SelectScalars"] = Seed(tickets => tickets.Select(t => new Row<int, string?>(t.Id, t.Title)))
        };

    private static Expression<Func<IQueryable<Ticket>, IQueryable>> WhereContains(List<int> ids)
        => Seed(tickets => tickets.Where(t => ids.Contains(t.Id)));

    /// <summary>Creates a row the way the compiler creates an anonymous type, so that EF Core knows which value each member has.</summary>
    public static NewExpression NewRow(IReadOnlyList<Expression> values)
    {
        var definition = values.Count switch
        {
            1 => typeof(Row<>),
            2 => typeof(Row<,>),
            3 => typeof(Row<,,>),
            4 => typeof(Row<,,,>),
            _ => throw new ArgumentException($"A row can't have {values.Count} values.")
        };
        return NewRow(definition.MakeGenericType(values.Select(v => v.Type).ToArray()), values);
    }

    public static NewExpression NewRow(Type type, IReadOnlyList<Expression> values)
        => Expression.New(
            type.GetConstructors().Single(c => c.GetParameters().Length == values.Count),
            values,
            "ABCD"[..values.Count].Select(name => (MemberInfo)type.GetProperty(name.ToString())!));

    private static Expression<Func<IQueryable<Ticket>, IQueryable>> Seed(Expression<Func<IQueryable<Ticket>, IQueryable>> query)
        => (Expression<Func<IQueryable<Ticket>, IQueryable>>)NameRowMembers(query);

    /// <summary>The compiler does this only for anonymous types.</summary>
    public static Expression NameRowMembers(Expression expression)
        => new RowMemberAdder().Visit(expression);

    private sealed class RowMemberAdder : ExpressionVisitor
    {
        protected override Expression VisitNew(NewExpression node)
            => node.Members == null && typeof(IRow).IsAssignableFrom(node.Type)
                ? NewRow(Visit(node.Arguments))
                : base.VisitNew(node);
    }
}
