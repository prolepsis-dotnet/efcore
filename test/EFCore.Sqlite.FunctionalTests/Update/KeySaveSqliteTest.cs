// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

public class KeySaveSqliteTest(NonSharedFixture fixture) : KeySaveTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqliteTestStoreFactory.Instance;

    protected override string KeyDefaultSql(Type type)
        => type == typeof(string)
            ? "(lower(hex(randomblob(16))))"
            : type == typeof(byte[])
                ? "(randomblob(16))"
                : type == typeof(Guid)
                    ? "(upper(hex(randomblob(4))) || '-0000-0000-0000-000000000000')"
                    : "(strftime('%Y-%m-%d %H:%M:%f', 'now'))";
}
