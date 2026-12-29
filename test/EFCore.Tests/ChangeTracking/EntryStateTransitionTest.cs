// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.ObjectModel;

namespace Microsoft.EntityFrameworkCore.ChangeTracking;

public class EntryStateTransitionTest
{
    private readonly string _databaseName = EntryTestContext.NewDatabaseName();

    [Theory, InlineData(false), InlineData(true)]
    public void Setting_Modified_entity_to_Unchanged_restores_every_kind_of_value(bool fromQuery)
    {
        Seed(NewItem());

        using (var context = CreateContext())
        {
            var item = fromQuery ? context.Set<Item>().Single() : context.Attach(NewItem()).Entity;
            var entry = context.Entry(item);
            ChangeAll(item);
            context.ChangeTracker.DetectChanges();

            Assert.Equal(EntityState.Modified, entry.State);
            Assert.All(entry.Properties.Where(p => !p.Metadata.IsPrimaryKey()), p => Assert.True(p.IsModified, p.Metadata.Name));

            entry.State = EntityState.Unchanged;

            AssertItem(NewItem(), item);
            AssertInSync(entry);
            Assert.False(context.ChangeTracker.HasChanges());
            Assert.Equal(0, context.SaveChanges());
        }

        AssertStored(NewItem());
    }

    [Fact]
    public void Setting_Modified_entity_to_Unchanged_also_restores_a_change_that_was_not_detected()
    {
        Seed(NewItem());

        using (var context = CreateContext())
        {
            var item = context.Set<Item>().Single();
            var entry = context.Entry(item);
            item.Name = "Detected";
            context.ChangeTracker.DetectChanges();
            item.Amount = 99;
            item.Numbers!.Add(99);

            entry.State = EntityState.Unchanged;

            AssertItem(NewItem(), item);
            Assert.False(context.ChangeTracker.HasChanges());
            Assert.Equal(0, context.SaveChanges());
        }

        AssertStored(NewItem());
    }

    [Fact]
    public void Setting_Unchanged_entity_to_Unchanged_does_not_lose_a_change_that_was_not_detected()
    {
        Seed(NewItem());

        using (var context = CreateContext())
        {
            var item = context.Set<Item>().Single();
            var entry = context.Entry(item);
            item.Name = "Not detected";

            entry.State = EntityState.Unchanged;

            Assert.Equal(EntityState.Unchanged, entry.State);
            Assert.Equal(1, context.SaveChanges());
            AssertInSync(entry);
            Assert.Equal(0, context.SaveChanges());

            var expected = NewItem();
            expected.Name = "Not detected";
            AssertItem(expected, item);
            AssertStored(expected);
        }
    }

    [Theory,
     InlineData(EntityState.Unchanged, false),
     InlineData(EntityState.Unchanged, true),
     InlineData(EntityState.Modified, false),
     InlineData(EntityState.Modified, true)]
    public void Changed_entity_that_was_Deleted_and_tracked_again_matches_the_database_after_saving(EntityState state, bool detect)
    {
        Seed(NewItem());

        using var context = CreateContext();
        var item = context.Set<Item>().Single();
        var entry = context.Entry(item);
        ChangeAll(item);
        if (detect)
        {
            context.ChangeTracker.DetectChanges();
        }

        entry.State = EntityState.Deleted;
        entry.State = state;
        Assert.Equal(state, entry.State);

        context.SaveChanges();

        AssertInSync(entry);
        AssertStored(item);
        Assert.Equal(0, context.SaveChanges());

        // For Modified the current values are saved. What Unchanged does with them is the next test.
        if (state == EntityState.Modified)
        {
            AssertItem(ChangeAll(NewItem()), item);
            AssertStored(ChangeAll(NewItem()));
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Changed_entity_that_was_Deleted_and_set_to_Unchanged_has_the_values_of_the_database(bool detect)
    {
        Seed(NewItem());

        KnownFailure.Run(
            "prolepsis-dotnet/efcore#622", "Expected: \"Name\"" + Environment.NewLine + "Actual:   null", () =>
            {
                using var context = CreateContext();
                var item = context.Set<Item>().Single();
                var entry = context.Entry(item);
                ChangeAll(item);
                if (detect)
                {
                    context.ChangeTracker.DetectChanges();
                }

                entry.State = EntityState.Deleted;
                entry.State = EntityState.Unchanged;

                // As from Modified, and as documented for Unchanged: no value differs from the database
                AssertItem(NewItem(), item);
                Assert.False(context.ChangeTracker.HasChanges());
                Assert.Equal(0, context.SaveChanges());
                AssertInSync(entry);
                AssertStored(NewItem());
            });
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Changed_entity_that_was_Deleted_is_deleted(bool detect)
    {
        Seed(NewItem());

        using (var context = CreateContext())
        {
            var item = context.Set<Item>().Single();
            var entry = context.Entry(item);
            ChangeAll(item);
            if (detect)
            {
                context.ChangeTracker.DetectChanges();
            }

            entry.State = EntityState.Deleted;

            Assert.Equal(1, context.SaveChanges());
            Assert.Equal(EntityState.Detached, entry.State);
            Assert.Empty(context.ChangeTracker.Entries());
        }

        using (var context = CreateContext())
        {
            Assert.Empty(context.Set<Item>());
        }
    }

    [Theory,
     InlineData(EntityState.Unchanged),
     InlineData(EntityState.Modified),
     InlineData(EntityState.Deleted)]
    public void Tracked_entity_set_to_Added_is_inserted_with_its_current_values(EntityState state)
    {
        using (var context = CreateContext())
        {
            var item = context.Attach(NewItem()).Entity;
            var entry = context.Entry(item);
            ChangeAll(item);
            entry.State = state;
            entry.State = EntityState.Added;

            Assert.All(entry.Properties, p => Assert.False(p.IsModified, p.Metadata.Name));

            Assert.Equal(1, context.SaveChanges());
            AssertItem(ChangeAll(NewItem()), item);
            AssertInSync(entry);
            Assert.Equal(0, context.SaveChanges());
        }

        AssertStored(ChangeAll(NewItem()));
    }

    [Theory,
     InlineData(EntityState.Unchanged, false),
     InlineData(EntityState.Unchanged, true),
     InlineData(EntityState.Modified, false),
     InlineData(EntityState.Modified, true),
     InlineData(EntityState.Deleted, false),
     InlineData(EntityState.Deleted, true),
     InlineData(EntityState.Added, false),
     InlineData(EntityState.Added, true)]
    public void Entity_changed_while_detached_has_new_original_values_when_tracked_again(EntityState state, bool sameEntry)
        => EntryTestContext.KnownFailureIf(
            sameEntry && state != EntityState.Added,
            "prolepsis-dotnet/efcore#471",
            state == EntityState.Unchanged
                ? "Expected: Unchanged" + Environment.NewLine + "Actual:   Modified"
                : "16 out of 17 items in the collection did not pass", () =>
            {
                using var context = CreateContext();
                var item = NewItem();
                var entry = context.Attach(item);
                entry.State = EntityState.Detached;
                ChangeAll(item);

                if (!sameEntry)
                {
                    entry = context.Entry(item);
                }

                entry.State = state;

                AssertItem(ChangeAll(NewItem()), item);
                Assert.Same(item, Assert.Single(context.ChangeTracker.Entries()).Entity);
                Assert.Equal(state, entry.State);
                AssertInSync(entry);
                Assert.Equal(state, entry.State);
            });

    [Fact]
    public void Entity_changed_while_detached_and_tracked_again_with_the_same_entry_is_not_saved()
    {
        Seed(NewItem());

        KnownFailure.Run(
            "prolepsis-dotnet/efcore#471", "The entity has changes after it was tracked again", () =>
            {
                using (var context = CreateContext())
                {
                    var item = context.Set<Item>().Single();
                    var entry = context.Entry(item);
                    entry.State = EntityState.Detached;
                    item.Name = "While detached";
                    entry.State = EntityState.Unchanged;

                    Assert.False(context.ChangeTracker.HasChanges(), "The entity has changes after it was tracked again");
                    Assert.Equal(0, context.SaveChanges());

                    item.Amount = 5;
                    Assert.Equal(1, context.SaveChanges());
                }

                // Same as with Attach: only the change made while tracked is saved
                var expected = NewItem();
                expected.Amount = 5;
                AssertStored(expected);
            });
    }

    [Theory, InlineData(EntityState.Unchanged), InlineData(EntityState.Modified), InlineData(EntityState.Deleted)]
    public void Added_entity_with_temporary_key_stays_Added_when_the_state_change_throws(EntityState state)
    {
        using (var context = CreateContext())
        {
            var item = NewItem();
            var entry = context.Add(item);
            entry.Property(e => e.Id).IsTemporary = true;

            Assert.Equal(
                CoreStrings.TempValuePersists(nameof(Item.Id), nameof(Item), state),
                Assert.Throws<InvalidOperationException>(() => entry.State = state).Message);

            Assert.Equal(EntityState.Added, entry.State);
            Assert.True(entry.Property(e => e.Id).IsTemporary);
            Assert.Same(item, Assert.Single(context.ChangeTracker.Entries()).Entity);

            entry.Property(e => e.Id).IsTemporary = false;
            Assert.Equal(1, context.SaveChanges());
            AssertInSync(entry);
            Assert.Equal(0, context.SaveChanges());
        }

        AssertStored(NewItem());
    }

    public enum Undo
    {
        IsModified,
        State,
        SetValues,
        SetClonedValues
    }

    public static IEnumerable<object[]> UndoData
        => from undo in Enum.GetValues<Undo>()
           from property in new[]
           {
               nameof(Item.Numbers), nameof(Item.Codes), nameof(Item.Tags), nameof(Item.Observable), nameof(Item.Box),
               nameof(Item.DeepBytes), nameof(Item.Sizes)
           }
           select new object[] { undo, property };

    [Theory, MemberData(nameof(UndoData))]
    public void Value_changed_in_place_can_be_undone_and_changed_in_place_again(Undo undo, string property)
    {
        Seed(NewItem());

        EntryTestContext.KnownFailureIf(
            undo == Undo.State,
            "prolepsis-dotnet/efcore#468",
            "Expected: " + ChangedInPlaceText(property), () =>
            {
                using (var context = CreateContext())
                {
                    var item = context.Set<Item>().Single();
                    var entry = context.Entry(item);

                    ChangeInPlace(item, property, 1);
                    context.ChangeTracker.DetectChanges();
                    Assert.True(entry.Property(property).IsModified);

                    switch (undo)
                    {
                        case Undo.IsModified:
                            entry.Property(property).IsModified = false;
                            break;
                        case Undo.State:
                            entry.State = EntityState.Unchanged;
                            break;
                        case Undo.SetValues:
                            entry.CurrentValues.SetValues(entry.OriginalValues);
                            break;
                        case Undo.SetClonedValues:
                            entry.CurrentValues.SetValues(entry.OriginalValues.Clone());
                            break;
                    }

                    AssertItem(NewItem(), item);

                    ChangeInPlace(item, property, 2);
                    context.SaveChanges();

                    AssertInSync(entry);
                    Assert.Equal(0, context.SaveChanges());
                }

                var expected = NewItem();
                ChangeInPlace(expected, property, 2);
                AssertStored(expected);
            });
    }

    [Theory, MemberData(nameof(UndoData))]
    public void Original_value_is_not_changed_by_a_change_in_place_after_undo(Undo undo, string property)
        => EntryTestContext.KnownFailureIf(
            undo != Undo.IsModified,
            "prolepsis-dotnet/efcore#468",
            "Actual:   " + ChangedInPlaceText(property), () =>
            {
                using var context = CreateContext();
                var item = NewItem();
                var entry = context.Attach(item);

                ChangeInPlace(item, property, 1);
                context.ChangeTracker.DetectChanges();

                switch (undo)
                {
                    case Undo.IsModified:
                        entry.Property(property).IsModified = false;
                        break;
                    case Undo.State:
                        entry.State = EntityState.Unchanged;
                        break;
                    case Undo.SetValues:
                        entry.CurrentValues.SetValues(entry.OriginalValues);
                        break;
                    case Undo.SetClonedValues:
                        entry.CurrentValues.SetValues(entry.OriginalValues.Clone());
                        break;
                }

                ChangeInPlace(item, property, 2);
                context.ChangeTracker.DetectChanges();

                AssertItem(NewItem(), (Item)entry.OriginalValues.ToObject());
                Assert.Equal(EntityState.Modified, entry.State);
            });

    private static string ChangedInPlaceText(string property)
        => property switch
        {
            nameof(Item.Numbers) => "[1, 2, 20]",
            nameof(Item.Codes) => "[1, 20]",
            nameof(Item.Tags) => "[\"a\", \"t2\"]",
            nameof(Item.Observable) => "\"o2\"",
            nameof(Item.Sizes) => "[20, null]",
            nameof(Item.Box) => "20",
            _ => "[20, 2]"
        };

    [Theory, InlineData(false), InlineData(true)]
    public void Undone_property_is_not_modified_when_another_property_is_changed_later(bool clearFlag)
        => EntryTestContext.KnownFailureIf(
            !clearFlag,
            "prolepsis-dotnet/efcore#472",
            "Actual:   [\"Amount\", \"Name\"]", () =>
            {
                using var context = CreateContext();
                var item = NewItem();
                var entry = context.Attach(item);
                item.Name = "Undone";
                context.ChangeTracker.DetectChanges();
                if (clearFlag)
                {
                    entry.Property(e => e.Name).IsModified = false;
                }
                else
                {
                    entry.State = EntityState.Unchanged;
                }

                item.Amount = 5;
                context.ChangeTracker.DetectChanges();

                Assert.Equal(
                    new[] { nameof(Item.Amount) },
                    entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name).ToArray());
            });

    [Fact]
    public void Value_changed_in_place_without_undo_is_saved_each_time()
    {
        Seed(NewItem());
        var expected = NewItem();

        foreach (var property in UndoData.Select(d => (string)d[1]).Distinct())
        {
            using var context = CreateContext();
            var item = context.Set<Item>().Single();
            for (var i = 1; i <= 3; i++)
            {
                ChangeInPlace(expected, property, i);
                ChangeInPlace(item, property, i);
                Assert.Equal(1, context.SaveChanges());
                AssertInSync(context.Entry(item));
                Assert.Equal(0, context.SaveChanges());
                AssertItem(expected, item);
                AssertStored(expected);
            }
        }
    }

    public static IEnumerable<object[]> KeyChangeData
        => from type in new[]
           {
               nameof(Int32), nameof(Byte), nameof(Char), nameof(String), nameof(Guid), nameof(DateOnly), nameof(TimeSpan)
           }
           from useUpdate in new[] { false, true }
           from other in new[] { "tracked", "not tracked", "missing" }
           select new object[] { type, useUpdate, other };

    [Theory, MemberData(nameof(KeyChangeData))]
    public void Changed_key_that_was_not_detected_is_not_saved_by_marking_the_entity_Modified(string type, bool useUpdate, string other)
    {
        switch (type)
        {
            case nameof(Int32):
                KeyChange([1, 2, 3], useUpdate, other);
                break;
            case nameof(Byte):
                KeyChange<byte>([1, 2, 3], useUpdate, other);
                break;
            case nameof(Char):
                KeyChange(['a', 'A', 'b'], useUpdate, other);
                break;
            case nameof(String):
                KeyChange(["a", "A", ""], useUpdate, other);
                break;
            case nameof(Guid):
                KeyChange([new Guid(1, 0, 0, new byte[8]), new Guid(2, 0, 0, new byte[8]), Guid.Empty], useUpdate, other);
                break;
            case nameof(DateOnly):
                KeyChange([new DateOnly(2000, 1, 1), DateOnly.MaxValue, DateOnly.MinValue], useUpdate, other);
                break;
            default:
                KeyChange([TimeSpan.FromTicks(1), TimeSpan.Zero, TimeSpan.MinValue], useUpdate, other);
                break;
        }
    }

    // The key of the first row is changed to the key of the second row, or to a key that no row has
    private static void KeyChange<TKey>(TKey[] keys, bool useUpdate, string other)
        where TKey : notnull
    {
        var target = other == "missing" ? 2 : 1;
        var databaseName = EntryTestContext.NewDatabaseName();
        var model = EntryTestContext.BuildModel(b => b.Entity<Keyed<TKey>>().Property(e => e.Id).ValueGeneratedNever());
        EntryTestContext.Seed(
            model, databaseName,
            new Keyed<TKey> { Id = keys[0], Name = "One" },
            new Keyed<TKey> { Id = keys[1], Name = "Two" });
        var noError = $"No error for the changed key of type {typeof(TKey).Name}.";

        EntryTestContext.KnownFailureIf(
            other != "tracked",
            "prolepsis-dotnet/efcore#240",
            other == "missing" ? "Actual:   typeof(Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException)" : noError, () =>
            {
                using (var context = EntryTestContext.Create(model, databaseName))
                {
                    var entity = context.Set<Keyed<TKey>>().Single(e => e.Name == "One");
                    if (other == "tracked")
                    {
                        context.Set<Keyed<TKey>>().Load();
                    }

                    var entry = context.Entry(entity);
                    entity.Id = keys[target];
                    entity.Name = "Changed";

                    var exception = Record.Exception(
                        () =>
                        {
                            if (useUpdate)
                            {
                                context.Update(entity);
                            }
                            else
                            {
                                entry.State = EntityState.Modified;
                            }

                            context.SaveChanges();
                        });

                    Assert.True(exception != null, noError);
                    Assert.IsType<InvalidOperationException>(exception);

                    // With another tracked instance the refusal is the identity conflict, else the read-only key
                    var entityType = entry.Metadata.DisplayName();
                    Assert.StartsWith(
                        other == "tracked"
                            ? CoreStrings.IdentityConflict(entityType, "{'Id'}")
                            : CoreStrings.KeyReadOnly(nameof(Keyed<TKey>.Id), entityType),
                        exception.Message);
                }

                using (var context = EntryTestContext.Create(model, databaseName))
                {
                    Assert.Equal(["One", "Two"], context.Set<Keyed<TKey>>().Select(e => e.Name).ToList().Order());
                }
            });
    }

    [Theory,
     InlineData("b", false, false),
     InlineData("b", false, true),
     InlineData("b", true, false),
     InlineData("b", true, true),
     InlineData(null, false, false),
     InlineData(null, true, true),
     InlineData("", false, false),
     InlineData("", true, true)]
    public void Changed_property_that_must_not_change_after_saving_throws_when_the_entity_is_marked_Modified(
        string? value,
        bool useUpdate,
        bool changeFirst)
    {
        var model = EntryTestContext.BuildModel(b => b.Entity<WithReadOnly>(
            b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.Property(e => e.Code).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
            }));
        EntryTestContext.Seed(model, _databaseName, new WithReadOnly { Id = 1, Code = "a", Name = "One" });

        EntryTestContext.KnownFailureIf(
            changeFirst,
            "prolepsis-dotnet/efcore#240",
            "Assert.Throws() Failure: No exception was thrown"
            + Environment.NewLine
            + "Expected: typeof(System.InvalidOperationException)", () =>
            {
                using (var context = EntryTestContext.Create(model, _databaseName))
                {
                    var entity = context.Set<WithReadOnly>().Single();
                    var entry = context.Entry(entity);
                    if (changeFirst)
                    {
                        entity.Code = value;
                    }

                    if (useUpdate)
                    {
                        context.Update(entity);
                    }
                    else
                    {
                        entry.State = EntityState.Modified;
                    }

                    entity.Code = value;

                    Assert.Equal(
                        CoreStrings.PropertyReadOnlyAfterSave(nameof(WithReadOnly.Code), nameof(WithReadOnly)),
                        Assert.Throws<InvalidOperationException>(() => context.SaveChanges()).Message);
                }

                using (var context = EntryTestContext.Create(model, _databaseName))
                {
                    Assert.Equal("a", context.Set<WithReadOnly>().Single().Code);
                }
            });
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Unchanged_property_that_must_not_change_after_saving_does_not_throw_when_the_entity_is_marked_Modified(bool useUpdate)
    {
        var model = EntryTestContext.BuildModel(b => b.Entity<WithReadOnly>(
            b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.Property(e => e.Code).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
            }));
        EntryTestContext.Seed(model, _databaseName, new WithReadOnly { Id = 1, Code = "a", Name = "One" });

        using (var context = EntryTestContext.Create(model, _databaseName))
        {
            var entity = context.Set<WithReadOnly>().Single();
            var entry = context.Entry(entity);
            entity.Name = "Two";
            entity.Code = new string('a', 1);

            if (useUpdate)
            {
                context.Update(entity);
            }
            else
            {
                entry.State = EntityState.Modified;
            }

            Assert.False(entry.Property(e => e.Code).IsModified);
            Assert.Equal(1, context.SaveChanges());
            AssertInSync(entry);
            Assert.Equal(0, context.SaveChanges());
        }

        using (var context = EntryTestContext.Create(model, _databaseName))
        {
            var stored = context.Set<WithReadOnly>().Single();
            Assert.Equal(("a", "Two"), (stored.Code, stored.Name));
        }
    }

    [Theory, InlineData(EntityState.Unchanged), InlineData(EntityState.Modified), InlineData(EntityState.Deleted)]
    public void Entity_stays_tracked_in_its_state_when_the_value_generator_throws(EntityState state)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#473", $"Expected: {state}" + Environment.NewLine + "Actual:   Detached", () =>
            {
                var model = EntryTestContext.BuildModel(b => b.Entity<WithReadOnly>(
                    b =>
                    {
                        b.Property(e => e.Id).ValueGeneratedNever();
                        b.Property(e => e.Code).ValueGeneratedOnAdd().HasValueGenerator<ThrowingGenerator>();
                    }));

                using var context = EntryTestContext.Create(model, _databaseName);
                var entity = new WithReadOnly { Id = 1, Code = "a", Name = "One" };
                var entry = context.Attach(entity);
                entry.State = state;
                entity.Code = null;

                Assert.Equal("Generator", Assert.Throws<NotImplementedException>(() => entry.State = EntityState.Added).Message);

                Assert.Equal(state, entry.State);
                Assert.Same(entity, Assert.Single(context.ChangeTracker.Entries()).Entity);
                Assert.Equal(state != EntityState.Unchanged, context.ChangeTracker.HasChanges());
            });

    private class ThrowingGenerator : ValueGenerator<string>
    {
        public override bool GeneratesTemporaryValues
            => false;

        public override string Next(EntityEntry entry)
            => throw new NotImplementedException("Generator");
    }

    [Theory, InlineData(1), InlineData(2), InlineData(3), InlineData(4), InlineData(6), InlineData(7), InlineData(10), InlineData(11)]
    public void Entity_is_Unchanged_when_no_property_is_modified_any_more_whatever_the_number_of_navigations(int navigations)
    {
        var model = EntryTestContext.BuildModel(b => BuildHub(b, navigations));
        EntryTestContext.Seed(model, _databaseName, new Hub { Id = 1, Name = "One" });

        EntryTestContext.KnownFailureIf(
            navigations > 3,
            "prolepsis-dotnet/efcore#474",
            "Expected: Unchanged" + Environment.NewLine + "Actual:   Modified", () =>
            {
                using (var context = EntryTestContext.Create(model, _databaseName))
                {
                    var hub = new Hub { Id = 1, Name = "Two" };
                    var entry = context.Attach(hub);
                    Assert.Equal(navigations, entry.Collections.Count());

                    entry.State = EntityState.Modified;
                    foreach (var property in entry.Properties)
                    {
                        property.IsModified = false;
                    }

                    Assert.All(entry.Properties, p => Assert.False(p.IsModified));
                    Assert.Equal(EntityState.Unchanged, entry.State);
                    Assert.False(context.ChangeTracker.HasChanges());
                    Assert.Equal(0, context.SaveChanges());

                    hub.Name = "Three";
                    Assert.Equal(1, context.SaveChanges());
                    Assert.Equal(EntityState.Unchanged, entry.State);
                    Assert.Equal("Three", entry.Property(e => e.Name).OriginalValue);
                    Assert.Equal(0, context.SaveChanges());
                }

                using (var context = EntryTestContext.Create(model, _databaseName))
                {
                    Assert.Equal("Three", context.Set<Hub>().Single().Name);
                }
            });
    }

    [Theory, InlineData(3), InlineData(4), InlineData(10)]
    public void Loaded_flags_of_navigations_are_independent_of_modified_flags_of_properties(int navigations)
    {
        var model = EntryTestContext.BuildModel(b => BuildHub(b, navigations));

        using var context = EntryTestContext.Create(model, _databaseName);
        var entry = context.Attach(new Hub { Id = 1, Name = "One" });
        var names = entry.Collections.Select(c => c.Metadata.Name).ToList();

        foreach (var name in names)
        {
            entry.Collection(name).IsLoaded = true;
            Assert.Equal(EntityState.Unchanged, entry.State);
        }

        entry.State = EntityState.Modified;
        Assert.All(names, n => Assert.True(entry.Collection(n).IsLoaded));

        entry.Collection(names[^1]).IsLoaded = false;
        Assert.True(entry.Property(e => e.Name).IsModified);

        entry.State = EntityState.Unchanged;
        Assert.All(names.SkipLast(1), n => Assert.True(entry.Collection(n).IsLoaded));
        Assert.False(entry.Collection(names[^1]).IsLoaded);
        Assert.False(entry.Property(e => e.Name).IsModified);
    }

    private static void BuildHub(ModelBuilder modelBuilder, int navigations)
    {
        modelBuilder.Entity<Hub>().Property(e => e.Id).ValueGeneratedNever();
        foreach (var property in typeof(Hub).GetProperties().Where(p => p.PropertyType == typeof(List<Leaf>)))
        {
            if (int.Parse(property.Name[1..]) <= navigations)
            {
                modelBuilder.Entity<Hub>().HasMany(typeof(Leaf), property.Name).WithOne().HasForeignKey("Fk" + property.Name);
            }
            else
            {
                modelBuilder.Entity<Hub>().Ignore(property.Name);
            }
        }
    }

    [Theory,
     InlineData(29, false),
     InlineData(29, true),
     InlineData(30, false),
     InlineData(30, true),
     InlineData(31, false),
     InlineData(31, true),
     InlineData(60, false),
     InlineData(61, false),
     InlineData(61, true)]
    public void Wide_entity_can_be_changed_undone_and_saved(int count, bool shadow)
    {
        // The key is one more property
        var names = Enumerable.Range(0, count - 1).Select(i => "P" + i.ToString("00")).ToList();
        var model = EntryTestContext.BuildModel(
            b =>
            {
                var entity = b.Entity<Wide>();
                entity.Property(e => e.Id).ValueGeneratedNever();
                for (var i = 0; i < names.Count; i++)
                {
                    if (shadow)
                    {
                        entity.Property(WideType(i), names[i]);
                    }
                    else
                    {
                        entity.IndexerProperty(WideType(i), names[i]);
                    }
                }
            });

        using (var context = EntryTestContext.Create(model, _databaseName))
        {
            var entry = context.Entry(new Wide { Id = 1 });
            SetAll(entry, 1);
            entry.State = EntityState.Added;
            Assert.Equal(1, context.SaveChanges());
        }

        using (var context = EntryTestContext.Create(model, _databaseName))
        {
            var entry = context.Entry(context.Set<Wide>().Single());
            AssertAll(entry.CurrentValues, 1);
            AssertAll(entry.OriginalValues, 1);

            SetAll(entry, 2);
            AssertAll(entry.CurrentValues, 2);
            AssertAll(entry.OriginalValues, 1);
            Assert.All(names, n => Assert.True(entry.Property(n).IsModified, n));

            entry.State = EntityState.Unchanged;
            AssertAll(entry.CurrentValues, 1);
            Assert.All(names, n => Assert.False(entry.Property(n).IsModified, n));
        }

        using (var context = EntryTestContext.Create(model, _databaseName))
        {
            var entry = context.Entry(context.Set<Wide>().Single());
            foreach (var i in new[] { 0, 28, 29, 30, names.Count - 1 }.Where(i => i < names.Count).Distinct())
            {
                entry.Property(names[i]).CurrentValue = WideValue(i, 3);
                Assert.Equal([names[i]], entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name));
                Assert.Equal(1, context.SaveChanges());
                Assert.Equal(WideValue(i, 3), entry.Property(names[i]).OriginalValue);
                Assert.Equal(0, context.SaveChanges());

                using var newContext = EntryTestContext.Create(model, _databaseName);
                Assert.Equal(WideValue(i, 3), newContext.Entry(newContext.Set<Wide>().Single()).Property(names[i]).CurrentValue);
                entry.Property(names[i]).CurrentValue = WideValue(i, 1);
                Assert.Equal(1, context.SaveChanges());
            }
        }

        void SetAll(EntityEntry entry, int version)
        {
            for (var i = 0; i < names.Count; i++)
            {
                entry.Property(names[i]).CurrentValue = WideValue(i, version);
            }
        }

        void AssertAll(PropertyValues values, int version)
        {
            for (var i = 0; i < names.Count; i++)
            {
                Assert.Equal(WideValue(i, version), values[names[i]]);
            }
        }
    }

    private static Type WideType(int index)
        => WideValue(index, 1)!.GetType();

    private static object WideValue(int index, int version)
        => (index % 13) switch
        {
            0 => index * 10 + version,
            1 => $"{index}-{version}",
            2 => (short)(index * 10 + version),
            3 => (char)('a' + index % 7 + version),
            4 => index + version / 4m,
            5 => new DateOnly(2000 + version, 1, 1 + index % 28),
            6 => new TimeOnly(version, index % 60),
            7 => TimeSpan.FromSeconds(index * 10 + version),
            8 => (sbyte)(-index - version),
            9 => (ulong)(index * 10 + version),
            10 => index + version / 4.0,
            11 => new DateTimeOffset(2000 + version, 1, 1 + index % 28, 0, 0, 0, TimeSpan.FromHours(version)),
            _ => new Guid(index, (short)version, 0, new byte[8])
        };

    private class Wide
    {
        private readonly Dictionary<string, object?> _values = [];

        public int Id { get; set; }

        public object? this[string name]
        {
            get => _values.GetValueOrDefault(name);
            set => _values[name] = value;
        }
    }

    private void Seed(Item item)
        => EntryTestContext.Seed(ItemModel, _databaseName, item);

    private DbContext CreateContext()
        => EntryTestContext.Create(ItemModel, _databaseName);

    private void AssertStored(Item expected)
    {
        using var context = CreateContext();
        AssertItem(expected, context.Set<Item>().AsNoTracking().Single());
    }

    private static void AssertInSync(EntityEntry entry)
    {
        Assert.All(
            entry.Properties, p =>
            {
                if (p.CurrentValue is Box current)
                {
                    Assert.Equal(current.Value, ((Box)p.OriginalValue!).Value);
                }
                else
                {
                    Assert.Equal(p.CurrentValue, p.OriginalValue);
                }
            });
    }

    private static Item NewItem()
        => new()
        {
            Id = 1,
            Name = "Name",
            Amount = 7,
            Price = 1.5m,
            Small = 3,
            Unsigned = uint.MaxValue,
            Letter = 'ä',
            Day = new DateOnly(2020, 2, 29),
            Time = new TimeOnly(23, 59, 59, 999),
            Span = TimeSpan.FromTicks(1),
            Numbers = [1, 2],
            Codes = [1, 2],
            Tags = ["a", null],
            Observable = ["x", "y"],
            Sizes = [1, null],
            Box = new Box { Value = 1 },
            DeepBytes = [1, 2]
        };

    private static Item ChangeAll(Item item)
    {
        item.Name = null;
        item.Amount = 0;
        item.Price = null;
        item.Small = 0;
        item.Unsigned = 0;
        item.Letter = '\0';
        item.Day = default;
        item.Time = default;
        item.Span = TimeSpan.MaxValue;
        item.Numbers = null;
        item.Codes = [];
        item.Tags = ["a", ""];
        item.Observable = [];
        item.Sizes = [1, 0];
        item.Box = new Box { Value = 2 };
        item.DeepBytes = [];
        return item;
    }

    private static void ChangeInPlace(Item item, string property, int version)
    {
        switch (property)
        {
            case nameof(Item.Numbers):
                item.Numbers!.Add(10 * version);
                break;
            case nameof(Item.Codes):
                item.Codes![1] = 10 * version;
                break;
            case nameof(Item.Tags):
                item.Tags![1] = "t" + version;
                break;
            case nameof(Item.Observable):
                item.Observable!.Insert(0, "o" + version);
                break;
            case nameof(Item.Sizes):
                item.Sizes![0] = (short)(10 * version);
                break;
            case nameof(Item.Box):
                item.Box!.Value = 10 * version;
                break;
            default:
                item.DeepBytes![0] = (byte)(10 * version);
                break;
        }
    }

    private static void AssertItem(Item expected, Item actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.Amount, actual.Amount);
        Assert.Equal(expected.Price, actual.Price);
        Assert.Equal(expected.Small, actual.Small);
        Assert.Equal(expected.Unsigned, actual.Unsigned);
        Assert.Equal(expected.Letter, actual.Letter);
        Assert.Equal(expected.Day, actual.Day);
        Assert.Equal(expected.Time, actual.Time);
        Assert.Equal(expected.Span, actual.Span);
        Assert.Equal(expected.Numbers, actual.Numbers);
        Assert.Equal(expected.Codes, actual.Codes);
        Assert.Equal(expected.Tags, actual.Tags);
        Assert.Equal(expected.Observable, actual.Observable);
        Assert.Equal(expected.Sizes, actual.Sizes);
        Assert.Equal(expected.Box?.Value, actual.Box?.Value);
        Assert.Equal(expected.DeepBytes, actual.DeepBytes);
    }

    private static readonly IModel ItemModel = EntryTestContext.BuildModel(
        b => b.Entity<Item>(
            b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.Property(e => e.DeepBytes).Metadata.SetValueComparer(new ArrayStructuralComparer<byte>());
                b.Property(e => e.Box).HasConversion(
                    v => v!.Value, v => new Box { Value = v },
                    new ValueComparer<Box>(
                        (l, r) => l == null || r == null ? l == r : l.Value == r.Value,
                        v => v.Value,
                        v => new Box { Value = v.Value }));
            }));

    private class Item
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int Amount { get; set; }
        public decimal? Price { get; set; }
        public sbyte Small { get; set; }
        public uint Unsigned { get; set; }
        public char Letter { get; set; }
        public DateOnly Day { get; set; }
        public TimeOnly Time { get; set; }
        public TimeSpan Span { get; set; }
        public List<int>? Numbers { get; set; }
        public int[]? Codes { get; set; }
        public List<string?>? Tags { get; set; }
        public ObservableCollection<string>? Observable { get; set; }
        public IList<short?>? Sizes { get; set; }
        public Box? Box { get; set; }
        public byte[]? DeepBytes { get; set; }
    }

    private class Box
    {
        public int Value { get; set; }
    }

    private class Keyed<TKey>
    {
        public TKey Id { get; set; } = default!;
        public string? Name { get; set; }
    }

    private class WithReadOnly
    {
        public int Id { get; set; }
        public string? Code { get; set; }
        public string? Name { get; set; }
    }

    private class Hub
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public List<Leaf> L1 { get; set; } = [];
        public List<Leaf> L2 { get; set; } = [];
        public List<Leaf> L3 { get; set; } = [];
        public List<Leaf> L4 { get; set; } = [];
        public List<Leaf> L5 { get; set; } = [];
        public List<Leaf> L6 { get; set; } = [];
        public List<Leaf> L7 { get; set; } = [];
        public List<Leaf> L8 { get; set; } = [];
        public List<Leaf> L9 { get; set; } = [];
        public List<Leaf> L10 { get; set; } = [];
        public List<Leaf> L11 { get; set; } = [];
    }

    private class Leaf
    {
        public int Id { get; set; }
    }
}
