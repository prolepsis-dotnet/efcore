// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class ResultRowsTests
{
    [Theory]
    // Rows of a ticket that is there twice are one row, or have each other's lists.
    [InlineData("Ticket#1 Ticket#1 Ticket#10", "Ticket#1 Ticket#10", true)]
    [InlineData("{Region#1, Ticket#1, [a]} {Region#2, Ticket#1, [a]}", "{Region#1, Ticket#1, [a a]}", true)]
    [InlineData("Ticket#1<Labels=[a]> Ticket#1<Labels=[a]>", "Ticket#1(Notes=[])<Labels=[]> Ticket#1(Notes=[b b])<Labels=[a a]>", true)]
    [InlineData("{1, 7} {1, 8} {2, 7}", "{1, 7} {2, 7}", true)]
    [InlineData("{1, 7} {2, 7}", "{1, 7}", true)]
    // There are no rows, or a ticket is missing.
    [InlineData("Ticket#1 Ticket#1", "", false)]
    [InlineData("Ticket#1 Ticket#1 Ticket#2 Ticket#2", "Ticket#1", false)]
    [InlineData("Ticket#1 Ticket#1 Ticket#2", "Ticket#1", false)]
    [InlineData("{1, 7} {1, 8} {2, 7}", "{1, 7}", false)]
    // Only the region stays.
    [InlineData("{Region#1, Ticket#1} {Region#1, Ticket#2} {Region#2, Ticket#1}", "{Region#1, Ticket#1} {Region#2, Ticket#1}", false)]
    // There are more rows, or other ones.
    [InlineData("Ticket#1 Ticket#1", "Ticket#1 Ticket#1 Ticket#1", false)]
    [InlineData("Ticket#1 Ticket#1", "Ticket#1 Ticket#2", false)]
    [InlineData("{1, 7} {1, 8}", "{1, 9}", false)]
    // What is there once is wrong.
    [InlineData("Ticket#1 Ticket#1 Ticket#2<Labels=[a]>", "Ticket#1 Ticket#2<Labels=[]>", false)]
    [InlineData("Ticket#1 Ticket#1 Ticket#2", "Ticket#1 Ticket#2 Ticket#2", false)]
    // Only the order is wrong, or nothing.
    [InlineData("Ticket#1 Ticket#1 Ticket#2", "Ticket#2 Ticket#1 Ticket#1", false)]
    [InlineData("Ticket#1 Ticket#1", "Ticket#1 Ticket#1", false)]
    [InlineData(null, "Ticket#1", false)]
    public void Merged_rows(string? expected, string actual, bool isMerged)
        => Assert.Equal(isMerged, ResultRows.AreMerged(expected, actual, "Ticket"));

    [Theory]
    [InlineData("{1, null} {2, {X=1}}", "{1, {X=0}} {2, {X=1}}", true)]
    // The rows are sorted by their text, which differs.
    [InlineData("{2, null} {2, {X=1}}", "{2, {X=1}} {2, {X=0}}", true)]
    [InlineData("{1, {Y=null}}", "{1, {Y={X=0}}}", true)]
    // Something else is wrong, alone or too.
    [InlineData("{1, null}", "{2, null}", false)]
    [InlineData("{1, null}", "{2, {X=0}}", false)]
    [InlineData("{1, {X=0}} {2, 3}", "{1, {X=0}} {2, 4}", false)]
    [InlineData("{1, null} {2, null}", "{1, {X=0}}", false)]
    [InlineData("{1, null}", "", false)]
    // The other way around, and only a part of a value.
    [InlineData("{1, {X=0}}", "{1, null}", false)]
    [InlineData("{1, nullable}", "{1, {X=0}able}", false)]
    // Only the order is wrong, or nothing.
    [InlineData("{1, null} {2, {X=0}}", "{2, {X=0}} {1, null}", false)]
    [InlineData("{1, {X=0}}", "{1, {X=0}}", false)]
    [InlineData(null, "{1, {X=0}}", false)]
    public void Difference_in_rows(string? expected, string actual, bool isDifference)
        => Assert.Equal(isDifference, ResultRows.DifferOnlyIn(expected, actual, new(@"null", @"\{X=0\}")));

    [Theory]
    [InlineData("[1 2]", "[]", true)]
    [InlineData("10", "1", true)]
    [InlineData("10", "12", false)]
    public void Difference_can_start_like_what_it_replaces(string expected, string actual, bool isDifference)
        => Assert.Equal(isDifference, ResultRows.DifferOnlyIn(expected, actual, new(@"\[[^\]]*\]|\d+", @"\[\]|1")));

    [Fact]
    public void Text_is_split_outside_of_brackets_and_strings()
        => Assert.Equal(["{1, \"a } b\"}", "A#1<B=[C#2 C#3]>", "x:", "[1 2]"], ResultRows.Split("{1, \"a } b\"} A#1<B=[C#2 C#3]> x: [1 2]", ' '));
}
