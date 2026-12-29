// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// ReSharper disable MethodHasAsyncOverload

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Tables with triggers that change what is saved. SQLite doesn't use RETURNING for them, which would give the values from
///     before the trigger.
/// </summary>
public abstract class TriggerSaveTestBase(NonSharedFixture fixture) : SavingTestBase(fixture)
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public virtual async Task Update_twice_and_remove_a_row_that_a_trigger_changes(bool token, bool async)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Note>(
                e =>
                {
                    ToTableWithTrigger(e, "Notes");
                    var version = e.Property(n => n.Version).HasDefaultValue(1).ValueGeneratedOnAddOrUpdate();
                    if (token)
                    {
                        version.IsConcurrencyToken();
                    }
                }),
            sqlite:
            [
                """
                CREATE TRIGGER TR_Notes AFTER UPDATE OF "Text" ON "Notes"
                BEGIN UPDATE "Notes" SET "Version" = OLD."Version" + 1 WHERE "Id" = NEW."Id"; END
                """
            ],
            sqlServer:
            [
                """
                CREATE TRIGGER TR_Notes ON [Notes] AFTER UPDATE AS
                BEGIN SET NOCOUNT ON; UPDATE n SET [Version] = d.[Version] + 1 FROM [Notes] n JOIN deleted d ON d.[Id] = n.[Id]; END
                """
            ]);

        using var context = factory.CreateDbContext();
        var notes = new[] { new Note { Text = "a" }, new Note { Text = "b" } };
        context.AddRange(notes.AsEnumerable());
        await SaveAsync(context, async);
        Assert.All(notes, n => Assert.Equal(1, n.Version));

        for (var version = 2; version <= 3; version++)
        {
            foreach (var note in notes)
            {
                note.Text += "+";
            }

            Assert.Equal(2, await SaveAsync(context, async));
            Assert.All(notes, n => Assert.Equal(version, n.Version));
            await AssertTrackedAsStoredAsync(context);
        }

        context.RemoveRange(notes.AsEnumerable());
        Assert.Equal(2, await SaveAsync(context, async));
        await AssertStoreAsync(factory, c => c.Set<Note>().Select(n => n.Id));
    }

    public static IEnumerable<object[]> StaleData
        => from generated in new[] { false, true }
           from remove in new[] { false, true }
           from missing in new[] { false, true }
           select new object[] { generated, remove, missing };

    // The trigger changes rows of another table, which must not be counted as the rows that the statement changed
    [Theory, MemberData(nameof(StaleData))]
    public virtual async Task Stale_or_missing_row_in_a_table_with_a_trigger(bool generated, bool remove, bool missing)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Note>(
                    e =>
                    {
                        ToTableWithTrigger(e, "Notes");
                        e.Property(n => n.Version).IsConcurrencyToken();
                        if (generated)
                        {
                            e.Property(n => n.Length).HasComputedColumnSql(
                                "Version + 100", stored: true);
                        }
                    });
                b.Entity<Log>().ToTable("Logs");
            },
            sqlite:
            [
                """CREATE TRIGGER TR_Notes AFTER UPDATE ON "Notes" BEGIN UPDATE "Logs" SET "Count" = "Count" + 1; END""",
                """CREATE TRIGGER TR_Notes_Delete AFTER DELETE ON "Notes" BEGIN UPDATE "Logs" SET "Count" = "Count" + 1; END"""
            ],
            sqlServer:
            [
                """
                CREATE TRIGGER TR_Notes ON [Notes] AFTER UPDATE, DELETE AS
                BEGIN UPDATE [Logs] SET [Count] = [Count] + 1; END
                """
            ],
            seed: context =>
            {
                context.AddRange(new Note { Text = "a" }, new Note { Text = "b" });
                context.AddRange(new Log(), new Log(), new Log());
            });

        using var context = factory.CreateDbContext();
        var notes = await context.Set<Note>().OrderBy(n => n.Text).ToListAsync();

        using (var other = factory.CreateDbContext())
        {
            var row = await other.Set<Note>().SingleAsync(n => n.Text == "b");
            if (missing)
            {
                other.Remove(row);
            }
            else
            {
                row.Version = 9;
            }

            other.SaveChanges();
        }

        if (remove)
        {
            context.RemoveRange(notes);
        }
        else
        {
            notes[0].Text = "a2";
            notes[1].Text = "b2";
        }

        var exception = Assert.Throws<DbUpdateConcurrencyException>(() => context.SaveChanges());

        Assert.Same(notes[1], Assert.Single(exception.Entries).Entity);
        await AssertStoreAsync(factory, c => c.Set<Note>().OrderBy(n => n.Text).Select(n => n.Text), missing ? ["a"] : ["a", "b"]);

        // The count is changed once by the other user for each of the three logs
        await AssertStoreAsync(factory, c => c.Set<Log>().Select(l => l.Count), 1, 1, 1);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(43)]
    public virtual async Task Keys_are_right_when_the_trigger_inserts_into_a_table_with_keys_of_its_own(int rows)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Note>(e => ToTableWithTrigger(e, "Notes"));
                b.Entity<Log>().ToTable("Logs");
            },
            sqlite:
            [
                """CREATE TRIGGER TR_Notes AFTER INSERT ON "Notes" BEGIN INSERT INTO "Logs" ("Count") VALUES (NEW."Id"); END"""
            ],
            sqlServer:
            [
                """
                CREATE TRIGGER TR_Notes ON [Notes] AFTER INSERT AS
                BEGIN SET NOCOUNT ON; INSERT INTO [Logs] ([Count]) SELECT [Id] FROM inserted; END
                """
            ],
            seed: context => context.AddRange(Enumerable.Range(0, 500).Select(_ => new Log())));

        using var context = factory.CreateDbContext();
        var notes = Enumerable.Range(0, rows).Select(i => new Note { Text = $"t{i}" }).ToList();
        context.AddRange(notes);

        context.SaveChanges();

        using (var other = factory.CreateDbContext())
        {
            var stored = await other.Set<Note>().ToListAsync();
            Assert.Equal(rows, stored.Count);
            Assert.All(notes, n => Assert.Equal(n.Text, stored.Single(s => s.Id == n.Id).Text));
            Assert.Equal(500 + rows, await other.Set<Log>().CountAsync());
        }

        await AssertTrackedAsStoredAsync(context);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public virtual async Task Guid_keys_from_a_default_in_a_table_with_a_trigger(int rows)
    {
        var isSqlite = IsSqliteStore;
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Ticket>(
                    e =>
                    {
                        ToTableWithTrigger(e, "Tickets");
                        e.Property(t => t.Id).HasDefaultValueSql(
                            isSqlite ? "('0A0A0A0A-0000-0000-0000-' || hex(randomblob(6)))" : "newsequentialid()");
                    });
                b.Entity<Log>().ToTable("Logs");
            },
            sqlite: ["""CREATE TRIGGER TR_Tickets AFTER INSERT ON "Tickets" BEGIN INSERT INTO "Logs" ("Count") VALUES (1); END"""],
            sqlServer:
            [
                """
                CREATE TRIGGER TR_Tickets ON [Tickets] AFTER INSERT AS
                BEGIN SET NOCOUNT ON; INSERT INTO [Logs] ([Count]) VALUES (1); END
                """
            ],
            seed: context => context.AddRange(Enumerable.Range(0, 10).Select(_ => new Log())));

        using var context = factory.CreateDbContext();
        var tickets = Enumerable.Range(0, rows).Select(i => new Ticket { Text = $"t{i}" }).ToList();
        context.AddRange(tickets);

        context.SaveChanges();

        Assert.All(tickets, t => Assert.NotEqual(Guid.Empty, t.Id));
        using (var other = factory.CreateDbContext())
        {
            var stored = await other.Set<Ticket>().ToListAsync();
            Assert.Equal(rows, stored.Count);
            Assert.All(tickets, t => Assert.Equal(t.Text, stored.Single(s => s.Id == t.Id).Text));
        }

        await AssertTrackedAsStoredAsync(context);
    }

    private static void ToTableWithTrigger<TEntity>(EntityTypeBuilder<TEntity> builder, string table)
        where TEntity : class
    {
        builder.ToTable(table, t => t.HasTrigger($"TR_{table}"));
        builder.Metadata.SetAnnotation("Sqlite:UseSqlReturningClause", false);
    }

    private Task<ContextFactory<DbContext>> CreateFactoryAsync(
        Action<ModelBuilder> onModelCreating,
        string[] sqlite,
        string[] sqlServer,
        Action<DbContext>? seed = null)
        => InitializeNonSharedTest<DbContext>(
            onModelCreating,
            seed: async context =>
            {
                seed?.Invoke(context);
                await context.SaveChangesAsync();
                foreach (var sql in IsSqlite(context) ? sqlite : sqlServer)
                {
                    await context.Database.ExecuteSqlRawAsync(sql);
                }
            });

    protected class Note
    {
        public int Id { get; set; }
        public string? Text { get; set; }
        public int Version { get; set; }
        public int Length { get; set; }
    }

    protected class Log
    {
        public int Id { get; set; }
        public int Count { get; set; }
    }

    protected class Ticket
    {
        public Guid Id { get; set; }
        public string? Text { get; set; }
    }
}
