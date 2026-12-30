// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.ChangeTracking;

public class StateStepSequenceTest
{
    [Theory,
     InlineData(StateStepSequences.Start.Loaded, StateStepSequences.Kind.Text, false, 3),
     InlineData(StateStepSequences.Start.Loaded, StateStepSequences.Kind.List, true, 2),
     InlineData(StateStepSequences.Start.Added, StateStepSequences.Kind.Text, true, 3),
     InlineData(StateStepSequences.Start.Added, StateStepSequences.Kind.List, false, 2),
     InlineData(StateStepSequences.Start.Attached, StateStepSequences.Kind.List, false, 3),
     InlineData(StateStepSequences.Start.NotTracked, StateStepSequences.Kind.Text, false, 3)]
    public Task Every_sequence_of_steps_tracks_and_saves_the_right_values(
        StateStepSequences.Start start,
        StateStepSequences.Kind kind,
        bool async,
        int maxSteps)
    {
        var databaseName = EntryTestContext.NewDatabaseName();
        var model = EntryTestContext.BuildModel(b => StateStepSequences.Configure(b, kind));

        return StateStepSequences.Run(() => EntryTestContext.Create(model, databaseName), start, kind, async, maxSteps);
    }
}
