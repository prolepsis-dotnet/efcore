// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

public class OwnedJsonShapesUpdatesSqliteTest(NonSharedFixture fixture) : OwnedJsonShapesUpdatesTestBase(fixture)
{
    // A number above long.MaxValue is sent as a negative number, and null as a change of a bool isn't expected.
    public override Task Change_only_one_value(string name)
        => name switch
        {
            nameof(AllValues.ULong) or nameof(AllValues.NullableULong)
                => KnownFailure.Run(
                    "dotnet/efcore#36689",
                    "Failed: reference 18446744073709551615: FormatException; element 18446744073709551615: FormatException; "
                    + "reference 9223372036854775808: FormatException; element 9223372036854775808: FormatException.",
                    () => base.Change_only_one_value(name)),
            nameof(AllValues.ULongEnum) or nameof(AllValues.NullableULongEnum)
                => KnownFailure.Run(
                    "dotnet/efcore#36689", "Failed: reference ULongEnum.Max: FormatException; element ULongEnum.Max: FormatException.",
                    () => base.Change_only_one_value(name)),
            nameof(AllValues.NullableBool) or nameof(AllValues.NullableTextAsBool)
                => KnownFailure.Run(
                    "dotnet/efcore#37411",
                    "Failed: reference null: UnreachableException; element null: UnreachableException; reference null: UnreachableException; "
                    + "element null: UnreachableException.",
                    () => base.Change_only_one_value(name)),
            _ => base.Change_only_one_value(name)
        };

    public override Task Json_property_name_with_special_characters(string name)
        => name switch
        {
            "with.dot" or "a[0]" => KnownFailure.Run(
                "prolepsis-dotnet/efcore#226",
                "{ Text: '1' }, ] Name: 'r' Number: 0 }", () => base.Json_property_name_with_special_characters(name)),
            "it's" => KnownFailure.Run(
                "prolepsis-dotnet/efcore#226",
                "SQLite Error 1: 'near \"s\": syntax error'", () => base.Json_property_name_with_special_characters(name)),
            _ => base.Json_property_name_with_special_characters(name)
        };

    public override Task Json_name_of_nested_collection_with_special_characters(string name)
        => name switch
        {
            "with.dot" or "a[0]" => KnownFailure.Run(
                "prolepsis-dotnet/efcore#226",
                "Leaf { Text: '1' }, ] Name: 'r'", () => base.Json_name_of_nested_collection_with_special_characters(name)),
            "it's" => KnownFailure.Run(
                "prolepsis-dotnet/efcore#226", "SQLite Error 1: 'near \"s\": syntax error'",
                () => base.Json_name_of_nested_collection_with_special_characters(name)),
            _ => base.Json_name_of_nested_collection_with_special_characters(name)
        };

    public override Task Remove_first_nested_element_then_change_the_next_one(bool fromQuery)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#520", "'b-1' }, Leaf { Text: 'b-2' }, Leaf { Text: 'cha",
            () => base.Remove_first_nested_element_then_change_the_next_one(fromQuery));

    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqliteTestStoreFactory.Instance;
}
