// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

public class KeyChangeRelationshipUpdatesSqlServerTest(NonSharedFixture fixture) : KeyChangeRelationshipUpdatesTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqlServerTestStoreFactory.Instance;

    protected override string NewGuidSql
        => "NEWID()";

    protected override void ConfigureProviderWarnings(DbContextOptionsBuilder builder)
        => builder.ConfigureWarnings(w => w.Log(SqlServerEventId.DecimalTypeKeyWarning));
}
