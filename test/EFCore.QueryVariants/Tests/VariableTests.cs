// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;
using System.Text.RegularExpressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class VariableTests
{
    private static readonly IReadOnlyList<string> Generated
        = Generator.Generate("WhereContainsVariable", 500).Select(v => CSharpPrinter.Print(v.Body)).ToList();

    [Fact]
    public void Shared_and_equal_variables_are_different_variants()
    {
        var (p0, p1) = (Expressions.Variable(1, typeof(int)), Expressions.Variable(1, typeof(int)));
        var shared = Where(p0, p0);
        var equal = Where(p0, p1);

        Assert.Equal("var p0 = 1;\ndb.Tickets.Where(t => t.Id == p0 || t.Priority == p0)", CSharpPrinter.Print(shared));
        Assert.NotEqual(Generator.GetId(shared), Generator.GetId(equal));
        Assert.Contains(Generated, text => Regex.IsMatch(text, @"^var p0 = \d;\n.*\bp0\b.*\bp0\b", RegexOptions.Multiline));

        static Expression Where(Expression first, Expression second)
            => TestDatabase.Where(
                t => Expression.OrElse(
                    Expression.Equal(Expression.Property(t, "Id"), first), Expression.Equal(Expression.Property(t, "Priority"), second))).Body;
    }

    public static TheoryData<ListKind, int, bool> Lists
        => [.. from kind in Enum.GetValues<ListKind>()
               from count in new[] { 0, 1, 2, 3, 2500 }
               from withNull in new[] { false, true }
               select (kind, count, withNull)];

    [Theory, MemberData(nameof(Lists))]
    public void List_kinds_run(ListKind kind, int count, bool withNull)
    {
        using var database = new TestDatabase();
        var ints = Expressions.ListVariable(kind, Enumerable.Range(0, count).ToArray());
        var values = Enumerable.Range(0, count).Select(i => (int?)i).ToArray();
        if (withNull)
        {
            values = count < 2500 ? [.. values, null] : values;
        }

        var nullableInts = Expressions.ListVariable(kind, values);

        AssertOk(database.RunWhere(t => Expressions.Contains(ints, Expression.Property(t, "Priority"))));
        AssertOk(database.RunWhere(t => Expressions.Contains(nullableInts, Expression.Property(t, "Score"))));
        AssertOk(database.RunWhere(t => Expression.Not(Expressions.Contains(nullableInts, Expression.Property(t, "Score")))));
    }

    [Fact]
    public void Long_list_is_printed_short()
    {
        Assert.Equal("var p0 = Enumerable.Range(0, 2500).ToArray();", Declare(ListKind.Array, Enumerable.Range(0, 2500).ToArray()));
        Assert.Equal(
            "var p0 = Enumerable.Range(0, 2500).Select(i => (int?)i).ToList();",
            Declare(ListKind.List, Enumerable.Range(0, 2500).Select(i => (int?)i).ToArray()));
    }

    [Fact]
    public void List_kinds_are_printed_with_their_type()
    {
        Assert.Equal("var p0 = new int[] { 1, 2 };", Declare(ListKind.Array, new[] { 1, 2 }));
        Assert.Equal("var p0 = new int[] { 1, 2 }.ToList();", Declare(ListKind.List, new[] { 1, 2 }));
        Assert.Equal("var p0 = new int[] { 1, 2 }.Select(i => i);", Declare(ListKind.Enumerable, new[] { 1, 2 }));
        Assert.Equal("var p0 = new int[] { 1, 2 }.ToImmutableArray();", Declare(ListKind.ImmutableArray, new[] { 1, 2 }));
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Condition_on_a_variable(bool value)
    {
        using var database = new TestDatabase();
        var variable = Expressions.Variable(value, typeof(bool));

        AssertOk(database.RunWhere(t => Expression.OrElse(variable, Expression.Property(t, "IsOpen"))));
        AssertOk(
            database.RunWhere(
                t => Expression.Condition(variable, Expression.Property(t, "IsOpen"), Expression.Not(Expression.Property(t, "IsOpen")))));
    }

    [Theory, InlineData(null), InlineData("bob")]
    public void Optional_condition(string? value)
    {
        using var database = new TestDatabase();
        var variable = Expressions.Variable(value, typeof(string));
        var line = database.RunWhere(
            t => Expression.OrElse(
                Expression.Equal(variable, Expression.Constant(null, typeof(string))),
                Expression.Equal(Expression.Property(t, "Title"), variable)));

        AssertOk(line);
        Assert.StartsWith(value == null ? "string p0 = null;\n" : "var p0 = \"bob\";\n", line.CSharp);
        Assert.EndsWith("db.Tickets.Where(t => p0 == null || t.Title == p0)", line.CSharp);
    }

    [Fact]
    public void Constant_and_parameter_markers()
    {
        using var database = new TestDatabase();
        var variable = Expressions.Variable(2, typeof(int));
        var asConstant = Run(Call(nameof(Values.AsConstant), variable));
        var asParameter = Run(Call(nameof(Values.AsParameter), Expression.Constant(2)));

        AssertOk(asConstant);
        AssertOk(asParameter);
        Assert.Equal(asConstant.Result, asParameter.Result);
        Assert.Contains("\"Priority\" = 2", asConstant.Sql);
        Assert.Contains("\"Priority\" = @", asParameter.Sql);
        Assert.Equal("var p0 = 2;\ndb.Tickets.Where(t => t.Priority == EF.Constant(p0))", asConstant.CSharp);
        Assert.Equal("db.Tickets.Where(t => t.Priority == EF.Parameter(2))", asParameter.CSharp);

        RunLine Run(Expression value)
            => database.RunWhere(t => Expression.Equal(Expression.Property(t, "Priority"), value));

        static Expression Call(string method, Expression value)
            => Expression.Call(typeof(Values), method, [value.Type], value);
    }

    [Theory,
     InlineData(@"p0 = new \w+\??\[\] \{[^}]*\};"), InlineData(@"\.ToList\(\);"), InlineData(@"\.Select\(i => i\);"),
     InlineData(@"\.ToImmutableArray\(\);"), // the kinds
     InlineData(@"\{  \}"), InlineData(@"= new \w+\??\[\] \{ [^,}]+ \}"), InlineData(@"= new \w+\??\[\] \{ [^,}]+, [^,}]+ \}"),
     InlineData(@"= new \w+\??\[\] \{ [^,}]+, [^,}]+, [^,}]+ \}"), InlineData(@"Range\(0, 2500\)"), // the counts
     InlineData(@"= new \w+\??\[\] \{[^}]*null[^}]*\}"),
     InlineData(@"\.Contains\([^)]*\?"), InlineData(@"p\d\.Any\(\w+ => "), InlineData(@"EF\.Constant\(p"), InlineData(@"EF\.Parameter\("),
     InlineData(@"p\d == null \|\| "),
     InlineData(@"new int\??\[\] \{ [^}]*\bp\d[^}]*\}\.Contains\("), InlineData(@"new int\??\[\] \{ [^}]*\b[a-z]\d*\.[^}]*\}\.Contains\(")]
    public void Every_list_shape_is_generated(string pattern)
    {
        var count = Generated.Count(text => Regex.IsMatch(text, pattern));
        Assert.True(count >= 5, $"{pattern}: {count}");
    }

    private static string Declare(ListKind kind, Array values)
        => CSharpPrinter.Print(
            TestDatabase.Where(
                t => Expressions.Contains(
                    Expressions.ListVariable(kind, values),
                    Expression.Property(t, values is int[] ? "Priority" : "Score"))).Body).Split('\n')[0];

    private static void AssertOk(RunLine line)
        => Assert.True(line.Outcome == Outcome.Ok, $"{line.Outcome}: {line.CSharp}\n{line.Error}\nexpected {line.Expected}\nactual {line.Result}");
}
