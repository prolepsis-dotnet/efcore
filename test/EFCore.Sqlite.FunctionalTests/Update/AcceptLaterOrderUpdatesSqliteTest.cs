// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

public class AcceptLaterOrderUpdatesSqliteTest(NonSharedFixture fixture) : AcceptLaterOrderUpdatesTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqliteTestStoreFactory.Instance;

    protected override bool ReusesRolledBackKeys
        => true;

    // SQLite gives the rolled back keys out again. The principal's key then looks unchanged to the context, and the dependents keep
    // the temporary key. When another user has taken the keys, the principal gets another one and it is passed on.
    protected override (string Issue, string Error)? RollbackFailure(bool detect, bool existing, string again, bool keysTaken)
        => (keysTaken, existing) switch
        {
            (false, false) => ("prolepsis-dotnet/efcore#439", "Saving failed for BlogInfo(BlogId=temporary): foreign key"),
            (false, true) => ("prolepsis-dotnet/efcore#439", "Saving failed for Comment(PostId=temporary): foreign key"),
            _ => null
        };
}
