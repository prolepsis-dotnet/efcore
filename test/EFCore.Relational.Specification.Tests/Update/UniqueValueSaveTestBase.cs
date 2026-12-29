// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// ReSharper disable MethodHasAsyncOverload

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Values of unique indexes that change hands in one save.
/// </summary>
public abstract class UniqueValueSaveTestBase(NonSharedFixture fixture) : SavingTestBase(fixture)
{
    [Theory]
    [InlineData(typeof(byte[]))]
    [InlineData(typeof(decimal))]
    [InlineData(typeof(DateTime))]
    [InlineData(typeof(DateTimeOffset))]
    [InlineData(typeof(DateOnly))]
    [InlineData(typeof(TimeOnly))]
    [InlineData(typeof(TimeSpan))]
    [InlineData(typeof(Guid))]
    [InlineData(typeof(char))]
    [InlineData(typeof(long))]
    [InlineData(typeof(ulong))]
    [InlineData(typeof(sbyte))]
    [InlineData(typeof(double))]
    [InlineData(typeof(float))]
    [InlineData(typeof(Color))]
    [InlineData(typeof(string))]
    public virtual Task Unique_values_move_along_a_chain(Type type)
        => type switch
        {
            _ when type == typeof(byte[]) => ChainAsync<byte[]>([1], [0, 1], [], [255]),
            _ when type == typeof(decimal) => ChainAsync(1.0m, -1.5m, 0m, 100.00m),
            _ when type == typeof(DateTime) => ChainAsync(
                DateTime.MinValue, DateTime.MaxValue, new DateTime(2000, 1, 1), new DateTime(2000, 1, 1).AddTicks(1)),
            _ when type == typeof(DateTimeOffset) => ChainAsync(
                DateTimeOffset.MinValue, DateTimeOffset.MaxValue,
                new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2000, 1, 1, 1, 0, 0, TimeSpan.FromHours(2))),
            _ when type == typeof(DateOnly) => ChainAsync(
                DateOnly.MinValue, DateOnly.MaxValue, new DateOnly(2000, 2, 29), new DateOnly(2000, 3, 1)),
            _ when type == typeof(TimeOnly) => ChainAsync(
                TimeOnly.MinValue, TimeOnly.MaxValue, new TimeOnly(1, 0), new TimeOnly(13, 0)),
            _ when type == typeof(TimeSpan) => ChainAsync(
                TimeSpan.Zero, TimeSpan.FromTicks(1), TimeSpan.FromHours(23), TimeSpan.FromSeconds(1)),
            _ when type == typeof(Guid) => ChainAsync(
                Guid.Empty, new Guid("ffffffff-ffff-ffff-ffff-ffffffffffff"),
                new Guid("00000000-0000-0000-0000-000000000001"), new Guid("01000000-0000-0000-0000-000000000000")),
            _ when type == typeof(char) => ChainAsync('a', 'b', '\'', 'é'),
            _ when type == typeof(long) => ChainAsync(long.MinValue, long.MaxValue, 0L, -1L),
            _ when type == typeof(ulong) => ChainAsync(0UL, (ulong)long.MaxValue, 1UL, 2UL),
            _ when type == typeof(sbyte) => ChainAsync<sbyte>(sbyte.MinValue, sbyte.MaxValue, 0, -1),
            _ when type == typeof(double) => ChainAsync(0.1, 0.2, 0.1 + 0.2, 0.3),
            _ when type == typeof(float) => ChainAsync(0.1f, -1f, 0f, 3.4e38f),
            _ when type == typeof(Color) => ChainAsync(Color.None, Color.Red, Color.Green, Color.Blue),
            _ => ChainAsync("", " x", "x", "é'")
        };

    // Each row takes the value of the row behind it, so the last row of the keys has to be saved first. One row gives its value
    // to nobody and takes a new one, and at the other end a row is added with the value that is left over.
    private async Task ChainAsync<T>(T first, T second, T third, T fourth)
    {
        var values = new[] { first, second, third };
        var factory = await CreateFactoryAsync(
            b => b.Entity<Holder<T>>(
                e =>
                {
                    e.ToTable("Holders");
                    e.Property(h => h.Id).ValueGeneratedNever();
                    e.HasIndex(h => h.Value).IsUnique();
                    if (typeof(T) == typeof(decimal))
                    {
                        e.Property(h => h.Value).HasPrecision(18, 2);
                    }
                }),
            async context =>
            {
                context.AddRange(values.Select((v, i) => new Holder<T> { Id = i + 1, Value = v }));
                await context.SaveChangesAsync();
            });

        using var context = factory.CreateDbContext();
        var rows = await context.Set<Holder<T>>().OrderBy(h => h.Id).ToListAsync();
        rows[0].Value = values[1];
        rows[1].Value = values[2];
        rows[2].Value = fourth;
        context.Add(new Holder<T> { Id = 4, Value = values[0] });

        Assert.Equal(4, context.SaveChanges());

        using (var other = factory.CreateDbContext())
        {
            var stored = await other.Set<Holder<T>>().OrderBy(h => h.Id).Select(h => h.Value).ToListAsync();
            Assert.Equal(new[] { second, third, fourth, first }, stored);
        }

        await AssertTrackedAsStoredAsync(context);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public virtual async Task Values_change_hands_through_two_unique_indexes(bool reversed, bool async)
    {
        // The reversed cases are controls: the order of the keys is already right for them
        var factory = await CreateFactoryAsync(
            b => b.Entity<Member>(
                e =>
                {
                    e.ToTable("Members");
                    e.Property(m => m.Id).ValueGeneratedNever();
                    e.HasIndex(m => m.Name).IsUnique();
                    e.HasIndex(m => m.Code).IsUnique();
                }),
            async context =>
            {
                context.AddRange(
                    new Member { Id = 1, Name = "a", Code = "A" },
                    new Member { Id = 2, Name = "b", Code = "B" },
                    new Member { Id = 3, Name = "c", Code = "C" });
                await context.SaveChangesAsync();
            });

        using var context = factory.CreateDbContext();
        var members = await context.Set<Member>().OrderBy(m => m.Id).ToListAsync();
        if (reversed)
        {
            members.Reverse();
        }

        // Member x takes the name of member y and the code of member z, so it waits for both
        var x = members[0];
        var y = members[1];
        var z = members[2];
        var (name, code) = (y.Name, z.Code);
        y.Name = "new y";
        z.Code = "new z";
        x.Name = name;
        x.Code = code;
        await SaveAsync(context, async);

        await AssertStoreAsync(
            factory, c => c.Set<Member>().OrderBy(m => m.Id).Select(m => m.Name + " " + m.Code),
            reversed ? ["a new z", "new y B", "b A"] : ["b C", "new y B", "c new z"]);
        await AssertTrackedAsStoredAsync(context);
    }

    [Fact]
    public virtual async Task Rows_outside_of_an_index_filter_swap_and_rows_inside_hand_over()
    {
        var factory = await CreateFilteredMembersAsync(idsReversed: false);

        using var context = factory.CreateDbContext();
        var members = await context.Set<Member>().ToListAsync();
        Member Row(string code) => members.Single(m => m.Code == code);

        // The deleted rows swap their names, which the index doesn't care about
        (Row("gone1").Name, Row("gone2").Name) = ("t", "s");

        // The giver leaves the index, and the taker gets its name
        Row("giver").Deleted = true;
        Row("taker").Name = "a";
        context.SaveChanges();

        await AssertStoreAsync(
            factory, c => c.Set<Member>().OrderBy(m => m.Code).Select(m => m.Code + " " + m.Name),
            "giver a", "gone1 t", "gone2 s", "taker a");
        await AssertTrackedAsStoredAsync(context);
    }

    // EF Core doesn't know the filter, so it doesn't know that the giver leaves the index and has to be saved before the taker. Two saves
    // avoid the exception.
    [Fact]
    public virtual async Task Row_that_leaves_an_index_filter_hands_over_only_in_two_saves_when_the_taker_is_saved_first()
    {
        var factory = await CreateFilteredMembersAsync(idsReversed: true);

        using var context = factory.CreateDbContext();
        var members = await context.Set<Member>().ToListAsync();
        var giver = members.Single(m => m.Code == "giver");
        var taker = members.Single(m => m.Code == "taker");
        giver.Deleted = true;
        taker.Name = "a";

        var exception = Assert.Throws<DbUpdateException>(() => context.SaveChanges());
        Assert.Contains(UniqueViolation("Members", "Name"), exception.InnerException!.Message);

        taker.Name = "b";
        context.SaveChanges();
        taker.Name = "a";
        context.SaveChanges();

        await AssertStoreAsync(
            factory, c => c.Set<Member>().OrderBy(m => m.Code).Select(m => m.Code + " " + m.Name),
            "giver a", "gone1 s", "gone2 t", "taker a");
        await AssertTrackedAsStoredAsync(context);
    }

    private Task<ContextFactory<DbContext>> CreateFilteredMembersAsync(bool idsReversed)
        => CreateFactoryAsync(
            b => b.Entity<Member>(
                e =>
                {
                    e.ToTable("Members");
                    e.Property(m => m.Id).ValueGeneratedNever();
                    e.HasIndex(m => m.Name).IsUnique().HasFilter("Deleted = 0");
                }),
            async context =>
            {
                context.AddRange(
                    new Member { Id = idsReversed ? 4 : 1, Name = "a", Code = "giver" },
                    new Member { Id = idsReversed ? 3 : 2, Name = "b", Code = "taker" },
                    new Member { Id = idsReversed ? 2 : 3, Name = "s", Code = "gone1", Deleted = true },
                    new Member { Id = idsReversed ? 1 : 4, Name = "t", Code = "gone2", Deleted = true });
                await context.SaveChangesAsync();
            });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public virtual async Task Siblings_hand_over_a_value_of_a_shared_indexed_column(bool fromSecondKind)
    {
        // From Coach to Player is a control: commands are sorted by the name of the type first, which puts the giver first
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Member>(
                    e =>
                    {
                        e.ToTable("Members");
                        e.Property(m => m.Id).ValueGeneratedNever();
                    });
                b.Entity<Coach>().Property(c => c.Badge).HasColumnName("Badge").HasMaxLength(10).HasConversion(v => "#" + v, v => v.Substring(1));
                b.Entity<Player>().Property(c => c.Badge).HasColumnName("Badge").HasMaxLength(10).HasConversion(v => "#" + v, v => v.Substring(1));
                b.Entity<Coach>().HasIndex(c => c.Badge).IsUnique();
            },
            async context =>
            {
                context.Add(fromSecondKind ? new Player { Id = 2, Badge = "7" } : new Coach { Id = 2, Badge = "7" });
                context.Add(fromSecondKind ? new Coach { Id = 1, Badge = "8" } : new Player { Id = 1, Badge = "8" });
                await context.SaveChangesAsync();
            });

        using var context = factory.CreateDbContext();
        var members = await context.Set<Member>().OrderBy(m => m.Id).ToListAsync();
        var taker = members[0];
        var giver = members[1];
        SetBadge(giver, "9");
        SetBadge(taker, "7");
        context.SaveChanges();

        await AssertStoreAsync(
            factory, c => c.Database.SqlQueryRaw<string>("SELECT \"Badge\" AS \"Value\" FROM \"Members\" ORDER BY \"Id\""),
            "#7", "#9");
        await AssertTrackedAsStoredAsync(context);

        static void SetBadge(Member member, string value)
        {
            if (member is Coach coach)
            {
                coach.Badge = value;
            }
            else
            {
                ((Player)member).Badge = value;
            }
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public virtual async Task Move_dependents_to_a_new_principal_and_give_the_name_of_the_old_one_away(bool heirFirst, bool filtered)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Team>(
                    e =>
                    {
                        e.ToTable("Teams");
                        e.Property(t => t.Id).ValueGeneratedNever();
                        e.HasIndex(t => t.Name).IsUnique().HasFilter(filtered ? "Name IS NOT NULL" : null);
                    });
                b.Entity<Runner>(
                    e =>
                    {
                        e.ToTable("Runners");
                        e.Property(t => t.Id).ValueGeneratedNever();
                        e.HasOne<Team>().WithMany().HasForeignKey(r => r.TeamId);
                    });
            },
            async context =>
            {
                context.Add(new Team { Id = 5, Name = "red" });
                context.Add(new Team { Id = heirFirst ? 1 : 9, Name = "green" });
                context.AddRange(new Runner { Id = 1, TeamId = 5 }, new Runner { Id = 2, TeamId = 5 });
                await context.SaveChangesAsync();
            });

        // As for the chain behind rows that swap: an edge of the filtered index is given up to break the cycle of the other edges
        await (filtered ? KnownFailure.Run("prolepsis-dotnet/efcore#515", UniqueViolation("Teams", "Name"), Body) : Body());

        async Task Body()
        {
            using var context = factory.CreateDbContext();
            var old = await context.Set<Team>().SingleAsync(t => t.Name == "red");
            var heir = await context.Set<Team>().SingleAsync(t => t.Name == "green");
            var runners = await context.Set<Runner>().ToListAsync();

            // The dependents move to a team that is new, the old team goes, and another team gets its name
            context.Add(new Team { Id = 7, Name = "blue" });
            foreach (var runner in runners)
            {
                runner.TeamId = 7;
            }

            context.Remove(old);
            heir.Name = "red";
            context.SaveChanges();

            await AssertStoreAsync(factory, c => c.Set<Team>().OrderBy(t => t.Name).Select(t => t.Name), "blue", "red");
            await AssertStoreAsync(factory, c => c.Set<Runner>().Select(t => t.TeamId), 7, 7);
            await AssertTrackedAsStoredAsync(context);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public virtual async Task Same_table_name_in_two_schemas(bool remove)
    {
        if (IsSqliteStore)
        {
            Assert.Skip("SQLite has no schemas");
        }

        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Team>(
                    e =>
                    {
                        e.ToTable("Things", "first");
                        e.Property(t => t.Id).ValueGeneratedNever();
                    });
                b.Entity<Runner>(
                    e =>
                    {
                        e.ToTable("Things", "second");
                        e.Property(t => t.Id).ValueGeneratedNever();
                        e.HasOne<Team>().WithMany().HasForeignKey(r => r.TeamId);
                    });
            },
            async context =>
            {
                context.Add(new Team { Id = 1, Name = "red" });
                context.Add(new Runner { Id = 1, TeamId = 1 });
                await context.SaveChangesAsync();
            });

        using var context = factory.CreateDbContext();
        var team = await context.Set<Team>().SingleAsync();
        var runner = await context.Set<Runner>().SingleAsync();

        // The rows have the same keys in tables with the same name, and depend on each other
        context.Add(new Team { Id = 2, Name = "blue" });
        runner.TeamId = 2;
        context.Remove(team);
        if (remove)
        {
            context.Remove(runner);
            context.Add(new Runner { Id = 2, TeamId = 2 });
        }

        context.SaveChanges();

        await AssertStoreAsync(factory, c => c.Set<Team>().Select(t => t.Name), "blue");
        await AssertStoreAsync(factory, c => c.Set<Runner>().Select(t => t.Id + " " + t.TeamId), remove ? "2 2" : "1 2");
        await AssertTrackedAsStoredAsync(context);
    }

    private string UniqueViolation(string table, string column)
        => IsSqliteStore ? $"UNIQUE constraint failed: {table}.{column}" : $"with unique index 'IX_{table}_{column}'";

    public enum Color
    {
        None,
        Red,
        Green,
        Blue
    }

    private Task<ContextFactory<DbContext>> CreateFactoryAsync(
        Action<ModelBuilder> onModelCreating,
        Func<DbContext, Task> seed)
        => InitializeNonSharedTest<DbContext>(onModelCreating, seed: seed);

    protected class Holder<T>
    {
        public int Id { get; set; }
        public T Value { get; set; } = default!;
    }

    protected class Member
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? Code { get; set; }
        public bool Deleted { get; set; }
    }

    protected class Coach : Member
    {
        public string? Badge { get; set; }
    }

    protected class Player : Member
    {
        public string? Badge { get; set; }
    }

    protected class Team
    {
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    protected class Runner
    {
        public int Id { get; set; }
        public int TeamId { get; set; }
    }
}
