// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Query.Translations;

public class EnumTranslationsCosmosTest : EnumTranslationsTestBase<BasicTypesQueryCosmosFixture>
{
    public EnumTranslationsCosmosTest(BasicTypesQueryCosmosFixture fixture, ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        Fixture.TestSqlLoggerFactory.Clear();
        Fixture.TestSqlLoggerFactory.SetTestOutputHelper(testOutputHelper);
    }

    #region Equality

    public override async Task Equality_to_constant()
    {
        await base.Equality_to_constant();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE (c["Enum"] = 0)
""");
    }

    public override async Task Equality_to_parameter()
    {
        await base.Equality_to_parameter();

        AssertSql(
            """
@basicEnum='0'

SELECT VALUE c
FROM root c
WHERE (c["Enum"] = @basicEnum)
""");
    }

    public override async Task Equality_nullable_enum_to_constant()
    {
        await base.Equality_nullable_enum_to_constant();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE (c["Enum"] = 0)
""");
    }

    public override async Task Equality_nullable_enum_to_parameter()
    {
        await base.Equality_nullable_enum_to_parameter();

        AssertSql(
            """
@basicEnum='0'

SELECT VALUE c
FROM root c
WHERE (c["Enum"] = @basicEnum)
""");
    }

    public override async Task Equality_nullable_enum_to_null_constant()
    {
        await base.Equality_nullable_enum_to_null_constant();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE (c["Enum"] = null)
""");
    }

    public override async Task Equality_nullable_enum_to_null_parameter()
    {
        await base.Equality_nullable_enum_to_null_parameter();

        AssertSql(
            """
@basicEnum=null

SELECT VALUE c
FROM root c
WHERE (c["Enum"] = @basicEnum)
""");
    }

    public override async Task Equality_nullable_enum_to_nullable_parameter()
    {
        await base.Equality_nullable_enum_to_nullable_parameter();

        AssertSql(
            """
@basicEnum='0'

SELECT VALUE c
FROM root c
WHERE (c["Enum"] = @basicEnum)
""");
    }

    #endregion Equality

    #region Combined comparisons of one column

    public override async Task Equality_and_inline_Contains()
    {
        await base.Equality_and_inline_Contains();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE ((c["Enum"] = 1) AND c["Enum"] IN (1, 2))
""");
    }

    public override async Task Equality_and_Equals()
    {
        await base.Equality_and_Equals();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE ((c["Enum"] = 1) AND (c["Enum"] = 1))
""");
    }

    public override async Task Equality_and_Equals_in_separate_Where_calls()
    {
        await base.Equality_and_Equals_in_separate_Where_calls();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE ((c["Enum"] = 1) AND (c["Enum"] = 1))
""");
    }

    public override async Task Inequality_or_negated_inline_Contains()
    {
        await base.Inequality_or_negated_inline_Contains();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE ((c["Enum"] != 1) OR c["Enum"] NOT IN (1, 2))
""");
    }

    public override async Task Equality_or_inline_Contains()
    {
        await base.Equality_or_inline_Contains();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE ((c["Enum"] = 1) OR c["Enum"] IN (1, 2))
""");
    }

    public override async Task Inequality_and_negated_inline_Contains()
    {
        await base.Inequality_and_negated_inline_Contains();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE ((c["Enum"] != 1) AND c["Enum"] NOT IN (1, 2))
""");
    }

    public override async Task Equality_and_inline_Contains_without_common_values()
    {
        await base.Equality_and_inline_Contains_without_common_values();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE ((c["Enum"] = 0) AND c["Enum"] IN (1, 2))
""");
    }

    public override async Task Equality_and_inline_Contains_of_nullable_enum()
    {
        await base.Equality_and_inline_Contains_of_nullable_enum();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE ((c["Enum"] = 1) AND c["Enum"] IN (1, null))
""");
    }

    public override async Task Equality_to_null_and_inline_Contains_of_nullable_enum()
    {
        await base.Equality_to_null_and_inline_Contains_of_nullable_enum();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE ((c["Enum"] = null) AND c["Enum"] IN (1, null))
""");
    }

    public override async Task Equality_and_inline_Contains_of_enum_cast_to_int()
    {
        await base.Equality_and_inline_Contains_of_enum_cast_to_int();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE ((c["Enum"] = 1) AND c["Enum"] IN (1, 2))
""");
    }

    #endregion Combined comparisons of one column

    public override async Task Bitwise_and_enum_constant()
    {
        await base.Bitwise_and_enum_constant();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE ((c["FlagsEnum"] & 1) > 0)
""",
            //
            """
SELECT VALUE c
FROM root c
WHERE ((c["FlagsEnum"] & 1) = 1)
""");
    }

    public override async Task Bitwise_and_integral_constant()
    {
        await base.Bitwise_and_integral_constant();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE ((c["FlagsEnum"] & 8) = 8)
""",
            //
            """
SELECT VALUE c
FROM root c
WHERE ((c["FlagsEnum"] & 8) = 8)
""",
            //
            """
SELECT VALUE c
FROM root c
WHERE ((c["FlagsEnum"] & 8) = 8)
""");
    }

    public override async Task Bitwise_and_nullable_enum_with_constant()
    {
        await base.Bitwise_and_nullable_enum_with_constant();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE ((c["FlagsEnum"] & 8) > 0)
""");
    }

    public override async Task Where_bitwise_and_nullable_enum_with_null_constant()
    {
        await base.Where_bitwise_and_nullable_enum_with_null_constant();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE ((c["FlagsEnum"] & null) > 0)
""");
    }

    public override async Task Where_bitwise_and_nullable_enum_with_non_nullable_parameter()
    {
        await base.Where_bitwise_and_nullable_enum_with_non_nullable_parameter();

        AssertSql(
            """
@flagsEnum='8'

SELECT VALUE c
FROM root c
WHERE ((c["FlagsEnum"] & @flagsEnum) > 0)
""");
    }

    public override async Task Where_bitwise_and_nullable_enum_with_nullable_parameter()
    {
        await base.Where_bitwise_and_nullable_enum_with_nullable_parameter();

        AssertSql(
            """
@flagsEnum='8'

SELECT VALUE c
FROM root c
WHERE ((c["FlagsEnum"] & @flagsEnum) > 0)
""",
            //
            """
@flagsEnum=null

SELECT VALUE c
FROM root c
WHERE ((c["FlagsEnum"] & @flagsEnum) > 0)
""");
    }

    public override async Task Bitwise_or()
    {
        await base.Bitwise_or();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE ((c["FlagsEnum"] | 8) > 0)
""");
    }

    public override async Task Bitwise_projects_values_in_select()
    {
        await base.Bitwise_projects_values_in_select();

        AssertSql(
            """
SELECT VALUE
{
    "BitwiseTrue" : ((c["FlagsEnum"] & 8) = 8),
    "BitwiseFalse" : ((c["FlagsEnum"] & 8) = 4),
    "BitwiseValue" : (c["FlagsEnum"] & 8)
}
FROM root c
WHERE ((c["FlagsEnum"] & 8) = 8)
OFFSET 0 LIMIT 1
""");
    }

    // #35317
    public override Task HasFlag()
        => AssertTranslationFailed(base.HasFlag);

    // #35317
    public override Task HasFlag_with_non_nullable_parameter()
        => AssertTranslationFailed(base.HasFlag);

    // #35317
    public override Task HasFlag_with_nullable_parameter()
        => AssertTranslationFailed(base.HasFlag);

    [Fact]
    public virtual void Check_all_tests_overridden()
        => TestHelpers.AssertAllMethodsOverridden(GetType());

    private void AssertSql(params string[] expected)
        => Fixture.TestSqlLoggerFactory.AssertBaseline(expected);
}
