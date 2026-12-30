// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

// This class runs a sample of the cases, and SQLite has the full set, because all of them take many minutes on SQL Server. The sample has
// each mapping, each way to set or save the value, and the known failures of the mappings to columns and to JSON.
public class NestedOptionalUpdatesSqlServerTest(NonSharedFixture fixture) : NestedOptionalUpdatesTestBase(fixture)
{
    public static new readonly IEnumerable<object[]> HowData =
    [
        // Known failures
        ["columns", "entry without detection"], ["json", "entry without detection"], ["json", "other entry"], ["json", "clone"],
        ["element", "entry without detection"], ["element", "clone"], ["element", "update"],

        ["columns", "other entry"], ["columns", "dictionary"], ["json", "new instances"], ["json", "entries without detection"],
        ["owned", "entries"], ["owned", "clone"], ["derived", "instance"], ["element", "attach"], ["nested part", "in place"],
        ["struct", "update"], ["struct json", "new instances"]
    ];

    public static new readonly IEnumerable<object[]> TwiceData = [["columns", "added"], ["json", "loaded"]];

    public static new readonly IEnumerable<object[]> UndoData =
    [
        // Known failures
        ["columns", "IsModified"], ["json", "Unchanged"], ["json", "IsModified"], ["json", "SetValues"], ["json", "SetValues clone"],
        ["json", "Reload"], ["element", "Unchanged"], ["element", "SetValues"], ["element", "SetValues clone"], ["element", "Reload"],

        ["columns", "Unchanged"], ["json", "set original value"], ["owned", "Reload"], ["derived", "SetValues"],
        ["nested part", "SetValues clone"]
    ];

    public static new readonly IEnumerable<object[]> StateData =
    [
        // Known failures, the last one only in a debug build
        ["element", "Deleted, Unchanged, Modified"], ["element", "Detached, Modified"], ["element", "Added, Modified"],

        ["columns", "Deleted, Modified"], ["columns", "accept later"], ["json", "Detached, Modified"], ["owned", "Modified, Modified"],
        ["element", "accept before"], ["struct", "Deleted, Unchanged, Modified"], ["struct json", "Added, Modified"]
    ];

    // Each shape is the first one twice and the second one twice. A test goes to the second shape and mostly back again.
    protected override IEnumerable<(string From, string To)> Pairs
        => from distance in new[] { 2, 3 }
           from i in Enumerable.Range(0, Shapes.Length)
           select (Shapes[i], Shapes[(i + distance) % Shapes.Length]);

    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqlServerTestStoreFactory.Instance;

    protected override IEnumerable<string> LastShapes
        => ["none", "omi other"];
}
