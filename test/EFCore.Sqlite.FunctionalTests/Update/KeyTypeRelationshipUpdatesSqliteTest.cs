// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

public class KeyTypeRelationshipUpdatesSqliteTest(NonSharedFixture fixture) : KeyTypeRelationshipUpdatesTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqliteTestStoreFactory.Instance;

    protected override string CaseInsensitiveCollation
        => "NOCASE";

    protected override string ForeignKeyViolation
        => "FOREIGN KEY constraint failed";
}
