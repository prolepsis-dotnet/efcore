// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

public class DetailSaveSqliteTest(NonSharedFixture fixture) : DetailSaveTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqliteTestStoreFactory.Instance;

    protected override (string IgnoresCase, string IgnoresSpaces) Collations
        => ("NOCASE", "RTRIM");
}
