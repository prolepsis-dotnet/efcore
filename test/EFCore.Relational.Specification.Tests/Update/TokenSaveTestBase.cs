// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// ReSharper disable MethodHasAsyncOverload

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Concurrency tokens of many types, several conflicts, and tokens of an entity that has more than one table.
/// </summary>
public abstract class TokenSaveTestBase(NonSharedFixture fixture) : SavingTestBase(fixture)
{
    [Theory]
    [InlineData(typeof(bool))]
    [InlineData(typeof(byte))]
    [InlineData(typeof(sbyte))]
    [InlineData(typeof(short))]
    [InlineData(typeof(ushort))]
    [InlineData(typeof(int))]
    [InlineData(typeof(uint))]
    [InlineData(typeof(long))]
    [InlineData(typeof(ulong))]
    [InlineData(typeof(char))]
    [InlineData(typeof(float))]
    [InlineData(typeof(double))]
    [InlineData(typeof(decimal))]
    [InlineData(typeof(string))]
    [InlineData(typeof(Guid))]
    [InlineData(typeof(DateTime))]
    [InlineData(typeof(DateTimeOffset))]
    [InlineData(typeof(DateOnly))]
    [InlineData(typeof(TimeOnly))]
    [InlineData(typeof(TimeSpan))]
    [InlineData(typeof(byte[]))]
    [InlineData(typeof(Shade))]
    [InlineData(typeof(Wide))]
    public virtual Task Token_goes_from_null_to_values_and_back(Type type)
        => type switch
        {
            _ when type == typeof(bool) => TokenLifeAsync<bool?>(true, false),
            _ when type == typeof(byte) => TokenLifeAsync<byte?>(byte.MaxValue, 0),
            _ when type == typeof(sbyte) => TokenLifeAsync<sbyte?>(sbyte.MinValue, 0),
            _ when type == typeof(short) => TokenLifeAsync<short?>(short.MinValue, 0),
            _ when type == typeof(ushort) => TokenLifeAsync<ushort?>(ushort.MaxValue, 0),
            _ when type == typeof(int) => TokenLifeAsync<int?>(int.MinValue, 0),
            _ when type == typeof(uint) => TokenLifeAsync<uint?>(uint.MaxValue, 0),
            _ when type == typeof(long) => TokenLifeAsync<long?>(long.MaxValue, 0),
            _ when type == typeof(ulong) => TokenLifeAsync<ulong?>(ulong.MaxValue, 0),
            _ when type == typeof(char) => TokenLifeAsync<char?>('\'', 'é'),
            _ when type == typeof(float) => TokenLifeAsync<float?>(0.1f, -0.0f),
            _ when type == typeof(double) => TokenLifeAsync<double?>(1.0 / 3, 0),
            _ when type == typeof(decimal) => TokenLifeAsync<decimal?>(9999999999999999.99m, 0.00m),
            _ when type == typeof(string) => TokenLifeAsync<string>("ü'\"%_", ""),
            _ when type == typeof(Guid) => TokenLifeAsync<Guid?>(new Guid("ffffffff-ffff-ffff-ffff-ffffffffffff"), Guid.Empty),
            _ when type == typeof(DateTime) => TokenLifeAsync<DateTime?>(DateTime.MaxValue, DateTime.MinValue),
            _ when type == typeof(DateTimeOffset) => TokenLifeAsync<DateTimeOffset?>(
                new DateTimeOffset(2000, 1, 2, 3, 4, 5, 678, TimeSpan.FromHours(-11.5)), DateTimeOffset.MinValue),
            _ when type == typeof(DateOnly) => TokenLifeAsync<DateOnly?>(DateOnly.MaxValue, DateOnly.MinValue),
            _ when type == typeof(TimeOnly) => TokenLifeAsync<TimeOnly?>(TimeOnly.MaxValue, TimeOnly.MinValue),
            _ when type == typeof(TimeSpan) => TokenLifeAsync<TimeSpan?>(TimeSpan.FromTicks(TimeSpan.TicksPerDay - 1), TimeSpan.Zero),
            _ when type == typeof(byte[]) => TokenLifeAsync<byte[]>([0, 255, 0], []),
            _ when type == typeof(Shade) => TokenLifeAsync<Shade?>(Shade.Dark, Shade.None),
            _ => TokenLifeAsync<Wide?>(Wide.Huge, Wide.None)
        };

    private async Task TokenLifeAsync<T>(T first, T second)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Stamped<T>>(
                e =>
                {
                    e.ToTable("Stamped");
                    e.Property(s => s.Id).ValueGeneratedNever();
                    var stamp = e.Property(s => s.Stamp).IsConcurrencyToken().IsRequired(false);
                    if (typeof(T) == typeof(decimal?))
                    {
                        stamp.HasPrecision(18, 2);
                    }
                }));

        using var context = factory.CreateDbContext();
        var row = new Stamped<T> { Id = 1, Name = "a" };
        context.Add(row);
        context.SaveChanges();

        var expectedName = "a";
        foreach (var stamp in new[] { default, first, second, default, second, first })
        {
            row.Stamp = stamp!;
            Assert.Equal(context.ChangeTracker.HasChanges() ? 1 : 0, context.SaveChanges());

            expectedName += "+";
            row.Name = expectedName;
            Assert.Equal(1, context.SaveChanges());
            await AssertStoreAsync(factory, c => c.Set<Stamped<T>>().Select(s => s.Name), expectedName);
            await AssertTrackedAsStoredAsync(context);
        }

        // Another user changes the token, so the row is not overwritten
        using (var other = factory.CreateDbContext())
        {
            (await other.Set<Stamped<T>>().SingleAsync()).Stamp = second!;
            other.SaveChanges();
        }

        row.Name = "lost";
        Assert.Throws<DbUpdateConcurrencyException>(() => context.SaveChanges());
        await AssertStoreAsync(factory, c => c.Set<Stamped<T>>().Select(s => s.Name), expectedName);
    }

    [Theory]
    [InlineData("decimal(18,2)")]
    [InlineData("datetime")]
    [InlineData("datetime2(3)")]
    [InlineData("real")]
    [InlineData("nchar(5)")]
    [InlineData("char(5)")]
    public virtual Task Token_with_more_precision_than_the_column(string columnType)
        => columnType switch
        {
            "decimal(18,2)" => RoundedTokenAsync(columnType, 1.005m, 2.0049m),
            "datetime" => RoundedTokenAsync(
                columnType, new DateTime(2000, 1, 1, 1, 1, 1).AddTicks(12_345), new DateTime(2000, 1, 1, 23, 59, 59, 999)),
            "datetime2(3)" => RoundedTokenAsync(
                columnType, new DateTime(2000, 1, 1, 1, 1, 1).AddTicks(12_345), new DateTime(2000, 1, 1, 1, 1, 1).AddTicks(9_999_999)),
            "real" => RoundedTokenAsync(columnType, 1.0 / 3, 1.0000000001),
            _ => RoundedTokenAsync(columnType, "ab", "é ")
        };

    private async Task RoundedTokenAsync<T>(string columnType, T first, T second)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Stamped<T>>(
                e =>
                {
                    e.ToTable("Stamped");
                    e.Property(s => s.Id).ValueGeneratedNever();
                    var stamp = e.Property(s => s.Stamp).IsConcurrencyToken();

                    // SQLite has no such types, so only the values are used there
                    if (!IsSqliteStore)
                    {
                        stamp.HasColumnType(columnType);
                    }
                }));

        using var context = factory.CreateDbContext();
        var row = new Stamped<T> { Id = 1, Name = "a", Stamp = first };
        context.Add(row);
        context.SaveChanges();

        // Nobody else changes the row, so the next saves must work
        row.Name = "b";
        Assert.Equal(1, await SaveStepAsync(context, async: false, "The first update"));
        row.Stamp = second;
        Assert.Equal(1, await SaveStepAsync(context, async: false, "The change of the token"));
        row.Name = "c";
        Assert.Equal(1, await SaveStepAsync(context, async: false, "The second update"));
        context.Remove(row);
        Assert.Equal(1, await SaveStepAsync(context, async: false, "The delete"));
        await AssertStoreAsync(factory, c => c.Set<Stamped<T>>().Select(s => s.Name));
    }

    public static IEnumerable<object[]> ConflictData
        => from storeWins in new[] { false, true }
           from async in new[] { false, true }
           select new object[] { storeWins, async };

    [Theory, MemberData(nameof(ConflictData))]
    public virtual async Task Solve_conflicts_of_a_batch_one_after_the_other(bool storeWins, bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Account>(
                    e =>
                    {
                        e.ToTable("Accounts");
                        e.Property(a => a.Id).ValueGeneratedNever();
                        e.Property(a => a.Version).IsConcurrencyToken();
                        e.Property(a => a.Doubled).HasComputedColumnSql("Balance * 2", stored: true);
                    });
                b.Entity<Movement>().ToTable("Movements");
            },
            async context =>
            {
                context.AddRange(Enumerable.Range(1, 4).Select(i => new Account { Id = i, Balance = i }));
                await context.SaveChangesAsync();
            });

        using var context = factory.CreateDbContext();
        var accounts = await context.Set<Account>().OrderBy(a => a.Id).ToListAsync();

        using (var other = factory.CreateDbContext())
        {
            foreach (var account in await other.Set<Account>().Where(a => a.Id == 2 || a.Id == 3).ToListAsync())
            {
                account.Balance = 1000 + account.Id;
                account.Version++;
            }

            other.SaveChanges();
        }

        foreach (var account in accounts)
        {
            account.Balance = 10 * account.Id;
            account.Version++;
            account.Movements.Add(new Movement { Amount = account.Id });
        }

        var conflicts = new List<int>();
        while (true)
        {
            try
            {
                await SaveAsync(context, async);
                break;
            }
            catch (DbUpdateConcurrencyException exception)
            {
                var entry = Assert.Single(exception.Entries);
                var account = (Account)entry.Entity;
                conflicts.Add(account.Id);
                Assert.True(conflicts.Count <= 2);

                // Nothing of the failed save is kept
                await AssertStoreAsync(factory, c => c.Set<Movement>().Select(m => m.Amount));
                await AssertStoreAsync(
                    factory, c => c.Set<Account>().OrderBy(a => a.Id).Select(a => a.Balance), 1, 1002, 1003, 4);

                if (storeWins)
                {
                    await entry.ReloadAsync();
                }
                else
                {
                    entry.OriginalValues.SetValues((await entry.GetDatabaseValuesAsync())!);
                }
            }
        }

        Assert.Equal([2, 3], conflicts.Order());
        var expected = storeWins ? new[] { 10, 1002, 1003, 40 } : new[] { 10, 20, 30, 40 };
        await AssertStoreAsync(factory, c => c.Set<Account>().OrderBy(a => a.Id).Select(a => a.Balance), expected);
        await AssertStoreAsync(
            factory, c => c.Set<Account>().OrderBy(a => a.Id).Select(a => a.Doubled), expected.Select(e => 2 * e).ToArray());
        await AssertStoreAsync(
            factory, c => c.Set<Movement>().OrderBy(m => m.Amount).Select(m => m.AccountId + " " + m.Amount),
            "1 1", "2 2", "3 3", "4 4");
        await AssertTrackedAsStoredAsync(context);
    }

    public static IEnumerable<object[]> TwoTokenData
        => from stale in new[] { "none", "Version", "Owner", "RowVersion" }
           from remove in new[] { false, true }
           select new object[] { stale, remove };

    [Theory, MemberData(nameof(TwoTokenData))]
    public virtual async Task One_of_two_tokens_is_stale(string stale, bool remove)
    {
        if (stale == "RowVersion" && IsSqliteStore)
        {
            Assert.Skip("SQLite has no row version");
        }

        var factory = await CreateFactoryAsync(
            b => b.Entity<Account>(
                e =>
                {
                    e.ToTable("Accounts");
                    e.Ignore(a => a.Movements);
                    e.Ignore(a => a.Doubled);
                    e.Property(a => a.Id).ValueGeneratedNever();
                    e.Property(a => a.Owner).IsConcurrencyToken();
                    e.Property(a => a.Version).IsConcurrencyToken();
                    if (IsSqliteStore)
                    {
                        e.Ignore(a => a.RowVersion);
                    }
                    else
                    {
                        e.Property(a => a.RowVersion).IsRowVersion();
                    }
                }),
            async context =>
            {
                context.Add(new Account { Id = 1, Balance = 1, Owner = "a" });
                await context.SaveChangesAsync();
            });

        using var context = factory.CreateDbContext();
        var account = await context.Set<Account>().SingleAsync();
        if (stale == "RowVersion")
        {
            // Another user changes a column that isn't a token of its own, so only the row version of this context is old
            using var other = factory.CreateDbContext();
            (await other.Set<Account>().SingleAsync()).Balance = 3;
            other.SaveChanges();
        }
        else if (stale != "none")
        {
            // Only this token doesn't match the row. The other ones, and the row version of SQL Server, do.
            var property = context.Entry(account).Property(stale);
            object other = stale == "Version" ? 7 : "b";
            property.CurrentValue = other;
            property.OriginalValue = other;
            property.IsModified = false;
        }

        if (remove)
        {
            context.Remove(account);
        }
        else
        {
            account.Balance = 2;
        }

        if (stale == "none")
        {
            Assert.Equal(1, context.SaveChanges());
            await AssertStoreAsync(factory, c => c.Set<Account>().Select(a => a.Balance), remove ? [] : [2]);
            await AssertTrackedAsStoredAsync(context);
        }
        else
        {
            var exception = Assert.Throws<DbUpdateConcurrencyException>(() => context.SaveChanges());
            Assert.Same(account, Assert.Single(exception.Entries).Entity);
            await AssertStoreAsync(factory, c => c.Set<Account>().Select(a => a.Balance), stale == "RowVersion" ? 3 : 1);
        }
    }

    [Theory]
    [InlineData(TwoTables.Split)]
    [InlineData(TwoTables.Tpt)]
    public virtual Task Conflict_when_both_tables_of_an_entity_are_changed(TwoTables mapping)
        => ConflictInTwoTablesAsync(mapping, alsoFirstTable: true);

    // The other user has changed the version, so a change of the same entity must notice that in whatever table it is
    [Theory]
    [InlineData(TwoTables.Split)]
    [InlineData(TwoTables.Tpt)]
    public virtual Task Conflict_when_only_the_table_without_the_token_is_changed(TwoTables mapping)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#628",
            "Assert.Throws() Failure: No exception was thrown"
            + Environment.NewLine
            + "Expected: typeof(Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException)",
            () => ConflictInTwoTablesAsync(mapping, alsoFirstTable: false));

    private async Task ConflictInTwoTablesAsync(TwoTables mapping, bool alsoFirstTable)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Document>(
                    e =>
                    {
                        e.ToTable("Documents");
                        e.Property(d => d.Id).ValueGeneratedNever();
                        e.Property(d => d.Version).IsConcurrencyToken();
                        if (mapping == TwoTables.Split)
                        {
                            e.SplitToTable("DocumentBodies", t => t.Property(d => d.Body));
                        }
                        else
                        {
                            e.Ignore(d => d.Body);
                        }
                    });
                if (mapping == TwoTables.Tpt)
                {
                    b.Entity<Letter>().ToTable("Letters");
                }
            },
            async context =>
            {
                context.Add(
                    mapping == TwoTables.Tpt
                        ? new Letter { Id = 1, Title = "t", Text = "x" }
                        : new Document { Id = 1, Title = "t", Body = "x" });
                await context.SaveChangesAsync();
            });

        void Change(Document document, string value)
        {
            if (document is Letter letter)
            {
                letter.Text = value;
            }
            else
            {
                document.Body = value;
            }

            if (alsoFirstTable)
            {
                document.Title = value;
            }
        }

        using var context = factory.CreateDbContext();
        var document = await context.Set<Document>().SingleAsync();

        using (var other = factory.CreateDbContext())
        {
            var theirs = await other.Set<Document>().SingleAsync();
            theirs.Version++;
            Change(theirs, "theirs");
            other.SaveChanges();
        }

        Change(document, "mine");

        Assert.Throws<DbUpdateConcurrencyException>(() => context.SaveChanges());

        using var check = factory.CreateDbContext();
        var stored = await check.Set<Document>().SingleAsync();
        Assert.Equal("theirs", stored is Letter l ? l.Text : stored.Body);
        Assert.Equal(1, stored.Version);
    }

    public enum Shade : byte
    {
        None,
        Dark = 255
    }

    public enum Wide : long
    {
        None,
        Huge = long.MinValue
    }

    public enum TwoTables
    {
        Split,
        Tpt
    }

    private Task<ContextFactory<DbContext>> CreateFactoryAsync(
        Action<ModelBuilder> onModelCreating,
        Func<DbContext, Task>? seed = null)
        => InitializeNonSharedTest<DbContext>(onModelCreating, seed: seed);

    protected class Stamped<T>
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public T Stamp { get; set; } = default!;
    }

    protected class Account
    {
        public int Id { get; set; }
        public int Balance { get; set; }
        public int Doubled { get; set; }
        public int Version { get; set; }
        public string? Owner { get; set; }
        public byte[]? RowVersion { get; set; }
        public List<Movement> Movements { get; set; } = [];
    }

    protected class Movement
    {
        public int Id { get; set; }
        public int AccountId { get; set; }
        public int Amount { get; set; }
    }

    protected class Document
    {
        public int Id { get; set; }
        public int Version { get; set; }
        public string? Title { get; set; }
        public string? Body { get; set; }
    }

    protected class Letter : Document
    {
        public string? Text { get; set; }
    }
}
