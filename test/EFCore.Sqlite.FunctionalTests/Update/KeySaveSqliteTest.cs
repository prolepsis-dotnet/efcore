// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

public class KeySaveSqliteTest(NonSharedFixture fixture) : KeySaveTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqliteTestStoreFactory.Instance;

    // The date has no fraction: SQLite compares it as text, and EF Core writes .120 as .12
    protected override string KeyDefaultSql(Type type)
        => type == typeof(string)
            ? "(lower(hex(randomblob(16))))"
            : type == typeof(byte[])
                ? "(randomblob(16))"
                : type == typeof(Guid)
                    ? "(upper(hex(randomblob(4))) || '-0000-0000-0000-000000000000')"
                    : "(strftime('%Y-%m-%d %H:%M:%S', 'now'))";
}
