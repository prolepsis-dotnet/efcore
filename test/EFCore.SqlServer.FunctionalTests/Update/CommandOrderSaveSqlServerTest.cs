// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

public class CommandOrderSaveSqlServerTest(NonSharedFixture fixture) : CommandOrderSaveTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqlServerTestStoreFactory.Instance;

    // Savepoints are not used with MARS, which the test store otherwise turns on at random
    protected override TestStore CreateTestStore()
        => SqlServerTestStore.Create(NonSharedStoreName, multipleActiveResultSets: false);
}
