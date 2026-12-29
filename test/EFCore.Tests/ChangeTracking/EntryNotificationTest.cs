// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Microsoft.EntityFrameworkCore.ChangeTracking;

public class EntryNotificationTest
{
    private readonly string _databaseName = EntryTestContext.NewDatabaseName();

    public static IEnumerable<object[]> Strategies
        => Enum.GetValues<ChangeTrackingStrategy>().Select(s => new object[] { s });

    public static IEnumerable<object[]> StrategiesAndBool
        => from s in Enum.GetValues<ChangeTrackingStrategy>() from b in new[] { false, true } select new object[] { s, b };

    // ChangingAndChangedNotifications keeps the original values only of some properties
    public static IEnumerable<object[]> StrategiesWithOriginalValues
        => Strategies.Where(d => (ChangeTrackingStrategy)d[0] != ChangeTrackingStrategy.ChangingAndChangedNotifications);

    public static IEnumerable<object[]> DuplicateData
        => StrategiesAndBool.Where(
            d => (ChangeTrackingStrategy)d[0] != ChangeTrackingStrategy.ChangingAndChangedNotifications || !(bool)d[1]);

    [Theory, MemberData(nameof(Strategies))]
    public void Every_kind_of_value_is_saved(ChangeTrackingStrategy strategy)
    {
        var model = BuildModel(strategy);
        EntryTestContext.Seed(model, _databaseName, NewThing());

        using (var context = EntryTestContext.Create(model, _databaseName))
        {
            var thing = context.Set<Thing>().Single();
            var entry = context.Entry(thing);
            ChangeAll(thing);

            Assert.Equal(EntityState.Modified, strategy == ChangeTrackingStrategy.Snapshot ? DetectState(entry) : entry.State);
            Assert.Equal(1, context.SaveChanges());
            Assert.Equal(EntityState.Unchanged, entry.State);
            Assert.Equal(20, entry.Property(e => e.Token).OriginalValue);
            Assert.Equal(0, context.SaveChanges());
        }

        AssertStored(model, ChangeAll(NewThing()));

        static EntityState DetectState(EntityEntry entry)
        {
            entry.DetectChanges();
            return entry.State;
        }
    }

    // Without a changed token and with ChangingAndChangedNotifications no original value is recorded at all: the next test
    public static IEnumerable<object[]> UndoData
        => StrategiesAndBool.Where(
            d => (ChangeTrackingStrategy)d[0] != ChangeTrackingStrategy.ChangingAndChangedNotifications || (bool)d[1]);

    [Theory, MemberData(nameof(UndoData))]
    public void Modified_entity_can_be_set_to_Unchanged(ChangeTrackingStrategy strategy, bool changeToken)
    {
        var model = BuildModel(strategy);
        EntryTestContext.Seed(model, _databaseName, NewThing());

        EntryTestContext.KnownFailureIf(
            strategy == ChangeTrackingStrategy.ChangingAndChangedNotifications,
            "prolepsis-dotnet/efcore#466",
            NotTrackedMessage, () =>
            {
                using (var context = EntryTestContext.Create(model, _databaseName))
                {
                    var thing = context.Set<Thing>().Single();
                    var entry = context.Entry(thing);
                    thing.Name = "Changed";
                    if (changeToken)
                    {
                        thing.Token = 20;
                    }

                    context.ChangeTracker.DetectChanges();
                    Assert.Equal(EntityState.Modified, entry.State);

                    entry.State = EntityState.Unchanged;

                    Assert.Equal(EntityState.Unchanged, entry.State);
                    Assert.False(context.ChangeTracker.HasChanges());
                    AssertThing(NewThing(), thing);
                    Assert.Equal(0, context.SaveChanges());
                }

                AssertStored(model, NewThing());
            });
    }

    [Fact]
    public void Entity_without_recorded_original_values_that_is_set_to_Unchanged_has_the_values_of_the_database()
    {
        var model = BuildModel(ChangeTrackingStrategy.ChangingAndChangedNotifications);
        EntryTestContext.Seed(model, _databaseName, NewThing());

        KnownFailure.Run(
            "prolepsis-dotnet/efcore#466", "Expected: \"Name\"" + Environment.NewLine + "Actual:   \"Changed\"", () =>
            {
                using (var context = EntryTestContext.Create(model, _databaseName))
                {
                    var thing = context.Set<Thing>().Single();
                    var entry = context.Entry(thing);
                    thing.Name = "Changed";
                    Assert.Equal(EntityState.Modified, entry.State);

                    entry.State = EntityState.Unchanged;

                    Assert.Equal(EntityState.Unchanged, entry.State);
                    Assert.False(context.ChangeTracker.HasChanges());
                    AssertThing(NewThing(), thing);
                    Assert.Equal(0, context.SaveChanges());
                }

                AssertStored(model, NewThing());
            });
    }

    [Theory, MemberData(nameof(StrategiesAndBool))]
    public void Entity_marked_Modified_as_a_whole_can_be_set_to_Unchanged(ChangeTrackingStrategy strategy, bool useUpdate)
        => EntryTestContext.KnownFailureIf(
            strategy == ChangeTrackingStrategy.ChangingAndChangedNotifications,
            "prolepsis-dotnet/efcore#466",
            NotTrackedMessage, () =>
            {
                var model = BuildModel(strategy);
                using var context = EntryTestContext.Create(model, _databaseName);
                var thing = NewThing();
                var entry = context.Attach(thing);
                if (useUpdate)
                {
                    context.Update(thing);
                }
                else
                {
                    entry.State = EntityState.Modified;
                }

                entry.State = EntityState.Unchanged;

                Assert.Equal(EntityState.Unchanged, entry.State);
                Assert.False(context.ChangeTracker.HasChanges());
                AssertThing(NewThing(), thing);
            });

    [Theory, MemberData(nameof(StrategiesAndBool))]
    public async Task Entity_can_be_reloaded(ChangeTrackingStrategy strategy, bool modified)
    {
        var model = BuildModel(strategy);
        EntryTestContext.Seed(model, _databaseName, NewThing());

        await EntryTestContext.KnownFailureIf(
            strategy == ChangeTrackingStrategy.ChangingAndChangedNotifications,
            "prolepsis-dotnet/efcore#466",
            NotTrackedMessage, async () =>
            {
                using (var context = EntryTestContext.Create(model, _databaseName))
                {
                    var thing = context.Set<Thing>().Single();
                    var entry = context.Entry(thing);

                    using (var otherContext = EntryTestContext.Create(model, _databaseName))
                    {
                        ChangeAll(otherContext.Set<Thing>().Single());
                        Assert.Equal(1, otherContext.SaveChanges());
                    }

                    if (modified)
                    {
                        thing.Name = "Lost";
                        thing.Token = 30;
                    }

                    await entry.ReloadAsync();

                    AssertThing(ChangeAll(NewThing()), thing);
                    Assert.Equal(EntityState.Unchanged, entry.State);
                    Assert.Equal(20, entry.Property(e => e.Token).OriginalValue);
                    Assert.Equal(0, context.SaveChanges());

                    thing.Name = "After";
                    Assert.Equal(1, context.SaveChanges());
                    Assert.Equal(0, context.SaveChanges());
                }

                var expected = ChangeAll(NewThing());
                expected.Name = "After";
                AssertStored(model, expected);
            });
    }

    [Theory, MemberData(nameof(StrategiesWithOriginalValues))]
    public void Concurrency_conflict_can_be_resolved_by_setting_all_original_values(ChangeTrackingStrategy strategy)
    {
        var model = BuildModel(strategy);
        EntryTestContext.Seed(model, _databaseName, NewThing());

        using (var context = EntryTestContext.Create(model, _databaseName))
        {
            var thing = context.Set<Thing>().Single();

            using (var otherContext = EntryTestContext.Create(model, _databaseName))
            {
                otherContext.Set<Thing>().Single().Token = 20;
                Assert.Equal(1, otherContext.SaveChanges());
            }

            thing.Name = "Mine";
            thing.Token = 30;
            var exception = Assert.Throws<DbUpdateConcurrencyException>(() => context.SaveChanges());
            var entry = exception.Entries.Single();
            entry.OriginalValues.SetValues(entry.GetDatabaseValues()!);

            Assert.Equal(1, context.SaveChanges());
            Assert.Equal(0, context.SaveChanges());
        }

        var expected = NewThing();
        expected.Name = "Mine";
        expected.Token = 30;
        AssertStored(model, expected);
    }

    // ChangingAndChangedNotifications records only the original values that it needs, and setting the others throws
    [Fact]
    public void Concurrency_conflict_is_resolved_by_setting_only_the_recorded_original_values()
    {
        var model = BuildModel(ChangeTrackingStrategy.ChangingAndChangedNotifications);
        EntryTestContext.Seed(model, _databaseName, NewThing());

        using (var context = EntryTestContext.Create(model, _databaseName))
        {
            var thing = context.Set<Thing>().Single();

            using (var otherContext = EntryTestContext.Create(model, _databaseName))
            {
                otherContext.Set<Thing>().Single().Token = 20;
                Assert.Equal(1, otherContext.SaveChanges());
            }

            thing.Name = "Mine";
            thing.Token = 30;
            var exception = Assert.Throws<DbUpdateConcurrencyException>(() => context.SaveChanges());
            var entry = exception.Entries.Single();
            var databaseValues = entry.GetDatabaseValues()!;

            Assert.Equal(
                NotTrackedMessage,
                Assert.Throws<InvalidOperationException>(() => entry.OriginalValues.SetValues(databaseValues)).Message);

            entry.Property(nameof(Thing.Token)).OriginalValue = databaseValues[nameof(Thing.Token)];
            Assert.Equal(1, context.SaveChanges());
            Assert.Equal(0, context.SaveChanges());
        }

        var expected = NewThing();
        expected.Name = "Mine";
        expected.Token = 30;
        AssertStored(model, expected);
    }

    [Theory, MemberData(nameof(DuplicateData))]
    public void Duplicate_instance_updates_the_tracked_instance(ChangeTrackingStrategy strategy, bool updateOriginalValues)
    {
        var model = BuildModel(strategy);
        using var context = EntryTestContext.Create(
            model, _databaseName, new UpdatingIdentityResolutionInterceptor(updateOriginalValues: updateOriginalValues));
        var thing = NewThing();
        var entry = context.Attach(thing);

        context.Attach(ChangeAll(NewThing()));

        AssertThing(ChangeAll(NewThing()), thing);
        Assert.Same(thing, Assert.Single(context.ChangeTracker.Entries()).Entity);
        Assert.Equal(EntityState.Modified, entry.State);
        Assert.Equal(updateOriginalValues ? 20 : 10, entry.Property(e => e.Token).OriginalValue);
    }

    // ChangingAndChangedNotifications records only the original values that it needs, and setting the others throws
    [Fact]
    public void Duplicate_instance_cannot_update_original_values_that_are_not_recorded()
    {
        var model = BuildModel(ChangeTrackingStrategy.ChangingAndChangedNotifications);
        using var context = EntryTestContext.Create(
            model, _databaseName, new UpdatingIdentityResolutionInterceptor(updateOriginalValues: true));
        var thing = NewThing();
        context.Attach(thing);

        Assert.Equal(
            NotTrackedMessage,
            Assert.Throws<InvalidOperationException>(() => context.Attach(ChangeAll(NewThing()))).Message);

        Assert.Same(thing, Assert.Single(context.ChangeTracker.Entries()).Entity);
    }

    [Theory,
     InlineData(ChangeTrackingStrategy.ChangedNotifications, null),
     InlineData(ChangeTrackingStrategy.ChangedNotifications, ""),
     InlineData(ChangeTrackingStrategy.ChangingAndChangedNotifications, null),
     InlineData(ChangeTrackingStrategy.ChangingAndChangedNotifications, ""),
     InlineData(ChangeTrackingStrategy.ChangingAndChangedNotificationsWithOriginalValues, null),
     InlineData(ChangeTrackingStrategy.ChangingAndChangedNotificationsWithOriginalValues, "")]
    public void Notification_for_all_properties_saves_all_values(ChangeTrackingStrategy strategy, string? name)
    {
        var model = BuildModel(strategy);
        EntryTestContext.Seed(model, _databaseName, NewThing());

        using (var context = EntryTestContext.Create(model, _databaseName))
        {
            var thing = context.Set<Thing>().Single();
            var entry = context.Entry(thing);
            thing.ChangeSilently(name, t => ChangeAll(t));

            Assert.Equal(EntityState.Modified, entry.State);
            Assert.False(entry.Property(e => e.Id).IsModified);
            Assert.True(entry.Property(e => e.Name).IsModified);
            Assert.True(entry.Property(e => e.Numbers).IsModified);

            Assert.Equal(1, context.SaveChanges());
            Assert.Equal(20, entry.Property(e => e.Token).OriginalValue);
            Assert.Equal(0, context.SaveChanges());
        }

        AssertStored(model, ChangeAll(NewThing()));
    }

    [Theory,
     InlineData(ChangeTrackingStrategy.ChangedNotifications),
     InlineData(ChangeTrackingStrategy.ChangingAndChangedNotifications),
     InlineData(ChangeTrackingStrategy.ChangingAndChangedNotificationsWithOriginalValues)]
    public void List_changed_in_place_is_saved_only_after_a_notification(ChangeTrackingStrategy strategy)
    {
        var model = BuildModel(strategy);
        EntryTestContext.Seed(model, _databaseName, NewThing());

        using (var context = EntryTestContext.Create(model, _databaseName))
        {
            var thing = context.Set<Thing>().Single();
            thing.Numbers!.Add(3);
            Assert.False(context.ChangeTracker.HasChanges());
            Assert.Equal(0, context.SaveChanges());
            AssertStored(model, NewThing());

            thing.ChangeSilently(nameof(Thing.Numbers), t => t.Numbers!.Add(4));
            Assert.Equal(1, context.SaveChanges());
            Assert.Equal(0, context.SaveChanges());
        }

        var expected = NewThing();
        expected.Numbers = [1, 2, 3, 4];
        AssertStored(model, expected);
    }

    [Theory, MemberData(nameof(StrategiesAndBool))]
    public void Entity_tracked_again_after_detaching_is_saved(ChangeTrackingStrategy strategy, bool useClear)
    {
        var model = BuildModel(strategy);
        EntryTestContext.Seed(model, _databaseName, NewThing());

        using (var context = EntryTestContext.Create(model, _databaseName))
        {
            var thing = context.Set<Thing>().Single();
            if (useClear)
            {
                context.ChangeTracker.Clear();
            }
            else
            {
                context.Entry(thing).State = EntityState.Detached;
            }

            thing.Name = "Not tracked";
            Assert.Empty(context.ChangeTracker.Entries());

            var entry = context.Attach(thing);
            Assert.False(context.ChangeTracker.HasChanges());
            thing.Token = 20;
            Assert.Equal(["Token"], ModifiedAfterDetection(entry));

            Assert.Equal(1, context.SaveChanges());
            Assert.Equal(0, context.SaveChanges());
        }

        var expected = NewThing();
        expected.Token = 20;
        AssertStored(model, expected);

        static IEnumerable<string> ModifiedAfterDetection(EntityEntry entry)
        {
            entry.DetectChanges();
            return entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name);
        }
    }

    public static IEnumerable<object[]> ComplexData
        => from s in Enum.GetValues<ChangeTrackingStrategy>()
           from c in new[] { "replace", "to null", "from null" }
           select new object[] { s, c };

    [Theory, MemberData(nameof(ComplexData))]
    public void Replaced_complex_property_of_a_notification_entity_is_found(ChangeTrackingStrategy strategy, string change)
        => EntryTestContext.KnownFailureIf(
            strategy != ChangeTrackingStrategy.Snapshot,
            "prolepsis-dotnet/efcore#445",
            "The context has no changes after the complex value was set", () =>
            {
                var model = EntryTestContext.BuildModel(
                    b => b.Entity<WithComplex>(
                        b =>
                        {
                            b.HasChangeTrackingStrategy(strategy);
                            b.Property(e => e.Id).ValueGeneratedNever();
                            b.ComplexProperty(e => e.Required);
                            b.ComplexProperty(e => e.Optional);
                        }));

                using var context = EntryTestContext.Create(model, _databaseName);
                var entity = new WithComplex
                {
                    Id = 1,
                    Required = new Address { Street = "A", Number = 1 },
                    Optional = change == "from null" ? null : new Address { Street = "B", Number = 2 }
                };
                var entry = context.Attach(entity);

                if (change == "replace")
                {
                    entity.Required = new Address { Street = "C", Number = 3 };
                }
                else
                {
                    entity.Optional = change == "to null" ? null : new Address { Street = "D", Number = 0 };
                }

                Assert.True(context.ChangeTracker.HasChanges(), "The context has no changes after the complex value was set");
                Assert.Equal(EntityState.Modified, entry.State);
                var complexEntry = entry.ComplexProperty(change == "replace" ? "Required" : "Optional");
                Assert.True(complexEntry.IsModified);
                Assert.Equal(change == "replace" ? 3 : 0, complexEntry.Property("Number").CurrentValue);
            });

    // The first property without an original value
    private static readonly string NotTrackedMessage = CoreStrings.OriginalValueNotTracked(nameof(Thing.Big), nameof(Thing));

    private static IModel BuildModel(ChangeTrackingStrategy strategy)
        => EntryTestContext.BuildModel(
            b => b.Entity<Thing>(
                b =>
                {
                    b.HasChangeTrackingStrategy(strategy);
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.Property(e => e.Token).IsConcurrencyToken();
                }));

    private void AssertStored(IModel model, Thing expected)
    {
        using var context = EntryTestContext.Create(model, _databaseName);
        AssertThing(expected, context.Set<Thing>().AsNoTracking().Single());
    }

    private static Thing NewThing()
        => new()
        {
            Id = 1,
            Name = "Name",
            Token = 10,
            Letter = 'a',
            Day = new DateOnly(2020, 1, 1),
            Span = TimeSpan.FromHours(1),
            Big = ulong.MaxValue,
            Numbers = [1, 2]
        };

    private static Thing ChangeAll(Thing thing)
    {
        thing.Name = null;
        thing.Token = 20;
        thing.Letter = 'b';
        thing.Day = DateOnly.MaxValue;
        thing.Span = null;
        thing.Big = 0;
        thing.Numbers = [];
        return thing;
    }

    private static void AssertThing(Thing expected, Thing actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.Token, actual.Token);
        Assert.Equal(expected.Letter, actual.Letter);
        Assert.Equal(expected.Day, actual.Day);
        Assert.Equal(expected.Span, actual.Span);
        Assert.Equal(expected.Big, actual.Big);
        Assert.Equal(expected.Numbers, actual.Numbers);
    }

    private abstract class Notifier : INotifyPropertyChanging, INotifyPropertyChanged
    {
        private bool _silent;

        public event PropertyChangingEventHandler? PropertyChanging;
        public event PropertyChangedEventHandler? PropertyChanged;

        protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (!_silent)
            {
                PropertyChanging?.Invoke(this, new PropertyChangingEventArgs(name));
            }

            field = value;

            if (!_silent)
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            }
        }

        protected void ChangeWithOneNotification(string? name, Action change)
        {
            PropertyChanging?.Invoke(this, new PropertyChangingEventArgs(name));
            _silent = true;
            change();
            _silent = false;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    private class Thing : Notifier
    {
        private int _id;
        private string? _name;
        private int _token;
        private char _letter;
        private DateOnly _day;
        private TimeSpan? _span;
        private ulong _big;
        private List<int>? _numbers;

        public int Id
        {
            get => _id;
            set => Set(ref _id, value);
        }

        public string? Name
        {
            get => _name;
            set => Set(ref _name, value);
        }

        public int Token
        {
            get => _token;
            set => Set(ref _token, value);
        }

        public char Letter
        {
            get => _letter;
            set => Set(ref _letter, value);
        }

        public DateOnly Day
        {
            get => _day;
            set => Set(ref _day, value);
        }

        public TimeSpan? Span
        {
            get => _span;
            set => Set(ref _span, value);
        }

        public ulong Big
        {
            get => _big;
            set => Set(ref _big, value);
        }

        public List<int>? Numbers
        {
            get => _numbers;
            set => Set(ref _numbers, value);
        }

        public void ChangeSilently(string? name, Action<Thing> change)
            => ChangeWithOneNotification(name, () => change(this));
    }

    private class WithComplex : Notifier
    {
        private int _id;
        private Address _required = null!;
        private Address? _optional;

        public int Id
        {
            get => _id;
            set => Set(ref _id, value);
        }

        public Address Required
        {
            get => _required;
            set => Set(ref _required, value);
        }

        public Address? Optional
        {
            get => _optional;
            set => Set(ref _optional, value);
        }
    }

    private class Address
    {
        public string? Street { get; set; }
        public int Number { get; set; }
    }
}
