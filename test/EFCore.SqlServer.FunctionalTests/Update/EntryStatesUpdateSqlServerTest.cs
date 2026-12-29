// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

public class EntryStatesUpdateSqlServerTest(NonSharedFixture fixture) : EntryStatesUpdateTestBase(fixture)
{
    protected override object[] GetValues(string type)
        => type switch
        {
            // SQL Server has no infinity
            nameof(Single) => [0f, float.MinValue, float.MaxValue, 0.1f],
            nameof(Double) => [0d, double.MinValue, double.MaxValue, 0.1],
            // The type is 'time'
            nameof(TimeSpan) => [TimeSpan.Zero, TimeSpan.FromTicks(1), TimeSpan.FromDays(1).Subtract(TimeSpan.FromTicks(1))],
            _ => base.GetValues(type)
        };

    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqlServerTestStoreFactory.Instance;
}
