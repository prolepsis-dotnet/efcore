// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

public class OwnedJsonShapesUpdatesSqlServerTest(NonSharedFixture fixture) : OwnedJsonShapesUpdatesTestBase(fixture)
{
    public override Task Change_only_one_value(string name)
        => name switch
        {
            nameof(AllValues.Double) or nameof(AllValues.NullableDouble)
                => KnownFailure.Run(
                    "prolepsis-dotnet/efcore#498",
                    "Failed: reference 1.7976931348623157E+308: different value; element 1.7976931348623157E+308: different value; "
                    + "reference -1.7976931348623157E+308: different value; element -1.7976931348623157E+308: different value; "
                    + "reference 0.30000000000000004: different value; element 0.30000000000000004: different value.",
                    () => base.Change_only_one_value(name)),
            nameof(AllValues.ULongEnum) or nameof(AllValues.NullableULongEnum)
                => KnownFailure.Run(
                    "prolepsis-dotnet/efcore#499",
                    "Failed: reference ULongEnum.Max: FormatException; element ULongEnum.Max: FormatException.",
                    () => base.Change_only_one_value(name)),
            _ => base.Change_only_one_value(name)
        };

    // JSON_VALUE returns NULL for strings with more than 4000 characters.
    public override Task Change_only_a_long_string(int length)
        => length > 4000
            ? KnownFailure.Run("prolepsis-dotnet/efcore#367", "Name: null Number: 0 }", () => base.Change_only_a_long_string(length))
            : base.Change_only_a_long_string(length);

    public override Task Change_only_a_long_string_with_characters_that_json_escapes(int length)
        => length > 2000
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#367",
                "Leaf: Leaf { Text: null }", () => base.Change_only_a_long_string_with_characters_that_json_escapes(length))
            : base.Change_only_a_long_string_with_characters_that_json_escapes(length);

    public override Task Json_property_name_with_special_characters(string name)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#226", JsonPathError(name), () => base.Json_property_name_with_special_characters(name));

    public override Task Json_name_of_nested_collection_with_special_characters(string name)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#226", JsonPathError(name), () => base.Json_name_of_nested_collection_with_special_characters(name));

    // The names aren't quoted in the JSON path.
    private static string JsonPathError(string name)
        => name switch
        {
            "with.dot" or "a[0]" => "Property cannot be found on the specified JSON path.",
            "it's" => "Incorrect syntax near 's'.",
            _ => "JSON path is not properly formatted. Unexpected character"
        };

    public override Task Change_value_that_is_missing_in_the_stored_document(bool inCollection, bool twoValues)
        => twoValues
            ? base.Change_value_that_is_missing_in_the_stored_document(inCollection, twoValues)
            : KnownFailure.Run(
                "dotnet/efcore#33565", "Property cannot be found on the specified JSON path.",
                () => base.Change_value_that_is_missing_in_the_stored_document(inCollection, twoValues));

    public override Task Add_part_that_is_missing_in_the_stored_document(bool collection)
        => KnownFailure.Run(
            "dotnet/efcore#33565", "Property cannot be found on the specified JSON path.",
            () => base.Add_part_that_is_missing_in_the_stored_document(collection));

    public override Task Remove_first_nested_element_then_change_the_next_one(bool fromQuery)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#520", "Property cannot be found on the specified JSON path.",
            () => base.Remove_first_nested_element_then_change_the_next_one(fromQuery));

    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqlServerTestStoreFactory.Instance;
}
