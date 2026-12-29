// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

// ReSharper disable MethodHasAsyncOverload

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Saves entities after unusual sequences of state changes, undo, reload, and use of the entries.
/// </summary>
public abstract class EntryStatesUpdateTestBase(NonSharedFixture fixture)
    : NonSharedModelTestBase(fixture), IClassFixture<NonSharedFixture>
{
    protected override string NonSharedStoreName
        => "EntryStatesUpdateTest";

    /// <summary>
    ///     The values that are stored for each type. A provider replaces the ones it can't store.
    /// </summary>
    protected virtual object[] GetValues(string type)
        => type switch
        {
            nameof(Boolean) => [false, true],
            nameof(Byte) => [(byte)0, (byte)1, byte.MaxValue],
            nameof(SByte) => [(sbyte)0, sbyte.MinValue, sbyte.MaxValue],
            nameof(Int16) => [(short)0, short.MinValue, short.MaxValue],
            nameof(UInt16) => [(ushort)0, (ushort)(short.MaxValue + 1), ushort.MaxValue],
            nameof(Int32) => [0, int.MinValue, int.MaxValue],
            nameof(UInt32) => [0u, (uint)int.MaxValue + 1, uint.MaxValue],
            nameof(Int64) => [0L, long.MinValue, long.MaxValue],
            nameof(UInt64) => [0ul, (ulong)long.MaxValue + 1, ulong.MaxValue],
            nameof(Char) => ['a', 'A', 'é', '\'', ' '],
            nameof(Single) => [0f, float.MinValue, float.MaxValue, 0.1f, float.PositiveInfinity],
            nameof(Double) => [0d, double.MinValue, double.MaxValue, 0.1, double.NegativeInfinity],
            nameof(Decimal) => [0m, -99999999999999.9999m, 99999999999999.9999m, 0.0001m],
            nameof(String) => ["", " ", "a", "A", "a ", "It's \"quoted\"", "日本語", new string('x', 5000)],
            nameof(Guid) => [Guid.Empty, new Guid("11111111-2222-3333-4444-555555555555"), Guid.AllBitsSet],
            nameof(DateTime) => [default(DateTime), DateTime.MaxValue, new DateTime(2020, 2, 29).AddTicks(1)],
            nameof(DateTimeOffset) =>
            [
                new DateTimeOffset(2020, 2, 29, 12, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2020, 2, 29, 13, 0, 0, TimeSpan.FromHours(1)),
                new DateTimeOffset(2020, 2, 29, 1, 30, 0, TimeSpan.FromHours(-10.5)),
                default(DateTimeOffset)
            ],
            nameof(DateOnly) => [DateOnly.MinValue, DateOnly.MaxValue, new DateOnly(2020, 2, 29)],
            nameof(TimeOnly) => [TimeOnly.MinValue, TimeOnly.MaxValue, new TimeOnly(1)],
            nameof(TimeSpan) => [TimeSpan.Zero, TimeSpan.FromTicks(1), TimeSpan.FromDays(-2), TimeSpan.MaxValue],
            nameof(ByteEnum) => [default(ByteEnum), ByteEnum.Max, (ByteEnum)77],
            nameof(ULongEnum) => [default(ULongEnum), ULongEnum.Max],
            nameof(RecordStruct) => [default(RecordStruct), new RecordStruct(1), new RecordStruct(-1)],
            _ => throw new UnreachableException()
        };

    public static IEnumerable<object[]> TypeData
        => new[]
        {
            nameof(Boolean), nameof(Byte), nameof(SByte), nameof(Int16), nameof(UInt16), nameof(Int32), nameof(UInt32), nameof(Int64),
            nameof(UInt64), nameof(Char), nameof(Single), nameof(Double), nameof(Decimal), nameof(String), nameof(Guid), nameof(DateTime),
            nameof(DateTimeOffset), nameof(DateOnly), nameof(TimeOnly), nameof(TimeSpan), nameof(ByteEnum), nameof(ULongEnum),
            nameof(RecordStruct)
        }.Select(t => new object[] { t });

    private Task ForType(string method, string type)
    {
        var values = GetValues(type);
        return (Task)typeof(EntryStatesUpdateTestBase).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
            .MakeGenericMethod(values[0].GetType(), values[0] is string ? typeof(string) : typeof(Nullable<>).MakeGenericType(values[0].GetType()))
            .Invoke(this, BindingFlags.DoNotWrapExceptions, null, [values], null)!;
    }

    [Theory, MemberData(nameof(TypeData))]
    public virtual Task Every_change_of_a_value_is_saved_and_reloaded(string type)
        => ForType(nameof(SaveAndReload), type);

    private async Task SaveAndReload<T, TNullable>(object[] values)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: b => b.Entity<Holder<T, TNullable>>(
                b =>
                {
                    b.ToTable("Holder");
                    b.Property(e => e.Id).ValueGeneratedNever();
                    if (typeof(T) == typeof(decimal))
                    {
                        b.Property(e => e.Value).HasPrecision(18, 4);
                        b.Property(e => e.NullableValue).HasPrecision(18, 4);
                    }
                    else if (typeof(T) == typeof(RecordStruct))
                    {
                        b.Property(e => e.Value).HasConversion(new RecordStructConverter());
                        b.Property(e => e.NullableValue).HasConversion(new RecordStructConverter());
                    }
                }),
            seed: async context =>
            {
                context.Add(new Holder<T, TNullable> { Id = 1, Value = (T)values[0] });
                await context.SaveChangesAsync();
            });

        object?[] all = [null, .. values];
        using var context = contextFactory.CreateDbContext();
        var holder = context.Set<Holder<T, TNullable>>().Single();
        var entry = context.Entry(holder);
        for (var i = 0; i < all.Length; i++)
        {
            for (var j = 0; j < all.Length; j++)
            {
                if (i == j)
                {
                    continue;
                }

                await Change(all[i]);
                await Change(all[j]);
            }
        }

        // Changed by another context, then reloaded
        foreach (var value in all)
        {
            using (var otherContext = contextFactory.CreateDbContext())
            {
                var other = otherContext.Set<Holder<T, TNullable>>().Single();
                Set(other, value);
                await otherContext.SaveChangesAsync();
            }

            await entry.ReloadAsync();
            AssertValues(value, entry);
            Assert.Equal(EntityState.Unchanged, entry.State);
            Assert.Equal(0, await context.SaveChangesAsync());
        }

        async Task Change(object? value)
        {
            var isChange = value is DateTimeOffset newOffset && holder.NullableValue is DateTimeOffset oldOffset
                ? !newOffset.EqualsExact(oldOffset)
                : !Equals(value, holder.NullableValue);
            Set(holder, value);
            Assert.Equal(isChange ? 1 : 0, await context.SaveChangesAsync());
            AssertValues(value, entry);
            Assert.Equal(EntityState.Unchanged, entry.State);
            Assert.Equal(0, await context.SaveChangesAsync());

            using var newContext = contextFactory.CreateDbContext();
            AssertValues(value, newContext.Entry(newContext.Set<Holder<T, TNullable>>().Single()));
        }

        void Set(Holder<T, TNullable> target, object? value)
        {
            target.NullableValue = (TNullable?)value;
            target.Value = (T)(value ?? values[0]);
        }

        void AssertValues(object? value, EntityEntry<Holder<T, TNullable>> actual)
        {
            Assert.Equal(Exact(value), Exact(actual.Entity.NullableValue));
            Assert.Equal(Exact(value ?? values[0]), Exact(actual.Entity.Value));
            Assert.Equal(Exact(value), Exact(actual.Property(e => e.NullableValue).OriginalValue));
            Assert.Equal(Exact(value ?? values[0]), Exact(actual.Property(e => e.Value).OriginalValue));
        }
    }

    [Theory, MemberData(nameof(TypeData))]
    public virtual Task Lists_of_every_type_are_saved_after_changes_in_place(string type)
        => ForType(nameof(SaveLists), type);

    // JSON has no infinity
    private static bool IsJsonValue(object value)
        => value is not float.PositiveInfinity and not double.NegativeInfinity;

    private async Task SaveLists<T, TNullable>(object[] values)
    {
        values = values.Where(IsJsonValue).ToArray();
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: b => b.Entity<ListHolder<T, TNullable>>(
                b =>
                {
                    b.ToTable("ListHolder");
                    b.Property(e => e.Id).ValueGeneratedNever();
                    if (typeof(T) == typeof(RecordStruct))
                    {
                        b.PrimitiveCollection(e => e.List).ElementType().HasConversion(typeof(RecordStructConverter));
                        b.PrimitiveCollection(e => e.Array).ElementType().HasConversion(typeof(RecordStructConverter));
                    }
                }),
            seed: async context =>
            {
                context.Add(new ListHolder<T, TNullable> { Id = 1, List = [(T)values[0]], Array = null });
                await context.SaveChangesAsync();
            });

        using var context = contextFactory.CreateDbContext();
        var holder = context.Set<ListHolder<T, TNullable>>().Single();
        Assert.Equal([(T)values[0]], holder.List);
        var expected = new ListHolder<T, TNullable> { Id = 1, List = [(T)values[0]], Array = null };

        await Check(h => h.List!.Clear());
        await Check(h => h.List!.Add((T)values[0]));
        await Check(h => h.List!.Add((T)values[1]));
        await Check(h => h.List!.Reverse());
        await Check(h => h.List!.AddRange(values.Cast<T>()));
        await Check(h => h.List![^1] = (T)values[0]);
        await Check(h => h.List!.RemoveAt(0));
        await Check(h => h.List = null);
        await Check(h => h.List = []);
        await Check(h => h.Array = []);
        await Check(h => h.Array = new TNullable?[1]);
        await Check(h => h.Array![0] = (TNullable)values[0]);
        await Check(h => h.Array = [(TNullable)values[1], default, (TNullable)values[0]]);
        await Check(h => Array.Reverse(h.Array!));
        await Check(h => h.Array![1] = (TNullable)values[^1]);
        await Check(h => h.Array = null);

        async Task Check(Action<ListHolder<T, TNullable>> change)
        {
            change(expected);
            change(holder);
            Assert.Equal(1, await context.SaveChangesAsync());
            Assert.Equal(0, await context.SaveChangesAsync());
            AssertLists(holder);
            AssertLists((ListHolder<T, TNullable>)context.Entry(holder).OriginalValues.ToObject());

            using var newContext = contextFactory.CreateDbContext();
            AssertLists(newContext.Set<ListHolder<T, TNullable>>().Single());
        }

        void AssertLists(ListHolder<T, TNullable> actual)
        {
            Assert.Equal(expected.List, actual.List, new ExactComparer<T>());
            Assert.Equal(expected.Array, actual.Array, new ExactComparer<TNullable?>());
        }
    }

    [Theory, InlineData("IsModified"), InlineData("Unchanged"), InlineData("Reload"), InlineData("none")]
    public virtual async Task List_changed_in_place_after_undo_is_saved(string undo)
    {
        var contextFactory = await InitializeRows();
        await KnownFailureIf(
            undo == "Unchanged", "prolepsis-dotnet/efcore#468", "Expected: 1" + Environment.NewLine + "Actual:   0", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    var row = context.Set<Row>().Single(e => e.Id == 1);
                    var entry = context.Entry(row);
                    row.Numbers!.Add(3);
                    row.Tags![0] = "changed";
                    context.ChangeTracker.DetectChanges();

                    switch (undo)
                    {
                        case "IsModified":
                            entry.Property(e => e.Numbers).IsModified = false;
                            entry.Property(e => e.Tags).IsModified = false;
                            break;
                        case "Unchanged":
                            entry.State = EntityState.Unchanged;
                            break;
                        case "Reload":
                            await entry.ReloadAsync();
                            break;
                        default:
                            row.Numbers!.Remove(3);
                            row.Tags![0] = "a";
                            break;
                    }

                    AssertRow(NewRow(1), row);
                    if (undo != "none")
                    {
                        Assert.Equal(EntityState.Unchanged, entry.State);
                        Assert.Equal(0, await context.SaveChangesAsync());
                    }

                    row.Numbers!.Add(4);
                    row.Tags![1] = "b";
                    Assert.Equal(1, await context.SaveChangesAsync());
                    Assert.Equal(0, await context.SaveChangesAsync());
                    AssertRow(row, (Row)entry.OriginalValues.ToObject());
                }

                var expected = NewRow(1);
                expected.Numbers = [1, 2, 4];
                expected.Tags = ["a", "b"];
                AssertStored(contextFactory, expected);
            });
    }

    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task Undone_value_does_not_overwrite_a_change_of_another_user(bool clearFlag)
    {
        var contextFactory = await InitializeRows();
        await KnownFailureIf(
            !clearFlag, "prolepsis-dotnet/efcore#472", "Expected: \"Other user\"", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    var row = context.Set<Row>().Single(e => e.Id == 1);
                    var entry = context.Entry(row);
                    row.Name = "Undone";
                    context.ChangeTracker.DetectChanges();
                    if (clearFlag)
                    {
                        entry.Property(e => e.Name).IsModified = false;
                    }
                    else
                    {
                        entry.State = EntityState.Unchanged;
                    }

                    using (var otherContext = contextFactory.CreateDbContext())
                    {
                        otherContext.Set<Row>().Single(e => e.Id == 1).Name = "Other user";
                        Assert.Equal(1, await otherContext.SaveChangesAsync());
                    }

                    row.Amount = 5;
                    Assert.Equal(1, await context.SaveChangesAsync());
                    Assert.Equal(0, await context.SaveChangesAsync());
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    var stored = context.Set<Row>().Single(e => e.Id == 1);
                    Assert.Equal(5, stored.Amount);
                    Assert.Equal("Other user", stored.Name);
                }
            });
    }

    [Theory,
     InlineData(EntityState.Modified, false),
     InlineData(EntityState.Modified, true),
     InlineData(EntityState.Deleted, false),
     InlineData(EntityState.Deleted, true)]
    public virtual async Task Entity_brought_up_to_date_while_detached_is_saved_without_conflict(EntityState state, bool sameEntry)
    {
        var contextFactory = await InitializeRows();
        await KnownFailureIf(
            sameEntry, "prolepsis-dotnet/efcore#471", "The original token after tracking again is 1", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    var row = context.Set<Row>().Single(e => e.Id == 1);
                    var entry = context.Entry(row);
                    entry.State = EntityState.Detached;

                    using (var otherContext = contextFactory.CreateDbContext())
                    {
                        var other = otherContext.Set<Row>().Single(e => e.Id == 1);
                        other.Token = 2;
                        Assert.Equal(1, await otherContext.SaveChangesAsync());
                    }

                    row.Token = 2;
                    row.Name = "Changed";
                    var tracked = sameEntry ? entry : context.Entry(row);
                    tracked.State = state;

                    var originalToken = tracked.Property(e => e.Token).OriginalValue;
                    Assert.True(originalToken == 2, $"The original token after tracking again is {originalToken}");
                    Assert.Equal(1, await context.SaveChangesAsync());
                    Assert.Equal(0, await context.SaveChangesAsync());
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    var stored = context.Set<Row>().SingleOrDefault(e => e.Id == 1);
                    Assert.Equal(state == EntityState.Deleted ? null : "Changed", stored?.Name);
                }
            });
    }

    [Theory,
     InlineData(false, false),
     InlineData(false, true),
     InlineData(true, false),
     InlineData(true, true)]
    public virtual async Task Undetected_key_change_does_not_overwrite_another_row(bool useUpdate, bool async)
    {
        var contextFactory = await InitializeRows();
        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#240", "Expected: \"Name2\"", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    var row = context.Set<Row>().Single(e => e.Id == 1);
                    var entry = context.Entry(row);
                    row.Id = 2;

                    try
                    {
                        if (useUpdate)
                        {
                            context.Update(row);
                        }
                        else
                        {
                            entry.State = EntityState.Modified;
                        }

                        _ = async ? await context.SaveChangesAsync() : context.SaveChanges();
                    }
                    catch (InvalidOperationException)
                    {
                        // Expected: a key can't be changed
                    }
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    Assert.Equal("Name2", context.Set<Row>().Single(e => e.Id == 2).Name);
                    AssertRow(NewRow(1), context.Set<Row>().Single(e => e.Id == 1));
                }
            });
    }

    [Theory, InlineData("Add"), InlineData("Attach"), InlineData("Update")]
    public virtual async Task Entity_refused_for_its_key_is_not_saved_with_later_changes(string action)
    {
        var contextFactory = await InitializeRows();
        await KnownFailureIf(
            action != "Attach",
            "dotnet/efcore#29060",
            "Unexpected entry.EntityState: Detached", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    var row = context.Set<Row>().Single(e => e.Id == 1);
                    var refused = NewRow(1);
                    refused.Name = "Refused";
                    Assert.Throws<InvalidOperationException>(
                        () => action switch
                        {
                            "Add" => context.Add(refused),
                            "Attach" => context.Attach(refused),
                            _ => context.Update(refused)
                        });

                    row.Name = "Changed";
                    context.Add(NewRow(3));
                    Assert.Equal(2, await context.SaveChangesAsync());
                    Assert.Equal(EntityState.Unchanged, context.Entry(row).State);
                    Assert.Equal(0, await context.SaveChangesAsync());
                }

                var expected = NewRow(1);
                expected.Name = "Changed";
                AssertStored(contextFactory, expected);
                AssertStored(contextFactory, NewRow(3));
            });
    }

    [Theory, InlineData(3), InlineData(4), InlineData(7)]
    public virtual async Task Nothing_is_sent_when_no_property_is_modified_any_more(int navigations)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: b =>
            {
                b.Entity<Hub>().Property(e => e.Id).ValueGeneratedNever();
                foreach (var name in Enumerable.Range(1, 7).Select(i => "L" + i))
                {
                    if (int.Parse(name[1..]) <= navigations)
                    {
                        b.Entity<Hub>().HasMany(typeof(Leaf), name).WithOne().HasForeignKey("Fk" + name);
                    }
                    else
                    {
                        b.Entity<Hub>().Ignore(name);
                    }
                }
            },
            seed: async context =>
            {
                context.Add(new Hub { Id = 1, Name = "One" });
                await context.SaveChangesAsync();
            });
        await KnownFailureIf(
            navigations > 3, "prolepsis-dotnet/efcore#474", "Expected: Unchanged" + Environment.NewLine + "Actual:   Modified", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    // The row doesn't exist, so any command fails
                    var entry = context.Update(new Hub { Id = 2, Name = "Two" });
                    entry.Property(e => e.Name).IsModified = false;
                    Assert.Equal(EntityState.Unchanged, entry.State);
                    Assert.Equal(0, await context.SaveChangesAsync());
                }
            });
    }

    public static IEnumerable<object[]> StrategyData
        => Enum.GetValues<ChangeTrackingStrategy>().Select(s => new object[] { s });

    [Theory, MemberData(nameof(StrategyData))]
    public virtual async Task Notification_entity_is_saved_reloaded_and_resolved(ChangeTrackingStrategy strategy)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: b => b.Entity<Notifying>(
                b =>
                {
                    b.HasChangeTrackingStrategy(strategy);
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.Property(e => e.Token).IsConcurrencyToken();
                }),
            seed: async context =>
            {
                context.Add(new Notifying { Id = 1, Name = "One", Token = 1, Letter = 'a' });
                await context.SaveChangesAsync();
            });
        await KnownFailureIf(
            strategy == ChangeTrackingStrategy.ChangingAndChangedNotifications,
            "prolepsis-dotnet/efcore#466",
            CoreStrings.OriginalValueNotTracked(nameof(Notifying.Letter), nameof(Notifying)), async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    var entity = context.Set<Notifying>().Single();
                    var entry = context.Entry(entity);
                    entity.Name = null;
                    entity.Letter = 'b';
                    Assert.Equal(1, await context.SaveChangesAsync());
                    Assert.Equal(0, await context.SaveChangesAsync());

                    using (var otherContext = contextFactory.CreateDbContext())
                    {
                        var other = otherContext.Set<Notifying>().Single();
                        Assert.Null(other.Name);
                        Assert.Equal('b', other.Letter);
                        other.Token = 2;
                        other.Name = "Other";
                        Assert.Equal(1, await otherContext.SaveChangesAsync());
                    }

                    entity.Name = "Mine";
                    await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => context.SaveChangesAsync());
                    await entry.ReloadAsync();
                    Assert.Equal(("Other", 2, 'b'), (entity.Name, entity.Token, entity.Letter));
                    Assert.Equal(EntityState.Unchanged, entry.State);

                    entity.Name = "Mine";
                    entity.Token = 3;
                    Assert.Equal(1, await context.SaveChangesAsync());
                    Assert.Equal(0, await context.SaveChangesAsync());
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    var stored = context.Set<Notifying>().Single();
                    Assert.Equal(("Mine", 3, 'b'), (stored.Name, stored.Token, stored.Letter));
                }
            });
    }

    public static IEnumerable<object[]> OptionalData
        => from change in new[] { "to null", "from null", "replace", "member" }
           from undo in new[] { "IsModified", "Unchanged", "Reload" }
           select new object[] { change, undo };

    [Theory, MemberData(nameof(OptionalData))]
    public virtual async Task Optional_complex_property_is_saved_after_undo(string change, string undo)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: b => b.Entity<WithOptional>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.ComplexProperty(e => e.Part);
                }),
            seed: async context =>
            {
                context.Add(Create());
                await context.SaveChangesAsync();
            });

        await KnownFailureIf(
            undo == "IsModified" && (change is "to null" or "from null"),
            "prolepsis-dotnet/efcore#178",
            change == "to null"
                ? "IsModified = false throws NullReferenceException"
                : "The part is not null after the undo", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    var entity = context.Set<WithOptional>().Single();
                    var entry = context.Entry(entity);
                    Change(entity);
                    context.ChangeTracker.DetectChanges();
                    Assert.Equal(EntityState.Modified, entry.State);

                    switch (undo)
                    {
                        case "IsModified":
                            var exception = Record.Exception(() => entry.ComplexProperty(e => e.Part).IsModified = false);
                            Assert.True(exception == null, $"IsModified = false throws {exception?.GetType().Name}");
                            break;
                        case "Unchanged":
                            entry.State = EntityState.Unchanged;
                            break;
                        default:
                            await entry.ReloadAsync();
                            break;
                    }

                    AssertPart(Create().Part, entity.Part, "after the undo");
                    Assert.Equal(0, await context.SaveChangesAsync());

                    entity.Name = "Changed";
                    Assert.Equal(1, await context.SaveChangesAsync());
                    AssertStoredPart(Create().Part);

                    Change(entity);
                    Assert.Equal(1, await context.SaveChangesAsync());
                    Assert.Equal(0, await context.SaveChangesAsync());
                }

                var expected = Create();
                Change(expected);
                AssertStoredPart(expected.Part);

                void AssertStoredPart(Part? part)
                {
                    using var context = contextFactory.CreateDbContext();
                    var stored = context.Set<WithOptional>().Single();
                    AssertPart(part, stored.Part, "in the database");
                    Assert.Equal("Changed", stored.Name);
                }

                static void AssertPart(Part? expectedPart, Part? part, string when)
                {
                    if (expectedPart == null)
                    {
                        Assert.True(part == null, $"The part is not null {when}");
                    }
                    else
                    {
                        Assert.NotNull(part);
                        Assert.Equal((expectedPart.Text, expectedPart.Number), (part.Text, part.Number));
                    }
                }

                void Change(WithOptional entity)
                {
                    if (change == "member")
                    {
                        entity.Part!.Number = 0;
                    }
                    else
                    {
                        entity.Part = change == "to null" ? null : new Part { Text = "", Number = 0 };
                    }
                }
            });

        WithOptional Create()
            => new() { Id = 1, Name = "Name", Part = change == "from null" ? null : new Part { Text = "a", Number = 1 } };
    }

    [Theory, InlineData("null"), InlineData("empty"), InlineData("value")]
    public virtual async Task Reload_loads_properties_that_are_not_auto_loaded(string stored)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: b => b.Entity<Document>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.Property(e => e.Text).Metadata.IsAutoLoaded = false;
                    b.Property(e => e.Data).Metadata.IsAutoLoaded = false;
                }),
            seed: async context =>
            {
                context.Add(Create());
                await context.SaveChangesAsync();
            });
        await KnownFailureIf(
            stored == "null", "prolepsis-dotnet/efcore#476", "Text is not loaded after Reload", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    var document = context.Set<Document>().Single();
                    var entry = context.Entry(document);
                    Assert.Null(document.Text);
                    Assert.False(entry.Property(e => e.Text).IsLoaded);

                    document.Name = "Changed";
                    Assert.Equal(1, await context.SaveChangesAsync());

                    await entry.ReloadAsync();
                    Assert.Equal(Create().Text, document.Text);
                    Assert.Equal(Create().Data, document.Data);
                    Assert.Equal("Changed", document.Name);
                    Assert.True(entry.Property(e => e.Text).IsLoaded, "Text is not loaded after Reload");
                    Assert.True(entry.Property(e => e.Data).IsLoaded, "Data is not loaded after Reload");
                    Assert.Equal(0, await context.SaveChangesAsync());

                    document.Data = [9];
                    Assert.Equal(1, await context.SaveChangesAsync());
                    Assert.Equal(0, await context.SaveChangesAsync());
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    var values = context.Set<Document>().Select(e => new { e.Name, e.Text, e.Data }).Single();
                    Assert.Equal("Changed", values.Name);
                    Assert.Equal(Create().Text, values.Text);
                    Assert.Equal([9], values.Data);
                }
            });

        Document Create()
            => new()
            {
                Id = 1,
                Name = "Name",
                Text = stored switch { "null" => null, "empty" => "", _ => "Text" },
                Data = stored switch { "null" => null, "empty" => [], _ => [1] }
            };
    }

    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task Changes_can_be_accepted_after_saving_without_accepting(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(onModelCreating: b => b.Entity<Generated>());
        int id;
        using (var context = contextFactory.CreateDbContext())
        {
            var entity = new Generated { Name = "One" };
            var entry = context.Add(entity);
            Assert.Equal(1, async ? await context.SaveChangesAsync(false) : context.SaveChanges(false));
            Assert.Equal(EntityState.Added, entry.State);

            context.ChangeTracker.AcceptAllChanges();
            Assert.Equal(EntityState.Unchanged, entry.State);
            id = entity.Id;
            Assert.True(id > 0);
            Assert.Equal(id, entry.Property(e => e.Id).OriginalValue);

            entity.Name = "Two";
            Assert.Equal(1, async ? await context.SaveChangesAsync(false) : context.SaveChanges(false));
            Assert.Equal(EntityState.Modified, entry.State);
            Assert.Equal("One", entry.Property(e => e.Name).OriginalValue);

            // Not accepted, so it is saved again
            entity.Name = "Three";
            Assert.Equal(1, async ? await context.SaveChangesAsync() : context.SaveChanges());
            Assert.Equal(EntityState.Unchanged, entry.State);
            Assert.Equal(0, async ? await context.SaveChangesAsync() : context.SaveChanges());
        }

        using (var context = contextFactory.CreateDbContext())
        {
            var stored = context.Set<Generated>().Single();
            Assert.Equal((id, "Three"), (stored.Id, stored.Name));
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task Cleared_entity_can_be_added_again_and_saved_once(bool changePending)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: b => b.Entity<Generated>(),
            seed: async context =>
            {
                context.AddRange(new Generated { Name = "One" }, new Generated { Name = "Two" });
                await context.SaveChangesAsync();
            });

        using (var context = contextFactory.CreateDbContext())
        {
            var all = context.Set<Generated>().OrderBy(e => e.Name).ToList();
            if (changePending)
            {
                all[0].Name = "Lost";
                context.Remove(all[1]);
            }

            var added = new Generated { Name = "Three" };
            context.Add(added);
            context.ChangeTracker.Clear();
            Assert.Equal(0, await context.SaveChangesAsync());
            Assert.Equal(0, added.Id);

            context.Add(added);
            Assert.Equal(1, await context.SaveChangesAsync());
            Assert.Equal(0, await context.SaveChangesAsync());

            var again = context.Set<Generated>().OrderBy(e => e.Name).ToList();
            Assert.Equal(["One", "Three", "Two"], again.Select(e => e.Name));
            again[0].Name = "Changed";
            Assert.Equal(1, await context.SaveChangesAsync());
        }

        using (var context = contextFactory.CreateDbContext())
        {
            Assert.Equal(["Changed", "Three", "Two"], context.Set<Generated>().Select(e => e.Name).ToList().Order());
        }
    }

    [Theory, InlineData("pending"), InlineData("failed save"), InlineData("failed detection"), InlineData("refused entity")]
    public virtual async Task Pooled_context_has_nothing_left_of_the_previous_use(string use)
    {
        var contextFactory = await InitializeRows();

        var first = contextFactory.CreateDbContext();
        var local = first.Set<Row>().Local.ToObservableCollection();
        var one = first.Set<Row>().Single(e => e.Id == 1);
        var two = first.Set<Row>().Single(e => e.Id == 2);
        Assert.Equal(2, local.Count);
        first.ChangeTracker.AutoDetectChangesEnabled = false;
        first.ChangeTracker.DeleteOrphansTiming = CascadeTiming.Never;
        first.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        var events = 0;
        first.ChangeTracker.StateChanged += (_, _) => events++;
        first.SavingChanges += (_, _) => events++;

        one.Name = "Pending";
        first.Entry(two).State = EntityState.Deleted;
        first.ChangeTracker.DetectChanges();
        first.Add(NewRow(3));

        // Kept until the next lease exists, so that the pool can only give the first context again
        DbContext? otherContext = null;
        switch (use)
        {
            case "failed save":
                otherContext = contextFactory.CreateDbContext();
                Assert.NotSame(first, otherContext);
                otherContext.Add(NewRow(3));
                await otherContext.SaveChangesAsync();
                otherContext.Remove(otherContext.Set<Row>().Single(e => e.Id == 3));

                var exception = await Record.ExceptionAsync(() => first.SaveChangesAsync());
                Assert.IsType<DbUpdateException>(exception);
                await otherContext.SaveChangesAsync();
                break;
            case "failed detection":
                one.Id = 5;
                Assert.Throws<InvalidOperationException>(() => first.ChangeTracker.DetectChanges());
                break;
            case "refused entity":
                Assert.Throws<InvalidOperationException>(() => first.Add(NewRow(3)));
                break;
        }

        await first.DisposeAsync();
        events = 0;

        var second = contextFactory.CreateDbContext();
        Assert.Same(first, second);

        Assert.Empty(second.ChangeTracker.Entries());
        Assert.False(second.ChangeTracker.HasChanges());
        Assert.Empty(second.Set<Row>().Local);
        Assert.True(second.ChangeTracker.AutoDetectChangesEnabled);
        Assert.Equal(CascadeTiming.Immediate, second.ChangeTracker.DeleteOrphansTiming);
        Assert.Equal(QueryTrackingBehavior.TrackAll, second.ChangeTracker.QueryTrackingBehavior);
        Assert.Equal(0, await second.SaveChangesAsync());

        var newOne = second.Set<Row>().Single(e => e.Id == 1);
        Assert.NotSame(one, newOne);
        AssertRow(NewRow(1), newOne);

        // The entities of the first use don't belong to the context any more
        one.Amount = 100;
        two.Amount = 100;
        newOne.Amount = 5;
        second.Add(NewRow(3));
        Assert.Equal(2, await second.SaveChangesAsync());
        Assert.Equal(0, await second.SaveChangesAsync());
        Assert.Equal(0, events);
        await second.DisposeAsync();
        if (otherContext != null)
        {
            await otherContext.DisposeAsync();
        }

        var expected = NewRow(1);
        expected.Amount = 5;
        AssertStored(contextFactory, expected);
        AssertStored(contextFactory, NewRow(2));
        AssertStored(contextFactory, NewRow(3));
    }

    [Fact]
    public virtual async Task Entity_of_a_returned_pooled_context_can_be_tracked_and_loads_with_the_next_one()
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: b =>
            {
                b.Entity<LazyParent>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<LazyChild>().Property(e => e.Id).ValueGeneratedNever();
            },
            seed: async context =>
            {
                context.Add(new LazyParent { Id = 1, Children = [new LazyChild { Id = 1 }, new LazyChild { Id = 2 }] });
                await context.SaveChangesAsync();
            });

        LazyParent parent;
        using (var context = contextFactory.CreateDbContext())
        {
            parent = context.Set<LazyParent>().Single();
            Assert.Same(context, parent.Context);
        }

        using (var context = contextFactory.CreateDbContext())
        {
            context.Attach(parent);
            Assert.Same(context, parent.Context);
            parent.Loader!.Load(parent, nameof(LazyParent.Children));
            Assert.Equal([1, 2], parent.Children.Select(c => c.Id).Order());
            Assert.Equal(3, context.ChangeTracker.Entries().Count());

            parent.Children.RemoveAll(c => c.Id == 1);
            Assert.Equal(1, await context.SaveChangesAsync());
            Assert.Equal(0, await context.SaveChangesAsync());
        }

        using (var context = contextFactory.CreateDbContext())
        {
            Assert.Equal(2, context.Set<LazyChild>().Single().Id);
        }
    }

    // Nothing is promised for the services of an entity whose context was disposed
    [Fact]
    public virtual async Task Entity_keeps_a_context_that_was_returned_to_the_pool()
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: b => b.Entity<LazyParent>().Property(e => e.Id).ValueGeneratedNever());

        var first = contextFactory.CreateDbContext();
        var parent = first.Attach(new LazyParent { Id = 1 }).Entity;
        Assert.Same(first, parent.Context);
        await first.DisposeAsync();

        // The next user gets the same context
        using var second = contextFactory.CreateDbContext();
        Assert.Same(first, second);
        Assert.Same(second, parent.Context);
        Assert.Empty(second.ChangeTracker.Entries());
    }

    [Theory, InlineData(30), InlineData(31), InlineData(61)]
    public virtual async Task Single_changed_value_of_a_wide_entity_is_saved(int count)
    {
        var names = Enumerable.Range(0, count - 1).Select(i => "P" + i.ToString("00")).ToList();
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: b =>
            {
                b.Entity<Wide>().Property(e => e.Id).ValueGeneratedNever();
                for (var i = 0; i < names.Count; i++)
                {
                    b.Entity<Wide>().Property(Value(i, 0).GetType(), names[i]);
                }
            },
            seed: async context =>
            {
                var entry = context.Entry(new Wide { Id = 1 });
                for (var i = 0; i < names.Count; i++)
                {
                    entry.Property(names[i]).CurrentValue = Value(i, 0);
                }

                entry.State = EntityState.Added;
                await context.SaveChangesAsync();
            });

        using (var context = contextFactory.CreateDbContext())
        {
            var entry = context.Entry(context.Set<Wide>().Single());
            foreach (var i in Changed())
            {
                entry.Property(names[i]).CurrentValue = Value(i, 1);
                Assert.Equal([names[i]], entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name));
                Assert.Equal(1, await context.SaveChangesAsync());
                Assert.Equal(0, await context.SaveChangesAsync());
            }
        }

        using (var context = contextFactory.CreateDbContext())
        {
            var entry = context.Entry(context.Set<Wide>().Single());
            for (var i = 0; i < names.Count; i++)
            {
                var version = Changed().Contains(i) ? 1 : 0;
                Assert.Equal(Value(i, version), entry.Property(names[i]).CurrentValue);
                Assert.Equal(Value(i, version), entry.Property(names[i]).OriginalValue);
            }
        }

        IEnumerable<int> Changed()
            => new[] { 0, 28, 29, names.Count - 1 }.Where(i => i < names.Count).Distinct();

        static object Value(int index, int version)
            => (index % 7) switch
            {
                0 => index * 10 + version,
                1 => $"{index}-{version}",
                2 => (short)(index * 10 + version),
                3 => (char)('a' + index % 7 + version),
                4 => new DateOnly(2000 + version, 1, 1 + index % 28),
                5 => TimeSpan.FromSeconds(index * 10 + version),
                _ => (ulong)(index * 10 + version)
            };
    }

    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task Entity_changed_after_Reload_is_saved_with_the_new_token(bool async)
    {
        var contextFactory = await InitializeRows();
        using (var context = contextFactory.CreateDbContext())
        {
            var row = context.Set<Row>().Single(e => e.Id == 1);
            var entry = context.Entry(row);

            using (var otherContext = contextFactory.CreateDbContext())
            {
                var other = otherContext.Set<Row>().Single(e => e.Id == 1);
                other.Token = 2;
                other.Numbers!.Add(3);
                other.Tags = null;
                Assert.Equal(1, await otherContext.SaveChangesAsync());
            }

            row.Name = "Lost";
            row.Numbers!.Clear();
            if (async)
            {
                await entry.ReloadAsync();
            }
            else
            {
                entry.Reload();
            }

            Assert.Equal((2, "Name1"), (row.Token, row.Name));
            Assert.Equal([1, 2, 3], row.Numbers);
            Assert.Null(row.Tags);
            Assert.Equal(0, async ? await context.SaveChangesAsync() : context.SaveChanges());

            row.Numbers!.RemoveAt(0);
            row.Tags = [];
            Assert.Equal(1, async ? await context.SaveChangesAsync() : context.SaveChanges());
            Assert.Equal(0, async ? await context.SaveChangesAsync() : context.SaveChanges());
        }

        var expected = NewRow(1);
        expected.Token = 2;
        expected.Numbers = [2, 3];
        expected.Tags = [];
        AssertStored(contextFactory, expected);
    }

    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task Element_of_an_owned_collection_and_shadow_values_are_reloaded(bool modified)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: b => b.Entity<Owner>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.Property<TimeOnly?>("Shadow");
                    b.OwnsMany(
                        e => e.Items, b =>
                        {
                            b.Property(e => e.Number).ValueGeneratedNever();
                            b.HasKey("OwnerId", nameof(Item.Number));
                            b.Property<char>("Shadow");
                        });
                }),
            seed: async context =>
            {
                var owner = context.Add(
                    new Owner { Id = 1, Items = [new Item { Number = 1, Text = "One" }, new Item { Number = 2, Text = "Two" }] });
                owner.Property("Shadow").CurrentValue = new TimeOnly(1, 2);
                foreach (var item in owner.Entity.Items)
                {
                    owner.Collection(e => e.Items).FindEntry(item)!.Property("Shadow").CurrentValue = 'a';
                }

                await context.SaveChangesAsync();
            });

        using (var context = contextFactory.CreateDbContext())
        {
            var owner = context.Set<Owner>().Single();
            var ownerEntry = context.Entry(owner);
            var item = owner.Items.Single(i => i.Number == 2);
            var itemEntry = ownerEntry.Collection(e => e.Items).FindEntry(item)!;

            using (var otherContext = contextFactory.CreateDbContext())
            {
                var other = otherContext.Set<Owner>().Single();
                otherContext.Entry(other).Property("Shadow").CurrentValue = null;
                var otherItem = other.Items.Single(i => i.Number == 2);
                otherItem.Text = null;
                otherContext.Entry(other).Collection(e => e.Items).FindEntry(otherItem)!.Property("Shadow").CurrentValue = 'b';
                Assert.Equal(2, await otherContext.SaveChangesAsync());
            }

            if (modified)
            {
                item.Text = "Lost";
                itemEntry.Property("Shadow").CurrentValue = 'x';
                ownerEntry.Property("Shadow").CurrentValue = TimeOnly.MaxValue;
            }

            await itemEntry.ReloadAsync();
            Assert.Null(item.Text);
            Assert.Equal('b', itemEntry.Property("Shadow").CurrentValue);
            Assert.Equal('b', itemEntry.Property("Shadow").OriginalValue);
            Assert.Equal(EntityState.Unchanged, itemEntry.State);
            Assert.Equal(modified ? EntityState.Modified : EntityState.Unchanged, ownerEntry.State);
            Assert.Equal(2, owner.Items.Count);

            await ownerEntry.ReloadAsync();
            Assert.Null(ownerEntry.Property("Shadow").CurrentValue);
            Assert.Null(ownerEntry.Property("Shadow").OriginalValue);
            Assert.Equal(0, await context.SaveChangesAsync());

            item.Text = "";
            Assert.Equal(1, await context.SaveChangesAsync());
            Assert.Equal(0, await context.SaveChangesAsync());
        }

        using (var context = contextFactory.CreateDbContext())
        {
            var owner = context.Set<Owner>().Single();
            Assert.Equal([(1, "One"), (2, "")], owner.Items.OrderBy(i => i.Number).Select(i => (i.Number, i.Text)));
        }
    }

    [Fact]
    public virtual async Task Entity_hidden_by_a_query_filter_is_reloaded()
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: b => b.Entity<Document>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.HasQueryFilter(e => e.Name != "Deleted");
                }),
            seed: async context =>
            {
                context.Add(new Document { Id = 1, Name = "Name", Text = "Old", Data = [1] });
                await context.SaveChangesAsync();
            });

        using (var context = contextFactory.CreateDbContext())
        {
            var document = context.Set<Document>().Single();
            using (var otherContext = contextFactory.CreateDbContext())
            {
                var other = otherContext.Set<Document>().Single();
                other.Name = "Deleted";
                other.Text = "New";
                other.Data = [];
                Assert.Equal(1, await otherContext.SaveChangesAsync());
                Assert.Empty(otherContext.Set<Document>().AsNoTracking());
            }

            var entry = context.Entry(document);
            var values = (await entry.GetDatabaseValuesAsync())!;
            Assert.Equal(["Deleted", "New"], [values["Name"], values["Text"]]);
            Assert.Equal("Name", document.Name);

            await entry.ReloadAsync();
            Assert.Equal(("Deleted", "New"), (document.Name, document.Text));
            Assert.Empty(document.Data!);
            Assert.Equal(EntityState.Unchanged, entry.State);

            document.Name = "Restored";
            Assert.Equal(1, await context.SaveChangesAsync());
            Assert.Equal(0, await context.SaveChangesAsync());
        }

        using (var context = contextFactory.CreateDbContext())
        {
            var stored = context.Set<Document>().Single();
            Assert.Equal(("Restored", "New"), (stored.Name, stored.Text));
        }
    }

    [Fact]
    public virtual async Task Read_only_collections_are_saved()
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: b => b.Entity<ReadOnlyLists>().Property(e => e.Id).ValueGeneratedNever(),
            seed: async context =>
            {
                context.Add(new ReadOnlyLists { Id = 1, Numbers = new([1, null]), Texts = new(["a"]) });
                await context.SaveChangesAsync();
            });

        using var context = contextFactory.CreateDbContext();
        var lists = context.Set<ReadOnlyLists>().Single();
        Assert.Equal([1, null], lists.Numbers);
        var expected = new ReadOnlyLists { Id = 1, Numbers = new([1, null]), Texts = new(["a"]) };

        await Check(1, l => l.Numbers = new([null, 1]));
        await Check(0, l => l.Numbers = new([null, 1]));
        await Check(1, l => l.Numbers = new([]));
        await Check(1, l => l.Numbers = null);
        await Check(1, l => l.Texts = new(["", "b"]));
        await Check(0, l => l.Texts = new(["", "b"]));

        async Task Check(int count, Action<ReadOnlyLists> change)
        {
            change(expected);
            change(lists);
            Assert.Equal(count, await context.SaveChangesAsync());
            Assert.Equal(0, await context.SaveChangesAsync());
            Assert.Equal(expected.Numbers, lists.Numbers);
            Assert.Equal(expected.Texts, lists.Texts);

            using var newContext = contextFactory.CreateDbContext();
            var stored = newContext.Set<ReadOnlyLists>().Single();
            Assert.Equal(expected.Numbers, stored.Numbers);
            Assert.Equal(expected.Texts, stored.Texts);
        }
    }

    private Task<ContextFactory<DbContext>> InitializeRows()
        => InitializeNonSharedTest<DbContext>(
            onModelCreating: b => b.Entity<Row>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.Property(e => e.Token).IsConcurrencyToken();
                }),
            seed: async context =>
            {
                context.AddRange(NewRow(1), NewRow(2));
                await context.SaveChangesAsync();
            });

    private static Row NewRow(int id)
        => new()
        {
            Id = id,
            Name = "Name" + id,
            Amount = 1,
            Token = 1,
            Numbers = [1, 2],
            Tags = ["a", null]
        };

    private static void AssertRow(Row expected, Row actual)
    {
        Assert.Equal((expected.Id, expected.Name, expected.Amount, expected.Token), (actual.Id, actual.Name, actual.Amount, actual.Token));
        Assert.Equal(expected.Numbers, actual.Numbers);
        Assert.Equal(expected.Tags, actual.Tags);
    }

    private static void AssertStored(ContextFactory<DbContext> contextFactory, Row expected)
    {
        using var context = contextFactory.CreateDbContext();
        AssertRow(expected, context.Set<Row>().AsNoTracking().Single(e => e.Id == expected.Id));
    }

    private static Task KnownFailureIf(bool isKnownFailure, string issue, string expectedError, Func<Task> test)
        => isKnownFailure ? KnownFailure.Run(issue, expectedError, test) : test();

    // Two values of DateTimeOffset are equal when they are the same instant, whatever the offsets
    private static object? Exact(object? value)
        => value is DateTimeOffset offset ? (offset.DateTime, offset.Offset) : value;

    private class ExactComparer<T> : IEqualityComparer<T>
    {
        public bool Equals(T? x, T? y)
            => object.Equals(Exact(x), Exact(y));

        public int GetHashCode(T obj)
            => obj?.GetHashCode() ?? 0;
    }

    private class Row
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int Amount { get; set; }
        public int Token { get; set; }
        public List<int>? Numbers { get; set; }
        public List<string?>? Tags { get; set; }
    }

    private class Holder<T, TNullable>
    {
        public int Id { get; set; }
        public T Value { get; set; } = default!;
        public TNullable? NullableValue { get; set; }
    }

    private class ListHolder<T, TNullable>
    {
        public int Id { get; set; }
        public List<T>? List { get; set; }
        public TNullable?[]? Array { get; set; }
    }

    protected enum ByteEnum : byte
    {
        Max = byte.MaxValue
    }

    protected enum ULongEnum : ulong
    {
        Max = ulong.MaxValue
    }

    protected readonly record struct RecordStruct(int X);

    private class RecordStructConverter() : ValueConverter<RecordStruct, string>(v => "x" + v.X, v => new RecordStruct(int.Parse(v.Substring(1))));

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
    }

    private class Leaf
    {
        public int Id { get; set; }
    }

    private class WithOptional
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public Part? Part { get; set; }
    }

    private class Part
    {
        public string? Text { get; set; }
        public int Number { get; set; }
    }

    private class Document
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? Text { get; set; }
        public byte[]? Data { get; set; }
    }

    private class Owner
    {
        public int Id { get; set; }
        public List<Item> Items { get; set; } = [];
    }

    private class Item
    {
        public int Number { get; set; }
        public string? Text { get; set; }
    }

    private class ReadOnlyLists
    {
        public int Id { get; set; }
        public ReadOnlyCollection<int?>? Numbers { get; set; }
        public ReadOnlyCollection<string>? Texts { get; set; }
    }

    private class Generated
    {
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    private class LazyParent
    {
        public int Id { get; set; }
        public List<LazyChild> Children { get; set; } = [];
        public DbContext? Context { get; set; }
        public ILazyLoader? Loader { get; set; }
    }

    private class LazyChild
    {
        public int Id { get; set; }
        public int ParentId { get; set; }
        public LazyParent? Parent { get; set; }
    }

    private class Wide
    {
        public int Id { get; set; }
    }

    private class Notifying : INotifyPropertyChanging, INotifyPropertyChanged
    {
        private int _id;
        private string? _name;
        private int _token;
        private char _letter;

        public event PropertyChangingEventHandler? PropertyChanging;
        public event PropertyChangedEventHandler? PropertyChanged;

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

        private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            PropertyChanging?.Invoke(this, new PropertyChangingEventArgs(name));
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
