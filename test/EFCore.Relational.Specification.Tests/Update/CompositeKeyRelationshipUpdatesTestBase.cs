// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Changes relationships whose keys have several parts, share parts, or are alternate keys.
/// </summary>
public abstract class CompositeKeyRelationshipUpdatesTestBase(NonSharedFixture fixture) : RelationshipUpdatesTestBase(fixture)
{
    protected override string NonSharedStoreName
        => "CompositeKeyRelationshipUpdates";

    public enum SeatChange
    {
        Reference,
        PrincipalReference,
        EntryReference
    }

    [Theory,
     InlineData(SeatChange.Reference, true, true, false, false),
     InlineData(SeatChange.PrincipalReference, true, true, false, false),
     InlineData(SeatChange.EntryReference, true, true, false, false),
     InlineData(SeatChange.Reference, false, true, false, false),
     InlineData(SeatChange.PrincipalReference, false, true, false, false),
     InlineData(SeatChange.EntryReference, false, true, false, false),
     InlineData(SeatChange.Reference, true, true, true, false),
     InlineData(SeatChange.PrincipalReference, false, true, true, false),
     InlineData(SeatChange.Reference, true, true, false, true),
     InlineData(SeatChange.PrincipalReference, false, true, false, true),
     InlineData(SeatChange.Reference, true, false, false, false),
     InlineData(SeatChange.PrincipalReference, false, false, false, false)]
    public virtual Task Move_one_to_one_dependent_to_principal_with_another_composite_key(
        SeatChange change,
        bool required,
        bool bothPartsChange,
        bool numberFirst,
        bool notifications)
    {
        // The seat that has one part of the old key and one of the new, in the order of the key, is the one at risk
        var seatAtRisk = numberFirst ? "(1, 2)" : "(2, 1)";
        Func<Task> test = () => Move_one_to_one_dependent_to_principal_with_another_composite_keyTest(
            change, required, bothPartsChange, numberFirst, notifications);

        return bothPartsChange
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#489", $"The ticket of seat {seatAtRisk} is {(required ? "Deleted" : "Modified")}.", test)
            : test();
    }

    private async Task Move_one_to_one_dependent_to_principal_with_another_composite_keyTest(
        SeatChange change,
        bool required,
        bool bothPartsChange,
        bool numberFirst,
        bool notifications)
    {
        var factory = await InitializeAsync(
            b =>
            {
                if (notifications)
                {
                    b.HasChangeTrackingStrategy(ChangeTrackingStrategy.ChangedNotifications);
                }

                var seat = b.Entity<Seat>();
                seat.Property(e => e.Row).ValueGeneratedNever();
                seat.Property(e => e.Number).ValueGeneratedNever();
                b.Entity<Ticket>().Property(e => e.Id).ValueGeneratedNever();
                var relationship = b.Entity<Ticket>().HasOne(e => e.Seat).WithOne(e => e.Ticket);
                if (numberFirst)
                {
                    seat.HasKey(e => new { e.Number, e.Row });
                    relationship.HasForeignKey<Ticket>(e => new { e.SeatNumber, e.SeatRow }).IsRequired(required);
                }
                else
                {
                    seat.HasKey(e => new { e.Row, e.Number });
                    relationship.HasForeignKey<Ticket>(e => new { e.SeatRow, e.SeatNumber }).IsRequired(required);
                }
            },
            async c =>
            {
                c.AddRange(
                    new Seat { Row = 1, Number = 1, Ticket = new Ticket { Id = 10 } },
                    new Seat { Row = 2, Number = 1, Ticket = new Ticket { Id = 20 } },
                    new Seat { Row = 1, Number = 2, Ticket = new Ticket { Id = 30 } },
                    new Seat { Row = 2, Number = 2 });
                await c.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            var seats = await context.Set<Seat>().Include(e => e.Ticket).ToListAsync();
            var from = seats.Single(e => e is { Row: 1, Number: 1 });
            var to = bothPartsChange
                ? seats.Single(e => e is { Row: 2, Number: 2 })
                : seats.Single(e => e is { Row: 1, Number: 2 });
            var moved = from.Ticket!;

            // The tickets of the seats that the move doesn't name
            var bystanders = seats
                .Where(e => e != from && e != to && e.Ticket != null)
                .Select(e => (Seat: e, Ticket: e.Ticket!, Name: $"({e.Row}, {e.Number})"))
                .OrderBy(e => e.Name, StringComparer.Ordinal)
                .ToList();
            Assert.Equal(bothPartsChange ? 2 : 1, bystanders.Count);

            switch (change)
            {
                case SeatChange.Reference:
                    moved.Seat = to;
                    break;
                case SeatChange.PrincipalReference:
                    to.Ticket = moved;
                    break;
                default:
                    context.Entry(moved).Reference(e => e.Seat).CurrentValue = to;
                    break;
            }

            context.ChangeTracker.DetectChanges();

            foreach (var (seat, ticket, name) in bystanders)
            {
                var state = context.Entry(ticket).State;
                Assert.True(state == EntityState.Unchanged, $"The ticket of seat {name} is {state}.");
                Assert.Equal((byte?)seat.Row, ticket.SeatRow);
                Assert.Equal((ushort?)seat.Number, ticket.SeatNumber);
                Assert.Same(seat, ticket.Seat);
                Assert.Same(ticket, seat.Ticket);
            }

            Assert.Same(moved, to.Ticket);
            Assert.Null(from.Ticket);

            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            // When only one part changes, the target already has a ticket, which is severed
            string[] expected = bothPartsChange
                ? ["10|2|2", "20|2|1", "30|1|2"]
                : required
                    ? ["10|1|2", "20|2|1"]
                    : ["10|1|2", "20|2|1", "30|null|null"];
            AssertRows(expected, await ReadRowsAsync(context, "Ticket", "Id", "SeatRow", "SeatNumber"));
        }
    }

    public enum NullPartBy
    {
        Property,
        Entry
    }

    [Theory,
     InlineData(DeleteBehavior.ClientSetNull, NullPartBy.Property),
     InlineData(DeleteBehavior.ClientSetNull, NullPartBy.Entry),
     InlineData(DeleteBehavior.Cascade, NullPartBy.Property),
     InlineData(DeleteBehavior.Cascade, NullPartBy.Entry),
     InlineData(DeleteBehavior.Restrict, NullPartBy.Property)]
    public virtual async Task Null_one_part_of_composite_foreign_key(DeleteBehavior behavior, NullPartBy by)
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Voyage>().HasKey(e => new { e.Ship, e.Day, e.Leg });
                b.Entity<Voyage>().Property(e => e.Ship).ValueGeneratedNever();
                b.Entity<Cargo>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Cargo>().HasOne(e => e.Voyage).WithMany(e => e.Cargo).HasForeignKey(e => new { e.Ship, e.Day, e.Leg })
                    .OnDelete(behavior);
            },
            async c =>
            {
                c.AddRange(
                    new Voyage
                    {
                        Ship = short.MinValue,
                        Day = DateOnly.MinValue,
                        Leg = "a'b",
                        Cargo = { new Cargo { Id = 1 }, new Cargo { Id = 2 }, new Cargo { Id = 3 } }
                    },
                    new Voyage { Ship = short.MaxValue, Day = DateOnly.MaxValue, Leg = "", Cargo = { new Cargo { Id = 4 } } });
                await c.SaveChangesAsync();
            });

        const string first = "-32768";

        using (var context = factory.CreateDbContext())
        {
            var voyages = await context.Set<Voyage>().Include(e => e.Cargo).ToListAsync();
            var voyage = voyages.Single(e => e.Ship == short.MinValue);
            var cargo = voyage.Cargo.OrderBy(e => e.Id).ToList();

            if (by == NullPartBy.Entry)
            {
                context.Entry(cargo[0]).Property(e => e.Ship).CurrentValue = null;
                context.Entry(cargo[1]).Property(e => e.Day).CurrentValue = null;
                context.Entry(cargo[2]).Property(e => e.Leg).CurrentValue = null;
            }
            else
            {
                cargo[0].Ship = null;
                cargo[1].Day = null;
                cargo[2].Leg = null;
            }

            await SaveAndVerifyAsync(context);

            Assert.Empty(voyage.Cargo);
            Assert.All(cargo, e => Assert.Null(e.Voyage));
        }

        using (var context = factory.CreateDbContext())
        {
            var rows = await context.Set<Cargo>().OrderBy(e => e.Id).ToListAsync();
            Assert.Equal(
                [(null, DateOnly.MinValue, "a'b"), (short.MinValue, null, "a'b"), (short.MinValue, DateOnly.MinValue, null)],
                rows.Take(3).Select(e => (e.Ship, e.Day, e.Leg)));
        }

        using (var context = factory.CreateDbContext())
        {
            var voyage = await context.Set<Voyage>().Include(e => e.Cargo).SingleAsync(e => e.Ship == short.MinValue);
            Assert.Empty(voyage.Cargo);
            var cargo = await context.Set<Cargo>().OrderBy(e => e.Id).ToListAsync();

            // The missing part completes the key again
            cargo[0].Ship = short.MinValue;
            context.ChangeTracker.DetectChanges();
            Assert.Same(voyage, cargo[0].Voyage);
            Assert.Equal([cargo[0]], voyage.Cargo);
            await SaveAndVerifyAsync(context);

            // Cargo with only a part of the key doesn't belong to the voyage, so deleting it changes nothing there
            context.Remove(voyage);
            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            string[] others = [$"2|{first}|a'b", $"3|{first}|null", "4|32767|"];
            AssertRows(
                behavior == DeleteBehavior.Cascade ? others : ["1|null|null", .. others],
                await ReadRowsAsync(context, "Cargo", "Id", "Ship", "Leg"));
            Assert.Null((await context.Set<Cargo>().SingleAsync(e => e.Id == 2)).Day);
            Assert.Equal(DateOnly.MinValue, (await context.Set<Cargo>().SingleAsync(e => e.Id == 3)).Day);
            if (behavior != DeleteBehavior.Cascade)
            {
                Assert.Null((await context.Set<Cargo>().SingleAsync(e => e.Id == 1)).Day);
            }
        }
    }

    [Theory, InlineData(DeleteBehavior.Cascade), InlineData(DeleteBehavior.ClientCascade)]
    public virtual async Task Sever_optional_composite_relationship_with_cascade(DeleteBehavior behavior)
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Area>().HasKey(e => new { e.Region, e.Code });
                b.Entity<Area>().Property(e => e.Region).ValueGeneratedNever();
                b.Entity<Area>().Property(e => e.Code).ValueGeneratedNever();
                b.Entity<Shop>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Shop>().HasOne(e => e.Area).WithMany(e => e.Shops)
                    .HasForeignKey(e => new { e.Region, e.Code })
                    .OnDelete(behavior);
            },
            async c =>
            {
                var area = new Area { Region = sbyte.MinValue, Code = uint.MaxValue };
                c.Add(area);
                area.Shops.Add(new Shop { Id = 10 });

                await c.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            var area = await context.Set<Area>().SingleAsync();
            (await context.Set<Shop>().SingleAsync()).Area = null;

            await context.SaveChangesAsync();

            // As with a single nullable property, the orphan is kept
            AssertRows(["10|null|null"], await ReadRowsAsync(context, "Shop", "Id", "Region", "Code"));
            await VerifySavedAsync(context);
        }
    }

    // Cascade also deletes when the relationship is severed, even if a part of the foreign key can be null
    [Theory, InlineData(DeleteBehavior.Cascade), InlineData(DeleteBehavior.ClientCascade)]
    public virtual async Task Sever_composite_relationship_with_cascade_and_one_nullable_part_deletes_the_dependent(DeleteBehavior behavior)
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Area>().Ignore(e => e.Shops);
                b.Entity<Area>().HasKey(e => new { e.Region, e.Code });
                b.Entity<Area>().Property(e => e.Region).ValueGeneratedNever();
                b.Entity<Area>().Property(e => e.Code).ValueGeneratedNever();
                b.Entity<Kiosk>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Kiosk>().HasOne(e => e.Area).WithMany()
                    .HasForeignKey(e => new { e.Region, e.Code })
                    .OnDelete(behavior);
            },
            async c =>
            {
                c.Add(new Kiosk { Id = 10, Area = new Area { Region = sbyte.MinValue, Code = uint.MaxValue } });

                await c.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            (await context.Set<Kiosk>().Include(e => e.Area).SingleAsync()).Area = null;

            await context.SaveChangesAsync();

            AssertRows([], await ReadRowsAsync(context, "Kiosk", "Id", "Region", "Code"));
            await VerifySavedAsync(context);
        }
    }

    public enum SeverBy
    {
        Reference,
        Collection,
        DeletePrincipal
    }

    [Theory,
     InlineData(DeleteBehavior.ClientSetNull, true, SeverBy.Reference, CascadeTiming.Immediate),
     InlineData(DeleteBehavior.ClientSetNull, false, SeverBy.Reference, CascadeTiming.Immediate),
     InlineData(DeleteBehavior.ClientSetNull, true, SeverBy.Collection, CascadeTiming.OnSaveChanges),
     InlineData(DeleteBehavior.ClientSetNull, false, SeverBy.Collection, CascadeTiming.Never),
     InlineData(DeleteBehavior.Restrict, true, SeverBy.DeletePrincipal, CascadeTiming.Immediate),
     InlineData(DeleteBehavior.NoAction, false, SeverBy.DeletePrincipal, CascadeTiming.OnSaveChanges)]
    public virtual async Task Sever_partly_nullable_composite_foreign_key(
        DeleteBehavior behavior,
        bool requiredPartFirst,
        SeverBy severBy,
        CascadeTiming timing)
    {
        var factory = await InitializeAsync(
            b =>
            {
                var area = b.Entity<Plot>();
                if (requiredPartFirst)
                {
                    area.HasKey(e => new { e.Zone, e.Number });
                }
                else
                {
                    area.HasKey(e => new { e.Number, e.Zone });
                }

                area.Property(e => e.Zone).ValueGeneratedNever();
                area.Property(e => e.Number).ValueGeneratedNever();
                b.Entity<Shed>().Property(e => e.Id).ValueGeneratedNever();
                var relationship = b.Entity<Shed>().HasOne(e => e.Plot).WithMany(e => e.Sheds);
                (requiredPartFirst
                        ? relationship.HasForeignKey(e => new { e.Zone, e.Number })
                        : relationship.HasForeignKey(e => new { e.Number, e.Zone }))
                    .OnDelete(behavior);
            },
            async c =>
            {
                c.Add(new Plot { Zone = long.MinValue, Number = 0, Sheds = { new Shed { Id = 10 } } });
                await c.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.DeleteOrphansTiming = timing;
            context.ChangeTracker.CascadeDeleteTiming = timing;
            var plot = await context.Set<Plot>().Include(e => e.Sheds).SingleAsync();
            var shed = plot.Sheds.Single();

            switch (severBy)
            {
                case SeverBy.Reference:
                    shed.Plot = null;
                    break;
                case SeverBy.Collection:
                    plot.Sheds.Remove(shed);
                    break;
                default:
                    context.Remove(plot);
                    break;
            }

            await SaveAndVerifyAsync(context);

            Assert.Null(shed.Plot);
            Assert.Null(shed.Number);
            Assert.Equal(long.MinValue, shed.Zone);
            Assert.Equal(EntityState.Unchanged, context.Entry(shed).State);
            Assert.Equal(long.MinValue, context.Entry(shed).Property(e => e.Zone).OriginalValue);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["10|-9223372036854775808|null"], await ReadRowsAsync(context, "Shed", "Id", "Zone", "Number"));
        }
    }

    public enum OverlapChange
    {
        DeleteItem,
        NullReference,
        RemoveFromCollection
    }

    [Theory,
     InlineData(OverlapChange.DeleteItem, false),
     InlineData(OverlapChange.NullReference, false),
     InlineData(OverlapChange.RemoveFromCollection, false),
     InlineData(OverlapChange.DeleteItem, true),
     InlineData(OverlapChange.NullReference, true),
     InlineData(OverlapChange.RemoveFromCollection, true)]
    public virtual Task Sever_optional_relationship_that_shares_a_part_with_a_cascading_one(OverlapChange change, bool twoOnTheSameColumns)
        => twoOnTheSameColumns
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#490",
                change == OverlapChange.DeleteItem
                    ? "The association between entities 'Tenant' and 'Sheet' with the key value '{TenantId: 1}' has been severed"
                    : "Expected rows [100|1|null], actual rows [].",
                () => Sever_optional_relationship_that_shares_a_part_with_a_cascading_oneTest(change, twoOnTheSameColumns))
            : Sever_optional_relationship_that_shares_a_part_with_a_cascading_oneTest(change, twoOnTheSameColumns);

    private async Task Sever_optional_relationship_that_shares_a_part_with_a_cascading_oneTest(
        OverlapChange change,
        bool twoOnTheSameColumns)
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Tenant>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Item>().HasKey(e => new { e.TenantId, e.Id });
                b.Entity<Item>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Sheet>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Sheet>().HasOne(e => e.Tenant).WithMany(e => e.Sheets).HasForeignKey(e => e.TenantId)
                    .OnDelete(DeleteBehavior.Cascade);
                b.Entity<Sheet>().HasOne(e => e.Item).WithMany(e => e.Sheets).HasForeignKey(e => new { e.TenantId, e.ItemId })
                    .IsRequired(false).OnDelete(DeleteBehavior.ClientSetNull);
                if (twoOnTheSameColumns)
                {
                    b.Entity<Slot>().HasKey(e => new { e.TenantId, e.Id });
                    b.Entity<Slot>().Property(e => e.Id).ValueGeneratedNever();
                    b.Entity<Sheet>().HasOne(e => e.Slot).WithMany(e => e.Sheets).HasForeignKey(e => new { e.TenantId, e.ItemId })
                        .IsRequired(false).OnDelete(DeleteBehavior.ClientSetNull);
                }
                else
                {
                    b.Ignore<Slot>();
                    b.Entity<Sheet>().Ignore(e => e.Slot);
                }
            },
            async c =>
            {
                c.Add(new Tenant { Id = 1 });
                c.Add(new Item { TenantId = 1, Id = 5 });
                if (twoOnTheSameColumns)
                {
                    c.Add(new Slot { TenantId = 1, Id = 5 });
                }

                c.Add(new Sheet { Id = 100, TenantId = 1, ItemId = 5 });
                await c.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            var tenant = await context.Set<Tenant>().SingleAsync();
            var item = await context.Set<Item>().SingleAsync();
            if (twoOnTheSameColumns)
            {
                await context.Set<Slot>().LoadAsync();
            }

            var sheet = await context.Set<Sheet>().SingleAsync();
            Assert.Same(item, sheet.Item);

            switch (change)
            {
                case OverlapChange.DeleteItem:
                    context.Remove(item);
                    break;
                case OverlapChange.NullReference:
                    sheet.Item = null;
                    break;
                default:
                    item.Sheets.Remove(sheet);
                    break;
            }

            await context.SaveChangesAsync();

            // Only the optional relationship was severed; the sheet still belongs to its tenant
            AssertRows(["100|1|null"], await ReadRowsAsync(context, "Sheet", "Id", "TenantId", "ItemId"));
            Assert.Same(tenant, sheet.Tenant);
            await VerifySavedAsync(context);
        }
    }

    [Theory,
     InlineData(CascadeTiming.Immediate, true, false),
     InlineData(CascadeTiming.Immediate, true, true),
     InlineData(CascadeTiming.Immediate, false, false),
     InlineData(CascadeTiming.Immediate, false, true),
     InlineData(CascadeTiming.OnSaveChanges, true, false),
     InlineData(CascadeTiming.OnSaveChanges, true, true),
     InlineData(CascadeTiming.OnSaveChanges, false, false),
     InlineData(CascadeTiming.OnSaveChanges, false, true),
     InlineData(CascadeTiming.Never, true, false),
     InlineData(CascadeTiming.Never, true, true),
     InlineData(CascadeTiming.Never, false, false),
     InlineData(CascadeTiming.Never, false, true)]
    public virtual Task Replace_primary_key_dependent_that_has_children(
        CascadeTiming timing,
        bool requiredChildren,
        bool explicitRemove)
    {
        Func<Task> test = () => Replace_primary_key_dependent_that_has_childrenTest(timing, requiredChildren, explicitRemove);

        // With Immediate timing the pistons are handled by Remove, before the old and new engines are linked
        return explicitRemove && timing != CascadeTiming.Immediate
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#265",
                requiredChildren
                    ? "Expected rows [], actual rows [10|1 11|1]."
                    : "Expected rows [10|null 11|null], actual rows [10|1 11|1].",
                test)
            : test();
    }

    private async Task Replace_primary_key_dependent_that_has_childrenTest(
        CascadeTiming timing,
        bool requiredChildren,
        bool explicitRemove)
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Car>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Car>().HasOne(e => e.Engine).WithOne(e => e.Car).HasForeignKey<Engine>(e => e.Id);
                b.Entity<Piston>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Piston>().HasOne(e => e.Engine).WithMany(e => e.Pistons).HasForeignKey(e => e.EngineId)
                    .IsRequired(requiredChildren);
            },
            async c =>
            {
                c.Add(
                    new Car
                    {
                        Id = 1,
                        Engine = new Engine { Label = "old", Pistons = { new Piston { Id = 10 }, new Piston { Id = 11 } } }
                    });
                await c.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.CascadeDeleteTiming = timing;
            context.ChangeTracker.DeleteOrphansTiming = timing;
            var car = await context.Set<Car>().Include(e => e.Engine).ThenInclude(e => e!.Pistons).SingleAsync();
            var replacement = new Engine { Label = "new" };
            if (explicitRemove)
            {
                context.Remove(car.Engine!);
            }

            car.Engine = replacement;
            if (timing == CascadeTiming.Never)
            {
                // Then the cascade has to be asked for
                context.ChangeTracker.CascadeChanges();
            }

            await context.SaveChangesAsync();

            // The old engine is gone, so its required pistons are deleted and its optional ones are severed
            string[] expected = requiredChildren ? [] : ["10|null", "11|null"];
            var tracked = context.ChangeTracker.Entries<Piston>()
                .Select(e => $"{e.Entity.Id}|{Format(e.Entity.EngineId)}").Order(StringComparer.Ordinal).ToArray();
            AssertRows(expected, await ReadRowsAsync(context, "Piston", "Id", "EngineId"));
            Assert.Equal(expected, tracked);
            AssertRows(["1|new"], await ReadRowsAsync(context, "Engine", "Id", "Label"));
            await VerifySavedAsync(context);
        }
    }

    public enum Given
    {
        BeforeRemove,
        BetweenRemoveAndAdd,
        AfterAdd,
        ByFixupAlone
    }

    private const string LinesNulled = "Expected rows [10|A-ü'1 11|A-ü'1], actual rows [10|null 11|null].";
    private const string LinesDeleted = "Expected rows [10|A-ü'1 11|A-ü'1], actual rows [].";

    // With ByFixupAlone nobody assigns the lines, they have the new account only by their key value
    [Theory,
     InlineData(DeleteBehavior.ClientSetNull, CascadeTiming.Immediate, Given.AfterAdd, true, LinesNulled),
     InlineData(DeleteBehavior.ClientSetNull, CascadeTiming.Immediate, Given.AfterAdd, false, null),
     InlineData(DeleteBehavior.ClientSetNull, CascadeTiming.OnSaveChanges, Given.BeforeRemove, true, LinesNulled),
     InlineData(DeleteBehavior.ClientSetNull, CascadeTiming.OnSaveChanges, Given.BetweenRemoveAndAdd, true, LinesNulled),
     InlineData(DeleteBehavior.ClientSetNull, CascadeTiming.OnSaveChanges, Given.BeforeRemove, false, null),
     InlineData(DeleteBehavior.Cascade, CascadeTiming.OnSaveChanges, Given.BeforeRemove, true, LinesDeleted),
     InlineData(DeleteBehavior.Cascade, CascadeTiming.OnSaveChanges, Given.BetweenRemoveAndAdd, true, LinesDeleted),
     InlineData(DeleteBehavior.Cascade, CascadeTiming.OnSaveChanges, Given.BetweenRemoveAndAdd, false, null),
     InlineData(DeleteBehavior.ClientCascade, CascadeTiming.OnSaveChanges, Given.ByFixupAlone, true, LinesDeleted)]
    public virtual Task Move_children_to_new_principal_with_same_key(
        DeleteBehavior behavior,
        CascadeTiming timing,
        Given given,
        bool alternateKey,
        string? failure)
    {
        Func<Task> test = () => Move_children_to_new_principal_with_same_keyTest(behavior, timing, given, alternateKey);

        return failure == null ? test() : KnownFailure.Run("prolepsis-dotnet/efcore#459", failure, test);
    }

    private async Task Move_children_to_new_principal_with_same_keyTest(
        DeleteBehavior behavior,
        CascadeTiming timing,
        Given given,
        bool alternateKey)
    {
        const string code = "A-ü'1";
        var required = behavior is DeleteBehavior.Cascade or DeleteBehavior.ClientCascade;
        var factory = await InitializeAccountsAsync(behavior, required, code, alternateKey);

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.CascadeDeleteTiming = timing;
            var old = await context.Set<Account>().Include(e => e.Lines).SingleAsync();
            var lines = old.Lines.OrderBy(e => e.Id).ToList();
            var replacement = new Account { Id = alternateKey ? 2 : 1, Code = alternateKey ? code : "new" };

            void Give()
            {
                // The assignment must change something, or it says nothing
                Assert.All(lines, e => Assert.NotSame(replacement, e.Account));
                lines.ForEach(e => e.Account = replacement);
            }

            if (given == Given.BeforeRemove)
            {
                Give();
            }

            context.Remove(old);

            if (given == Given.BetweenRemoveAndAdd)
            {
                Give();
            }

            context.Add(replacement);

            if (given == Given.AfterAdd)
            {
                Give();
            }

            await context.SaveChangesAsync();

            // The lines belong to the new account, so deleting the old one must not touch them
            var table = await ReadRowsAsync(context, "Line", "Id", alternateKey ? "AccountCode" : "AccountId");
            var key = alternateKey ? code : "1";
            AssertRows([$"10|{key}", $"11|{key}"], table);
            AssertRows([$"{replacement.Id}|{replacement.Code}"], await ReadRowsAsync(context, "Account", "Id", "Code"));
            Assert.All(lines, e => Assert.Same(replacement, e.Account));
            await VerifySavedAsync(context);
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public virtual Task Dependents_are_fixed_up_after_replacement_of_principal_is_undone(bool alternateKey)
        => alternateKey
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#457", "Line(12).Account has 0 entities [], but the keys give 1 [Account(1)].",
                () => Dependents_are_fixed_up_after_replacement_of_principal_is_undoneTest(alternateKey))
            : Dependents_are_fixed_up_after_replacement_of_principal_is_undoneTest(alternateKey);

    private async Task Dependents_are_fixed_up_after_replacement_of_principal_is_undoneTest(bool alternateKey)
    {
        const string code = "";
        var factory = await InitializeAccountsAsync(DeleteBehavior.ClientSetNull, required: false, code, alternateKey);

        using (var context = factory.CreateDbContext())
        {
            var old = await context.Set<Account>().SingleAsync();
            var replacement = new Account { Id = alternateKey ? 2 : 1, Code = alternateKey ? code : "other" };

            context.Remove(old);
            context.Add(replacement);
            context.Remove(replacement);
            Assert.Equal(EntityState.Detached, context.Entry(replacement).State);
            context.Entry(old).State = EntityState.Unchanged;

            var lines = await context.Set<Line>().OrderBy(e => e.Id).ToListAsync();
            var added = new Line { Id = 12 };
            if (alternateKey)
            {
                added.AccountCode = code;
            }
            else
            {
                added.AccountId = 1;
            }

            context.Add(added);

            // The old account is tracked again, so it gets its dependents, loaded and new
            AssertNavigationsMatchKeys(context);
            Assert.Same(old, lines[0].Account);
            Assert.Same(old, added.Account);
            Assert.Equal(3, old.Lines.Count);

            await SaveAndVerifyAsync(context);
        }
    }

    private Task<ContextFactory<DbContext>> InitializeAccountsAsync(
        DeleteBehavior behavior,
        bool required,
        string code,
        bool alternateKey = true)
        => InitializeAsync(
            b =>
            {
                b.Entity<Account>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Line>().Property(e => e.Id).ValueGeneratedNever();
                var relationship = b.Entity<Line>().HasOne(e => e.Account).WithMany(e => e.Lines);
                if (alternateKey)
                {
                    relationship = relationship.HasForeignKey(e => e.AccountCode).HasPrincipalKey(e => e.Code);
                    b.Entity<Line>().Ignore(e => e.AccountId);
                }
                else
                {
                    relationship = relationship.HasForeignKey(e => e.AccountId);
                    b.Entity<Line>().Ignore(e => e.AccountCode);
                }

                // Without a constraint the database does nothing by itself
                relationship.IsRequired(required).IsConstrained(false).OnDelete(behavior);
            },
            async c =>
            {
                var account = new Account { Id = 1, Code = code };
                account.Lines.Add(new Line { Id = 10 });
                account.Lines.Add(new Line { Id = 11 });
                c.Add(account);
                await c.SaveChangesAsync();
            });

    // Raises the events also in the cases that detect changes by snapshot, where nothing listens
    protected abstract class Notifying : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (!EqualityComparer<T>.Default.Equals(field, value))
            {
                field = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            }
        }
    }

    protected class Seat : Notifying
    {
        private byte _row;
        private ushort _number;
        private Ticket? _ticket;

        public byte Row
        {
            get => _row;
            set => Set(ref _row, value);
        }

        public ushort Number
        {
            get => _number;
            set => Set(ref _number, value);
        }

        public Ticket? Ticket
        {
            get => _ticket;
            set => Set(ref _ticket, value);
        }
    }

    protected class Ticket : Notifying
    {
        private int _id;
        private byte? _seatRow;
        private ushort? _seatNumber;
        private Seat? _seat;

        public int Id
        {
            get => _id;
            set => Set(ref _id, value);
        }

        public byte? SeatRow
        {
            get => _seatRow;
            set => Set(ref _seatRow, value);
        }

        public ushort? SeatNumber
        {
            get => _seatNumber;
            set => Set(ref _seatNumber, value);
        }

        public Seat? Seat
        {
            get => _seat;
            set => Set(ref _seat, value);
        }
    }

    protected class Voyage
    {
        public short Ship { get; set; }
        public DateOnly Day { get; set; }
        public string Leg { get; set; } = null!;
        public List<Cargo> Cargo { get; set; } = [];
    }

    protected class Cargo
    {
        public int Id { get; set; }
        public short? Ship { get; set; }
        public DateOnly? Day { get; set; }
        public string? Leg { get; set; }
        public Voyage? Voyage { get; set; }
    }

    protected class Area
    {
        public sbyte Region { get; set; }
        public uint Code { get; set; }
        public List<Shop> Shops { get; set; } = [];
    }

    protected class Shop
    {
        public int Id { get; set; }
        public sbyte? Region { get; set; }
        public uint? Code { get; set; }
        public Area? Area { get; set; }
    }

    protected class Kiosk
    {
        public int Id { get; set; }
        public sbyte Region { get; set; }
        public uint? Code { get; set; }
        public Area? Area { get; set; }
    }

    protected class Plot
    {
        public long Zone { get; set; }
        public int Number { get; set; }
        public List<Shed> Sheds { get; set; } = [];
    }

    protected class Shed
    {
        public int Id { get; set; }
        public long Zone { get; set; }
        public int? Number { get; set; }
        public Plot? Plot { get; set; }
    }

    protected class Tenant
    {
        public int Id { get; set; }
        public List<Sheet> Sheets { get; set; } = [];
    }

    protected class Item
    {
        public int TenantId { get; set; }
        public int Id { get; set; }
        public List<Sheet> Sheets { get; set; } = [];
    }

    protected class Slot
    {
        public int TenantId { get; set; }
        public int Id { get; set; }
        public List<Sheet> Sheets { get; set; } = [];
    }

    protected class Sheet
    {
        public int Id { get; set; }
        public int TenantId { get; set; }
        public int? ItemId { get; set; }
        public Tenant? Tenant { get; set; }
        public Item? Item { get; set; }
        public Slot? Slot { get; set; }
    }

    protected class Car
    {
        public int Id { get; set; }
        public Engine? Engine { get; set; }
    }

    protected class Engine
    {
        public int Id { get; set; }
        public string? Label { get; set; }
        public Car? Car { get; set; }
        public List<Piston> Pistons { get; set; } = [];
    }

    protected class Piston
    {
        public int Id { get; set; }
        public int? EngineId { get; set; }
        public Engine? Engine { get; set; }
    }

    protected class Account
    {
        public int Id { get; set; }
        public string Code { get; set; } = null!;
        public List<Line> Lines { get; set; } = [];
    }

    protected class Line
    {
        public int Id { get; set; }
        public string? AccountCode { get; set; }
        public int? AccountId { get; set; }
        public Account? Account { get; set; }
    }
}
