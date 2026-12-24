// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.EntityFrameworkCore.TestModels.BasicTypesModel;

namespace Microsoft.EntityFrameworkCore.Query.Translations;

public abstract class EnumTranslationsTestBase<TFixture>(TFixture fixture) : QueryTestBase<TFixture>(fixture)
    where TFixture : BasicTypesQueryFixtureBase, new()
{
    #region Equality

    [Fact]
    public virtual Task Equality_to_constant()
        => AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.Enum == BasicEnum.One));

    [Fact]
    public virtual Task Equality_to_parameter()
    {
        var basicEnum = BasicEnum.One;

        return AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.Enum == basicEnum));
    }

    [Fact]
    public virtual Task Equality_nullable_enum_to_constant()
        => AssertQuery(ss => ss.Set<NullableBasicTypesEntity>().Where(b => b.Enum == BasicEnum.One));

    [Fact]
    public virtual Task Equality_nullable_enum_to_parameter()
    {
        var basicEnum = BasicEnum.One;

        return AssertQuery(ss => ss.Set<NullableBasicTypesEntity>().Where(b => b.Enum == basicEnum));
    }

    [Fact]
    public virtual Task Equality_nullable_enum_to_null_constant()
        => AssertQuery(ss => ss.Set<NullableBasicTypesEntity>().Where(b => b.Enum == null));

    [Fact]
    public virtual Task Equality_nullable_enum_to_null_parameter()
    {
        BasicEnum? basicEnum = null;

        return AssertQuery(ss => ss.Set<NullableBasicTypesEntity>().Where(b => b.Enum == basicEnum));
    }

    [Fact]
    public virtual Task Equality_nullable_enum_to_nullable_parameter()
    {
        BasicEnum? basicEnum = BasicEnum.One;

        return AssertQuery(ss => ss.Set<NullableBasicTypesEntity>().Where(b => b.Enum == basicEnum));
    }

    #endregion Equality

    #region Combined comparisons of one column

    [Fact]
    public virtual Task Equality_and_inline_Contains()
        => AssertQuery(ss => ss.Set<BasicTypesEntity>()
            .Where(b => b.Enum == BasicEnum.Two && new[] { BasicEnum.Two, BasicEnum.Three }.Contains(b.Enum)));

    [Fact]
    public virtual Task Equality_and_Equals()
        => AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.Enum == BasicEnum.Two && b.Enum.Equals(BasicEnum.Two)));

    [Fact]
    public virtual Task Equality_and_Equals_in_separate_Where_calls()
        => AssertQuery(ss => ss.Set<BasicTypesEntity>()
            .Where(b => b.Enum == BasicEnum.Two)
            .Where(b => b.Enum.Equals(BasicEnum.Two)));

    [Fact]
    public virtual Task Inequality_or_negated_inline_Contains()
        => AssertQuery(ss => ss.Set<BasicTypesEntity>()
            .Where(b => b.Enum != BasicEnum.Two || !new[] { BasicEnum.Two, BasicEnum.Three }.Contains(b.Enum)));

    [Fact]
    public virtual Task Equality_or_inline_Contains()
        => AssertQuery(ss => ss.Set<BasicTypesEntity>()
            .Where(b => b.Enum == BasicEnum.Two || new[] { BasicEnum.Two, BasicEnum.Three }.Contains(b.Enum)));

    [Fact]
    public virtual Task Inequality_and_negated_inline_Contains()
        => AssertQuery(ss => ss.Set<BasicTypesEntity>()
            .Where(b => b.Enum != BasicEnum.Two && !new[] { BasicEnum.Two, BasicEnum.Three }.Contains(b.Enum)));

    [Fact]
    public virtual Task Equality_and_inline_Contains_without_common_values()
        => AssertQuery(
            ss => ss.Set<BasicTypesEntity>()
                .Where(b => b.Enum == BasicEnum.One && new[] { BasicEnum.Two, BasicEnum.Three }.Contains(b.Enum)),
            assertEmpty: true);

    [Fact]
    public virtual Task Equality_and_inline_Contains_of_nullable_enum()
        => AssertQuery(ss => ss.Set<NullableBasicTypesEntity>()
            .Where(b => b.Enum == BasicEnum.Two && new BasicEnum?[] { BasicEnum.Two, null }.Contains(b.Enum)));

    [Fact]
    public virtual Task Equality_to_null_and_inline_Contains_of_nullable_enum()
        => AssertQuery(ss => ss.Set<NullableBasicTypesEntity>()
            .Where(b => b.Enum == null && new BasicEnum?[] { BasicEnum.Two, null }.Contains(b.Enum)));

    [Fact]
    public virtual Task Equality_and_inline_Contains_of_enum_cast_to_int()
        => AssertQuery(ss => ss.Set<BasicTypesEntity>()
            .Where(b => b.Enum == BasicEnum.Two && new[] { 1, 2 }.Contains((int)b.Enum)));

    #endregion Combined comparisons of one column

    [Fact]
    public virtual async Task Bitwise_and_enum_constant()
    {
        await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(g => (g.FlagsEnum & BasicFlagsEnum.One) > 0));

        await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(g => (g.FlagsEnum & BasicFlagsEnum.One) == BasicFlagsEnum.One));
    }

    [Fact]
    public virtual async Task Bitwise_and_integral_constant()
    {
        await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(g => ((int)g.FlagsEnum & 8) == 8));

        await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(g => ((long)g.FlagsEnum & 8L) == 8L));

        await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(g => ((short)g.FlagsEnum & 8) == 8));
    }

    [Fact]
    public virtual Task Bitwise_and_nullable_enum_with_constant()
        => AssertQuery(ss => ss.Set<NullableBasicTypesEntity>().Where(w => (w.FlagsEnum & BasicFlagsEnum.Eight) > 0));

    [Fact]
    public virtual Task Where_bitwise_and_nullable_enum_with_null_constant()
        => AssertQuery(
#pragma warning disable CS0458 // The result of the expression is always 'null'
            ss => ss.Set<NullableBasicTypesEntity>().Where(w => (w.FlagsEnum & null) > 0),
#pragma warning restore CS0458 // The result of the expression is always 'null'
            assertEmpty: true);

    [Fact]
    public virtual Task Where_bitwise_and_nullable_enum_with_non_nullable_parameter()
    {
        var flagsEnum = BasicFlagsEnum.Eight;

        return AssertQuery(ss => ss.Set<NullableBasicTypesEntity>().Where(w => (w.FlagsEnum & flagsEnum) > 0));
    }

    [Fact]
    public virtual async Task Where_bitwise_and_nullable_enum_with_nullable_parameter()
    {
        BasicFlagsEnum? flagsEnum = BasicFlagsEnum.Eight;

        await AssertQuery(ss => ss.Set<NullableBasicTypesEntity>().Where(w => (w.FlagsEnum & flagsEnum) > 0));

        flagsEnum = null;

        await AssertQuery(
            ss => ss.Set<NullableBasicTypesEntity>().Where(w => (w.FlagsEnum & flagsEnum) > 0),
            assertEmpty: true);
    }

    [Fact]
    public virtual Task Bitwise_or()
        => AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(g => (g.FlagsEnum | BasicFlagsEnum.Eight) > 0));

    [Fact]
    public virtual Task Bitwise_projects_values_in_select()
        => AssertFirst(ss => ss.Set<BasicTypesEntity>()
            .Where(g => (g.FlagsEnum & BasicFlagsEnum.Eight) == BasicFlagsEnum.Eight)
            .Select(b => new
            {
                BitwiseTrue = (b.FlagsEnum & BasicFlagsEnum.Eight) == BasicFlagsEnum.Eight,
                // ReSharper disable once NonConstantEqualityExpressionHasConstantResult
                BitwiseFalse = (b.FlagsEnum & BasicFlagsEnum.Eight) == BasicFlagsEnum.Four,
                BitwiseValue = b.FlagsEnum & BasicFlagsEnum.Eight
            }));

    [Fact]
    public virtual async Task HasFlag()
    {
        // Constant
        await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.FlagsEnum.HasFlag(BasicFlagsEnum.Eight)));

        // Expression
        await AssertQuery(
            ss => ss.Set<BasicTypesEntity>().Where(b => b.FlagsEnum.HasFlag(BasicFlagsEnum.Eight | BasicFlagsEnum.Four)),
            assertEmpty: true);

        // Casting
        await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.FlagsEnum.HasFlag((BasicFlagsEnum)8)));

        // Casting to nullable
        await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.FlagsEnum.HasFlag((BasicFlagsEnum?)8)));

        // QuerySource
        await AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => BasicFlagsEnum.Eight.HasFlag(b.FlagsEnum)));

        // Project out
        await AssertFirst(ss => ss.Set<BasicTypesEntity>()
            .Where(b => b.FlagsEnum.HasFlag(BasicFlagsEnum.Eight))
            .Select(b => new
            {
                hasFlagTrue = b.FlagsEnum.HasFlag(BasicFlagsEnum.Eight),
                hasFlagFalse = b.FlagsEnum.HasFlag(BasicFlagsEnum.Four)
            }));
    }

    [Fact]
    public virtual Task HasFlag_with_non_nullable_parameter()
    {
        var flagsEnum = BasicFlagsEnum.Eight;

        return AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.FlagsEnum.HasFlag(flagsEnum)));
    }

    [Fact]
    public virtual Task HasFlag_with_nullable_parameter()
    {
        BasicFlagsEnum? flagsEnum = BasicFlagsEnum.Eight;

        return AssertQuery(ss => ss.Set<BasicTypesEntity>().Where(b => b.FlagsEnum.HasFlag(flagsEnum)));
    }

    protected BasicTypesContext CreateContext()
        => Fixture.CreateContext();

    protected virtual void ClearLog()
    {
    }
}
