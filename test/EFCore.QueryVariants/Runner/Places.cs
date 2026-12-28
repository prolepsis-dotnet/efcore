// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>
///     Follows something that is in the rows of a query, by its place: "" for the row itself, "A.B" for a part of it, and "[]" for the elements
///     of a group.
/// </summary>
public static class Places
{
    /// <summary>Returns where the things are after an operator, when these are their places before it.</summary>
    public static IReadOnlyDictionary<string, T> Move<T>(MethodCallExpression call, IReadOnlyDictionary<string, T> things)
    {
        if (call.Method.DeclaringType != typeof(Queryable))
        {
            return things;
        }

        switch (call.Method.Name)
        {
            case "Join" or "SelectMany" or "LeftJoin" or "GroupJoin":
                return things.ToDictionary(t => Combine("A", t.Key), t => t.Value);
            case "GroupBy":
                return things.ToDictionary(t => Combine("[]", t.Key), t => t.Value);
            case "Select":
                var lambda = Expected.Unquote(call.Arguments[1]);
                var result = new Dictionary<string, T>();
                foreach (var (name, value) in GetValues(lambda))
                {
                    if (GetPath(value, lambda.Parameters[0]) is not { } path)
                    {
                        continue;
                    }

                    foreach (var (place, thing) in things)
                    {
                        if (path == "" || place == path || place.StartsWith(path + ".", StringComparison.Ordinal))
                        {
                            result[Combine(name, place[path.Length..].TrimStart('.'))] = thing;
                        }
                    }
                }

                return result;
            default:
                return things;
        }
    }

    /// <summary>The values that a projection creates, with their places. When it doesn't create a row, there is one, at "".</summary>
    public static IEnumerable<(string Name, Expression Value)> GetValues(LambdaExpression projection)
    {
        return Get("", projection.Body);

        static IEnumerable<(string Name, Expression Value)> Get(string name, Expression value)
            => value is NewExpression { Members: { } members } row
                ? row.Arguments.SelectMany((a, i) => Get(Combine(name, members[i].Name), a))
                : [(name, value)];
    }

    private static string Combine(string first, string rest)
        => first == "" ? rest : rest == "" ? first : first + "." + rest;

    private static string? GetPath(Expression value, ParameterExpression element)
        => value == element ? ""
            : value is MemberExpression { Expression: { } instance, Member.Name: var name } && GetPath(instance, element) is { } path
                ? Combine(path, name)
                : null;
}
