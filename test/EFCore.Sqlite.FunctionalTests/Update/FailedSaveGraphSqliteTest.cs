// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

public class FailedSaveGraphSqliteTest(NonSharedFixture fixture) : FailedSaveGraphTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqliteTestStoreFactory.Instance;

    protected override string? GetKnownError(string test, Shape shape, Retry? retry)
        => base.GetKnownError(test, shape, retry)
            ?? (test, shape) switch
            {
                // SQLite generates the same key again. The dependents aren't told, and keep their temporary value. The entity in
                // the message is the first one that is saved with such a value.
                (nameof(Insert_graph_after_failed_save) or nameof(Insert_graph_after_failed_commit), Shape.OwnedCollectionTable)
                    when WithoutDetectingChanges(retry) => ForeignKeyFails(SaveStepName(retry), "Address"),
                (nameof(Insert_graph_after_failed_commit), Shape.Children)
                    when WithoutDetectingChanges(retry) => ForeignKeyFails(SaveStepName(retry), "Line"),
                (nameof(Insert_graph_after_failed_commit), Shape.SelfReference)
                    when WithoutDetectingChanges(retry) => ForeignKeyFails(SaveStepName(retry), "Order"),
                (nameof(Insert_graph_after_failed_commit) or nameof(Update_graph_after_failed_commit), Shape.ManyToMany)
                    when WithoutDetectingChanges(retry)
                    => ForeignKeyFails(SaveStepName(retry), "OrderTag (Dictionary<string, object>)"),

                // The gate is saved before the other dependents, so its own foreign key fails first
                (nameof(Insert_graph_after_failed_save) or nameof(Update_graph_after_failed_save), _)
                    when WithoutDetectingChanges(retry) => ForeignKeyFails(SaveStepName(retry), "Gate"),
                _ => null
            };

    private static string ForeignKeyFails(string step, string entity)
        => $"{step} threw DbUpdateException for {entity}: SQLite Error 19: 'FOREIGN KEY constraint failed'";
}
