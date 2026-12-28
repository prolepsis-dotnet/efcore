// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>Finds out in which way a result is wrong. The results are texts, as in <see cref="RunLine" />.</summary>
public static class ResultRows
{
    private const string Delimiters = @"\s""{}\[\]()<>,=";

    private static readonly Regex Token = new($@"\G(?:""[^""]*""|[^{Delimiters}]+|.)", RegexOptions.Singleline);

    /// <summary>
    ///     Whether rows with the same entity became fewer rows, or got each other's lists, and nothing else is wrong. Without entities of this
    ///     type in the rows, it can be any value that is at the same place in every row.
    /// </summary>
    public static bool AreMerged(string? expected, string? actual, string entity)
    {
        var (expectedRows, actualRows) = (Rows(expected), Rows(actual));
        if (expectedRows.Concat(actualRows).Any(r => r.Values.Any(IsEntity)))
        {
            return AreMergedBy(r => Name(r.Values.FirstOrDefault(IsEntity) ?? ""));
        }

        var places = expectedRows.Concat(actualRows).Select(r => r.Values.Count).DefaultIfEmpty().Min();
        return Enumerable.Range(0, places).Any(place => AreMergedBy(r => r.Values[place]));

        static List<(string Text, List<string> Values)> Rows(string? result)
            => Split(result ?? "", ' ').Select(r => (r, Values(r).ToList())).ToList();

        bool IsEntity(string value)
            => value.StartsWith(entity + "#", StringComparison.Ordinal);

        // Without what is written after the entity: wrong values, and what is loaded.
        static string Name(string value)
            => Regex.Match(value, @"^\w+#\d+").Value;

        bool AreMergedBy(Func<(string Text, List<string> Values), string> getKey)
        {
            var (all, returned) = (expectedRows.ToLookup(getKey, r => r.Text), actualRows.ToLookup(getKey, r => r.Text));
            var isMerged = false;
            foreach (var rows in all)
            {
                var others = Without(returned[rows.Key], rows);
                if (others.Count == 0 && returned[rows.Key].Count() == rows.Count())
                {
                    continue;
                }

                if (rows.Count() == 1
                    || returned[rows.Key].Count() is var count && (count == 0 || count > rows.Count())
                    || others.Any(r => !r.Contains('[')))
                {
                    return false;
                }

                isMerged = true;
            }

            return isMerged && returned.All(rows => all.Contains(rows.Key));
        }
    }

    /// <summary>
    ///     Whether the rows are the expected ones, except that in some, a part that matches the first pattern became one that matches the
    ///     second. The order of the rows doesn't matter.
    /// </summary>
    public static bool DifferOnlyIn(string? expected, string? actual, Difference difference)
    {
        var (expectedRows, actualRows) = (Split(expected ?? "", ' '), Split(actual ?? "", ' '));
        var wrong = Without(actualRows, expectedRows);
        if (expectedRows.Count != actualRows.Count || wrong.Count == 0)
        {
            return false;
        }

        var missing = Without(expectedRows, actualRows);
        var (before, after) = (Part(difference.Expected), Part(difference.Actual));
        return wrong.All(row => missing.FindIndex(r => Becomes(r, row, before, after)) is >= 0 and var index && RemoveAt(index));

        bool RemoveAt(int index)
        {
            missing.RemoveAt(index);
            return true;
        }

        static Regex Part(string pattern)
            => new($@"\G(?:{pattern})(?![^{Delimiters}])");
    }

    // Reads both rows at the same time. Where they are the same, it can still be the start of a part that differs.
    private static bool Becomes(string expected, string actual, Regex before, Regex after)
    {
        var seen = new HashSet<(int, int)>();
        var next = new Stack<(int, int)>([(0, 0)]);
        while (next.TryPop(out var position))
        {
            var (i, j) = position;
            if (i == expected.Length && j == actual.Length)
            {
                return true;
            }

            if (!seen.Add(position))
            {
                continue;
            }

            if (before.Match(expected, i) is { Success: true } part && after.Match(actual, j) is { Success: true } other)
            {
                next.Push((i + part.Length, j + other.Length));
            }

            if (Token.Match(expected, i) is { Success: true } token && Token.Match(actual, j).Value == token.Value)
            {
                next.Push((i + token.Length, j + token.Length));
            }
        }

        return false;
    }

    /// <summary>Splits a text where the separator isn't inside of brackets or a string.</summary>
    public static IReadOnlyList<string> Split(string text, char separator)
    {
        var parts = new List<string>();
        var (start, depth, isString) = (0, 0, false);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            isString ^= c == '"';
            if (isString)
            {
                continue;
            }

            depth += "{[(<".Contains(c) ? 1 : "}])>".Contains(c) ? -1 : 0;
            if (c == separator && depth == 0)
            {
                parts.Add(text[start..i]);
                start = i + 1;
            }
        }

        return text == "" ? [] : [.. parts, text[start..]];
    }

    // The values of a row, and of the rows in it. An object, which has the names of its members, is one value.
    private static IEnumerable<string> Values(string row)
        => row.StartsWith('{') && !Regex.IsMatch(row, @"^\{\w+=")
            ? Split(row[1..^1], ',').SelectMany(v => Values(v.TrimStart(' ')))
            : [row];

    private static List<string> Without(IEnumerable<string> rows, IEnumerable<string> others)
    {
        var left = rows.ToList();
        foreach (var row in others)
        {
            left.Remove(row);
        }

        return left;
    }
}
