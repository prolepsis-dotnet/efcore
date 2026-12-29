// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// ReSharper disable MethodHasAsyncOverload

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Saves that are interrupted or not accepted, for several kinds of generated values.
/// </summary>
public abstract class InterruptedSaveTestBase(NonSharedFixture fixture) : SavingTestBase(fixture)
{
    /// <summary>
    ///     The SQL of a default that gives a new key of the type.
    /// </summary>
    protected abstract string KeyDefaultSql(Type type);

    public static IEnumerable<object[]> KeyRetryData
        => from type in new[] { typeof(long), typeof(Guid), typeof(string), typeof(FolderId) }
           from strategy in new[] { false, true }
           from async in new[] { false, true }
           select new object[] { type, strategy, async };

    [Theory, MemberData(nameof(KeyRetryData))]
    public virtual Task Save_again_after_failed_save_with_generated_keys_of_type(Type type, bool strategy, bool async)
        => type switch
        {
            _ when type == typeof(long) => RetryAsync<long>(strategy, async),
            _ when type == typeof(Guid) => RetryAsync<Guid>(strategy, async),
            _ when type == typeof(string) => RetryAsync<string>(strategy, async),
            _ => RetryAsync<FolderId>(strategy, async)
        };

    private async Task RetryAsync<TKey>(bool strategy, bool async)
    {
        var clientSheetKeys = typeof(TKey) == typeof(Guid) || typeof(TKey) == typeof(string);
        var interceptor = new FailingCommandInterceptor { FailWhen = s => s.Contains("Gates") };
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Folder<TKey>>(
                    e =>
                    {
                        e.ToTable("Folders");
                        var id = e.Property(f => f.Id);
                        if (typeof(TKey) == typeof(Guid))
                        {
                            id.HasDefaultValueSql(KeyDefaultSql(typeof(TKey)));
                        }
                        else if (typeof(TKey) == typeof(string))
                        {
                            id.HasDefaultValueSql(KeyDefaultSql(typeof(TKey))).HasMaxLength(64);
                        }
                        else
                        {
                            if (typeof(TKey) == typeof(FolderId))
                            {
                                e.Property<FolderId>("Id").HasConversion(v => v.Value, v => new FolderId(v));
                            }

                            id.ValueGeneratedOnAdd();
                        }

                        e.HasMany(f => f.Sheets).WithOne().HasForeignKey(s => s.FolderId);
                    });
                b.Entity<Sheet<TKey>>(
                    e =>
                    {
                        e.ToTable("Sheets");

                        // A generated number here would hide what happens to the key of the folder
                        if (clientSheetKeys)
                        {
                            e.Property(s => s.Id).ValueGeneratedNever();
                        }
                    });
                b.Entity<Gate<TKey>>(
                    e =>
                    {
                        e.ToTable("Gates");
                        e.Property(g => g.Id).ValueGeneratedNever();
                    });
            },
            interceptor: interceptor,
            retry: strategy);

        // SQLite generates the same number again, and the dependents aren't told
        var sameKeyAgain = IsSqliteStore && strategy && !clientSheetKeys;

        await (sameKeyAgain
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#439",
                $"The save that is tried again threw DbUpdateException for Sheet<{typeof(TKey).ShortDisplayName()}>: "
                + "SQLite Error 19: 'FOREIGN KEY constraint failed'",
                Body)
            : Body());

        async Task Body()
        {
            using var context = factory.CreateDbContext();
            var folder = new Folder<TKey> { Name = "f", Sheets = [new Sheet<TKey> { Name = "a" }, new Sheet<TKey> { Name = "b" }] };
            if (clientSheetKeys)
            {
                (folder.Sheets[0].Id, folder.Sheets[1].Id) = (1, 2);
            }

            context.Add(folder);

            // It needs a key of the first sheet, so it is saved last
            context.Add(new Gate<TKey> { Id = 1, Sheet = folder.Sheets[1] });
            var before = DescribeTracker(context);

            interceptor.FailuresLeft = 1;
            if (!strategy)
            {
                await SaveFailsAsync<DbUpdateException>(context, async);
                Assert.Equal(before, DescribeTracker(context));
            }

            await SaveStepAsync(context, async, "The save that is tried again");
            Assert.Equal(0, interceptor.FailuresLeft);

            using var other = factory.CreateDbContext();
            var stored = await other.Set<Folder<TKey>>().Include(f => f.Sheets).SingleAsync();
            Assert.Equal(folder.Id, stored.Id);
            Assert.Equal(["a", "b"], stored.Sheets.Select(s => s.Name).Order());
            Assert.Equal(folder.Sheets[1].Id, (await other.Set<Gate<TKey>>().SingleAsync()).SheetId);
            await AssertTrackedAsStoredAsync(context);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public virtual async Task Save_again_in_own_transaction_with_a_generated_token(bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Page>(
                    e =>
                    {
                        e.ToTable("Pages", t => t.HasTrigger("TR_Pages"));
                        if (IsSqliteStore)
                        {
                            e.Metadata.SetAnnotation("Sqlite:UseSqlReturningClause", false);
                            e.Ignore(p => p.RowVersion);
                            e.Property(p => p.Version).HasDefaultValue(1).ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
                        }
                        else
                        {
                            e.Ignore(p => p.Version);
                            e.Property(p => p.RowVersion).IsRowVersion();
                        }
                    });
                b.Entity<Door>(
                    e =>
                    {
                        e.ToTable("Doors");
                        e.Property(g => g.Id).ValueGeneratedNever();
                    });
            },
            seed: async context =>
            {
                if (IsSqlite(context))
                {
                    await context.Database.ExecuteSqlRawAsync(
                        """
                        CREATE TRIGGER TR_Pages AFTER UPDATE OF "Text" ON "Pages"
                        BEGIN UPDATE "Pages" SET "Version" = OLD."Version" + 1 WHERE "Id" = NEW."Id"; END
                        """);
                }
                else
                {
                    await context.Database.ExecuteSqlRawAsync("CREATE TRIGGER TR_Pages ON [Pages] AFTER UPDATE AS SET NOCOUNT ON");
                }

                context.Add(new Page { Text = "a" });
                context.Add(new Door { Id = 1, Code = "taken" });
                await context.SaveChangesAsync();
            });

        // The read back token stays marked as modified
        await KnownFailure.Run("prolepsis-dotnet/efcore#512", "The token is marked as modified after the failed save", Body);

        async Task Body()
        {
            using var context = factory.CreateDbContext();
            var page = await context.Set<Page>().SingleAsync();
            using var transaction = context.Database.BeginTransaction();
            Assert.True(transaction.SupportsSavepoints);

            page.Text = "b";
            var added = new Page { Text = "n" };
            context.Add(added);

            // The key is the same as the one of the seeded door, so the last command fails
            var door = context.Add(new Door { Id = 1, Code = "new", Page = added });
            context.ChangeTracker.DetectChanges();
            var before = DescribeTracker(context);

            await SaveFailsAsync<DbUpdateException>(context, async);

            // Apart from the flag on the token, which is checked at the end
            Assert.Equal(WithoutModifiedFlags(before), WithoutModifiedFlags(DescribeTracker(context)));
            var tokenModified = context.Entry(page).Property(IsSqliteStore ? "Version" : "RowVersion").IsModified;
            door.State = EntityState.Detached;
            context.Add(new Door { Id = 2, Code = "new", Page = added });

            await SaveAsync(context, async);
            transaction.Commit();

            using var other = factory.CreateDbContext();
            Assert.Equal(["b", "n"], (await other.Set<Page>().OrderBy(p => p.Id).ToListAsync()).Select(p => p.Text));
            Assert.Equal(2, await other.Set<Door>().CountAsync());
            await AssertTrackedAsStoredAsync(context);
            Assert.False(tokenModified, "The token is marked as modified after the failed save");
        }
    }

    // AutoTransactionBehavior.Never is documented to possibly leave the database in an inconsistent state after a failure. Nothing
    // says that the context then knows which rows were saved, so nothing is expected of saving again.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public virtual async Task Failed_save_without_a_transaction_keeps_the_first_row(bool async)
    {
        var interceptor = new FailingCommandInterceptor { FailWhen = s => s.Contains("Sheets") };
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Folder<int>>().ToTable("Folders").HasMany(f => f.Sheets).WithOne().HasForeignKey(s => s.FolderId);
                b.Entity<Sheet<int>>().ToTable("Sheets");
            },
            interceptor: interceptor);

        using var context = factory.CreateDbContext();
        context.Database.AutoTransactionBehavior = AutoTransactionBehavior.Never;
        var folder = new Folder<int> { Name = "f", Sheets = [new Sheet<int> { Name = "a" }] };
        context.Add(folder);
        var before = DescribeTracker(context);
        interceptor.FailuresLeft = 1;

        await SaveFailsAsync<DbUpdateException>(context, async);

        // Without a transaction the first row stays, and the context is as it was before the save
        Assert.Equal(0, interceptor.FailuresLeft);
        await AssertStoreAsync(factory, c => c.Set<Folder<int>>().Select(f => f.Name), "f");
        await AssertStoreAsync(factory, c => c.Set<Sheet<int>>().Select(s => s.Name));
        Assert.Equal(before, DescribeTracker(context));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public virtual async Task Exception_from_an_interceptor_around_the_save(bool afterSave, bool async)
    {
        var interceptor = new ThrowingSaveInterceptor();
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Folder<int>>().ToTable("Folders").HasMany(f => f.Sheets).WithOne().HasForeignKey(s => s.FolderId);
                b.Entity<Sheet<int>>().ToTable("Sheets");
            },
            otherInterceptor: interceptor);

        using var context = factory.CreateDbContext();
        var folder = new Folder<int> { Name = "f", Sheets = [new Sheet<int> { Name = "a" }] };
        context.Add(folder);
        var before = DescribeTracker(context);
        interceptor.ThrowAfter = afterSave;
        interceptor.ThrowBefore = !afterSave;

        await Assert.ThrowsAsync<TransientTestException>(async () => await SaveAsync(context, async));

        interceptor.ThrowAfter = interceptor.ThrowBefore = false;
        if (afterSave)
        {
            // The rows are there, and the context knows it
            Assert.Equal(0, await SaveAsync(context, async));
        }
        else
        {
            Assert.Equal(before, DescribeTracker(context));
            await AssertStoreAsync(factory, c => c.Set<Folder<int>>().Select(f => f.Name));
            Assert.Equal(2, await SaveAsync(context, async));
        }

        await AssertStoreAsync(factory, c => c.Set<Folder<int>>().Select(f => f.Name + " " + f.Sheets.Count), "f 1");
        await AssertTrackedAsStoredAsync(context);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public virtual async Task Accept_the_changes_later_with_values_from_the_database(bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Meter>(
                    e =>
                    {
                        e.ToTable("Meters");
                        e.Property(m => m.Start).HasDefaultValue(10);
                        e.Property(m => m.Doubled).HasComputedColumnSql("Start * 2", stored: true);
                    });
                b.Entity<Reading>().ToTable("Readings");
            });

        using var context = factory.CreateDbContext();
        var meter = new Meter { Readings = { new Reading { Value = 1 } } };
        context.Add(meter);

        await SaveNotAcceptedAsync();

        // The values can be seen through the entry before they are accepted
        Assert.Equal(EntityState.Added, context.Entry(meter).State);
        Assert.Equal(10, context.Entry(meter).Property(m => m.Start).CurrentValue);
        Assert.Equal(20, context.Entry(meter).Property(m => m.Doubled).CurrentValue);
        var id = context.Entry(meter).Property(m => m.Id).CurrentValue;
        Assert.Equal(id, context.Entry(meter.Readings[0]).Property(r => r.MeterId).CurrentValue);

        context.ChangeTracker.AcceptAllChanges();
        Assert.Equal((id, 10, 20, id), (meter.Id, meter.Start, meter.Doubled, meter.Readings[0].MeterId));
        await AssertTrackedAsStoredAsync(context);

        // An update of the same entity, not accepted at once either
        meter.Start = 7;
        await SaveNotAcceptedAsync();
        Assert.Equal(14, context.Entry(meter).Property(m => m.Doubled).CurrentValue);
        context.ChangeTracker.AcceptAllChanges();
        Assert.Equal(14, meter.Doubled);
        await AssertTrackedAsStoredAsync(context);

        async Task SaveNotAcceptedAsync()
        {
            if (async)
            {
                await context.SaveChangesAsync(acceptAllChangesOnSuccess: false);
            }
            else
            {
                context.SaveChanges(acceptAllChangesOnSuccess: false);
            }
        }
    }

    private Task<ContextFactory<DbContext>> CreateFactoryAsync(
        Action<ModelBuilder> onModelCreating,
        Func<DbContext, Task>? seed = null,
        FailingCommandInterceptor? interceptor = null,
        bool retry = false,
        IInterceptor? otherInterceptor = null)
        => InitializeNonSharedTest<DbContext>(
            onModelCreating,
            onConfiguring: b =>
            {
                if (interceptor != null)
                {
                    b.AddInterceptors(interceptor);
                }

                if (otherInterceptor != null)
                {
                    b.AddInterceptors(otherInterceptor);
                }

                if (retry)
                {
                    ConfigureRelational(b, o => o.WithExecutionStrategyFactory(d => new RetryTransientTestExceptionStrategy(d)));
                }
            },
            seed: seed);

    private static IEnumerable<string> WithoutModifiedFlags(IEnumerable<string> tracker)
        => tracker.Select(line => line.Replace(", modified", ""));

    public readonly record struct FolderId(int Value) : IComparable<FolderId>
    {
        public int CompareTo(FolderId other)
            => Value.CompareTo(other.Value);
    }

    protected sealed class ThrowingSaveInterceptor : SaveChangesInterceptor
    {
        public bool ThrowBefore { get; set; }
        public bool ThrowAfter { get; set; }

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
            => ThrowBefore ? throw new TransientTestException() : result;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
            => ThrowBefore ? throw new TransientTestException() : new ValueTask<InterceptionResult<int>>(result);

        public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
            => ThrowAfter ? throw new TransientTestException() : result;

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
            => ThrowAfter ? throw new TransientTestException() : new ValueTask<int>(result);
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

    protected class Gate<TKey>
    {
        public int Id { get; set; }
        public int SheetId { get; set; }
        public Sheet<TKey>? Sheet { get; set; }
    }

    protected class Door
    {
        public int Id { get; set; }
        public string? Code { get; set; }
        public int? PageId { get; set; }
        public Page? Page { get; set; }
    }

    protected class Page
    {
        public int Id { get; set; }
        public string? Text { get; set; }
        public int Version { get; set; }
        public byte[]? RowVersion { get; set; }
    }

    protected class Meter
    {
        public int Id { get; set; }
        public int Start { get; set; }
        public int Doubled { get; set; }
        public List<Reading> Readings { get; } = [];
    }

    protected class Reading
    {
        public int Id { get; set; }
        public int MeterId { get; set; }
        public int Value { get; set; }
    }
}
