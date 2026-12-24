// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Query.Translations.Operators;

public class ComparisonOperatorTranslationsCosmosTest : ComparisonOperatorTranslationsTestBase<BasicTypesQueryCosmosFixture>
{
    public ComparisonOperatorTranslationsCosmosTest(BasicTypesQueryCosmosFixture fixture, ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        Fixture.TestSqlLoggerFactory.Clear();
        Fixture.TestSqlLoggerFactory.SetTestOutputHelper(testOutputHelper);
    }

    public override async Task Equal()
    {
        await base.Equal();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE (c["Int"] = 8)
""");
    }

    public override async Task NotEqual()
    {
        await base.NotEqual();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE (c["Int"] != 8)
""");
    }

    public override async Task Equal_and_inline_Contains_of_short()
    {
        await base.Equal_and_inline_Contains_of_short();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE ((c["Short"] = 8) AND c["Short"] IN (8, 9))
""");
    }

    public override async Task Equal_and_inline_Contains_of_byte()
    {
        await base.Equal_and_inline_Contains_of_byte();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE ((c["Byte"] = 8) AND c["Byte"] IN (8, 9))
""");
    }

    public override async Task Equal_and_inline_Contains_with_parameter()
    {
        await base.Equal_and_inline_Contains_with_parameter();

        AssertSql(
            """
@eight='8'

SELECT VALUE c
FROM root c
WHERE ((c["Int"] = 8) AND c["Int"] IN (@eight, 9))
""");
    }

    public override async Task Equal_and_inline_Contains_with_parameter_and_common_constant()
    {
        await base.Equal_and_inline_Contains_with_parameter_and_common_constant();

        AssertSql(
            """
@nine='9'

SELECT VALUE c
FROM root c
WHERE ((c["Int"] = 8) AND c["Int"] IN (@nine, 8))
""");
    }

    public override async Task Equal_and_inline_Contains_with_column()
    {
        await base.Equal_and_inline_Contains_with_column();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE ((c["Int"] = 8) AND c["Int"] IN (c["Short"], 9))
""");
    }

    public override async Task NotEqual_or_negated_inline_Contains_with_parameter()
    {
        await base.NotEqual_or_negated_inline_Contains_with_parameter();

        AssertSql(
            """
@eight='8'

SELECT VALUE c
FROM root c
WHERE ((c["Int"] != 8) OR c["Int"] NOT IN (@eight, 9))
""");
    }

    public override async Task GreaterThan()
    {
        await base.GreaterThan();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE (c["Int"] > 8)
""");
    }

    public override async Task GreaterThanOrEqual()
    {
        await base.GreaterThanOrEqual();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE (c["Int"] >= 8)
""");
    }

    public override async Task LessThan()
    {
        await base.LessThan();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE (c["Int"] < 8)
""");
    }

    public override async Task LessThanOrEqual()
    {
        await base.LessThanOrEqual();

        AssertSql(
            """
SELECT VALUE c
FROM root c
WHERE (c["Int"] <= 8)
""");
    }

    [Fact]
    public virtual void Check_all_tests_overridden()
        => TestHelpers.AssertAllMethodsOverridden(GetType());

    private void AssertSql(params string[] expected)
        => Fixture.TestSqlLoggerFactory.AssertBaseline(expected);
}
