// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

public class KeyChangeRelationshipUpdatesSqliteTest(NonSharedFixture fixture) : KeyChangeRelationshipUpdatesTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqliteTestStoreFactory.Instance;

    protected override string NewGuidSql
        => "hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-4' || substr(hex(randomblob(2)), 2) || '-A' "
            + "|| substr(hex(randomblob(2)), 2) || '-' || hex(randomblob(6))";

    // SQLite compares the two columns after converting to the type of the key
    protected override bool ConstraintAllowsOtherTypes
        => true;
}
