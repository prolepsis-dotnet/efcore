// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// ReSharper disable MethodHasAsyncOverload

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Which entities a failed save names, settings of the batch size, and values that only the database or .NET takes to be
///     equal.
/// </summary>
public abstract class DetailSaveTestBase(NonSharedFixture fixture) : SavingTestBase(fixture)
{
    /// <summary>
    ///     A collation for which case doesn't matter, and one for which spaces at the end don't.
    /// </summary>
    protected abstract (string IgnoresCase, string IgnoresSpaces) Collations { get; }

    public static IEnumerable<object[]> ViolationData
        => from position in new[] { 0, 2, 4 }
           from update in new[] { false, true }
           from singleRowBatches in new[] { false, true }
           from async in new[] { false, true }
           select new object[] { position, update, singleRowBatches, async };

    [Theory, MemberData(nameof(ViolationData))]
    public virtual async Task Exception_names_the_entity_that_violates_a_unique_index(
        int position,
        bool update,
        bool singleRowBatches,
        bool async)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Entry>(
                e =>
                {
                    e.ToTable("Entries");
                    e.HasIndex(x => x.Code).IsUnique();
                }),
            async context =>
            {
                context.Add(new Entry { Code = "taken" });
                if (update)
                {
                    context.AddRange(Enumerable.Range(0, 5).Select(i => new Entry { Code = $"old{i}" }));
                }

                await context.SaveChangesAsync();
            },
            singleRowBatches ? b => ConfigureRelational(b, o => o.WithMaxBatchSize(1)) : null);

        using var context = factory.CreateDbContext();
        var entries = update
            ? await context.Set<Entry>().Where(e => e.Code != "taken").OrderBy(e => e.Id).ToListAsync()
            : Enumerable.Range(0, 5).Select(_ => new Entry()).ToList();
        for (var i = 0; i < 5; i++)
        {
            entries[i].Code = i == position ? "taken" : $"new{i}";
        }

        if (!update)
        {
            context.AddRange(entries);
        }

        var exception = await SaveFailsAsync<DbUpdateException>(context, async);

        var named = exception.Entries.Select(e => e.Entity).ToList();
        if (!IsSqliteStore && !update && !singleRowBatches)
        {
            // SQL Server inserts the rows of a batch with one statement, so it can't tell which of them failed
            Assert.Equal(5, named.Count);
            Assert.All(entries, e => Assert.Contains(e, named));
        }
        else
        {
            Assert.Same(entries[position], Assert.Single(named));
        }

        entries[position].Code = "free";
        Assert.Equal(5, await SaveAsync(context, async));
        await AssertTrackedAsStoredAsync(context);
    }

    public static IEnumerable<object[]> BatchSizeData
        => from size in new (int? Min, int? Max)[] { (null, null), (2, null), (4, null), (50, null), (4, 4), (1, 2) }
           from async in new[] { false, true }
           select new object?[] { size.Min, size.Max, async };

    [Theory, MemberData(nameof(BatchSizeData))]
    public virtual async Task Inserts_updates_and_deletes_with_batch_size_settings(int? min, int? max, bool async)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Entry>(
                e =>
                {
                    e.ToTable("Entries");
                    e.Property(x => x.Version).IsConcurrencyToken();
                    e.Property(x => x.Length).HasComputedColumnSql("Version + 100", stored: true);
                }),
            async context =>
            {
                context.AddRange(Enumerable.Range(0, 6).Select(i => new Entry { Code = $"old{i}" }));
                await context.SaveChangesAsync();
            },
            b => ConfigureRelational(b, o => o.WithMinBatchSize(min).WithMaxBatchSize(max)));

        using var context = factory.CreateDbContext();
        var old = await context.Set<Entry>().OrderBy(e => e.Id).ToListAsync();

        using (var other = factory.CreateDbContext())
        {
            (await other.Set<Entry>().SingleAsync(e => e.Code == "old4")).Version = 9;
            other.SaveChanges();
        }

        foreach (var entry in old.Take(3))
        {
            entry.Code += "+";
            entry.Version++;
        }

        context.RemoveRange(old.Skip(3));
        var added = Enumerable.Range(0, 3).Select(i => new Entry { Code = $"new{i}" }).ToList();
        context.AddRange(added);
        context.ChangeTracker.DetectChanges();
        var before = DescribeTracker(context);

        var exception = await SaveFailsAsync<DbUpdateConcurrencyException>(context, async);

        Assert.Same(old[4], Assert.Single(exception.Entries).Entity);
        Assert.Equal(before, DescribeTracker(context));
        await AssertStoreAsync(
            factory, c => c.Set<Entry>().OrderBy(e => e.Id).Select(e => e.Code), "old0", "old1", "old2", "old3", "old4", "old5");

        await exception.Entries[0].ReloadAsync();
        context.Remove(old[4]);
        Assert.Equal(9, await SaveAsync(context, async));

        await AssertStoreAsync(
            factory, c => c.Set<Entry>().OrderBy(e => e.Id).Select(e => e.Code + " " + e.Length),
            "old0+ 101", "old1+ 101", "old2+ 101", "new0 100", "new1 100", "new2 100");
        await AssertTrackedAsStoredAsync(context);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public virtual async Task Take_a_unique_value_that_differs_only_for_dotnet(bool space)
    {
        var factory = await CreateEntriesAsync(space, takerFirst: false);

        var taken = space ? "abc " : "ABC";

        using var context = factory.CreateDbContext();
        var giver = await context.Set<Entry>().SingleAsync(e => e.Code == "abc");
        var taker = await context.Set<Entry>().SingleAsync(e => e.Code == "xyz");

        giver.Code = "other";
        taker.Code = taken;
        context.SaveChanges();

        await AssertStoreAsync(factory, c => c.Set<Entry>().OrderBy(e => e.Code == "other").Select(e => e.Code), taken, "other");
        await AssertTrackedAsStoredAsync(context);
    }

    // EF Core doesn't know the collation, and .NET takes the two values to be different. So it doesn't know that the row that gives up the
    // value has to be saved first. Two saves avoid the exception.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public virtual async Task Take_a_unique_value_that_differs_only_for_dotnet_in_two_saves_when_the_taker_is_saved_first(bool space)
    {
        var factory = await CreateEntriesAsync(space, takerFirst: true);
        var taken = space ? "abc " : "ABC";

        using var context = factory.CreateDbContext();
        var giver = await context.Set<Entry>().SingleAsync(e => e.Code == "abc");
        var taker = await context.Set<Entry>().SingleAsync(e => e.Code == "xyz");
        giver.Code = "other";
        taker.Code = taken;

        var exception = Assert.Throws<DbUpdateException>(() => context.SaveChanges());
        Assert.Contains(
            IsSqliteStore ? "UNIQUE constraint failed: Entries.Code" : "with unique index 'IX_Entries_Code'",
            exception.InnerException!.Message);

        taker.Code = "xyz";
        context.SaveChanges();
        taker.Code = taken;
        context.SaveChanges();

        await AssertStoreAsync(factory, c => c.Set<Entry>().OrderBy(e => e.Code == "other").Select(e => e.Code), taken, "other");
        await AssertTrackedAsStoredAsync(context);
    }

    private Task<ContextFactory<DbContext>> CreateEntriesAsync(bool space, bool takerFirst)
        => CreateFactoryAsync(
            b => b.Entity<Entry>(
                e =>
                {
                    e.ToTable("Entries");
                    e.Property(x => x.Id).ValueGeneratedNever();
                    e.Property(x => x.Code).HasMaxLength(10).UseCollation(space ? Collations.IgnoresSpaces : Collations.IgnoresCase);
                    e.HasIndex(x => x.Code).IsUnique();
                }),
            async context =>
            {
                context.Add(new Entry { Id = takerFirst ? 2 : 1, Code = "abc" });
                context.Add(new Entry { Id = takerFirst ? 1 : 2, Code = "xyz" });
                await context.SaveChangesAsync();
            });

    [Theory]
    [InlineData(typeof(float), "negative zero")]
    [InlineData(typeof(double), "negative zero")]
    [InlineData(typeof(float), "not a number")]
    [InlineData(typeof(double), "not a number")]
    public virtual Task Special_floating_point_values_as_the_value_that_means_not_set(Type type, string value)
        => type == typeof(float)
            ? SpecialSentinelAsync(value == "negative zero" ? -0.0f : float.NaN, value == "negative zero" ? 0.0f : float.NaN, 5f)
            : SpecialSentinelAsync(value == "negative zero" ? -0.0 : double.NaN, value == "negative zero" ? 0.0 : double.NaN, 5d);

    // The value equals the sentinel, so the default of the database is used
    private async Task SpecialSentinelAsync<T>(T value, T sentinel, T databaseDefault)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Reading<T>>(
                e =>
                {
                    e.ToTable("Readings");
                    e.Property(x => x.Value).HasDefaultValue(databaseDefault).HasSentinel(sentinel);
                }));

        using var context = factory.CreateDbContext();
        var reading = new Reading<T> { Value = value };
        context.Add(reading);
        context.SaveChanges();

        await AssertStoreAsync(factory, c => c.Set<Reading<T>>().Select(r => r.Value), databaseDefault);
        Assert.Equal(databaseDefault, reading.Value);
        await AssertTrackedAsStoredAsync(context);
    }

    private Task<ContextFactory<DbContext>> CreateFactoryAsync(
        Action<ModelBuilder> onModelCreating,
        Func<DbContext, Task>? seed = null,
        Action<DbContextOptionsBuilder>? onConfiguring = null)
        => InitializeNonSharedTest<DbContext>(onModelCreating, onConfiguring: onConfiguring, seed: seed);

    protected class Entry
    {
        public int Id { get; set; }
        public string? Code { get; set; }
        public int Version { get; set; }
        public int Length { get; set; }
    }

    protected class Reading<T>
    {
        public int Id { get; set; }
        public T Value { get; set; } = default!;
    }
}
