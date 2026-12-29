// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

public class GeneratedKeyRelationshipUpdatesSqlServerTest(NonSharedFixture fixture) : GeneratedKeyRelationshipUpdatesTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqlServerTestStoreFactory.Instance;

    protected override Type SwapFailure
        => typeof(DbUpdateException);
}
