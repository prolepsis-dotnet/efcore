// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>Finds out which order a query asks for: that of its rows, and that of the lists in them.</summary>
public static class Orderings
{
    /// <summary>
    ///     For each row of the result in memory, the values that it is ordered by. Null when the rows have no order: there is no ordering, or
    ///     it is followed by an operator that doesn't keep it.
    /// </summary>
    public static List<string>? GetKeys(Expression query, ParameterExpression root, Graph graph)
    {
        // The operators that keep the order.
        var later = new Stack<MethodCallExpression>();
        while (query is MethodCallExpression
               {
                   Method.Name: "Skip" or "Take" or "Where" or "Select" or "OfType" or "Include" or "ThenInclude" or "AsSplitQuery"
               } call)
        {
            later.Push(call);
            query = call.Arguments[0];
        }

        var selectors = new List<Delegate>();
        for (var ordered = query;
             ordered is MethodCallExpression { Method.Name: "OrderBy" or "OrderByDescending" or "ThenBy" or "ThenByDescending" } ordering;
             ordered = ordering.Arguments[0])
        {
            selectors.Insert(0, CompileKey(Expected.Unquote(ordering.Arguments[1])));
            if (ordering.Method.Name.StartsWith("OrderBy", StringComparison.Ordinal))
            {
                break;
            }
        }

        if (selectors.Count == 0)
        {
            return null;
        }

        // A later operator can remove what the rows are ordered by, so the keys go along with the rows. An operator or a projection can fail
        // for a row that the result doesn't need. LINQ doesn't look at that row, so this must not either: nothing runs before it is needed.
        var rows = Executor.ExecuteInMemory(query, root, graph)
            .Select(item => (Item: new Lazy<object?>(item), Key: string.Join("|", selectors.Select(s => Executor.Format(s.DynamicInvoke(item))))))
            .ToList().AsEnumerable();
        foreach (var call in later)
        {
            switch (call.Method.Name)
            {
                case "Skip":
                    rows = rows.Skip(GetCount(call));
                    break;
                case "Take":
                    rows = rows.Take(GetCount(call));
                    break;
                case "Where":
                    var predicate = Compile(call.Arguments[1]);
                    rows = rows.Where(r => (bool)predicate.DynamicInvoke(r.Item.Value)!);
                    break;
                case "Select":
                    var selector = Compile(call.Arguments[1]);
                    rows = rows.Select(r => (new Lazy<object?>(() => selector.DynamicInvoke(r.Item.Value)), r.Key));
                    break;
                case "OfType":
                    rows = rows.Where(r => call.Method.GetGenericArguments()[0].IsInstanceOfType(r.Item.Value));
                    break;
            }
        }

        return rows.Select(r => r.Key).ToList();

        Delegate Compile(Expression argument)
            => ((LambdaExpression)new Expected(root, graph).Visit(Expected.Unquote(argument))).Compile();

        // A value that is missing stays null here. As the lambda's own type, it could become 0.
        Delegate CompileKey(LambdaExpression selector)
            => Expression.Lambda(new Expected(root, graph).Visit(selector.Body), selector.Parameters).Compile();

        int GetCount(MethodCallExpression paging)
            => (int)Expression.Lambda(new Expected(root, graph).Visit(paging.Arguments[1])).Compile().DynamicInvoke()!;
    }

    /// <summary>Where the rows of the result have a list that the query orders. See <see cref="Places" />.</summary>
    public static IReadOnlySet<string> FindLists(Expression query)
    {
        return Find(query).Keys.ToHashSet();

        static IReadOnlyDictionary<string, bool> Find(Expression query)
        {
            if (query is not MethodCallExpression call || call.Method.DeclaringType == typeof(Tables))
            {
                return new Dictionary<string, bool>();
            }

            var lists = Places.Move(call, Find(call.Arguments[0])).ToDictionary();
            if (call.Method.Name == "Select")
            {
                foreach (var (name, value) in Places.GetValues(Expected.Unquote(call.Arguments[1])))
                {
                    if (value is MethodCallExpression { Method.Name: "ToList" or "ToArray" } list && IsOrdered(list.Arguments[0]))
                    {
                        lists[name] = true;
                    }
                }
            }

            return lists;
        }

        static bool IsOrdered(Expression list)
            => list is MethodCallExpression { Method.Name: var name } call
                && (name.StartsWith("OrderBy", StringComparison.Ordinal)
                    || name is "ThenBy" or "ThenByDescending" or "Skip" or "Take" or "Where" or "Select" or "OfType" && IsOrdered(call.Arguments[0]));
    }
}
