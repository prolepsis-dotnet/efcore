// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

public class FailedSaveGraphSqlServerTest(NonSharedFixture fixture) : FailedSaveGraphTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqlServerTestStoreFactory.Instance;

    // Savepoints are not used with MARS, which the test store otherwise turns on at random
    protected override TestStore CreateTestStore()
        => SqlServerTestStore.Create(NonSharedStoreName, multipleActiveResultSets: false);

    protected override string? GetKnownError(string test, Shape shape, Retry? retry)
        => base.GetKnownError(test, shape, retry)
            ?? (test, shape) switch
            {
                (nameof(Insert_graph_after_failed_save), Shape.OwnedJson or Shape.OwnedJsonCollection)
                    when WithoutDetectingChanges(retry) => "Actual:   \"A -\"",
                (nameof(Update_graph_after_failed_save), Shape.OwnedJsonCollection)
                    when WithoutDetectingChanges(retry) => "State of 'Address': Deleted",
                _ => null
            };
}
