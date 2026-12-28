// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class GeneratorTests
{
    // The builds run in processes of their own, and each has other hash codes for strings.
    [Fact]
    public void Immutable_set_of_strings_has_the_same_order_in_every_process()
    {
        var list = Expressions.ListVariable(ListKind.ImmutableHashSet, new[] { "one", "two", "three", "four", "five", "six", "seven", "eight" });

        Assert.Equal(
            "var p0 = new string[] { \"one\", \"six\", \"two\", \"five\", \"four\", \"eight\", \"seven\", \"three\" }.ToImmutableHashSet();\np0",
            CSharpPrinter.Print(list));
    }

    public static TheoryData<string> SeedNames
        => new(Seeds.All.Keys);

    private static readonly Dictionary<string, IReadOnlyList<Variant>> Variants
        = Seeds.All.Keys.ToDictionary(name => name, name => Generator.Generate(name, 500));

    [Fact]
    public void Generation_is_repeatable()
    {
        var again = Generator.Generate("Issue40074", 300);

        Assert.Equal(300, again.Count);
        Assert.Equal(Variants["Issue40074"].Take(300).Select(v => (v.Id, v.Body.ToString())), again.Select(v => (v.Id, v.Body.ToString())));
        Assert.Equal(Seeds.All["Issue40074"].Body.ToString(), again[0].Body.ToString());
        Assert.Empty(again[0].Mutations);
        Assert.Equal(300, again.Select(v => v.Id).Distinct().Count());
    }

    [Theory, MemberData(nameof(SeedNames))]
    public void Half_of_the_variants_stay_close_to_the_starting_query(string seed)
    {
        var steps = QueryChain.Parse(Seeds.All[seed].Body).Steps.Count;

        Assert.InRange(Variants[seed].Count(v => QueryChain.Parse(v.Body).Steps.Count == steps), 200, 400);
    }

    // The more ways there are to change a query, the more they get in the way of the bugs that need only a small change.
    [Fact]
    public void Simple_bug_is_found_more_than_once()
    {
        using var database = new TestDatabase();

        // Our issue 73.
        var wrong = Generator.Generate("WhereEnum", 1000).Where(
                v => !v.Mutations.Contains("join") && Regex.IsMatch(CSharpPrinter.Print(v.Body), @"\.Channel\b.*\.Channel\b"))
            .Count(v => database.Run(v.Body, v.Root).Outcome == Outcome.Wrong);

        Assert.True(wrong >= 3, $"{wrong}");
    }

    [Fact]
    public void Unknown_seed_lists_the_known_ones()
        => Assert.Contains("WhereEnum", Assert.Throws<ArgumentException>(() => Generator.Generate("Nope", 1)).Message);

    [Fact]
    public void Every_mutator_is_used()
    {
        var counts = Variants.Values.SelectMany(v => v).SelectMany(v => v.Mutations).CountBy(name => name).ToDictionary();

        Assert.All(Mutators.All, mutator => Assert.True(counts.GetValueOrDefault(mutator.Name) >= 5, mutator.Name));
    }

    [Theory, MemberData(nameof(SeedNames))]
    public void Results_do_not_depend_on_the_order_of_the_rows(string seed)
    {
        var graph = Data.Graph(ModelKind.Plain);
        var reversed = Data.Graph(ModelKind.Plain);
        reversed.Tickets.Reverse();
        foreach (var type in HelpDesk.OtherTypes)
        {
            ArrayList.Adapter(reversed.All(type)).Reverse();
        }

        Assert.All(
            Variants[seed],
            v => Assert.Equal(
                InMemory.Run(v.Body, v.Root, graph).Select(Describe).Order(StringComparer.Ordinal),
                InMemory.Run(v.Body, v.Root, reversed).Select(Describe).Order(StringComparer.Ordinal)));

        static string Describe(object? item)
            => Executor.Format(item);
    }

    [Theory,
     InlineData(@"SelectMany\(\w+ => [\w.]+, "), InlineData(@"SelectMany\(\w+ => [\w.]+\.DefaultIfEmpty\(\)"),
     InlineData(@"SelectMany\(\w+ => db\."), InlineData(@"\.Where\([^,]*\.DefaultIfEmpty\(\), \("),
     InlineData(@"SelectMany\([^,]*\.Select\(\w+ => [^,]*\)\.DefaultIfEmpty\(\), \("), InlineData(@"\.Join\(db"), InlineData(@"\.Join\(p\d"),
     InlineData(@"\.LeftJoin\("), InlineData(@"\.GroupJoin\("), InlineData(@"Join\(db.*Join\(db"), InlineData(@"SelectMany\(.*GroupBy\("),
     InlineData(@"GroupBy\(\w+ => .*\.Select\(\w+ => new \{.*\w+\.\w+\(\w+ => \w+\.B\.")]
    public void Every_join_is_generated(string pattern)
    {
        var count = Variants.Where(v => v.Key.Contains("Join") || v.Key.Contains("Many")).SelectMany(v => v.Value)
            .Count(v => Regex.IsMatch(CSharpPrinter.Print(v.Body), pattern));

        Assert.True(count >= 5, $"{pattern}: {count}");
    }

    [Theory, MemberData(nameof(SeedNames))]
    public void First_of_a_group_is_always_taken_by_id(string seed)
        => Assert.All(Variants[seed], v => new NestedOrderingChecker().Visit(v.Body));

    [Theory, MemberData(nameof(SeedNames))]
    public void Values_that_can_be_null_are_never_compared_by_size(string seed)
        => Assert.All(Variants[seed], v => new SizeComparisonChecker().Visit(v.Body));

    [Theory, InlineData(" == "), InlineData(".Equals("), InlineData("new [] {"), InlineData(@"@\[")]
    public void Enum_equality_takes_every_form(string form)
        => Assert.True(
            Variants["WhereEnum"].Count(v => Regex.IsMatch(v.Body.ToString(), form.Replace("new [] {", @"new \[\] \{").Replace(".Equals(", @"\.Equals\(")))
            >= 5);

    [Fact]
    public void Distinct_groups_are_not_generated()
        => Assert.DoesNotContain(
            Variants.Values.SelectMany(v => v),
            v => QueryChain.Parse(v.Body) is var chain
                && chain.Steps.Where((s, i) => s.Method == "Distinct" && Expressions.IsGrouping(chain.ElementTypes[i])).Any());

    [Fact]
    public void Comparisons_of_one_member_are_combined()
        => Assert.Contains(
            Variants["WhereEnum"],
            v => Regex.IsMatch(v.Body.ToString(), @"\(Convert\(t\.Channel, Int32\) == 2\) AndAlso new \[\] \{[^}]*\}\.Contains\(t\.Channel\)"));

    private sealed class NestedOrderingChecker : ExpressionVisitor
    {
        private int _depth;

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            _depth++;
            base.VisitLambda(node);
            _depth--;
            return node;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (_depth > 0 && node.Method.Name.StartsWith("OrderBy"))
            {
                Assert.Equal(nameof(Ticket.Id), Assert.IsAssignableFrom<MemberExpression>(Expected.Unquote(node.Arguments[1]).Body).Member.Name);
            }

            return base.VisitMethodCall(node);
        }
    }

    private sealed class SizeComparisonChecker : ExpressionVisitor
    {
        protected override Expression VisitBinary(BinaryExpression node)
        {
            if (node.NodeType is ExpressionType.LessThan or ExpressionType.LessThanOrEqual
                or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual)
            {
                Assert.False(CanBeNull(node.Left) || CanBeNull(node.Right), node.ToString());
            }

            return base.VisitBinary(node);
        }

        private static bool CanBeNull(Expression expression)
            => expression switch
            {
                { Type: var type } when Nullable.GetUnderlyingType(type) != null || !type.IsValueType => true,
                // An array that is there has a length.
                UnaryExpression { NodeType: ExpressionType.ArrayLength, Operand: MemberExpression array }
                    => array.Expression is MemberExpression owner && IsOptional(owner),
                UnaryExpression unary => CanBeNull(unary.Operand),
                ConditionalExpression conditional => CanBeNull(conditional.IfTrue) || CanBeNull(conditional.IfFalse),
                MemberExpression { Expression: MemberExpression parent } => IsOptional(parent),
                _ => false
            };

        private static bool IsOptional(MemberExpression reference)
            => HelpDesk.IsEntity(reference.Type)
                && (reference.Member.DeclaringType is { IsGenericType: true } row
                    ? row.GetGenericTypeDefinition() == typeof(OptionalRow<,>) && reference.Member.Name == "B"
                        : new NullabilityInfoContext().Create((PropertyInfo)reference.Member).ReadState == NullabilityState.Nullable
                    || reference.Expression is MemberExpression parent && IsOptional(parent));
    }
}
