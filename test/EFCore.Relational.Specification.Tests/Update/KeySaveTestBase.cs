// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// ReSharper disable MethodHasAsyncOverload

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Keys from a sequence or a database default, alternate keys, converted tokens and values computed for another entity of
///     the same row.
/// </summary>
public abstract class KeySaveTestBase(NonSharedFixture fixture) : SavingTestBase(fixture)
{
    // SQL Server only: the values of the sequence are reserved a block at a time
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public virtual async Task HiLo_blocks_that_run_out_in_the_middle_of_a_save(bool async)
    {
        if (IsSqliteStore)
        {
            Assert.Skip("SQLite has no sequences");
        }

        var factory = await CreateFactoryAsync(
            b =>
            {
                b.HasSequence<int>("Numbers").IncrementsBy(3);
                b.Entity<Numbered>(
                    e =>
                    {
                        e.ToTable("Numbered");
                        ConfigureHiLo(e.Property(n => n.Id));
                    });
            });

        var keys = new List<int>();

        // Ten rows need four blocks, and the next context goes on with the rest of the fourth one
        foreach (var count in new[] { 10, 5 })
        {
            using var context = factory.CreateDbContext();
            var rows = Enumerable.Range(0, count).Select(_ => new Numbered()).ToList();
            if (async)
            {
                foreach (var row in rows)
                {
                    await context.AddAsync(row);
                }
            }
            else
            {
                context.AddRange(rows);
            }

            // The keys are known before the save
            keys.AddRange(rows.Select(r => r.Id));
            Assert.Equal(count, await SaveAsync(context, async));
            Assert.Equal(keys.TakeLast(count), rows.Select(r => r.Id));
            await AssertTrackedAsStoredAsync(context);
        }

        Assert.Equal(Enumerable.Range(1, 15), keys);
        await AssertStoreAsync(factory, c => c.Set<Numbered>().OrderBy(n => n.Id).Select(n => n.Id), keys.ToArray());
    }

    /// <summary>
    ///     Configures the key to use blocks of values of the sequence "Numbers".
    /// </summary>
    protected virtual void ConfigureHiLo(PropertyBuilder<int> property)
    {
    }

    public static IEnumerable<object[]> DefaultKeyData
        => new[]
        {
            new object[] { typeof(string), 1 }, [typeof(string), 3], [typeof(byte[]), 1], [typeof(byte[]), 3], [typeof(Guid), 1],
            [typeof(Guid), 3], [typeof(DateTime), 1]
        };

    /// <summary>
    ///     The SQL of a default that gives a new key of the type.
    /// </summary>
    protected abstract string KeyDefaultSql(Type type);

    [Theory, MemberData(nameof(DefaultKeyData))]
    public virtual Task Keys_from_a_database_default_get_to_the_dependents(Type type, int rows)
        => type switch
        {
            _ when type == typeof(string) => DefaultKeyAsync<string>(rows),
            _ when type == typeof(byte[]) => DefaultKeyAsync<byte[]>(rows),
            _ when type == typeof(Guid) => DefaultKeyAsync<Guid>(rows),
            _ => DefaultKeyAsync<DateTime>(rows)
        };

    private async Task DefaultKeyAsync<TKey>(int rows)
    {
        var sql = KeyDefaultSql(typeof(TKey));
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Folder<TKey>>(
                    e =>
                    {
                        e.ToTable("Folders");
                        var id = e.Property(f => f.Id).HasDefaultValueSql(sql);
                        if (typeof(TKey) == typeof(string)
                            || typeof(TKey) == typeof(byte[]))
                        {
                            id.HasMaxLength(64);
                        }

                        e.HasMany(f => f.Sheets).WithOne().HasForeignKey(s => s.FolderId);
                    });
                b.Entity<Sheet<TKey>>().ToTable("Sheets");
            });

        using var context = factory.CreateDbContext();
        var folders = Enumerable.Range(0, rows)
            .Select(i => new Folder<TKey> { Name = $"f{i}", Sheets = [new Sheet<TKey> { Name = $"f{i}" }] })
            .ToList();
        context.AddRange(folders);
        context.SaveChanges();

        using (var other = factory.CreateDbContext())
        {
            var stored = await other.Set<Folder<TKey>>().Include(f => f.Sheets).ToListAsync();
            Assert.Equal(rows, stored.Count);
            Assert.All(stored, f => Assert.Equal(f.Name, Assert.Single(f.Sheets).Name));
        }

        Assert.All(folders, f => Assert.Equal(f.Id, f.Sheets.Single().FolderId));
        await AssertTrackedAsStoredAsync(context);

        // The same context can use the keys
        foreach (var folder in folders)
        {
            folder.Name += "+";
            folder.Sheets.Add(new Sheet<TKey> { Name = "more" });
        }

        Assert.Equal(2 * rows, context.SaveChanges());
        await AssertTrackedAsStoredAsync(context);
    }

    public static IEnumerable<object[]> ComputedData
        => from amountOnPrincipal in new[] { false, true }
           from loadBoth in new[] { false, true }
           from async in new[] { false, true }
           select new object[] { amountOnPrincipal, loadBoth, async };

    // Two entities share the row: the column of one is computed from the column of the other
    [Theory, MemberData(nameof(ComputedData))]
    public virtual async Task Computed_value_of_the_entity_that_shares_the_row(bool amountOnPrincipal, bool loadBoth, bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Bill>(
                    e =>
                    {
                        e.ToTable("Bills");
                        e.Property(x => x.Id).ValueGeneratedNever();
                        e.Property(x => x.Amount).HasColumnName("Amount");
                        e.Property(x => x.Doubled).HasColumnName("Doubled");
                        e.HasOne(x => x.Summary).WithOne().HasForeignKey<Summary>(s => s.Id);
                        e.Navigation(x => x.Summary).IsRequired();
                    });
                b.Entity<Summary>(
                    e =>
                    {
                        e.ToTable("Bills");
                        e.Property(x => x.Amount).HasColumnName("Amount2");
                        e.Property(x => x.Doubled).HasColumnName("Doubled2");
                    });
                if (amountOnPrincipal)
                {
                    b.Entity<Summary>().Property(x => x.Doubled).HasComputedColumnSql("Amount * 2", stored: true);
                }
                else
                {
                    b.Entity<Bill>().Property(x => x.Doubled).HasComputedColumnSql("Amount2 * 2", stored: true);
                }
            },
            async context =>
            {
                context.Add(new Bill { Id = 1, Amount = 1, Summary = new Summary { Amount = 1 } });
                await context.SaveChangesAsync();
            });

        using var context = factory.CreateDbContext();
        var bill = loadBoth
            ? await context.Set<Bill>().Include(x => x.Summary).SingleAsync()
            : null;
        Bill? onlyBill = null;
        Summary? onlySummary = null;
        if (!loadBoth)
        {
            if (amountOnPrincipal)
            {
                onlyBill = await context.Set<Bill>().SingleAsync();
            }
            else
            {
                onlySummary = await context.Set<Summary>().SingleAsync();
            }
        }

        // Only the column that the other one is computed from changes
        if (amountOnPrincipal)
        {
            (bill ?? onlyBill)!.Amount = 50;
        }
        else
        {
            (bill?.Summary ?? onlySummary)!.Amount = 50;
        }

        await SaveAsync(context, async);

        await AssertStoreAsync(
            factory,
            c => c.Set<Bill>().Select(x => amountOnPrincipal ? x.Summary!.Doubled : x.Doubled),
            100);
        await AssertTrackedAsStoredAsync(context);
    }

    public static IEnumerable<object[]> AlternateKeyData
        => from newKeyIsLower in new[] { false, true }
           from async in new[] { false, true }
           select new object[] { newKeyIsLower, async };

    [Theory, MemberData(nameof(AlternateKeyData))]
    public virtual async Task Replace_a_principal_by_one_with_the_same_alternate_key(bool newKeyIsLower, bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Team>(
                    e =>
                    {
                        // The name sorts before the name of the dependent table
                        e.ToTable("Clubs");
                        e.Property(t => t.Id).ValueGeneratedNever();
                        e.HasAlternateKey(t => t.Code);
                    });
                b.Entity<Runner>(
                    e =>
                    {
                        e.ToTable("Runners");
                        e.Property(t => t.Id).ValueGeneratedNever();
                        e.HasOne<Team>().WithMany(t => t.Runners).HasForeignKey(r => r.TeamCode).HasPrincipalKey(t => t.Code);
                    });
            },
            async context =>
            {
                context.Add(new Team { Id = 5, Code = "red", Name = "old", Runners = { new Runner { Id = 1 } } });
                await context.SaveChangesAsync();
            });

        using var context = factory.CreateDbContext();
        var old = await context.Set<Team>().Include(t => t.Runners).SingleAsync();

        context.Remove(old);
        context.Add(new Team { Id = newKeyIsLower ? 1 : 9, Code = "red", Name = "new", Runners = { new Runner { Id = 2 } } });
        await SaveAsync(context, async);

        await AssertStoreAsync(factory, c => c.Set<Team>().Select(t => t.Name), "new");
        await AssertStoreAsync(factory, c => c.Set<Runner>().Select(t => t.Id + " " + t.TeamCode), "2 red");
        await AssertTrackedAsStoredAsync(context);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public virtual async Task Token_with_a_converter_that_loses_information(bool round)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Stamped>(
                e =>
                {
                    e.ToTable("Stamped");
                    e.Property(s => s.Id).ValueGeneratedNever();
                    if (round)
                    {
                        e.Ignore(s => s.Text);
                        e.Property(s => s.Number).HasConversion(v => (int)Math.Round(v), v => v).IsConcurrencyToken();
                    }
                    else
                    {
                        e.Ignore(s => s.Number);
                        e.Property(s => s.Text).HasConversion(v => v!.ToUpperInvariant(), v => v).IsConcurrencyToken();
                    }
                }));

        using var context = factory.CreateDbContext();
        var row = new Stamped { Id = 1, Name = "a", Text = "abc", Number = 2.4 };
        context.Add(row);
        context.SaveChanges();

        // The tracked value is not the stored one, but the condition of the next save must be
        row.Name = "b";
        Assert.Equal(1, context.SaveChanges());
        (row.Text, row.Number) = ("Def", 3.5);
        Assert.Equal(1, context.SaveChanges());
        row.Name = "c";
        Assert.Equal(1, context.SaveChanges());
        Assert.Equal(round ? "3.5" : "Def", round ? Format(row.Number) : row.Text);

        // The same value of the store is no change for the database, and no conflict
        (row.Text, row.Number) = ("DEF", 4.0);
        Assert.Equal(1, context.SaveChanges());
        context.Remove(row);
        Assert.Equal(1, context.SaveChanges());
        await AssertStoreAsync(factory, c => c.Set<Stamped>().Select(s => s.Id));
    }

    private Task<ContextFactory<DbContext>> CreateFactoryAsync(
        Action<ModelBuilder> onModelCreating,
        Func<DbContext, Task>? seed = null)
        => InitializeNonSharedTest<DbContext>(onModelCreating, seed: seed);

    protected class Numbered
    {
        public int Id { get; set; }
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

    protected class Bill
    {
        public int Id { get; set; }
        public int Amount { get; set; }
        public int Doubled { get; set; }
        public Summary? Summary { get; set; }
    }

    protected class Summary
    {
        public int Id { get; set; }
        public int Amount { get; set; }
        public int Doubled { get; set; }
    }

    protected class Team
    {
        public int Id { get; set; }
        public string Code { get; set; } = null!;
        public string? Name { get; set; }
        public List<Runner> Runners { get; } = [];
    }

    protected class Runner
    {
        public int Id { get; set; }
        public string TeamCode { get; set; } = null!;
    }

    protected class Stamped
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? Text { get; set; }
        public double Number { get; set; }
    }
}
