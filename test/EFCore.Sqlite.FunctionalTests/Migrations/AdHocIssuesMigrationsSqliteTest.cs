// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

public class AdHocIssuesMigrationsSqliteTest(NonSharedFixture fixture) : AdHocIssuesMigrationsTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqliteTestStoreFactory.Instance;

    protected override TestHelpers TestHelpers
        => SqliteTestHelpers.Instance;
}
