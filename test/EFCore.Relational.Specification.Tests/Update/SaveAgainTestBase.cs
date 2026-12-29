// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// ReSharper disable MethodHasAsyncOverload

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     What the same context can do after a save that failed, was cancelled, or was rolled back.
/// </summary>
public abstract class SaveAgainTestBase(NonSharedFixture fixture) : SavingTestBase(fixture)
{
    [Theory]
    [InlineData(PropertySaveBehavior.Ignore, false, false)]
    [InlineData(PropertySaveBehavior.Ignore, true, false)]
    [InlineData(PropertySaveBehavior.Ignore, true, true)]
    [InlineData(PropertySaveBehavior.Save, false, false)]
    [InlineData(PropertySaveBehavior.Save, true, false)]
    [InlineData(PropertySaveBehavior.Save, true, true)]
    [InlineData(PropertySaveBehavior.Throw, false, false)]
    [InlineData(PropertySaveBehavior.Throw, true, false)]
    [InlineData(PropertySaveBehavior.Throw, true, true)]
    public virtual async Task Update_of_a_value_generated_on_update_after_failed_save(
        PropertySaveBehavior afterSave,
        bool fail,
        bool async)
    {
        var error = !fail
            ? null
            : afterSave switch
            {
                // The second save writes the old revision, and doesn't read the new one
                PropertySaveBehavior.Save => "'Item.Revision': tracked value 1, stored value 2",
                PropertySaveBehavior.Throw => "The property 'Item.Revision' is defined as read-only after it has been saved",
                _ => "Revision is marked as modified after the failed save"
            };

        var factory = await CreateFactoryAsync(
            b =>
            {
                ConfigureBlockers(b);
                b.Entity<Item>(
                    e =>
                    {
                        e.ToTable("Items", t => t.HasTrigger("TR_Items_Revision"));

                        // SQLite returns the values from before the trigger when RETURNING is used
                        e.Metadata.SetAnnotation("Sqlite:UseSqlReturningClause", false);
                        e.Property(i => i.Revision).HasDefaultValue(1).ValueGeneratedOnAddOrUpdate()
                            .Metadata.SetAfterSaveBehavior(afterSave);
                    });
            },
            seed: async context =>
            {
                await context.Database.ExecuteSqlRawAsync(
                    IsSqlite(context)
                        ? """
                          CREATE TRIGGER TR_Items_Revision AFTER UPDATE OF "Name" ON "Items"
                          BEGIN UPDATE "Items" SET "Revision" = OLD."Revision" + 1 WHERE "Id" = NEW."Id"; END
                          """
                        : """
                          CREATE TRIGGER TR_Items_Revision ON [Items] AFTER UPDATE AS
                          BEGIN SET NOCOUNT ON; UPDATE i SET [Revision] = d.[Revision] + 1
                          FROM [Items] i JOIN deleted d ON d.[Id] = i.[Id]; END
                          """);
                context.Add(new Item { Name = "a" });
                await SeedBlockerAsync(context);
            });

        await (error == null ? Body() : KnownFailure.Run("prolepsis-dotnet/efcore#512", error, Body));

        async Task Body()
        {
            using var context = factory.CreateDbContext();
            var item = await context.Set<Item>().SingleAsync();
            Assert.Equal(1, item.Revision);

            item.Name = "b";
            var blocker = AddBlocker(context, fail ? "taken" : "free");
            var modifiedAfterFailure = false;
            if (fail)
            {
                await SaveFailsAsync<DbUpdateException>(context, async);

                Assert.Equal(1, item.Revision);
                modifiedAfterFailure = context.Entry(item).Property(i => i.Revision).IsModified;
                blocker.Code = "free";
            }

            await SaveAsync(context, async);

            await AssertStoreAsync(factory, c => c.Set<Item>().Select(i => i.Name + " " + i.Revision), "b 2");
            await AssertTrackedAsStoredAsync(context);
            Assert.False(modifiedAfterFailure, "Revision is marked as modified after the failed save");
        }
    }

    [Theory]
    [InlineData(Lookup.Find)]
    [InlineData(Lookup.FindEntry)]
    [InlineData(Lookup.Attach)]
    public virtual async Task Key_of_failed_insert_is_free_again_in_the_same_context(Lookup lookup)
    {
        // The local view detects changes, which repairs the lookup first
        var error = lookup switch
        {
            Lookup.Find => "Find returned the entity that wasn't saved",
            Lookup.Attach => "cannot be tracked because another instance with the key value",
            _ => null
        };

        var interceptor = new FailingCommandInterceptor { FailWhen = IsBlockerCommand };
        var factory = await CreateBlockedFactoryAsync(interceptor);

        await (error == null ? Body() : KnownFailure.Run("prolepsis-dotnet/efcore#439", error, Body));

        async Task Body()
        {
            using var context = factory.CreateDbContext();
            var item = new Item { Name = "a" };
            context.Add(item);
            var rolledBack = await SaveBlockedAsync(context, interceptor, item);
            await AssertStoreAsync(factory, c => c.Set<Item>().Select(i => i.Id));

            // Nothing may look for changes before this, which would repair the lookup
            switch (lookup)
            {
                case Lookup.Find:
                    var found = context.Find<Item>(rolledBack);
                    Assert.True(found == null, "Find returned the entity that wasn't saved");
                    break;
                case Lookup.FindEntry:
                    var local = context.Set<Item>().Local.FindEntry(rolledBack);
                    Assert.True(local == null, "The local view still has the rolled back key");
                    break;
                default:
                    var attached = context.Attach(new Item { Id = rolledBack, Name = "other" });
                    Assert.Equal(EntityState.Unchanged, attached.State);
                    Assert.Equal(EntityState.Added, context.Entry(item).State);

                    // What was attached isn't in the database, so it is let go again before the item is saved
                    attached.State = EntityState.Detached;
                    context.ChangeTracker.Entries<Blocker>().Single().Entity.Code = "free";
                    context.SaveChanges();
                    await AssertStoreAsync(factory, c => c.Set<Item>().Select(i => i.Name), "a");
                    await AssertTrackedAsStoredAsync(context);
                    break;
            }
        }
    }

    // The original values of an added entity have no effect on the data, so they keep what the database had generated
    [Fact]
    public virtual async Task Original_values_of_added_entity_after_failed_save_are_the_rolled_back_ones()
    {
        var interceptor = new FailingCommandInterceptor { FailWhen = IsBlockerCommand };
        var factory = await CreateBlockedFactoryAsync(interceptor);

        using var context = factory.CreateDbContext();
        var item = new Item { Name = "a" };
        var entry = context.Add(item);
        var temporaryId = entry.Property(i => i.Id).CurrentValue;

        var rolledBack = await SaveBlockedAsync(context, interceptor, item);

        Assert.Equal(temporaryId, entry.Property(i => i.Id).CurrentValue);
        Assert.Equal(0, entry.Property(i => i.Revision).CurrentValue);
        Assert.Equal(rolledBack, entry.Property(i => i.Id).OriginalValue);
        Assert.Equal(7, entry.Property(i => i.Revision).OriginalValue);

        context.ChangeTracker.Entries<Blocker>().Single().Entity.Code = "free";
        context.SaveChanges();
        await AssertStoreAsync(factory, c => c.Set<Item>().Select(i => i.Name + " " + i.Revision), "a 7");
        await AssertTrackedAsStoredAsync(context);
    }

    private static bool IsBlockerCommand(string sql)
        => sql.Contains("\"Blockers\"") || sql.Contains("[Blockers]");

    private Task<ContextFactory<DbContext>> CreateBlockedFactoryAsync(FailingCommandInterceptor interceptor)
        => CreateFactoryAsync(
            b =>
            {
                ConfigureBlockers(b);
                b.Entity<Item>(
                    e =>
                    {
                        e.ToTable("Items");
                        e.Property(i => i.Revision).HasDefaultValue(7);
                    });
            },
            seed: SeedBlockerAsync,
            interceptor);

    // Adds a blocker that fails, and returns the key that the database had given to the item when it did
    private static async Task<int> SaveBlockedAsync(DbContext context, FailingCommandInterceptor interceptor, Item item)
    {
        AddBlocker(context, "taken");
        var entry = context.Entry(item);
        var generated = 0;
        interceptor.BeforeFailure = () => generated = entry.Property(i => i.Id).CurrentValue;
        interceptor.FailuresLeft = 1;

        await SaveFailsAsync<DbUpdateException>(context, async: true);

        Assert.True(generated > 0, $"The item wasn't saved before the blocker: {generated}");
        return generated;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public virtual async Task Changes_after_rollback_of_a_successful_save_are_not_lost_silently(bool remove, bool async)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Parent>().ToTable("Parents"));

        using var context = factory.CreateDbContext();
        var parent = new Parent { Name = "p", Children = [new Child { Name = "c" }] };
        context.Add(parent);
        using (context.Database.BeginTransaction())
        {
            await SaveAsync(context, async);
        }

        // The context believes that the rows are there
        Assert.Equal(EntityState.Unchanged, context.Entry(parent).State);
        await AssertStoreAsync(factory, c => c.Set<Parent>().Select(p => p.Id));

        if (remove)
        {
            context.Remove(parent.Children[0]);
        }
        else
        {
            parent.Children[0].Name = "d";
        }

        var exception = await SaveFailsAsync<DbUpdateConcurrencyException>(context, async);

        Assert.Equal("Child", Assert.Single(exception.Entries).Metadata.ShortName());
        await AssertStoreAsync(factory, c => c.Set<Child>().Select(p => p.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public virtual async Task Save_after_circular_dependency_error(bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Item>(
                    e =>
                    {
                        e.ToTable("Items");
                        e.HasIndex(i => i.Name).IsUnique().HasFilter(null);
                    });
                b.Entity<Parent>().ToTable("Parents");
            },
            seed: async context =>
            {
                context.AddRange(new Item { Name = "a", Revision = 1 }, new Item { Name = "b", Revision = 2 });
                await context.SaveChangesAsync();
            });

        using var context = factory.CreateDbContext();
        var items = await context.Set<Item>().OrderBy(i => i.Revision).ToListAsync();
        (items[0].Name, items[1].Name) = ("b", "a");

        // A part with generated keys is in the same save
        var parent = new Parent { Name = "p", Children = [new Child { Name = "c" }] };
        context.Add(parent);
        context.ChangeTracker.DetectChanges();
        var before = DescribeTracker(context);

        var exception = await SaveFailsAsync<InvalidOperationException>(context, async);

        Assert.Contains("circular dependency", exception.Message);
        Assert.Equal(before, DescribeTracker(context));

        items[0].Name = "x";
        await SaveAsync(context, async);
        items[0].Name = "b";
        await SaveAsync(context, async);

        await AssertStoreAsync(
            factory, c => c.Set<Item>().OrderBy(i => i.Revision).Select(i => i.Name + " " + i.Revision), "b 1", "a 2");
        await AssertStoreAsync(factory, c => c.Set<Child>().Select(i => i.Name + " " + i.ParentId), "c " + parent.Id);
        await AssertTrackedAsStoredAsync(context);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public virtual async Task Cancelled_save_leaves_no_rows(int cancelAt, bool ownTransaction)
    {
        using var cancellation = new CancellationTokenSource();
        var commands = 0;
        var interceptor = new FailingCommandInterceptor
        {
            FailWhen = _ => ++commands == cancelAt,
            BeforeFailure = () => cancellation.Cancel()
        };
        var factory = await CreateFactoryAsync(
            b => b.Entity<Parent>().ToTable("Parents"),
            interceptor: interceptor);

        // The savepoint is rolled back with the cancelled token, so the rows of the first command are committed
        await (cancelAt == 2 && ownTransaction
            ? KnownFailure.Run("prolepsis-dotnet/efcore#513", "Rows after the commit: 1 parents", Body)
            : Body());

        async Task Body()
        {
            using var context = factory.CreateDbContext();
            var parent = new Parent { Name = "p", Children = [new Child { Name = "c" }, new Child { Name = "d" }] };
            context.Add(parent);
            var before = DescribeTracker(context);

            using (var transaction = ownTransaction ? context.Database.BeginTransaction() : null)
            {
                Assert.True(transaction?.SupportsSavepoints != false);
                interceptor.FailuresLeft = 1000;

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.SaveChangesAsync(cancellation.Token));

                interceptor.FailuresLeft = 0;

                // The application goes on and commits what else it did in the transaction
                transaction?.Commit();
            }

            using (var other = factory.CreateDbContext())
            {
                var parents = await other.Set<Parent>().CountAsync();
                var children = await other.Set<Child>().CountAsync();
                Assert.True(parents == 0 && children == 0, $"Rows after the commit: {parents} parents, {children} children");
            }

            Assert.Equal(before, DescribeTracker(context));
            context.SaveChanges();

            await AssertStoreAsync(factory, c => c.Set<Parent>().Select(p => p.Name + " " + p.Children.Count), "p 2");
            await AssertTrackedAsStoredAsync(context);
        }
    }

    [Theory]
    [InlineData(ConvertedColumn.Plain, false)]
    [InlineData(ConvertedColumn.Plain, true)]
    [InlineData(ConvertedColumn.UniqueIndex, false)]
    [InlineData(ConvertedColumn.UniqueIndex, true)]
    [InlineData(ConvertedColumn.ConcurrencyToken, false)]
    [InlineData(ConvertedColumn.ConcurrencyToken, true)]
    public virtual async Task Save_after_a_value_converter_threw(ConvertedColumn column, bool update)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Item>(
                e =>
                {
                    e.ToTable("Items");
                    var property = e.Property(i => i.Name).HasConversion(v => Convert(v), v => v);
                    if (column == ConvertedColumn.UniqueIndex)
                    {
                        e.HasIndex(i => i.Name).IsUnique();
                    }
                    else if (column == ConvertedColumn.ConcurrencyToken)
                    {
                        property.IsConcurrencyToken();
                    }
                }),
            seed: async context =>
            {
                context.AddRange(new Item { Name = "a", Revision = 1 }, new Item { Name = "b", Revision = 2 });
                await context.SaveChangesAsync();
            });

        using var context = factory.CreateDbContext();
        var items = await context.Set<Item>().OrderBy(i => i.Revision).ToListAsync();

        // A row that is saved first, with a generated key
        var other = new Item { Name = "c", Revision = 3 };
        context.Add(other);
        Item bad;
        if (update)
        {
            bad = items[1];
            bad.Name = "boom";
        }
        else
        {
            bad = new Item { Name = "boom", Revision = 4 };
            context.Add(bad);
        }

        items[0].Name = "a2";
        context.ChangeTracker.DetectChanges();
        var before = DescribeTracker(context);

        var exception = Assert.ThrowsAny<Exception>(() => context.SaveChanges());

        Assert.Contains("The converter failed", exception.ToString());
        Assert.Equal(before, DescribeTracker(context));
        await AssertStoreAsync(factory, c => c.Set<Item>().OrderBy(i => i.Revision).Select(i => i.Name), "a", "b");

        bad.Name = "d";
        context.SaveChanges();

        await AssertStoreAsync(
            factory, c => c.Set<Item>().OrderBy(i => i.Revision).Select(i => i.Name),
            update ? ["a2", "d", "c"] : ["a2", "b", "c", "d"]);
        await AssertTrackedAsStoredAsync(context);
    }

    private static string Convert(string value)
        => value == "boom" ? throw new InvalidOperationException("The converter failed") : value;

    public enum Lookup
    {
        Find,
        FindEntry,
        Attach
    }

    public enum ConvertedColumn
    {
        Plain,
        UniqueIndex,
        ConcurrencyToken
    }

    private static async Task SeedBlockerAsync(DbContext context)
    {
        context.Add(new Blocker { Id = 1, Code = "taken" });
        await context.SaveChangesAsync();
    }

    private Task<ContextFactory<DbContext>> CreateFactoryAsync(
        Action<ModelBuilder> onModelCreating,
        Func<DbContext, Task>? seed = null,
        FailingCommandInterceptor? interceptor = null)
        => InitializeNonSharedTest<DbContext>(
            onModelCreating,
            onConfiguring: b =>
            {
                // As for an application, where these are only logged
                b.ConfigureWarnings(
                    w => w.Log(
                        RelationalEventId.BatchExecutorFailedToRollbackToSavepoint,
                        RelationalEventId.BatchExecutorFailedToReleaseSavepoint));
                if (interceptor != null)
                {
                    b.AddInterceptors(interceptor);
                }
            },
            seed: seed);

    // The blocker needs a generated key first, so it is saved after the other rows
    private static void ConfigureBlockers(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Blocker>(
            e =>
            {
                e.ToTable("Blockers");
                e.Property(b => b.Id).ValueGeneratedNever();
                e.Property(b => b.Code).HasMaxLength(20);
                e.HasIndex(b => b.Code).IsUnique();
            });

    private static Blocker AddBlocker(DbContext context, string code)
    {
        var blocker = new Blocker { Id = 2, Code = code, Owner = new BlockerOwner() };
        context.Add(blocker);
        return blocker;
    }

    protected class Item
    {
        public int Id { get; set; }
        public string Name { get; set; } = null!;
        public int Revision { get; set; }
    }

    protected class Blocker
    {
        public int Id { get; set; }
        public string? Code { get; set; }
        public BlockerOwner? Owner { get; set; }
    }

    protected class BlockerOwner
    {
        public int Id { get; set; }
    }

    protected class Parent
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public List<Child> Children { get; set; } = [];
    }

    protected class Child
    {
        public int Id { get; set; }
        public int ParentId { get; set; }
        public string? Name { get; set; }
    }
}
