// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

public class AdHocIssuesUpdatesSqliteTest(NonSharedFixture fixture) : AdHocIssuesUpdatesRelationalTestBase(fixture)
{
    public override Task Changed_list_in_owned_JSON_type_configured_with_Property_can_be_read_back()
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#299", "Invalid token type: 'String'",
            () => base.Changed_list_in_owned_JSON_type_configured_with_Property_can_be_read_back());

    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqliteTestStoreFactory.Instance;
}
