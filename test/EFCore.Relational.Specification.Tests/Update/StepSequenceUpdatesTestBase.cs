// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Every sequence of up to two steps on one entity, from each starting point, and then a save. <c>StateStepSequenceTest</c> takes
///     three steps, without complex types.
/// </summary>
public abstract class StepSequenceUpdatesTestBase(NonSharedFixture fixture) : ShapesUpdatesTestBase(fixture)
{
    [Theory,
     InlineData(StateStepSequences.Start.Loaded, StateStepSequences.Kind.OptionalComplex, false),
     InlineData(StateStepSequences.Start.Loaded, StateStepSequences.Kind.OptionalComplex, true),
     InlineData(StateStepSequences.Start.Attached, StateStepSequences.Kind.OptionalComplex, false),
     InlineData(StateStepSequences.Start.Added, StateStepSequences.Kind.OptionalComplex, true),
     InlineData(StateStepSequences.Start.NotTracked, StateStepSequences.Kind.OptionalComplex, false),
     InlineData(StateStepSequences.Start.Loaded, StateStepSequences.Kind.OptionalStruct, false),
     InlineData(StateStepSequences.Start.Added, StateStepSequences.Kind.OptionalStruct, false),
     InlineData(StateStepSequences.Start.Loaded, StateStepSequences.Kind.Text, false),
     InlineData(StateStepSequences.Start.Loaded, StateStepSequences.Kind.List, false)]
    public virtual async Task Every_sequence_of_two_steps_tracks_and_saves_the_right_values(
        StateStepSequences.Start start,
        StateStepSequences.Kind kind,
        bool async)
    {
        var factory = await InitializeShapes(mb => StateStepSequences.Configure(mb, kind));
        await StateStepSequences.Run(factory.CreateDbContext, start, kind, async, maxSteps: 2);
    }
}
