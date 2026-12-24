// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.EntityFrameworkCore.TestModels.BasicTypesModel;

namespace Microsoft.EntityFrameworkCore.Query.Translations.Operators;

public abstract class ComparisonOperatorTranslationsTestBase<TFixture>(TFixture fixture) : QueryTestBase<TFixture>(fixture)
    where TFixture : BasicTypesQueryFixtureBase, new()
{
    [Fact]
    public virtual async Task Equal()
        => await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.Int == 8));

    [Fact]
    public virtual async Task NotEqual()
        => await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.Int != 8));

    [Fact]
    public virtual async Task Equal_and_inline_Contains_of_short()
        => await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.Short == 8 && new short[] { 8, 9 }.Contains(b.Short)));

    [Fact]
    public virtual async Task Equal_and_inline_Contains_of_byte()
        => await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.Byte == 8 && new byte[] { 8, 9 }.Contains(b.Byte)));

    [Fact]
    public virtual async Task Equal_and_inline_Contains_with_parameter()
    {
        var eight = 8;

        await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.Int == 8 && new[] { eight, 9 }.Contains(b.Int)));
    }

    [Fact]
    public virtual async Task Equal_and_inline_Contains_with_parameter_and_common_constant()
    {
        var nine = 9;

        await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.Int == 8 && new[] { nine, 8 }.Contains(b.Int)));
    }

    [Fact]
    public virtual async Task Equal_and_inline_Contains_with_column()
        => await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.Int == 8 && new[] { b.Short, 9 }.Contains(b.Int)));

    [Fact]
    public virtual async Task NotEqual_or_negated_inline_Contains_with_parameter()
    {
        var eight = 8;

        await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.Int != 8 || !new[] { eight, 9 }.Contains(b.Int)));
    }

    [Fact]
    public virtual async Task GreaterThan()
        => await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.Int > 8));

    [Fact]
    public virtual async Task GreaterThanOrEqual()
        => await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.Int >= 8));

    [Fact]
    public virtual async Task LessThan()
        => await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.Int < 8));

    [Fact]
    public virtual async Task LessThanOrEqual()
        => await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.Int <= 8));
}
