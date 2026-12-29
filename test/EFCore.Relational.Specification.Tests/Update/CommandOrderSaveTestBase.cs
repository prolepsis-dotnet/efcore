// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// ReSharper disable MethodHasAsyncOverload

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Saves that only work if the commands are in the right order: values of unique indexes and foreign keys that move from
///     one row to another. The first row of each pair has the lower key, so it is saved first if nothing says otherwise.
/// </summary>
public abstract class CommandOrderSaveTestBase(NonSharedFixture fixture) : SavingTestBase(fixture)
{
    public static IEnumerable<object[]> ReplacedIndexData
        => from columns in new[] { 1, 2 }
           from replace in new[] { false, true }
           from takerFirst in new[] { false, true }
           select new object[] { columns, replace, takerFirst };

    [Theory, MemberData(nameof(ReplacedIndexData))]
    public virtual async Task Take_the_unique_values_of_a_changed_or_replaced_row(int columns, bool replace, bool takerFirst)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Seat>(
                e =>
                {
                    e.ToTable("Seats");
                    e.Property(s => s.Id).ValueGeneratedNever();
                    if (columns == 1)
                    {
                        e.HasIndex(s => s.Row).IsUnique();
                    }
                    else
                    {
                        e.HasIndex(s => new { s.Row, s.Number }).IsUnique();
                    }
                }),
            seed: async context =>
            {
                context.AddRange(
                    new Seat { Id = takerFirst ? 2 : 1, Row = 1, Number = 1, Name = "giver" },
                    new Seat { Id = takerFirst ? 1 : 2, Row = 3, Number = 3, Name = "taker" });
                await context.SaveChangesAsync();
            });

        // The old values of a replaced row are not looked up for an index of more than one column
        await (columns == 2 && replace && takerFirst
            ? KnownFailure.Run("prolepsis-dotnet/efcore#455", UniqueViolation(factory, "Seats", "Row", "Number"), Body)
            : Body());

        async Task Body()
        {
            using var context = factory.CreateDbContext();
            var giver = await context.Set<Seat>().SingleAsync(s => s.Name == "giver");
            var taker = await context.Set<Seat>().SingleAsync(s => s.Name == "taker");

            if (replace)
            {
                context.Remove(giver);
                context.Add(new Seat { Id = giver.Id, Row = 2, Number = 2, Name = "giver" });
            }
            else
            {
                (giver.Row, giver.Number) = (2, 2);
            }

            (taker.Row, taker.Number) = (1, 1);
            context.SaveChanges();

            await AssertStoreAsync(
                factory, c => c.Set<Seat>().OrderBy(s => s.Name).Select(s => s.Name + " " + s.Row + " " + s.Number),
                "giver 2 2", "taker 1 1");
            await AssertTrackedAsStoredAsync(context);
        }
    }

    public static IEnumerable<object[]> ReplacedDependentData
        => from composite in new[] { false, true }
           from replace in new[] { false, true }
           from async in new[] { false, true }
           select new object[] { composite, replace, async };

    [Theory, MemberData(nameof(ReplacedDependentData))]
    public virtual async Task Move_a_changed_or_replaced_dependent_and_remove_its_principal(bool composite, bool replace, bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Hall>(
                    e =>
                    {
                        // The name sorts before the name of the dependent table, so only the foreign key puts the dependent first
                        e.ToTable("Arenas");
                        e.Property(h => h.Id).ValueGeneratedNever();
                        e.Property(h => h.Part).ValueGeneratedNever();
                        if (composite)
                        {
                            e.HasKey(h => new { h.Id, h.Part });
                        }
                    });
                b.Entity<Booking>(
                    e =>
                    {
                        e.ToTable("Bookings");
                        e.Property(k => k.Id).ValueGeneratedNever();
                        if (composite)
                        {
                            e.HasOne<Hall>().WithMany().HasForeignKey(k => new { k.HallId, k.HallPart });
                        }
                        else
                        {
                            e.HasOne<Hall>().WithMany().HasForeignKey(k => k.HallId);
                        }
                    });
            },
            seed: async context =>
            {
                context.AddRange(
                    new Hall { Id = 1, Part = 1 },
                    new Hall { Id = 2, Part = 2 },
                    new Booking { Id = 1, HallId = 1, HallPart = 1, Name = "x" });
                await context.SaveChangesAsync();
            });

        // The old principal of a replaced dependent is not looked up for a foreign key of more than one column
        await (composite && replace
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#455",
                "The move threw DbUpdateConcurrencyException for Booking: The database operation was expected to affect 1 row(s), "
                + "but actually affected 0 row(s)",
                Body)
            : Body());

        async Task Body()
        {
            using var context = factory.CreateDbContext();
            var booking = await context.Set<Booking>().SingleAsync();
            var halls = await context.Set<Hall>().OrderBy(h => h.Id).ToListAsync();

            if (replace)
            {
                context.Remove(booking);
                context.Add(new Booking { Id = 1, HallId = 2, HallPart = 2, Name = "y" });
            }
            else
            {
                (booking.HallId, booking.HallPart, booking.Name) = (2, 2, "y");
            }

            context.Remove(halls[0]);
            await SaveStepAsync(context, async, "The move");

            await AssertStoreAsync(factory, c => c.Set<Hall>().Select(h => h.Id), 2);
            await AssertStoreAsync(
                factory, c => c.Set<Booking>().Select(k => k.Name + " " + k.HallId + " " + k.HallPart), "y 2 2");
            await AssertTrackedAsStoredAsync(context);
        }
    }

    public static IEnumerable<object[]> ReleasedNullData
        => from text in new[] { false, true }
           from delete in new[] { false, true }
           from insert in new[] { false, true }
           from takerFirst in new[] { false, true }
           select new object[] { text, delete, insert, takerFirst };

    [Theory, MemberData(nameof(ReleasedNullData))]
    public virtual async Task Take_the_null_of_a_unique_index_without_filter(bool text, bool delete, bool insert, bool takerFirst)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Locker>(
                e =>
                {
                    e.ToTable("Lockers");
                    e.Property(l => l.Id).ValueGeneratedNever();
                    if (text)
                    {
                        e.Ignore(l => l.Number);
                        e.Property(l => l.Code).HasMaxLength(10);
                        e.HasIndex(l => l.Code).IsUnique().HasFilter(null);
                    }
                    else
                    {
                        e.Ignore(l => l.Code);
                        e.HasIndex(l => l.Number).IsUnique().HasFilter(null);
                    }
                }),
            seed: async context =>
            {
                context.Add(new Locker { Id = takerFirst ? 2 : 1, Name = "giver" });
                if (!insert)
                {
                    context.Add(new Locker { Id = takerFirst ? 1 : 2, Number = 5, Code = "e", Name = "taker" });
                }

                await context.SaveChangesAsync();
            });

        // SQL Server allows one null in such an index, but a null that a row gives up gets no command before the one that takes it.
        // SQLite allows any number of nulls.
        await (ComparesNullsAsValues(factory) && !delete && !insert && takerFirst
            ? KnownFailure.Run("prolepsis-dotnet/efcore#514", UniqueViolation(factory, "Lockers", text ? "Code" : "Number"), Body)
            : Body());

        async Task Body()
        {
            using var context = factory.CreateDbContext();
            var rows = await context.Set<Locker>().ToListAsync();
            var giver = rows.Single(l => l.Name == "giver");

            if (delete)
            {
                context.Remove(giver);
            }
            else
            {
                (giver.Number, giver.Code) = (7, "g");
            }

            if (insert)
            {
                context.Add(new Locker { Id = takerFirst ? 1 : 2, Name = "taker" });
            }
            else
            {
                var taker = rows.Single(l => l.Name == "taker");
                (taker.Number, taker.Code) = (null, null);
            }

            context.SaveChanges();

            await AssertStoreAsync(
                factory, c => c.Set<Locker>().OrderBy(l => l.Name).Select(l => l.Name), delete ? ["taker"] : ["giver", "taker"]);
            using (var other = factory.CreateDbContext())
            {
                var taken = await other.Set<Locker>().SingleAsync(l => l.Name == "taker");
                Assert.Null(taken.Number);
                Assert.Null(taken.Code);
            }

            await AssertTrackedAsStoredAsync(context);
        }
    }

    public static IEnumerable<object[]> TrackingOrders
        => from a in Enumerable.Range(0, 4)
           from b in Enumerable.Range(0, 4)
           from c in Enumerable.Range(0, 4)
           from d in Enumerable.Range(0, 4)
           where a != b && a != c && a != d && b != c && b != d && c != d
           from swap in new[] { false, true }
           select new object[] { $"{"ABCD"[a]}{"ABCD"[b]}{"ABCD"[c]}{"ABCD"[d]}", swap };

    [Theory, MemberData(nameof(TrackingOrders))]
    public virtual async Task Chain_of_unique_values_behind_rows_that_swap_nulls(string order, bool swap)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Desk>(
                e =>
                {
                    e.ToTable("Desks");
                    e.Property(s => s.Name).HasMaxLength(1);
                    e.HasKey(s => s.Name);
                    e.HasIndex(s => new { s.Floor, s.Wing }).IsUnique();
                    e.HasIndex(s => s.Code).IsUnique().HasFilter("Code IS NOT NULL");
                }),
            seed: async context =>
            {
                context.AddRange(
                    new Desk { Name = "A", Floor = 1, Code = 10 },
                    new Desk { Name = "B", Floor = 2, Code = 20 },
                    new Desk { Name = "C", Code = 40 },
                    new Desk { Name = "D", Code = 30 });
                await context.SaveChangesAsync();
            });

        // A and B wait for each other through (Floor, null), which the database doesn't care about. To break this cycle, a
        // dependency that is needed can be given up instead: the one of a row that only waits for the cycle.
        // Only the rows with C or D first fail, and only if A and B swap
        var error = swap && order[0] is 'C' or 'D' ? UniqueViolation(factory, "Desks", "Code") : null;

        await (error == null ? Body() : KnownFailure.Run("prolepsis-dotnet/efcore#515", error, Body));

        async Task Body()
        {
            using var context = factory.CreateDbContext();
            var desks = new Dictionary<char, Desk>();
            foreach (var name in order)
            {
                desks[name] = await context.Set<Desk>().SingleAsync(s => s.Name == name.ToString());
            }

            desks['A'].Code = 11;
            if (swap)
            {
                desks['A'].Floor = 2;
                desks['B'].Floor = 1;
            }

            desks['D'].Code = 10;
            desks['C'].Code = 30;
            context.SaveChanges();

            await AssertStoreAsync(
                factory, c => c.Set<Desk>().OrderBy(s => s.Name).Select(s => s.Name + " " + s.Floor + " " + s.Code),
                swap ? "A 2 11" : "A 1 11", swap ? "B 1 20" : "B 2 20", "C  30", "D  10");
            await AssertTrackedAsStoredAsync(context);
        }
    }

    private Task<ContextFactory<DbContext>> CreateFactoryAsync(
        Action<ModelBuilder> onModelCreating,
        Func<DbContext, Task> seed)
        => InitializeNonSharedTest<DbContext>(onModelCreating, seed: seed);

    private static bool ComparesNullsAsValues(IDbContextFactory<DbContext> factory)
    {
        using var context = factory.CreateDbContext();
        return !IsSqlite(context);
    }

    private static string UniqueViolation(IDbContextFactory<DbContext> factory, string table, params string[] columns)
    {
        using var context = factory.CreateDbContext();
        return IsSqlite(context)
            ? $"UNIQUE constraint failed: {string.Join(", ", columns.Select(c => $"{table}.{c}"))}"
            : $"with unique index 'IX_{table}_{string.Join("_", columns)}'";
    }

    protected class Seat
    {
        public int Id { get; set; }
        public int Row { get; set; }
        public int Number { get; set; }
        public string? Name { get; set; }
    }

    protected class Hall
    {
        public int Id { get; set; }
        public int Part { get; set; }
    }

    protected class Booking
    {
        public int Id { get; set; }
        public int HallId { get; set; }
        public int HallPart { get; set; }
        public string? Name { get; set; }
    }

    protected class Locker
    {
        public int Id { get; set; }
        public int? Number { get; set; }
        public string? Code { get; set; }
        public string? Name { get; set; }
    }

    protected class Desk
    {
        public string Name { get; set; } = null!;
        public int? Floor { get; set; }
        public int? Wing { get; set; }
        public int? Code { get; set; }
    }
}
