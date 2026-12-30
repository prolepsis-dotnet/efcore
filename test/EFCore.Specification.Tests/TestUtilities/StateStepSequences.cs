// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.TestUtilities;

/// <summary>
///     Every sequence of up to three steps on one entity, from each starting point, and then a save. A small model says what must be
///     tracked after each step and stored at the end. It is written from the documentation of the states, not from the code.
/// </summary>
public static class StateStepSequences
{
    public enum Start
    {
        Loaded,
        Attached,
        Added,
        NotTracked
    }

    // What the first value of the entity is
    public enum Kind
    {
        Text,
        OptionalComplex,
        OptionalStruct,
        List
    }

    /// <summary>
    ///     Runs the sequences. The contexts must have the model of <see cref="Configure" /> and share one empty database.
    /// </summary>
    public static async Task Run(Func<DbContext> createContext, Start start, Kind kind, bool async, int maxSteps)
    {
        var failures = new List<string>();
        var count = 0;

        // Longer sequences are tried only when their start works, so that each failure is reported once, with the fewest steps
        var sequences = new List<Step[]> { Array.Empty<Step>() };
        for (var length = 0; length <= maxSteps; length++)
        {
            var next = new List<Step[]>();
            foreach (var sequence in sequences)
            {
                count++;
                var (failure, goOn) = await Run(createContext, start, kind, async, sequence);
                if (failure != null)
                {
                    failures.Add($"{string.Join(", ", sequence.Select(s => s.Name))}: {failure}");
                }
                else if (goOn && length < maxSteps)
                {
                    next.AddRange(Steps.Where(s => maxSteps < 3 || !s.IsVariant).Select(s => sequence.Append(s).ToArray()));
                }
            }

            sequences = next;
        }

        Assert.True(count > 100, $"Only {count} sequences");
        Assert.True(
            failures.Count == 0,
            $"{failures.Count} of {count} failed:" + Environment.NewLine + string.Join(Environment.NewLine, failures.Take(60)));
    }

    private static async Task<(string? Failure, bool GoOn)> Run(
        Func<DbContext> createContext,
        Start start,
        Kind kind,
        bool async,
        Step[] sequence)
    {
        await using (var resetContext = createContext())
        {
            // Often the row is still as the sequence needs it
            var row = resetContext.Set<Entity>().SingleOrDefault();
            if (row != null
                && (start == Start.Added || (GetFirst(row, kind), row.Second) != (1, 1)))
            {
                resetContext.Remove(row);
                resetContext.SaveChanges();
                row = null;
            }

            if (row == null
                && start != Start.Added)
            {
                resetContext.Add(NewEntity(kind));
                resetContext.SaveChanges();
            }
        }

        await using var context = createContext();
        var expected = new Expected { Row = start == Start.Added ? null : (1, 1), Kind = kind };
        Entity entity;
        switch (start)
        {
            case Start.Loaded:
                entity = context.Set<Entity>().Single();
                expected.State = EntityState.Unchanged;
                break;
            case Start.Attached:
                entity = NewEntity(kind);
                context.Attach(entity);
                expected.State = EntityState.Unchanged;
                break;
            case Start.Added:
                entity = NewEntity(kind);
                context.Add(entity);
                expected.State = EntityState.Added;
                break;
            default:
                entity = NewEntity(kind);
                expected.State = EntityState.Detached;
                break;
        }

        var actual = new Actual(context, entity, kind, async);
        for (var i = 0; i < sequence.Length; i++)
        {
            var step = sequence[i];
            var outcome = step.Expect(expected, 10 + i);
            if (outcome == Outcome.Undefined)
            {
                return (null, false);
            }

            var exception = await Record.ExceptionAsync(() => step.Act(actual, 10 + i));
            if (outcome == Outcome.Throws)
            {
                return exception == null ? ($"step {i} did not throw", false) : (null, false);
            }

            if (exception != null)
            {
                return ($"step {i} threw {exception.GetType().Name}: {exception.Message.ReplaceLineEndings(" ")}", false);
            }

            if (i == sequence.Length - 1
                && Compare(expected, actual) is { } difference)
            {
                return (difference, false);
            }
        }

        // The save at the end isn't part of the sequence, which goes on without it
        const bool goOn = true;
        var saveOutcome = Save.Expect(expected, 0);
        if (saveOutcome == Outcome.Undefined)
        {
            return (null, goOn);
        }

        if (saveOutcome == Outcome.Throws)
        {
            return await Record.ExceptionAsync(() => Save.Act(actual, 0)) == null ? ("the save did not throw", false) : (null, goOn);
        }

        if (await Record.ExceptionAsync(() => Save.Act(actual, 0)) is { } saveException)
        {
            return ($"the save threw {saveException.GetType().Name}: {saveException.Message.ReplaceLineEndings(" ")}", false);
        }

        if (Compare(expected, actual) is { } differenceAfterSave)
        {
            return ("after the save: " + differenceAfterSave, false);
        }

        await using var newContext = createContext();
        var stored = newContext.Set<Entity>().SingleOrDefault();
        (int?, int?)? storedValues = stored == null ? null : (GetFirst(stored, kind), stored.Second);
        if (storedValues != expected.Row)
        {
            return ($"stored {Text(storedValues)} instead of {Text(expected.Row)}", false);
        }

        if (context.ChangeTracker.HasChanges())
        {
            return ("changes after the save", false);
        }

        var written = context.SaveChanges();
        return written == 0 ? (null, goOn) : ($"the second save wrote {written}", false);

        static string Text((int?, int?)? values)
            => values == null ? "no row" : values.ToString()!;
    }

    private static string? Compare(Expected expected, Actual actual)
    {
        var entry = actual.Entry;
        var differences = new List<string>();
        Add("state", expected.State, entry.State);
        Add("first", expected.First, GetFirst(actual.Entity, actual.Kind));
        Add("second", expected.Second, actual.Entity.Second);
        if (entry.State != EntityState.Detached)
        {
            Add("first modified", expected is { State: EntityState.Modified, FirstModified: true }, actual.FirstMember.IsModified);
            Add("second modified", expected is { State: EntityState.Modified, SecondModified: true }, entry.Property(e => e.Second).IsModified);
            if (expected.State is EntityState.Modified or EntityState.Unchanged)
            {
                var original = (Entity)entry.OriginalValues.ToObject();
                Add("original first", expected.OriginalFirst, GetFirst(original, actual.Kind));
                Add("original second", expected.OriginalSecond, entry.Property(e => e.Second).OriginalValue);
            }
        }

        var tracked = actual.Context.ChangeTracker.GetEntriesForState(added: true, modified: true, deleted: true, unchanged: true).Count();
        Add("tracked", expected.State == EntityState.Detached ? 0 : 1, tracked);

        return differences.Count == 0 ? null : string.Join(", ", differences);

        void Add(string what, object? expectedValue, object? actualValue)
        {
            if (!Equals(expectedValue, actualValue))
            {
                differences.Add($"{what} is {actualValue ?? "null"} instead of {expectedValue ?? "null"}");
            }
        }
    }

    private static readonly Step Save = new(
        "save",
        a => a.Async ? a.Context.SaveChangesAsync() : Task.FromResult(a.Context.SaveChanges()),
        (e, _) => e.Save());

    // "found": with a detection of changes right after the change
    private static readonly Step[] Steps =
    [
        Change("first", true, (e, v) => e.First = v, (a, v) => SetFirst(a.Entity, a.Kind, v)),
        Change("first", false, (e, v) => e.First = v, (a, v) => SetFirst(a.Entity, a.Kind, v)),
        Change("first null", true, (e, _) => e.First = null, (a, _) => SetFirst(a.Entity, a.Kind, null)),
        Change("first back", true, (e, _) => e.First = 1, (a, _) => SetFirst(a.Entity, a.Kind, 1)),
        Change("second", true, (e, v) => e.Second = v, (a, v) => a.Entity.Second = v),
        SetState(EntityState.Unchanged),
        SetState(EntityState.Modified),
        SetState(EntityState.Deleted),
        SetState(EntityState.Detached),
        SetState(EntityState.Added),
        new("Attach", a => a.Context.Attach(a.Entity), (e, _) => e.Attach()),
        new("AttachRange", a => a.Context.AttachRange(a.Entity), (e, _) => e.Attach()) { IsVariant = true },
        new("Update", a => a.Context.Set<Entity>().Update(a.Entity), (e, _) => e.SetState(EntityState.Modified)),
        new("UpdateRange", a => a.Context.UpdateRange(new List<object> { a.Entity }), (e, _) => e.SetState(EntityState.Modified)) { IsVariant = true },
        new("Remove", a => a.Context.Remove(a.Entity), (e, _) => e.Remove()),
        new("RemoveRange", a => a.Context.Set<Entity>().RemoveRange(a.Entity), (e, _) => e.Remove()) { IsVariant = true },
        new(
            "Add", a => a.Async ? a.Context.AddAsync(a.Entity).AsTask() : Task.FromResult(a.Context.Add(a.Entity)),
            (e, _) => e.SetState(EntityState.Added)),
        new(
            "first modified", a =>
            {
                a.FirstMember.IsModified = true;
                return Task.CompletedTask;
            }, (e, _) => e.MarkFirst(true)),
        new(
            "first not modified", a =>
            {
                a.FirstMember.IsModified = false;
                return Task.CompletedTask;
            }, (e, _) => e.MarkFirst(false)),
        new(
            "second not modified", a =>
            {
                a.Entry.Property(e => e.Second).IsModified = false;
                return Task.CompletedTask;
            }, (e, _) => e.MarkSecond()),
        new(
            "original second", (a, v) =>
            {
                a.Entry.Property(e => e.Second).OriginalValue = v;
                return Task.CompletedTask;
            }, (e, v) => e.SetOriginalSecond(v)),
        new("accept", a => a.Context.ChangeTracker.AcceptAllChanges(), (e, _) => e.Accept()),
        new("detect", a => a.Context.ChangeTracker.DetectChanges(), (e, _) => e.Detect()),
        Save,
        new(
            "save, accept", async a =>
            {
                _ = a.Async ? await a.Context.SaveChangesAsync(false) : a.Context.SaveChanges(false);
                a.Context.ChangeTracker.AcceptAllChanges();
            }, (e, _) => e.Save()) { IsVariant = true },
        new(
            "reload", async a =>
            {
                if (a.Async)
                {
                    await a.Entry.ReloadAsync();
                }
                else
                {
                    a.Entry.Reload();
                }
            }, (e, _) => e.Reload()),
        new(
            "clear", a =>
            {
                a.Context.ChangeTracker.Clear();
                a.ForgetEntry();
            }, (e, _) => e.Clear())
    ];

    private static Step Change(string name, bool found, Action<Expected, int> expect, Action<Actual, int> act)
        => new(
            found ? name : name + " (not detected)", (a, v) =>
            {
                act(a, v);
                if (found)
                {
                    a.Context.ChangeTracker.DetectChanges();
                }

                return Task.CompletedTask;
            }, (e, v) =>
            {
                expect(e, v);
                return found ? e.Detect() : e.WorksUnlessKnownBug();
            });

    private static Step SetState(EntityState state)
        => new("State = " + state, a => a.Entry.State = state, (e, _) => e.SetState(state));

    private enum Outcome
    {
        Works,
        Throws,

        // Nothing says what the result is, or a known bug makes it different, which has its own test
        Undefined
    }

    private sealed class Step(string name, Func<Actual, int, Task> act, Func<Expected, int, Outcome> expect)
    {
        // Another way to do what another step does
        public bool IsVariant { get; init; }

        public Step(string name, Func<Actual, Task> act, Func<Expected, int, Outcome> expect)
            : this(name, (a, _) => act(a), expect)
        {
        }

        public Step(string name, Action<Actual> act, Func<Expected, int, Outcome> expect)
            : this(
                name, (a, _) =>
                {
                    act(a);
                    return Task.CompletedTask;
                }, expect)
        {
        }

        public string Name
            => name;

        public Task Act(Actual actual, int value)
            => act(actual, value);

        public Outcome Expect(Expected expected, int value)
            => expect(expected, value);
    }

    private sealed class Actual(DbContext context, Entity entity, Kind kind, bool async)
    {
        private EntityEntry<Entity>? _entry;

        public DbContext Context
            => context;

        public Entity Entity
            => entity;

        public Kind Kind
            => kind;

        public bool Async
            => async;

        // Entry detects the changes of the entity, and that isn't one of the steps
        public EntityEntry<Entity> Entry
        {
            get
            {
                if (_entry == null
                    || _entry.State == EntityState.Detached)
                {
                    var autoDetect = context.ChangeTracker.AutoDetectChangesEnabled;
                    context.ChangeTracker.AutoDetectChangesEnabled = false;
                    _entry = context.Entry(entity);
                    context.ChangeTracker.AutoDetectChangesEnabled = autoDetect;
                }

                return _entry;
            }
        }

        // The entry from before Clear isn't used any more
        public void ForgetEntry()
            => _entry = null;

        public MemberEntry FirstMember
            => Entry.Member(GetName(kind));
    }

    private sealed class Expected
    {
        private bool _firstModified;
        private bool _secondModified;

        // The changes that State = Unchanged took back
        private bool _firstTakenBack;
        private bool _secondTakenBack;

        // While the entity was added, an optional complex value became null or stopped being null
        private bool _hasWrongOriginalNull;

        public Kind Kind { get; init; }
        public EntityState State { get; set; }
        public (int? First, int? Second)? Row { get; set; }
        public int? First { get; set; } = 1;
        public int? Second { get; set; } = 1;
        public int? OriginalFirst { get; private set; } = 1;
        public int? OriginalSecond { get; private set; } = 1;

        public bool FirstModified
            => _firstModified;

        public bool SecondModified
            => _secondModified;

        // A change was made while the entity was added, deleted or not tracked, so nothing says what the original values are
        private bool HasOtherOriginalValues
            => First != OriginalFirst || Second != OriginalSecond;

        // Known bugs with their own tests: a property that was taken back with State = Unchanged is modified again when another one
        // changes (prolepsis-dotnet/efcore#472), and its original value is the current list (prolepsis-dotnet/efcore#468)
        public Outcome WorksUnlessKnownBug()
            => (State == EntityState.Modified && ((_firstTakenBack && !_firstModified) || (_secondTakenBack && !_secondModified)))
                || (_firstTakenBack && Kind == Kind.List && First != OriginalFirst)
                    ? Outcome.Undefined
                    : Outcome.Works;

        private bool IsComplex
            => Kind is Kind.OptionalComplex or Kind.OptionalStruct;

        // Setting a value inside a nullable struct throws, prolepsis-dotnet/efcore#418
        private bool IsKnownStructBug(int? newFirst)
            => Kind == Kind.OptionalStruct && First != newFirst;

        private void ValuesAreOriginal()
        {
            (_firstTakenBack, _secondTakenBack, _hasWrongOriginalNull) = (false, false, false);
            (OriginalFirst, OriginalSecond) = (First, Second);
            (_firstModified, _secondModified) = (false, false);
        }

        public Outcome Detect()
        {
            switch (State)
            {
                case EntityState.Unchanged or EntityState.Modified:
                    _firstModified |= First != OriginalFirst;
                    _secondModified |= Second != OriginalSecond;
                    State = _firstModified || _secondModified || State == EntityState.Modified
                        ? EntityState.Modified
                        : EntityState.Unchanged;
                    break;
                case EntityState.Added:
                    var hasWrongOriginalNull = _hasWrongOriginalNull || (IsComplex && First == null != (OriginalFirst == null));
                    ValuesAreOriginal();
                    _hasWrongOriginalNull = hasWrongOriginalNull;
                    break;
            }

            return WorksUnlessKnownBug();
        }

        public Outcome SetState(EntityState state)
        {
            var oldState = State;
            if (oldState == state)
            {
                if (state == EntityState.Modified)
                {
                    (_firstModified, _secondModified) = (true, true);
                }

                return Outcome.Works;
            }

            if (state == EntityState.Unchanged
                && oldState == EntityState.Modified
                && IsKnownStructBug(OriginalFirst))
            {
                return Outcome.Undefined;
            }

            if (_hasWrongOriginalNull)
            {
                // Has its own test: Added_entity_whose_optional_value_changed_to_or_from_null_has_no_changes_when_it_is_Unchanged
                return Outcome.Undefined;
            }

            State = state;
            switch (oldState, state)
            {
                case (EntityState.Modified, EntityState.Unchanged):
                    // Unchanged says that the values are the ones of the database, so the changes are undone
                    _firstTakenBack |= _firstModified || First != OriginalFirst;
                    _secondTakenBack |= _secondModified || Second != OriginalSecond;
                    (First, Second) = (OriginalFirst, OriginalSecond);
                    (_firstModified, _secondModified) = (false, false);
                    break;
                case (_, EntityState.Unchanged) when HasOtherOriginalValues:
                case (EntityState.Detached, _) when HasOtherOriginalValues:
                    // From Deleted, and with values that changed before the entity was tracked again: known bugs with their own tests.
                    // From Added: the change is found later or not, depending on when changes were detected.
                    return Outcome.Undefined;
                case (_, EntityState.Unchanged):
                    ValuesAreOriginal();
                    break;
                case (_, EntityState.Modified):
                    (_firstModified, _secondModified) = (true, true);
                    break;
                default:
                    (_firstModified, _secondModified) = (false, false);
                    break;
            }

            return Outcome.Works;
        }

        public Outcome Attach()
        {
            if (State is EntityState.Modified or EntityState.Unchanged)
            {
                // Begins tracking in the state Unchanged, with the values that the entity has
                if (State == EntityState.Unchanged)
                {
                    return Outcome.Works;
                }

                State = EntityState.Unchanged;
                ValuesAreOriginal();
                return Outcome.Works;
            }

            return SetState(EntityState.Unchanged);
        }

        public Outcome Remove()
            => SetState(State is EntityState.Added ? EntityState.Detached : EntityState.Deleted);

        public Outcome MarkFirst(bool modified)
        {
            switch (State)
            {
                case EntityState.Unchanged or EntityState.Modified when modified:
                    _firstModified = true;
                    State = EntityState.Modified;
                    return WorksUnlessKnownBug();
                case EntityState.Unchanged or EntityState.Modified
                    when IsKnownStructBug(OriginalFirst) || (IsComplex && First == null != (OriginalFirst == null)):
                    // The second is also a known bug, prolepsis-dotnet/efcore#178
                    return Outcome.Undefined;
                case EntityState.Unchanged or EntityState.Modified:
                    _firstModified = false;
                    First = OriginalFirst;
                    State = _secondModified ? EntityState.Modified : EntityState.Unchanged;
                    return Outcome.Works;
                case EntityState.Detached:
                    return Outcome.Undefined;
                default:
                    return HasOtherOriginalValues ? Outcome.Undefined : Outcome.Works;
            }
        }

        public Outcome MarkSecond()
        {
            switch (State)
            {
                case EntityState.Unchanged or EntityState.Modified:
                    _secondModified = false;
                    Second = OriginalSecond;
                    State = _firstModified ? EntityState.Modified : EntityState.Unchanged;
                    return Outcome.Works;
                case EntityState.Detached:
                    return Outcome.Undefined;
                default:
                    return HasOtherOriginalValues ? Outcome.Undefined : Outcome.Works;
            }
        }

        public Outcome SetOriginalSecond(int value)
        {
            if (State is EntityState.Added or EntityState.Deleted or EntityState.Detached)
            {
                return Outcome.Undefined;
            }

            OriginalSecond = value;
            if (Second != value)
            {
                // The value is now known to differ from the one of the database
                _secondModified = true;
                State = EntityState.Modified;
            }

            return WorksUnlessKnownBug();
        }

        public Outcome Accept()
        {
            switch (State)
            {
                case EntityState.Added or EntityState.Modified:
                    State = EntityState.Unchanged;
                    ValuesAreOriginal();
                    break;
                case EntityState.Deleted:
                    State = EntityState.Detached;
                    break;
            }

            return Outcome.Works;
        }

        public Outcome Save()
        {
            if (Detect() == Outcome.Undefined)
            {
                return Outcome.Undefined;
            }

            switch (State)
            {
                case EntityState.Added:
                    if (Row != null)
                    {
                        return Outcome.Throws;
                    }

                    Row = (First, Second);
                    break;
                case EntityState.Modified:
                    if (Row == null)
                    {
                        return Outcome.Throws;
                    }

                    Row = (_firstModified ? First : Row.Value.First, _secondModified ? Second : Row.Value.Second);
                    break;
                case EntityState.Deleted:
                    if (Row == null)
                    {
                        return Outcome.Throws;
                    }

                    Row = null;
                    break;
            }

            return Accept();
        }

        public Outcome Reload()
        {
            if (Row == null)
            {
                if (State != EntityState.Added)
                {
                    State = EntityState.Detached;
                }

                return Outcome.Works;
            }

            if (IsKnownStructBug(Row.Value.First))
            {
                return Outcome.Undefined;
            }

            State = EntityState.Unchanged;
            (First, Second) = Row.Value;
            ValuesAreOriginal();
            return Outcome.Works;
        }

        public Outcome Clear()
        {
            State = EntityState.Detached;

            // The next entry is a new one, so what was original before is forgotten
            ValuesAreOriginal();
            return Outcome.Works;
        }
    }

    /// <summary>
    ///     Adds the entity type. The first value is of the given kind, and the others aren't mapped.
    /// </summary>
    public static void Configure(ModelBuilder modelBuilder, Kind kind)
        => modelBuilder.Entity<Entity>(
            b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                foreach (var otherKind in Enum.GetValues<Kind>().Where(k => k != kind))
                {
                    b.Ignore(GetName(otherKind));
                }

                switch (kind)
                {
                    case Kind.OptionalComplex:
                        b.ComplexProperty(e => e.Part);
                        break;
                    case Kind.OptionalStruct:
                        b.ComplexProperty(e => e.PartStruct);
                        break;
                }
            });

    private static string GetName(Kind kind)
        => kind switch
        {
            Kind.Text => nameof(Entity.Text),
            Kind.OptionalComplex => nameof(Entity.Part),
            Kind.OptionalStruct => nameof(Entity.PartStruct),
            _ => nameof(Entity.Numbers)
        };

    private static Entity NewEntity(Kind kind)
    {
        var entity = new Entity { Id = 1, Second = 1 };
        SetFirst(entity, kind, 1);
        return entity;
    }

    private static void SetFirst(Entity entity, Kind kind, int? value)
    {
        switch (kind)
        {
            case Kind.Text:
                entity.Text = value?.ToString();
                break;
            case Kind.OptionalComplex:
                if (value != null && entity.Part != null)
                {
                    entity.Part.Number = value.Value;
                }
                else
                {
                    entity.Part = value == null ? null : new Part { Number = value.Value };
                }

                break;
            case Kind.OptionalStruct:
                entity.PartStruct = value == null ? null : new PartStruct { Number = value.Value };
                break;
            default:
                if (value != null && entity.Numbers != null)
                {
                    entity.Numbers[0] = value.Value;
                }
                else
                {
                    entity.Numbers = value == null ? null : [value.Value];
                }

                break;
        }
    }

    private static int? GetFirst(Entity entity, Kind kind)
        => kind switch
        {
            Kind.Text => entity.Text == null ? null : int.Parse(entity.Text),
            Kind.OptionalComplex => entity.Part?.Number,
            Kind.OptionalStruct => entity.PartStruct?.Number,
            _ => entity.Numbers?[0]
        };

    public class Entity
    {
        public int Id { get; set; }
        public string? Text { get; set; }
        public int? Second { get; set; }
        public List<int>? Numbers { get; set; }
        public Part? Part { get; set; }
        public PartStruct? PartStruct { get; set; }
    }

    public class Part
    {
        public int Number { get; set; }
        public string? Text { get; set; }
    }

    public struct PartStruct
    {
        public int Number { get; set; }
        public string? Text { get; set; }
    }
}
