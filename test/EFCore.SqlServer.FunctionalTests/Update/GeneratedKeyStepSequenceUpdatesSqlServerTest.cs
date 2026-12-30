// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

public class GeneratedKeyStepSequenceUpdatesSqlServerTest(NonSharedFixture fixture) : GeneratedKeyStepSequenceUpdatesTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqlServerTestStoreFactory.Instance;

    protected override int MaxSteps
        => 2;

    // An identity column doesn't accept a given key
    protected override void Configure(ModelBuilder modelBuilder)
    {
        base.Configure(modelBuilder);
        modelBuilder.UseKeySequences();
    }
}
