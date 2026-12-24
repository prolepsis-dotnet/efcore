// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.BulkUpdates;

public class NonSharedModelBulkUpdatesSqlServerTest(NonSharedFixture fixture) : NonSharedModelBulkUpdatesRelationalTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqlServerTestStoreFactory.Instance;

    [Fact]
    public virtual void Check_all_tests_overridden()
        => TestHelpers.AssertAllMethodsOverridden(GetType());

    public override async Task Delete_aggregate_root_when_eager_loaded_owned_collection(bool async)
    {
        await base.Delete_aggregate_root_when_eager_loaded_owned_collection(async);

        AssertSql(
            """
SET NOCOUNT OFF;
DELETE FROM [o]
FROM [Owner] AS [o]
""");
    }

    public override async Task Delete_with_owned_collection_and_non_natively_translatable_query(bool async)
    {
        await base.Delete_with_owned_collection_and_non_natively_translatable_query(async);

        AssertSql(
            """
@p='1'

SET NOCOUNT OFF;
DELETE FROM [o]
FROM [Owner] AS [o]
WHERE [o].[Id] IN (
    SELECT [o0].[Id]
    FROM [Owner] AS [o0]
    ORDER BY [o0].[Title]
    OFFSET @p ROWS
)
""");
    }

    public override async Task Delete_aggregate_root_when_table_sharing_with_owned(bool async)
    {
        await base.Delete_aggregate_root_when_table_sharing_with_owned(async);

        AssertSql(
            """
SET NOCOUNT OFF;
DELETE FROM [o]
FROM [Owner] AS [o]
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
@p='SomeValue' (Size = 4000)

SET NOCOUNT OFF;
UPDATE [o0]
SET [o0].[Value] = @p
FROM [Owner] AS [o]
INNER JOIN [OwnedCollection] AS [o0] ON [o].[Id] = [o0].[OwnerId]
""");
    }

    public override async Task Update_non_owned_property_on_entity_with_owned(bool async)
    {
        await base.Update_non_owned_property_on_entity_with_owned(async);

        AssertSql(
            """
@p='SomeValue' (Size = 4000)

SET NOCOUNT OFF;
UPDATE [o]
SET [o].[Title] = @p
FROM [Owner] AS [o]
""");
    }

    public override async Task Update_non_owned_property_on_entity_with_owned2(bool async)
    {
        await base.Update_non_owned_property_on_entity_with_owned2(async);

        AssertSql(
            """
SET NOCOUNT OFF;
UPDATE [o]
SET [o].[Title] = ISNULL([o].[Title], N'') + N'_Suffix'
FROM [Owner] AS [o]
""");
    }

    public override async Task Update_non_owned_property_on_entity_with_owned_in_join(bool async)
    {
        await base.Update_non_owned_property_on_entity_with_owned_in_join(async);

        AssertSql(
            """
@p='NewValue' (Size = 4000)

SET NOCOUNT OFF;
UPDATE [o]
SET [o].[Title] = @p
FROM [Owner] AS [o]
INNER JOIN [Owner] AS [o0] ON [o].[Id] = [o0].[Id]
""");
    }

    public override async Task Update_owned_and_non_owned_properties_with_table_sharing(bool async)
    {
        await base.Update_owned_and_non_owned_properties_with_table_sharing(async);

        AssertSql(
            """
SET NOCOUNT OFF;
UPDATE [o]
SET [o].[Title] = COALESCE(CONVERT(varchar(11), [o].[OwnedReference_Number]), ''),
    [o].[OwnedReference_Number] = CAST(LEN([o].[Title]) AS int)
FROM [Owner] AS [o]
""");
    }

    public override async Task Update_main_table_in_entity_with_entity_splitting(bool async)
    {
        await base.Update_main_table_in_entity_with_entity_splitting(async);

        AssertSql(
            """
SET NOCOUNT OFF;
UPDATE [b]
SET [b].[CreationTimestamp] = '2020-01-01T00:00:00.0000000'
FROM [Blogs] AS [b]
""");
    }

    public override async Task Update_non_main_table_in_entity_with_entity_splitting(bool async)
    {
        await base.Update_non_main_table_in_entity_with_entity_splitting(async);

        AssertSql(
            """
SET NOCOUNT OFF;
UPDATE [b0]
SET [b0].[Title] = CONVERT(varchar(11), [b0].[Rating]),
    [b0].[Rating] = CAST(LEN([b0].[Title]) AS int)
FROM [Blogs] AS [b]
INNER JOIN [BlogsPart1] AS [b0] ON [b].[Id] = [b0].[Id]
""");
    }

    public override async Task Delete_entity_with_auto_include(bool async)
    {
        await base.Delete_entity_with_auto_include(async);

        AssertSql(
            """
SET NOCOUNT OFF;
DELETE FROM [c]
FROM [Context30572_Principal] AS [c]
""");
    }

    public override async Task Delete_predicate_based_on_optional_navigation(bool async)
    {
        await base.Delete_predicate_based_on_optional_navigation(async);

        AssertSql(
            """
SET NOCOUNT OFF;
DELETE FROM [p]
FROM [Posts] AS [p]
LEFT JOIN [Blogs] AS [b] ON [p].[BlogId] = [b].[Id]
WHERE [b].[Title] LIKE N'Arthur%'
""");
    }

    public override async Task Update_with_alias_uniquification_in_setter_subquery(bool async)
    {
        await base.Update_with_alias_uniquification_in_setter_subquery(async);

        AssertSql(
            """
SET NOCOUNT OFF;
UPDATE [o]
SET [o].[Total] = (
    SELECT ISNULL(SUM([o0].[Amount]), 0)
    FROM [OrderProduct] AS [o0]
    WHERE [o].[Id] = [o0].[OrderId])
FROM [Orders] AS [o]
WHERE [o].[Id] = 1
""");
    }

    public override async Task Delete_with_view_mapping(bool async)
    {
        await base.Delete_with_view_mapping(async);

        AssertSql(
            """
SET NOCOUNT OFF;
DELETE FROM [b]
FROM [Blogs] AS [b]
""");
    }

    public override async Task Update_with_view_mapping(bool async)
    {
        await base.Update_with_view_mapping(async);

        AssertSql(
            """
@p='Updated' (Size = 4000)

SET NOCOUNT OFF;
UPDATE [b]
SET [b].[Data] = @p
FROM [Blogs] AS [b]
""");
    }

    public override async Task Update_complex_type_with_view_mapping(bool async)
    {
        await base.Update_complex_type_with_view_mapping(async);

        AssertSql(
            """
@complex_type_p_Prop1='3' (Nullable = true)
@complex_type_p_Prop2='4' (Nullable = true)

SET NOCOUNT OFF;
UPDATE [b]
SET [b].[ComplexThing_Prop1] = @complex_type_p_Prop1,
    [b].[ComplexThing_Prop2] = @complex_type_p_Prop2
FROM [Blogs] AS [b]
""");
    }

    public override async Task Update_complex_type_property_with_view_mapping(bool async)
    {
        await base.Update_complex_type_property_with_view_mapping(async);

        AssertSql(
            """
@p='6'

SET NOCOUNT OFF;
UPDATE [b]
SET [b].[ComplexThing_Prop1] = @p
FROM [Blogs] AS [b]
""");
    }

    public override async Task Update_with_join_on_nullable_key(bool async)
    {
        await base.Update_with_join_on_nullable_key(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 4000)

SET NOCOUNT OFF;
UPDATE [b]
SET [b].[Name] = @p
FROM [Blogs] AS [b]
INNER JOIN [Posts] AS [p] ON [b].[OwnerId] = [p].[AuthorId]
""");
    }

    public override async Task Update_with_join_on_nullable_key_and_setter_from_other_table(bool async)
    {
        await base.Update_with_join_on_nullable_key_and_setter_from_other_table(async);

        AssertExecuteUpdateSql(
            """
SET NOCOUNT OFF;
UPDATE [b]
SET [b].[Name] = [p].[Title]
FROM [Blogs] AS [b]
INNER JOIN [Posts] AS [p] ON [b].[OwnerId] = [p].[AuthorId]
""");
    }

    public override async Task Update_with_join_on_nullable_key_when_target_is_inner(bool async)
    {
        await base.Update_with_join_on_nullable_key_when_target_is_inner(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 4000)

SET NOCOUNT OFF;
UPDATE [b]
SET [b].[Name] = @p
FROM [Posts] AS [p]
INNER JOIN [Blogs] AS [b] ON [p].[AuthorId] = [b].[OwnerId]
""");
    }

    public override async Task Update_with_two_joins_on_nullable_key(bool async)
    {
        await base.Update_with_two_joins_on_nullable_key(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 4000)

SET NOCOUNT OFF;
UPDATE [b]
SET [b].[Name] = @p
FROM [Blogs] AS [b]
INNER JOIN [Posts] AS [p] ON [b].[OwnerId] = [p].[AuthorId]
INNER JOIN [Posts] AS [p0] ON [b].[Lang] = [p0].[Lang]
""");
    }

    public override async Task Update_with_join_to_subquery_on_nullable_key(bool async)
    {
        await base.Update_with_join_to_subquery_on_nullable_key(async);

        AssertExecuteUpdateSql(
            """
@p1='New' (Size = 4000)
@p='3'

SET NOCOUNT OFF;
UPDATE [b]
SET [b].[Name] = @p1
FROM [Blogs] AS [b]
INNER JOIN (
    SELECT TOP(@p) [p].[AuthorId]
    FROM [Posts] AS [p]
    ORDER BY [p].[Id]
) AS [p0] ON [b].[OwnerId] = [p0].[AuthorId]
""");
    }

    public override async Task Update_with_join_and_left_join_on_nullable_keys(bool async)
    {
        await base.Update_with_join_and_left_join_on_nullable_keys(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 4000)

SET NOCOUNT OFF;
UPDATE [b]
SET [b].[Name] = @p
FROM [Blogs] AS [b]
INNER JOIN [Posts] AS [p] ON [b].[OwnerId] = [p].[AuthorId]
LEFT JOIN [Posts] AS [p0] ON [p].[Lang] = [p0].[Lang]
""");
    }

    public override async Task Update_with_join_on_nullable_key_and_equality_on_nullable_columns_in_Where(bool async)
    {
        await base.Update_with_join_on_nullable_key_and_equality_on_nullable_columns_in_Where(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 4000)

SET NOCOUNT OFF;
UPDATE [b]
SET [b].[Name] = @p
FROM [Blogs] AS [b]
INNER JOIN [Posts] AS [p] ON [b].[OwnerId] = [p].[AuthorId]
WHERE [b].[Lang] = [p].[Lang] OR ([b].[Lang] IS NULL AND [p].[Lang] IS NULL)
""");
    }

    public override async Task Update_with_left_join_on_nullable_key(bool async)
    {
        await base.Update_with_left_join_on_nullable_key(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 4000)

SET NOCOUNT OFF;
UPDATE [b]
SET [b].[Name] = @p
FROM [Blogs] AS [b]
LEFT JOIN [Posts] AS [p] ON [b].[OwnerId] = [p].[AuthorId]
WHERE [p].[Id] IS NOT NULL
""");
    }

    public override async Task Update_with_join_on_anonymous_nullable_key(bool async)
    {
        await base.Update_with_join_on_anonymous_nullable_key(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 4000)

SET NOCOUNT OFF;
UPDATE [b]
SET [b].[Name] = @p
FROM [Blogs] AS [b]
INNER JOIN [Posts] AS [p] ON [b].[OwnerId] = [p].[AuthorId] OR ([b].[OwnerId] IS NULL AND [p].[AuthorId] IS NULL)
""");
    }

    public override async Task Update_with_join_on_composite_nullable_key(bool async)
    {
        await base.Update_with_join_on_composite_nullable_key(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 4000)

SET NOCOUNT OFF;
UPDATE [b]
SET [b].[Name] = @p
FROM [Blogs] AS [b]
INNER JOIN [Posts] AS [p] ON ([b].[OwnerId] = [p].[AuthorId] OR ([b].[OwnerId] IS NULL AND [p].[AuthorId] IS NULL)) AND ([b].[Lang] = [p].[Lang] OR ([b].[Lang] IS NULL AND [p].[Lang] IS NULL))
""");
    }

    public override async Task Update_with_join_on_composite_key_with_one_nullable_part(bool async)
    {
        await base.Update_with_join_on_composite_key_with_one_nullable_part(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 4000)

SET NOCOUNT OFF;
UPDATE [b]
SET [b].[Name] = @p
FROM [Blogs] AS [b]
INNER JOIN [Posts] AS [p] ON ([b].[OwnerId] = [p].[AuthorId] OR ([b].[OwnerId] IS NULL AND [p].[AuthorId] IS NULL)) AND [b].[Id] = [p].[Id]
""");
    }

    public override async Task Update_with_cross_join_and_equality_on_nullable_columns(bool async)
    {
        await base.Update_with_cross_join_and_equality_on_nullable_columns(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 4000)

SET NOCOUNT OFF;
UPDATE [b]
SET [b].[Name] = @p
FROM [Blogs] AS [b]
CROSS JOIN [Posts] AS [p]
WHERE [b].[OwnerId] = [p].[AuthorId] OR ([b].[OwnerId] IS NULL AND [p].[AuthorId] IS NULL)
""");
    }

    public override async Task Update_with_SelectMany_filtered_by_equality_on_nullable_columns_updates_rows_returned_by_query(bool async)
    {
        await base.Update_with_SelectMany_filtered_by_equality_on_nullable_columns_updates_rows_returned_by_query(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 4000)

SET NOCOUNT OFF;
UPDATE [b]
SET [b].[Name] = @p
FROM [Blogs] AS [b]
INNER JOIN [Posts] AS [p] ON [b].[OwnerId] = [p].[AuthorId]
""");
    }

    public override async Task Delete_with_join_on_nullable_key(bool async)
    {
        await base.Delete_with_join_on_nullable_key(async);

        AssertExecuteUpdateSql(
            """
SET NOCOUNT OFF;
DELETE FROM [b]
FROM [Blogs] AS [b]
INNER JOIN [Posts] AS [p] ON [b].[OwnerId] = [p].[AuthorId]
""");
    }

    public override async Task Update_with_join_on_anonymous_nullable_key_using_relational_nulls(bool async)
    {
        await base.Update_with_join_on_anonymous_nullable_key_using_relational_nulls(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 4000)

SET NOCOUNT OFF;
UPDATE [b]
SET [b].[Name] = @p
FROM [Blogs] AS [b]
INNER JOIN [Posts] AS [p] ON [b].[OwnerId] = [p].[AuthorId]
""");
    }

    public override async Task Update_with_two_joins_on_anonymous_nullable_keys_and_OR_in_Where(bool async)
    {
        await base.Update_with_two_joins_on_anonymous_nullable_keys_and_OR_in_Where(async);

        AssertExecuteUpdateSql(
            """
@p='New' (Size = 4000)

SET NOCOUNT OFF;
UPDATE [b]
SET [b].[Name] = @p
FROM [Blogs] AS [b]
INNER JOIN [Posts] AS [p] ON [b].[OwnerId] = [p].[AuthorId] OR ([b].[OwnerId] IS NULL AND [p].[AuthorId] IS NULL)
INNER JOIN [Posts] AS [p0] ON [b].[Lang] = [p0].[Lang] OR ([b].[Lang] IS NULL AND [p0].[Lang] IS NULL)
WHERE [b].[Id] = 2 OR [b].[OwnerId] = 30
""");
    }

    public override async Task Update_with_unused_join_to_required_principal_and_uncorrelated_left_join(bool async)
    {
        await base.Update_with_unused_join_to_required_principal_and_uncorrelated_left_join(async);

        AssertExecuteUpdateSql(
            """
@value='10' (Nullable = true)

SET NOCOUNT OFF;
UPDATE [p]
SET [p].[Title] = ISNULL([s].[Name], N'New')
FROM [Posts] AS [p]
LEFT JOIN [Settings] AS [s] ON @value = [s].[Value]
""");
    }

    public override async Task Update_main_table_in_entity_with_entity_splitting_and_uncorrelated_left_join(bool async)
    {
        await base.Update_main_table_in_entity_with_entity_splitting_and_uncorrelated_left_join(async);

        AssertSql(
            """
@title='SomeOwner' (Size = 4000)

SET NOCOUNT OFF;
UPDATE [b]
SET [b].[CreationTimestamp] = '2020-01-01T00:00:00.0000000'
FROM [Blogs] AS [b]
LEFT JOIN [Owner] AS [o] ON @title = [o].[Title]
""");
    }

    private void AssertSql(params string[] expected)
        => TestSqlLoggerFactory.AssertBaseline(expected);

    private void AssertExecuteUpdateSql(params string[] expected)
        => TestSqlLoggerFactory.AssertBaseline(expected, forUpdate: true);
}
