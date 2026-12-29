// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

public class KeySaveSqlServerTest(NonSharedFixture fixture) : KeySaveTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqlServerTestStoreFactory.Instance;

    // Savepoints are not used with MARS, which the test store otherwise turns on at random
    protected override TestStore CreateTestStore()
        => SqlServerTestStore.Create(NonSharedStoreName, multipleActiveResultSets: false);

    protected override void ConfigureHiLo(PropertyBuilder<int> property)
        => property.UseHiLo("Numbers");

    protected override string KeyDefaultSql(Type type)
        => type == typeof(string)
            ? "CONVERT(nvarchar(36), NEWID())"
            : type == typeof(byte[])
                ? "CONVERT(varbinary(16), NEWID())"
                : type == typeof(Guid)
                    ? "NEWID()"
                    : "SYSUTCDATETIME()";
}
