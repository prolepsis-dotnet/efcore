// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// ReSharper disable MethodHasAsyncOverload

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Many rows with generated values in one save: every entity must get the values of its own row.
/// </summary>
public abstract class BatchedInsertSaveTestBase(NonSharedFixture fixture) : SavingTestBase(fixture)
{
    public static IEnumerable<object[]> BatchSizeData
        => from max in new int?[] { null, 1, 2, 3, 41, 43 }
           from async in new[] { false, true }
           select new object?[] { max, async };

    // Each row leaves another set of columns to the database, so rows of one table need different statements
    [Theory, MemberData(nameof(BatchSizeData))]
    public virtual async Task Insert_rows_that_leave_different_columns_to_the_database(int? maxBatchSize, bool async)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Parcel>(
                e =>
                {
                    e.ToTable("Parcels");
                    e.Property(p => p.Weight).HasDefaultValue(100);
                    e.Property(p => p.Label).HasDefaultValue("none");
                    e.Property(p => p.Doubled).HasComputedColumnSql("Weight * 2", stored: true);
                }),
            maxBatchSize: maxBatchSize);

        using var context = factory.CreateDbContext();

        // Weight and label: none, one, the other, both; then the same again, so that equal statements aren't next to each other
        var parcels = Enumerable.Range(0, 50)
            .Select(
                i => new Parcel
                {
                    Weight = i % 4 is 1 or 3 ? i : 0,
                    Label = i % 4 is 2 or 3 ? $"l{i}" : null!,
                    Items = { new ParcelItem { Position = i } }
                })
            .ToList();
        var expected = Enumerable.Range(0, 50)
            .Select(i => $"{i} {(i % 4 is 1 or 3 ? i : 100)} {(i % 4 is 2 or 3 ? $"l{i}" : "none")} {2 * (i % 4 is 1 or 3 ? i : 100)}")
            .ToList();
        context.AddRange(parcels);

        Assert.Equal(100, await SaveAsync(context, async));

        Assert.Equal(expected, parcels.Select((p, i) => $"{i} {p.Weight} {p.Label} {p.Doubled}"));

        // The dependent of each row tells which row it is
        using (var other = factory.CreateDbContext())
        {
            var stored = await other.Set<Parcel>().Include(p => p.Items).ToListAsync();
            Assert.Equal(
                expected,
                stored.OrderBy(p => p.Items.Single().Position)
                    .Select(p => $"{p.Items.Single().Position} {p.Weight} {p.Label} {p.Doubled}"));
            Assert.All(parcels, p => Assert.Equal(p.Items[0].Position, stored.Single(s => s.Id == p.Id).Items.Single().Position));
        }

        await AssertTrackedAsStoredAsync(context);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(43)]
    public virtual async Task Insert_into_a_table_with_a_trigger_and_a_composite_key_with_an_identity_part(int rows)
    {
        if (IsSqliteStore)
        {
            Assert.Skip("SQLite generates no value for a part of a composite key");
        }

        var factory = await CreateFactoryAsync(
            b => b.Entity<Shelf>(
                e =>
                {
                    e.ToTable("Shelves", t => t.HasTrigger("TR_Shelves"));
                    e.Metadata.SetAnnotation("Sqlite:UseSqlReturningClause", false);
                    e.Property(s => s.Store).ValueGeneratedNever();
                    e.Property(s => s.Number).ValueGeneratedOnAdd();
                    e.HasKey(s => new { s.Store, s.Number });
                }));

        using var context = factory.CreateDbContext();
        var shelves = Enumerable.Range(0, rows).Select(i => new Shelf { Store = 7 - (i % 2), Title = $"t{rows - i}" }).ToList();
        context.AddRange(shelves);

        context.SaveChanges();

        Assert.Equal(rows, shelves.Select(s => s.Number).Distinct().Count());
        using (var other = factory.CreateDbContext())
        {
            foreach (var shelf in shelves)
            {
                var stored = await other.Set<Shelf>().SingleAsync(s => s.Store == shelf.Store && s.Number == shelf.Number);
                Assert.Equal(shelf.Title, stored.Title);
            }
        }

        await AssertTrackedAsStoredAsync(context);
    }

    // SQL Server allows 2100 parameters in one command, which is reached before the number of rows
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public virtual async Task Save_rows_with_more_parameters_than_one_command_can_have(bool async)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Wide>(
                e =>
                {
                    e.ToTable("Wides");
                    e.Property(w => w.Version).IsConcurrencyToken();
                    for (var i = 0; i < 60; i++)
                    {
                        e.Property<int>($"C{i}");
                    }
                }),
            maxBatchSize: 1000);

        using var context = factory.CreateDbContext();
        var rows = Enumerable.Range(0, 80).Select(i => new Wide { Name = $"n{i}" }).ToList();
        foreach (var (row, i) in rows.Select((r, i) => (r, i)))
        {
            context.Add(row);
            for (var c = 0; c < 60; c++)
            {
                context.Entry(row).Property<int>($"C{c}").CurrentValue = (i * 100) + c;
            }
        }

        Assert.Equal(80, await SaveAsync(context, async));
        await AssertAllAsync(_ => 0);

        foreach (var (row, i) in rows.Select((r, i) => (r, i)))
        {
            row.Version++;
            for (var c = 0; c < 60; c++)
            {
                context.Entry(row).Property<int>($"C{c}").CurrentValue = (i * 100) + c + 1;
            }
        }

        Assert.Equal(80, await SaveAsync(context, async));
        await AssertAllAsync(_ => 1);
        await AssertTrackedAsStoredAsync(context);

        async Task AssertAllAsync(Func<int, int> offset)
        {
            using var other = factory.CreateDbContext();
            var stored = await other.Set<Wide>().OrderBy(w => w.Id).ToListAsync();
            Assert.Equal(80, stored.Count);
            foreach (var (row, i) in stored.Select((r, i) => (r, i)))
            {
                Assert.Equal($"n{i}", row.Name);
                for (var c = 0; c < 60; c++)
                {
                    Assert.Equal((i * 100) + c + offset(i), other.Entry(row).Property<int>($"C{c}").CurrentValue);
                }
            }
        }
    }

    [Theory]
    [InlineData(typeof(byte))]
    [InlineData(typeof(sbyte))]
    [InlineData(typeof(short))]
    [InlineData(typeof(ushort))]
    [InlineData(typeof(uint))]
    [InlineData(typeof(long))]
    [InlineData(typeof(ulong))]
    public virtual Task Generated_keys_of_type_get_to_the_dependents(Type type)
        => type switch
        {
            _ when type == typeof(byte) => GeneratedKeyAsync<byte>(),
            _ when type == typeof(sbyte) => GeneratedKeyAsync<sbyte>(),
            _ when type == typeof(short) => GeneratedKeyAsync<short>(),
            _ when type == typeof(ushort) => GeneratedKeyAsync<ushort>(),
            _ when type == typeof(uint) => GeneratedKeyAsync<uint>(),
            _ when type == typeof(long) => GeneratedKeyAsync<long>(),
            _ => GeneratedKeyAsync<ulong>()
        };

    private async Task GeneratedKeyAsync<TKey>()
        where TKey : struct
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Folder<TKey>>(
                    e =>
                    {
                        e.ToTable("Folders");
                        e.Property(f => f.Id).ValueGeneratedOnAdd();
                        e.HasMany(f => f.Sheets).WithOne().HasForeignKey(s => s.FolderId);
                    });
                b.Entity<Sheet<TKey>>().ToTable("Sheets");
            });

        using var context = factory.CreateDbContext();

        // Added in another order than the order of their temporary values, which go down for some types
        var folders = Enumerable.Range(0, 5)
            .Select(i => new Folder<TKey> { Name = $"f{i}", Sheets = [new Sheet<TKey> { Name = $"f{i}" }] })
            .ToList();
        context.AddRange(folders);
        context.SaveChanges();

        using (var other = factory.CreateDbContext())
        {
            var stored = await other.Set<Folder<TKey>>().Include(f => f.Sheets).ToListAsync();
            Assert.Equal(5, stored.Count);
            Assert.All(stored, f => Assert.Equal(f.Name, Assert.Single(f.Sheets).Name));
            Assert.All(folders, f => Assert.Equal(f.Name, stored.Single(s => s.Id.Equals(f.Id)).Name));
        }

        await AssertTrackedAsStoredAsync(context);

        // The order of the adding is the order of the keys. For byte it is the reverse, because its temporary values go down. The order
        // of generated keys isn't promised.
        var byKey = folders.OrderBy(f => f.Id).Select(f => f.Name).ToList();
        string[] expected = typeof(TKey) == typeof(byte) ? ["f4", "f3", "f2", "f1", "f0"] : ["f0", "f1", "f2", "f3", "f4"];
        Assert.True(expected.SequenceEqual(byKey), $"Order of the keys: {string.Join(" ", byKey)}");
    }

    private Task<ContextFactory<DbContext>> CreateFactoryAsync(
        Action<ModelBuilder> onModelCreating,
        int? maxBatchSize = null)
        => InitializeNonSharedTest<DbContext>(
            onModelCreating,
            onConfiguring: maxBatchSize == null
                ? null
                : b => ConfigureRelational(b, o => o.WithMaxBatchSize(maxBatchSize)));

    protected class Parcel
    {
        public int Id { get; set; }
        public int Weight { get; set; }
        public string Label { get; set; } = null!;
        public int Doubled { get; set; }
        public List<ParcelItem> Items { get; } = [];
    }

    protected class ParcelItem
    {
        public int Id { get; set; }
        public int ParcelId { get; set; }
        public int Position { get; set; }
    }

    protected class Shelf
    {
        public int Store { get; set; }
        public int Number { get; set; }
        public string? Title { get; set; }
    }

    protected class Wide
    {
        public int Id { get; set; }
        public int Version { get; set; }
        public string? Name { get; set; }
    }

    protected class Folder<TKey>
    {
        public TKey Id { get; set; } = default!;
        public string? Name { get; set; }
        public List<Sheet<TKey>> Sheets { get; set; } = [];
    }

    protected class Sheet<TKey>
    {
        public int Id { get; set; }
        public TKey FolderId { get; set; } = default!;
        public string? Name { get; set; }
    }
}
