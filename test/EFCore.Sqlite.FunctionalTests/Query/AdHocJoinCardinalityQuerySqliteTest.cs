// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Query;

public class AdHocJoinCardinalityQuerySqliteTest(NonSharedFixture fixture) : AdHocJoinCardinalityQueryRelationalTestBase(fixture)
{
    protected override string BinaryCollation
        => "BINARY";

    protected override string CaseInsensitiveCollation
        => "NOCASE";

    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqliteTestStoreFactory.Instance;
}
