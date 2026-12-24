// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.BulkUpdates;

public class NonSharedModelBulkUpdatesSqliteTest(NonSharedFixture fixture) : NonSharedModelBulkUpdatesRelationalTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqliteTestStoreFactory.Instance;

    [Fact]
    public virtual void Check_all_tests_overridden()
        => TestHelpers.AssertAllMethodsOverridden(GetType());

    public override async Task Delete_aggregate_root_when_eager_loaded_owned_collection(bool async)
    {
        await base.Delete_aggregate_root_when_eager_loaded_owned_collection(async);

        AssertSql(
            """
DELETE FROM "Owner" AS "o"
""");
    }

    public override async Task Delete_with_owned_collection_and_non_natively_translatable_query(bool async)
    {
        await base.Delete_with_owned_collection_and_non_natively_translatable_query(async);

        AssertSql(
            """
@p='1'

DELETE FROM "Owner" AS "o"
WHERE "o"."Id" IN (
    SELECT "o0"."Id"
    FROM "Owner" AS "o0"
    ORDER BY "o0"."Title"
    LIMIT -1 OFFSET @p
)
""");
    }

    public override async Task Delete_aggregate_root_when_table_sharing_with_owned(bool async)
    {
        await base.Delete_aggregate_root_when_table_sharing_with_owned(async);

        AssertSql(
            """
DELETE FROM "Owner" AS "o"
""");
    }

    public override async Task Delete_aggregate_root_when_table_sharing_with_non_owned_throws(bool async)
    {
        await base.Delete_aggregate_root_when_table_sharing_with_non_owned_throws(async);

        AssertSql();
    }

    public override async Task Replace_ColumnExpression_in_column_setter(bool async)
    {
        await base.Replace_ColumnExpression_in_column_setter(async);

        AssertSql(
            """
@p='SomeValue' (Size = 9)

UPDATE "OwnedCollection" AS "o0"
SET "Value" = @p
FROM "Owner" AS "o"
WHERE "o"."Id" = "o0"."OwnerId"
""");
    }

    public override async Task Update_non_owned_property_on_entity_with_owned(bool async)
    {
        await base.Update_non_owned_property_on_entity_with_owned(async);

        AssertSql(
            """
@p='SomeValue' (Size = 9)

UPDATE "Owner" AS "o"
SET "Title" = @p
""");
    }

    public override async Task Update_non_owned_property_on_entity_with_owned2(bool async)
    {
        await base.Update_non_owned_property_on_entity_with_owned2(async);

        AssertSql(
            """
UPDATE "Owner" AS "o"
SET "Title" = COALESCE("o"."Title", '') || '_Suffix'
""");
    }

    public override async Task Update_non_owned_property_on_entity_with_owned_in_join(bool async)
    {
        await base.Update_non_owned_property_on_entity_with_owned_in_join(async);

        AssertSql(
            """
@p='NewValue' (Size = 8)

UPDATE "Owner" AS "o"
SET "Title" = @p
FROM "Owner" AS "o0"
WHERE "o"."Id" = "o0"."Id"
""");
    }

    public override async Task Update_owned_and_non_owned_properties_with_table_sharing(bool async)
    {
        await base.Update_owned_and_non_owned_properties_with_table_sharing(async);

        AssertSql(
            """
UPDATE "Owner" AS "o"
SET "Title" = COALESCE(CAST("o"."OwnedReference_Number" AS TEXT), ''),
    "OwnedReference_Number" = length("o"."Title")
""");
    }

    public override async Task Update_main_table_in_entity_with_entity_splitting(bool async)
    {
        await base.Update_main_table_in_entity_with_entity_splitting(async);

        AssertSql(
            """
UPDATE "Blogs" AS "b"
SET "CreationTimestamp" = '2020-01-01 00:00:00'
FROM "BlogsPart1" AS "b0"
WHERE "b"."Id" = "b0"."Id"
""");
    }

    public override async Task Update_non_main_table_in_entity_with_entity_splitting(bool async)
    {
        await base.Update_non_main_table_in_entity_with_entity_splitting(async);

        AssertSql(
            """
UPDATE "BlogsPart1" AS "b0"
SET "Title" = CAST("b0"."Rating" AS TEXT),
    "Rating" = length("b0"."Title")
FROM "Blogs" AS "b"
WHERE "b"."Id" = "b0"."Id"
""");
    }

    public override async Task Delete_entity_with_auto_include(bool async)
    {
        await base.Delete_entity_with_auto_include(async);

        AssertSql(
            """
DELETE FROM "Context30572_Principal" AS "c"
WHERE "c"."Id" IN (
    SELECT "c0"."Id"
    FROM "Context30572_Principal" AS "c0"
)
""");
    }

    public override async Task Delete_predicate_based_on_optional_navigation(bool async)
    {
        await base.Delete_predicate_based_on_optional_navigation(async);

        AssertSql(
            """
DELETE FROM "Posts" AS "p"
WHERE "p"."Id" IN (
    SELECT "p0"."Id"
    FROM "Posts" AS "p0"
    LEFT JOIN "Blogs" AS "b" ON "p0"."BlogId" = "b"."Id"
    WHERE "b"."Title" LIKE 'Arthur%'
)
""");
    }

    public override async Task Update_with_alias_uniquification_in_setter_subquery(bool async)
    {
        await base.Update_with_alias_uniquification_in_setter_subquery(async);

        AssertSql(
            """
UPDATE "Orders" AS "o"
SET "Total" = (
    SELECT COALESCE(SUM("o0"."Amount"), 0)
    FROM "OrderProduct" AS "o0"
    WHERE "o"."Id" = "o0"."OrderId")
WHERE "o"."Id" = 1
""");
    }

    public override async Task Delete_with_view_mapping(bool async)
    {
        await base.Delete_with_view_mapping(async);

        AssertSql(
            """
DELETE FROM "Blogs" AS "b"
""");
    }

    public override async Task Update_with_view_mapping(bool async)
    {
        await base.Update_with_view_mapping(async);

        AssertSql(
            """
@p='Updated' (Size = 7)

UPDATE "Blogs" AS "b"
SET "Data" = @p
""");
    }

    public override async Task Update_complex_type_with_view_mapping(bool async)
    {
        await base.Update_complex_type_with_view_mapping(async);

        AssertSql(
            """
@complex_type_p_Prop1='3' (Nullable = true)
@complex_type_p_Prop2='4' (Nullable = true)

UPDATE "Blogs" AS "b"
SET "ComplexThing_Prop1" = @complex_type_p_Prop1,
    "ComplexThing_Prop2" = @complex_type_p_Prop2
""");
    }

    public override async Task Update_complex_type_property_with_view_mapping(bool async)
    {
        await base.Update_complex_type_property_with_view_mapping(async);

        AssertSql(
            """
@p='6'

UPDATE "Blogs" AS "b"
SET "ComplexThing_Prop1" = @p
""");
    }

    protected override DbContextOptionsBuilder AddNonSharedOptions(DbContextOptionsBuilder builder)
        => base.AddNonSharedOptions(builder).ConfigureWarnings(wcb => wcb.Log(SqliteEventId.CompositeKeyWithValueGeneration));

    public override async Task Update_with_join_on_nullable_key(bool async)
    {
        await base.Update_with_join_on_nullable_key(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 3)

UPDATE "Blogs" AS "b"
SET "Name" = @p
FROM "Posts" AS "p"
WHERE "b"."OwnerId" = "p"."AuthorId"
""");
    }

    public override async Task Update_with_join_on_nullable_key_and_setter_from_other_table(bool async)
    {
        await base.Update_with_join_on_nullable_key_and_setter_from_other_table(async);

        AssertExecuteUpdateSql(
            """
UPDATE "Blogs" AS "b"
SET "Name" = "p"."Title"
FROM "Posts" AS "p"
WHERE "b"."OwnerId" = "p"."AuthorId"
""");
    }

    public override async Task Update_with_join_on_nullable_key_when_target_is_inner(bool async)
    {
        await base.Update_with_join_on_nullable_key_when_target_is_inner(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 3)

UPDATE "Blogs" AS "b"
SET "Name" = @p
FROM "Posts" AS "p"
WHERE "p"."AuthorId" = "b"."OwnerId"
""");
    }

    public override async Task Update_with_two_joins_on_nullable_key(bool async)
    {
        await base.Update_with_two_joins_on_nullable_key(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 3)

UPDATE "Blogs" AS "b"
SET "Name" = @p
FROM "Posts" AS "p"
CROSS JOIN "Posts" AS "p0"
WHERE "b"."OwnerId" = "p"."AuthorId" AND "b"."Lang" = "p0"."Lang"
""");
    }

    public override async Task Update_with_join_to_subquery_on_nullable_key(bool async)
    {
        await base.Update_with_join_to_subquery_on_nullable_key(async);

        AssertExecuteUpdateSql(
            """
@p1='New' (Size = 3)
@p='3'

UPDATE "Blogs" AS "b"
SET "Name" = @p1
FROM (
    SELECT "p"."AuthorId"
    FROM "Posts" AS "p"
    ORDER BY "p"."Id"
    LIMIT @p
) AS "p0"
WHERE "b"."OwnerId" = "p0"."AuthorId"
""");
    }

    public override async Task Update_with_join_and_left_join_on_nullable_keys(bool async)
    {
        await base.Update_with_join_and_left_join_on_nullable_keys(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 3)

UPDATE "Blogs" AS "b"
SET "Name" = @p
FROM "Posts" AS "p"
LEFT JOIN "Posts" AS "p0" ON "p"."Lang" = "p0"."Lang"
WHERE "b"."OwnerId" = "p"."AuthorId"
""");
    }

    public override async Task Update_with_join_on_nullable_key_and_equality_on_nullable_columns_in_Where(bool async)
    {
        await base.Update_with_join_on_nullable_key_and_equality_on_nullable_columns_in_Where(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 3)

UPDATE "Blogs" AS "b"
SET "Name" = @p
FROM "Posts" AS "p"
WHERE ("b"."Lang" = "p"."Lang" OR ("b"."Lang" IS NULL AND "p"."Lang" IS NULL)) AND "b"."OwnerId" = "p"."AuthorId"
""");
    }

    public override async Task Update_with_left_join_on_nullable_key(bool async)
    {
        await base.Update_with_left_join_on_nullable_key(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 3)

UPDATE "Blogs" AS "b0"
SET "Name" = @p
FROM (
    SELECT "b"."Id"
    FROM "Blogs" AS "b"
    LEFT JOIN "Posts" AS "p" ON "b"."OwnerId" = "p"."AuthorId"
    WHERE "p"."Id" IS NOT NULL
) AS "s"
WHERE "b0"."Id" = "s"."Id"
""");
    }

    public override async Task Update_with_join_on_anonymous_nullable_key(bool async)
    {
        await base.Update_with_join_on_anonymous_nullable_key(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 3)

UPDATE "Blogs" AS "b"
SET "Name" = @p
FROM "Posts" AS "p"
WHERE "b"."OwnerId" = "p"."AuthorId" OR ("b"."OwnerId" IS NULL AND "p"."AuthorId" IS NULL)
""");
    }

    public override async Task Update_with_join_on_composite_nullable_key(bool async)
    {
        await base.Update_with_join_on_composite_nullable_key(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 3)

UPDATE "Blogs" AS "b"
SET "Name" = @p
FROM "Posts" AS "p"
WHERE ("b"."OwnerId" = "p"."AuthorId" OR ("b"."OwnerId" IS NULL AND "p"."AuthorId" IS NULL)) AND ("b"."Lang" = "p"."Lang" OR ("b"."Lang" IS NULL AND "p"."Lang" IS NULL))
""");
    }

    public override async Task Update_with_join_on_composite_key_with_one_nullable_part(bool async)
    {
        await base.Update_with_join_on_composite_key_with_one_nullable_part(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 3)

UPDATE "Blogs" AS "b"
SET "Name" = @p
FROM "Posts" AS "p"
WHERE ("b"."OwnerId" = "p"."AuthorId" OR ("b"."OwnerId" IS NULL AND "p"."AuthorId" IS NULL)) AND "b"."Id" = "p"."Id"
""");
    }

    public override async Task Update_with_cross_join_and_equality_on_nullable_columns(bool async)
    {
        await base.Update_with_cross_join_and_equality_on_nullable_columns(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 3)

UPDATE "Blogs" AS "b"
SET "Name" = @p
FROM "Posts" AS "p"
WHERE "b"."OwnerId" = "p"."AuthorId" OR ("b"."OwnerId" IS NULL AND "p"."AuthorId" IS NULL)
""");
    }

    public override async Task Update_with_SelectMany_filtered_by_equality_on_nullable_columns_updates_rows_returned_by_query(bool async)
    {
        await base.Update_with_SelectMany_filtered_by_equality_on_nullable_columns_updates_rows_returned_by_query(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 3)

UPDATE "Blogs" AS "b"
SET "Name" = @p
FROM "Posts" AS "p"
WHERE "b"."OwnerId" = "p"."AuthorId"
""");
    }

    public override async Task Delete_with_join_on_nullable_key(bool async)
    {
        await base.Delete_with_join_on_nullable_key(async);

        AssertExecuteUpdateSql(
            """
DELETE FROM "Blogs" AS "b"
WHERE "b"."Id" IN (
    SELECT "b0"."Id"
    FROM "Blogs" AS "b0"
    INNER JOIN "Posts" AS "p" ON "b0"."OwnerId" = "p"."AuthorId"
)
""");
    }

    public override async Task Update_with_join_on_anonymous_nullable_key_using_relational_nulls(bool async)
    {
        await base.Update_with_join_on_anonymous_nullable_key_using_relational_nulls(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 3)

UPDATE "Blogs" AS "b"
SET "Name" = @p
FROM "Posts" AS "p"
WHERE "b"."OwnerId" = "p"."AuthorId"
""");
    }

    public override async Task Update_with_two_joins_on_anonymous_nullable_keys_and_OR_in_Where(bool async)
    {
        await base.Update_with_two_joins_on_anonymous_nullable_keys_and_OR_in_Where(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 3)

UPDATE "Blogs" AS "b"
SET "Name" = @p
FROM "Posts" AS "p"
CROSS JOIN "Posts" AS "p0"
WHERE ("b"."Id" = 2 OR "b"."OwnerId" = 30) AND ("b"."OwnerId" = "p"."AuthorId" OR ("b"."OwnerId" IS NULL AND "p"."AuthorId" IS NULL)) AND ("b"."Lang" = "p0"."Lang" OR ("b"."Lang" IS NULL AND "p0"."Lang" IS NULL))
""");
    }

    public override async Task Update_with_unused_join_to_required_principal_and_uncorrelated_left_join(bool async)
    {
        await base.Update_with_unused_join_to_required_principal_and_uncorrelated_left_join(async);

        AssertExecuteUpdateSql(
            """
@value='10' (Nullable = true)

UPDATE "Posts" AS "p"
SET "Title" = COALESCE("s"."Name", 'New')
FROM "Blogs" AS "b"
LEFT JOIN "Settings" AS "s" ON @value = "s"."Value"
WHERE "p"."BlogId" = "b"."Id"
""");
    }

    public override async Task Update_main_table_in_entity_with_entity_splitting_and_uncorrelated_left_join(bool async)
    {
        await base.Update_main_table_in_entity_with_entity_splitting_and_uncorrelated_left_join(async);

        AssertSql(
            """
@title='SomeOwner' (Size = 9)

UPDATE "Blogs" AS "b"
SET "CreationTimestamp" = '2020-01-01 00:00:00'
FROM "BlogsPart1" AS "b0"
LEFT JOIN "Owner" AS "o" ON @title = "o"."Title"
WHERE "b"."Id" = "b0"."Id"
""");
    }

    private void AssertSql(params string[] expected)
        => TestSqlLoggerFactory.AssertBaseline(expected);

    private void AssertExecuteUpdateSql(params string[] expected)
        => TestSqlLoggerFactory.AssertBaseline(expected, forUpdate: true);
}
