// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;
using System.Text.RegularExpressions;

// ReSharper disable MethodHasAsyncOverload

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Several rows in one save through stored procedures with output and input/output parameters: every entity must get the values of
///     its own call, whatever the calls and commands before it have, and later saves must use them.
/// </summary>
public class StoredProcedureSaveSqlServerTest(NonSharedFixture fixture) : SavingTestBase(fixture)
{
    // The parameters with output are the first, a middle and the last one, and the update has them at other positions than the insert
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Insert_update_and_remove_rows_with_outputs_at_every_position(bool async)
    {
        var factory = await CreateItemsFactoryAsync();

        using var context = factory.CreateDbContext();
        var items = Enumerable.Range(1, 3).Select(i => new Item { Name = $"n{i}", Amount = i * 10 }).ToList();
        context.AddRange(items);

        Assert.Equal(3, await SaveAsync(context, async));

        Assert.Equal(["n1 10 20 11", "n2 20 40 21", "n3 30 60 31"], items.Select(Describe));
        Assert.Equal(3, items.Select(i => i.Id).Distinct().Count());
        await AssertItemsAsync(factory, items);

        // The values that come back include the default value of the type
        items[0].Amount = -1;
        items[1].Amount = 0;
        items[2].Name = null;

        Assert.Equal(3, await SaveAsync(context, async));

        Assert.Equal(["n1 -1 -2 1", "n2 0 0 2", " 30 60 32"], items.Select(Describe));
        await AssertItemsAsync(factory, items);

        // A change of one, a removal of one, and a new one
        items[1].Amount = 7;
        context.Remove(items[0]);
        items[0] = new Item { Name = "n4", Amount = 0 };
        context.Add(items[0]);

        Assert.Equal(3, await SaveAsync(context, async));

        Assert.Equal(["n4 0 0 1", "n2 7 14 9", " 30 60 32"], items.Select(Describe));
        await AssertItemsAsync(factory, items);
        await AssertTrackedAsStoredAsync(context, 3);
    }

    public static IEnumerable<object?[]> BatchLimitData
        => from limits in new (int? Max, int? Min, int Rows)[]
               { (1, null, 3), (2, null, 3), (3, null, 7), (null, 4, 3), (null, 2, 2), (2, 2, 5), (null, null, 43), (1000, null, 700) }
           from async in new[] { false, true }
           select new object?[] { limits.Max, limits.Min, limits.Rows, async };

    // With 700 rows, the limit is the number of parameters: a call that doesn't fit is taken back, and starts the next command
    [Theory, MemberData(nameof(BatchLimitData))]
    public virtual async Task Rows_with_outputs_and_limits_of_the_batch(int? maxBatchSize, int? minBatchSize, int rows, bool async)
    {
        var factory = await CreateItemsFactoryAsync(
            o => o.WithMaxBatchSize(maxBatchSize).WithMinBatchSize(minBatchSize));

        using var context = factory.CreateDbContext();
        var items = Enumerable.Range(1, rows).Select(i => new Item { Name = $"n{i}", Amount = i }).ToList();
        context.AddRange(items);

        Assert.Equal(rows, await SaveAsync(context, async));

        Assert.Equal(Enumerable.Range(1, rows).Select(i => $"n{i} {i} {2 * i} {i + 1}"), items.Select(Describe));
        await AssertItemsAsync(factory, items);

        items.ForEach(i => i.Amount += 1000);

        Assert.Equal(rows, await SaveAsync(context, async));

        Assert.Equal(Enumerable.Range(1, rows).Select(i => $"n{i} {i + 1000} {(2 * i) + 2000} {i + 1002}"), items.Select(Describe));
        await AssertItemsAsync(factory, items);
        Assert.Equal(0, await SaveAsync(context, async));
    }

    // The procedure fills in what isn't given. The rows with and without a value are in one save, in both orders.
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Insert_rows_with_and_without_the_values_of_input_output_parameters(bool async)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Label>(
                e =>
                {
                    e.ToTable("Labels");
                    e.Property(l => l.Text).ValueGeneratedOnAdd();
                    e.Property(l => l.Rank).ValueGeneratedOnAdd().Metadata.SetValueGenerationStrategy(SqlServerValueGenerationStrategy.None);
                    e.InsertUsingStoredProcedure(
                        "Label_Insert", p => p
                            .HasParameter(l => l.Text, x => x.IsInputOutput())
                            .HasParameter(l => l.Name)
                            .HasParameter(l => l.Id, x => x.IsOutput())
                            .HasParameter(l => l.Rank, x => x.IsInputOutput()));
                }),
            """
            CREATE PROCEDURE Label_Insert(@Text nvarchar(max) OUT, @Name nvarchar(max), @Id int OUT, @Rank int OUT) AS
            BEGIN
                SET @Text = COALESCE(@Text, N'text of ' + @Name);
                SET @Rank = COALESCE(@Rank, 100 + LEN(@Name));
                INSERT INTO [Labels] ([Text], [Name], [Rank]) VALUES (@Text, @Name, @Rank);
                SET @Id = SCOPE_IDENTITY();
            END
            """);

        using var context = factory.CreateDbContext();
        var labels = new[]
        {
            new Label { Name = "a", Text = "given", Rank = 5 },
            new Label { Name = "bb" },
            new Label { Name = "ccc", Text = "given too" },
            new Label { Name = "dddd", Rank = -1 }
        };
        context.AddRange(labels.AsEnumerable());

        Assert.Equal(4, await SaveAsync(context, async));

        string[] expected = ["a given 5", "bb text of bb 102", "ccc given too 103", "dddd text of dddd -1"];
        Assert.Equal(expected, labels.Select(Describe));
        await AssertLabelsAsync(expected);

        var more = new[]
        {
            new Label { Name = "e" },
            new Label { Name = "f", Text = "", Rank = 6 }
        };
        context.AddRange(more.AsEnumerable());

        Assert.Equal(2, await SaveAsync(context, async));

        Assert.Equal(["e text of e 101", "f  6"], more.Select(Describe));
        await AssertLabelsAsync([.. expected, "e text of e 101", "f  6"]);
        await AssertTrackedAsStoredAsync(context, 6);

        static string Describe(Label label)
            => $"{label.Name} {label.Text} {label.Rank}";

        async Task AssertLabelsAsync(string[] rows)
        {
            Assert.Equal(rows, await QueryAsync(factory, "SELECT CONCAT([Name], ' ', [Text], ' ', [Rank]) AS [Value] FROM [Labels]"));

            // Every entity has the key of its own row
            using var other = factory.CreateDbContext();
            Assert.All(labels, l => Assert.Equal(l.Name, other.Find<Label>(l.Id)!.Name));
        }
    }

    public static IEnumerable<object[]> TokenData
        => from kind in new[] { "one parameter", "two parameters" }
           from affected in new[] { "parameter first", "parameter last", "return value", "result column" }
           from async in new[] { false, true }
           select new object[] { kind, affected, async };

    // Every save must send the token that the one before it returned
    [Theory, MemberData(nameof(TokenData))]
    public virtual async Task Update_rows_again_and_again_with_a_returned_token(string kind, string affected, bool async)
    {
        var factory = await CreateDocumentsFactoryAsync(kind == "two parameters", affected);

        using var context = factory.CreateDbContext();
        var documents = Enumerable.Range(1, 3).Select(i => new Document { Title = $"d{i}" }).ToList();
        context.AddRange(documents);
        Assert.Equal(3, await SaveAsync(context, async));
        await AssertTrackedAsStoredAsync(context, 3);

        for (var round = 1; round <= 3; round++)
        {
            var before = documents.Select(d => d.Version).ToList();
            foreach (var document in documents.Skip(round - 1))
            {
                document.Title += $"-{round}";
            }

            Assert.Equal(4 - round, await SaveAsync(context, async));

            Assert.Equal(
                Enumerable.Range(0, 3).Select(i => i >= round - 1),
                documents.Select((d, i) => !d.Version.SequenceEqual(before[i])));
            Assert.Equal(3, documents.Select(d => Convert.ToHexString(d.Version)).Distinct().Count());
            await AssertDocumentsAsync(factory, "d1-1", "d2-1-2", "d3-1-2-3", round);
            await AssertTrackedAsStoredAsync(context, 3);
        }

        // The token of the last save lets the rows be removed
        context.RemoveRange(documents[2], documents[0]);
        Assert.Equal(2, await SaveAsync(context, async));
        Assert.Equal(["d2-1-2"], await QueryAsync(factory, "SELECT [Title] AS [Value] FROM [Documents]"));
        await AssertTrackedAsStoredAsync(context, 1);

        static async Task AssertDocumentsAsync(ContextFactory<DbContext> factory, string first, string second, string third, int round)
            => Assert.Equal(
                new[] { first, second, third }.Select(t => t[..Math.Min(t.Length, 2 + (2 * round))]),
                await QueryAsync(factory, "SELECT [Title] AS [Value] FROM [Documents] ORDER BY [Id]"));
    }

    public static IEnumerable<object[]> StaleRowData
        => from kind in new[] { "one parameter", "two parameters" }
           from affected in new[] { "parameter first", "parameter last", "return value", "result column" }
           from stale in new[] { 0, 1, 2 }
           select new object[] { kind, affected, stale, stale == 1 || kind == "one parameter" };

    // The calls before the failing one have already returned new tokens, which are not in the database after the rollback
    [Theory, MemberData(nameof(StaleRowData))]
    public virtual async Task Save_again_after_one_row_had_a_stale_token(string kind, string affected, int stale, bool async)
    {
        var factory = await CreateDocumentsFactoryAsync(kind == "two parameters", affected);

        using var context = factory.CreateDbContext();
        var documents = Enumerable.Range(1, 3).Select(i => new Document { Title = $"d{i}" }).ToList();
        context.AddRange(documents);
        await SaveAsync(context, async);
        var versions = documents.Select(d => d.Version).ToList();

        using (var other = factory.CreateDbContext())
        {
            (await other.FindAsync<Document>(documents[stale].Id))!.Title = "other";
            Assert.Equal(1, await SaveAsync(other, async));
        }

        documents.ForEach(d => d.Title += "+");

        var exception = await SaveFailsAsync<DbUpdateConcurrencyException>(context, async);

        Assert.Same(documents[stale], Assert.Single(exception.Entries).Entity);
        Assert.Equal(versions, documents.Select(d => d.Version));
        Assert.All(documents, d => Assert.Equal(EntityState.Modified, context.Entry(d).State));
        Assert.Equal(
            Enumerable.Range(0, 3).Select(i => i == stale ? "other" : $"d{i + 1}"),
            await QueryAsync(factory, "SELECT [Title] AS [Value] FROM [Documents] ORDER BY [Id]"));

        var entry = Assert.Single(exception.Entries);
        entry.OriginalValues.SetValues((await entry.GetDatabaseValuesAsync())!);

        Assert.Equal(3, await SaveAsync(context, async));

        Assert.Equal(["d1+", "d2+", "d3+"], await QueryAsync(factory, "SELECT [Title] AS [Value] FROM [Documents] ORDER BY [Id]"));
        await AssertTrackedAsStoredAsync(context, 3);
    }

    public static IEnumerable<object[]> RowsAffectedData
        => from affected in new[] { "none", "return value", "parameter first", "parameter middle", "parameter last", "result column" }
           from async in new[] { false, true }
           select new object[] { affected, async };

    [Theory, MemberData(nameof(RowsAffectedData))]
    public virtual async Task Update_rows_with_outputs_and_rows_affected(string affected, bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                ConfigureItem(b, "Items", update: false);
                b.Entity<Item>().UpdateUsingStoredProcedure(
                    "Item_Update2", p =>
                    {
                        if (affected == "parameter first")
                        {
                            p.HasRowsAffectedParameter();
                        }

                        p.HasOriginalValueParameter(i => i.Id).HasParameter(i => i.Revision, x => x.IsOutput());
                        if (affected == "parameter middle")
                        {
                            p.HasRowsAffectedParameter();
                        }

                        p.HasParameter(i => i.Name).HasParameter(i => i.Doubled, x => x.IsOutput()).HasParameter(i => i.Amount);
                        if (affected == "parameter last")
                        {
                            p.HasRowsAffectedParameter();
                        }

                        if (affected == "result column")
                        {
                            p.HasRowsAffectedResultColumn();
                        }

                        if (affected == "return value")
                        {
                            p.HasRowsAffectedReturnValue();
                        }
                    });
            },
            ItemProcedures("Items")
            + $"""

            GO
            CREATE PROCEDURE Item_Update2({(affected == "parameter first" ? "@RowsAffected int OUT, " : "")}@Id int, @Revision int OUT,
                {(affected == "parameter middle" ? "@RowsAffected int OUT, " : "")}@Name nvarchar(max), @Doubled int OUT,
                @Amount int{(affected == "parameter last" ? ", @RowsAffected int OUT" : "")}) AS
            BEGIN
                UPDATE [Items] SET [Name] = @Name, [Amount] = @Amount, [Revision] = @Amount + @Id * 1000 WHERE [Id] = @Id;
                DECLARE @Count int = @@ROWCOUNT;
                SELECT @Revision = [Revision], @Doubled = [Doubled] FROM [Items] WHERE [Id] = @Id;
                {(affected.StartsWith("parameter", StringComparison.Ordinal) ? "SET @RowsAffected = @Count;" : "")}
                {(affected == "result column" ? "SELECT @Count;" : "")}
                {(affected == "return value" ? "RETURN @Count;" : "")}
            END
            """);

        using var context = factory.CreateDbContext();
        var items = Enumerable.Range(1, 4).Select(i => new Item { Name = $"n{i}", Amount = i }).ToList();
        context.AddRange(items);
        await SaveAsync(context, async);

        items[0].Amount = 50;
        items[1].Name = "changed";
        items[3].Amount = 0;
        context.Remove(items[2]);

        Assert.Equal(4, await SaveAsync(context, async));

        items.RemoveAt(2);
        Assert.Equal(
            [$"n1 50 100 {50 + (items[0].Id * 1000)}", $"changed 2 4 {2 + (items[1].Id * 1000)}", $"n4 0 0 {items[2].Id * 1000}"],
            items.Select(Describe));
        await AssertItemsAsync(factory, items);

        // Once more, when one of the rows is gone
        using (var other = factory.CreateDbContext())
        {
            await other.Database.ExecuteSqlAsync($"DELETE FROM [Items] WHERE [Id] = {items[1].Id}");
        }

        items.ForEach(i => i.Amount = 9);

        if (affected != "none")
        {
            var exception = await SaveFailsAsync<DbUpdateConcurrencyException>(context, async);

            Assert.Same(items[1], Assert.Single(exception.Entries).Entity);
            Assert.Equal(["9 100", "9 4", "9 0"], items.Select(i => $"{i.Amount} {i.Doubled}"));
            Assert.Equal(["50", "0"], await QueryAsync(factory, "SELECT CAST([Amount] AS nvarchar(9)) AS [Value] FROM [Items]"));
        }

        context.Entry(items[1]).State = EntityState.Detached;
        items.RemoveAt(1);

        Assert.Equal(2, await SaveAsync(context, async));

        Assert.Equal(
            [$"n1 9 18 {9 + (items[0].Id * 1000)}", $"n4 9 18 {9 + (items[1].Id * 1000)}"],
            items.Select(Describe));
        await AssertItemsAsync(factory, items);
        await AssertTrackedAsStoredAsync(context, 2);
    }

    // For a property that wasn't changed, the procedure gets null and gives the value
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Update_rows_with_and_without_the_current_value_of_an_input_output_parameter(bool async)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Label>(
                e =>
                {
                    e.ToTable("Labels");
                    foreach (var property in new[] { e.Property(l => l.Text).Metadata, e.Property(l => l.Rank).Metadata })
                    {
                        property.ValueGenerated = ValueGenerated.OnUpdate;
                        property.SetBeforeSaveBehavior(PropertySaveBehavior.Save);
                        property.SetAfterSaveBehavior(PropertySaveBehavior.Save);
                    }

                    e.UpdateUsingStoredProcedure(
                        "Label_Update", p => p
                            .HasParameter(l => l.Rank, x => x.IsInputOutput())
                            .HasParameter(l => l.Name)
                            .HasParameter(l => l.Text, x => x.IsInputOutput())
                            .HasOriginalValueParameter(l => l.Id));
                }),
            """
            CREATE PROCEDURE Label_Update(@Rank int OUT, @Name nvarchar(max), @Text nvarchar(max) OUT, @Id int) AS
            BEGIN
                SELECT @Rank = COALESCE(@Rank, [Rank] + 1), @Text = COALESCE(@Text, N'text of ' + @Name) FROM [Labels] WHERE [Id] = @Id;
                UPDATE [Labels] SET [Rank] = @Rank, [Name] = @Name, [Text] = @Text WHERE [Id] = @Id;
            END
            """);

        using var context = factory.CreateDbContext();
        var labels = Enumerable.Range(1, 4).Select(i => new Label { Name = $"l{i}", Text = $"t{i}", Rank = i * 10 }).ToList();
        context.AddRange(labels);
        Assert.Equal(4, await SaveAsync(context, async));

        labels[0].Name = "a";
        labels[1].Text = "own";
        labels[2].Rank = 0;
        labels[3].Name = "d";
        labels[3].Rank = 7;
        labels[3].Text = "";

        Assert.Equal(4, await SaveAsync(context, async));
        await AssertLabelsAsync("a text of a 11", "l2 own 21", "l3 text of l3 0", "d  7");

        labels[0].Text = "own";
        labels[1].Name = "b";

        Assert.Equal(2, await SaveAsync(context, async));
        await AssertLabelsAsync("a own 12", "b text of b 22", "l3 text of l3 0", "d  7");
        await AssertTrackedAsStoredAsync(context, 4);

        async Task AssertLabelsAsync(params string[] expected)
        {
            Assert.Equal(expected, labels.Select(l => $"{l.Name} {l.Text} {l.Rank}"));
            Assert.Equal(
                expected,
                await QueryAsync(factory, "SELECT CONCAT([Name], ' ', [Text], ' ', [Rank]) AS [Value] FROM [Labels] ORDER BY [Id]"));
        }
    }

    public static IEnumerable<object[]> MixedCallsData
        => from delete in new[] { "none", "return value", "parameter", "result column" }
           from update in new[] { "none", "return value", "parameter", "result column", "output" }
           select new object[] { delete, update, delete == "none" || update == "return value" };

    // Only some of the calls have outputs, and the calls before them have another number of parameters
    [Theory, MemberData(nameof(MixedCallsData))]
    public virtual async Task Remove_change_and_insert_rows_in_one_save(string delete, string update, bool async)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Item>(
                e =>
                {
                    ConfigureItem(b, "Items", update: false, delete: false);
                    foreach (var property in new[] { e.Property(i => i.Doubled), e.Property(i => i.Revision) })
                    {
                        property.HasComputedColumnSql(null).ValueGeneratedOnAdd();
                        property.Metadata.SetValueGenerationStrategy(SqlServerValueGenerationStrategy.None);
                    }

                    if (update == "output")
                    {
                        e.Property(i => i.Doubled).ValueGeneratedOnAddOrUpdate();
                    }

                    e.UpdateUsingStoredProcedure(
                        "Item_Update2", p =>
                        {
                            p.HasOriginalValueParameter(i => i.Id).HasParameter(i => i.Name).HasParameter(i => i.Amount);
                            p.HasParameter(i => i.Revision);
                            if (update == "output")
                            {
                                p.HasParameter(i => i.Doubled, x => x.IsOutput());
                            }
                            else
                            {
                                p.HasParameter(i => i.Doubled);
                                AddRowsAffected(p, update);
                            }
                        });
                    e.DeleteUsingStoredProcedure(
                        "Item_Delete2", p =>
                        {
                            p.HasOriginalValueParameter(i => i.Id);
                            AddRowsAffected(p, delete);
                        });
                }),
            $"""
            CREATE PROCEDURE Item_Insert(@Doubled int OUT, @Name nvarchar(max), @Id int OUT, @Amount int, @Revision int OUT) AS
            BEGIN
                SET @Doubled = 2 * @Amount;
                SET @Revision = @Amount + 1;
                INSERT INTO [Items] ([Name], [Amount], [Doubled], [Revision]) VALUES (@Name, @Amount, @Doubled, @Revision);
                SET @Id = SCOPE_IDENTITY();
            END
            GO
            CREATE PROCEDURE Item_Update2(@Id int, @Name nvarchar(max), @Amount int, @Revision int,
                @Doubled int{(update == "output" ? " OUT" : "")}{RowsAffectedDeclaration(update)}) AS
            BEGIN
                {(update == "output" ? "SET @Doubled = 2 * @Amount;" : "")}
                UPDATE [Items] SET [Name] = @Name, [Amount] = @Amount, [Revision] = @Revision, [Doubled] = @Doubled WHERE [Id] = @Id;
                {RowsAffectedStatement(update)}
            END
            GO
            CREATE PROCEDURE Item_Delete2(@Id int{RowsAffectedDeclaration(delete)}) AS
            BEGIN
                DELETE FROM [Items] WHERE [Id] = @Id;
                {RowsAffectedStatement(delete)}
            END
            """);

        using var context = factory.CreateDbContext();
        var items = Enumerable.Range(1, 5).Select(i => new Item { Name = $"n{i}", Amount = i }).ToList();
        context.AddRange(items);
        await SaveAsync(context, async);
        Assert.Equal(["n1 1 2 2", "n2 2 4 3", "n3 3 6 4", "n4 4 8 5", "n5 5 10 6"], items.Select(Describe));

        context.RemoveRange(items[0], items[3]);
        items[1].Amount = 20;
        items[2].Name = "changed";
        var added = new[] { new Item { Name = "a1", Amount = 100 }, new Item { Name = "a2" }, new Item { Name = "a3", Amount = 300 } };
        context.AddRange(added.AsEnumerable());

        Assert.Equal(7, await SaveAsync(context, async));

        List<Item> left = [items[1], items[2], items[4], .. added];
        Assert.Equal(
            [
                $"n2 20 {(update == "output" ? 40 : 4)} 3", "changed 3 6 4", "n5 5 10 6",
                "a1 100 200 101", "a2 0 0 1", "a3 300 600 301"
            ],
            left.Select(Describe));
        await AssertItemsAsync(factory, left);
        await AssertTrackedAsStoredAsync(context, 6);

        // A removed row that is already gone
        if (delete != "none")
        {
            using (var other = factory.CreateDbContext())
            {
                await other.Database.ExecuteSqlAsync($"DELETE FROM [Items] WHERE [Id] = {left[1].Id}");
            }

            context.RemoveRange(left[0], left[1], left[2]);
            context.Add(new Item { Name = "a4" });

            if (delete == "result column")
            {
                await KnownFailure.Run("prolepsis-dotnet/efcore#658", NoConcurrencyException, CheckAsync);
            }
            else
            {
                await CheckAsync();
            }

            async Task CheckAsync()
                => Assert.Same(left[1], (await RemovingFailsAsync(context, async)).Entity);
        }
    }

    private const string NoConcurrencyException = "Removing a missing row: no exception";

    private static async Task<EntityEntry> RemovingFailsAsync(DbContext context, bool async)
    {
        var exception = await Record.ExceptionAsync(() => SaveAsync(context, async));
        Assert.True(exception != null, NoConcurrencyException);
        return Assert.Single(Assert.IsType<DbUpdateConcurrencyException>(exception).Entries);
    }

    // Commands without a procedure are counted in another way. The tables are saved in the order of their names, and in each of them the
    // rows are removed first, then changed, then inserted.
    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(5, true)]
    public virtual async Task Save_rows_without_a_procedure_before_and_after_rows_with_outputs(int rows, bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                ConfigureItem(b, "Items");
                b.Entity<EarlyNote>(
                    e =>
                    {
                        e.ToTable("A_Notes");
                        e.Property(n => n.Version).IsConcurrencyToken();
                        e.Property(n => n.Length).HasComputedColumnSql("CAST(LEN([Text]) AS int)");
                    });
                b.Entity<LateNote>(
                    e =>
                    {
                        e.ToTable("Z_Notes");
                        e.Property(n => n.Version).IsConcurrencyToken();
                        e.Property(n => n.Length).HasComputedColumnSql("CAST(LEN([Text]) AS int)");
                    });
            },
            ItemProcedures("Items"));

        using var context = factory.CreateDbContext();
        var early = Create(i => new EarlyNote { Text = new string('e', i), Version = i });
        var items = Create(i => new Item { Name = $"n{i}", Amount = i * 10 });
        var late = Create(i => new LateNote { Text = new string('l', i), Version = i });
        context.AddRange(early);
        context.AddRange(late);
        context.AddRange(items);

        Assert.Equal(3 * rows, await SaveAsync(context, async));

        Assert.Equal(Enumerable.Range(1, rows).Select(i => $"n{i} {i * 10} {i * 20} {(i * 10) + 1}"), items.Select(Describe));
        await AssertNotesAsync();
        await AssertItemsAsync(factory, items);

        // Update with a token and a value that comes back, insert, and remove, on both sides of the calls
        early.ForEach(n => (n.Text, n.Version) = (n.Text + "ee", n.Version + 1));
        late.ForEach(n => n.Text += "ll");
        items.ForEach(i => i.Amount++);
        context.Remove(late[0]);
        late.RemoveAt(0);
        early.AddRange(Create(i => new EarlyNote { Text = new string('f', i + 20) }));
        items.Add(new Item { Name = "new", Amount = 3 });
        late.Add(new LateNote { Text = "mmmmmmm" });
        context.UpdateRange(early.Skip(rows));
        context.Add(items[^1]);
        context.Add(late[^1]);

        Assert.Equal((4 * rows) + 2, await SaveAsync(context, async));

        Assert.Equal(
            [.. Enumerable.Range(1, rows).Select(i => $"n{i} {(i * 10) + 1} {(i * 20) + 2} {(i * 10) + 3}"), "new 3 6 4"],
            items.Select(Describe));
        await AssertNotesAsync();
        await AssertItemsAsync(factory, items);

        context.RemoveRange(early);
        context.RemoveRange(items.Skip(1));
        items.RemoveRange(1, rows);
        items[0].Amount = 0;
        early = [new EarlyNote { Text = "" }];
        context.Add(early[0]);

        await SaveAsync(context, async);

        Assert.Equal(["n1 0 0 2"], items.Select(Describe));
        await AssertNotesAsync();
        await AssertItemsAsync(factory, items);
        await AssertTrackedAsStoredAsync(context);

        List<T> Create<T>(Func<int, T> create)
            => Enumerable.Range(1, rows).Select(create).ToList();

        async Task AssertNotesAsync()
        {
            Assert.Equal(
                early.Select(n => $"{n.Id} {n.Text} {n.Version} {n.Text!.Length}"),
                early.Select(n => $"{n.Id} {n.Text} {n.Version} {n.Length}"));
            Assert.Equal(
                early.OrderBy(n => n.Id).Select(n => $"{n.Id} {n.Text} {n.Version}"),
                await QueryAsync(factory, "SELECT CONCAT([Id], ' ', [Text], ' ', [Version]) AS [Value] FROM [A_Notes] ORDER BY [Id]"));
            Assert.Equal(
                late.OrderBy(n => n.Id).Select(n => $"{n.Id} {n.Text} {n.Version} {n.Text!.Length}"),
                late.OrderBy(n => n.Id).Select(n => $"{n.Id} {n.Text} {n.Version} {n.Length}"));
            Assert.Equal(
                late.OrderBy(n => n.Id).Select(n => $"{n.Id} {n.Text} {n.Version}"),
                await QueryAsync(factory, "SELECT CONCAT([Id], ' ', [Text], ' ', [Version]) AS [Value] FROM [Z_Notes] ORDER BY [Id]"));
        }
    }

    // A result set for each call, read before the output parameters are there. The columns are in another order than the properties.
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Save_rows_with_output_parameters_and_result_columns(bool async)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Item>(
                e =>
                {
                    ConfigureItem(b, "Items", insert: false, update: false);
                    e.InsertUsingStoredProcedure(
                        "Item_Insert2", p => p
                            .HasParameter(i => i.Name)
                            .HasParameter(i => i.Revision, x => x.IsOutput())
                            .HasParameter(i => i.Amount)
                            .HasResultColumn(i => i.Doubled)
                            .HasResultColumn(i => i.Id));
                    e.UpdateUsingStoredProcedure(
                        "Item_Update2", p => p
                            .HasParameter(i => i.Doubled, x => x.IsOutput())
                            .HasOriginalValueParameter(i => i.Id)
                            .HasParameter(i => i.Name)
                            .HasParameter(i => i.Amount)
                            .HasResultColumn(i => i.Revision));
                }),
            ItemProcedures("Items")
            + """

            GO
            CREATE PROCEDURE Item_Insert2(@Name nvarchar(max), @Revision int OUT, @Amount int) AS
            BEGIN
                SET @Revision = @Amount + 1;
                INSERT INTO [Items] ([Name], [Amount], [Revision]) VALUES (@Name, @Amount, @Revision);
                SELECT [Doubled], [Id] FROM [Items] WHERE [Id] = SCOPE_IDENTITY();
            END
            GO
            CREATE PROCEDURE Item_Update2(@Doubled int OUT, @Id int, @Name nvarchar(max), @Amount int) AS
            BEGIN
                UPDATE [Items] SET [Name] = @Name, [Amount] = @Amount, [Revision] = @Amount + 2 WHERE [Id] = @Id;
                SELECT @Doubled = [Doubled] FROM [Items] WHERE [Id] = @Id;
                SELECT [Revision] FROM [Items] WHERE [Id] = @Id;
            END
            """);

        using var context = factory.CreateDbContext();
        var items = Enumerable.Range(1, 3).Select(i => new Item { Name = $"n{i}", Amount = i * 10 }).ToList();
        context.AddRange(items);

        Assert.Equal(3, await SaveAsync(context, async));

        Assert.Equal(["n1 10 20 11", "n2 20 40 21", "n3 30 60 31"], items.Select(Describe));
        await AssertItemsAsync(factory, items);

        items[0].Amount = 1;
        items[2].Amount = 3;
        items.Add(new Item { Name = "n4", Amount = 4 });
        items.Add(new Item { Name = "n5", Amount = 5 });
        context.AddRange(items[3], items[4]);
        context.Remove(items[1]);

        Assert.Equal(5, await SaveAsync(context, async));

        items.RemoveAt(1);
        Assert.Equal(["n1 1 2 3", "n3 3 6 5", "n4 4 8 5", "n5 5 10 6"], items.Select(Describe));
        await AssertItemsAsync(factory, items);
        await AssertTrackedAsStoredAsync(context, 4);
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Keys_in_input_output_parameters_get_to_the_dependents(bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.HasSequence<int>("Numbers").StartsAt(100);
                ConfigureNode(b);
                b.Entity<Node>().Property(n => n.Id).HasDefaultValueSql("NEXT VALUE FOR [Numbers]");
                b.Entity<Node>().InsertUsingStoredProcedure(
                    "Node_Insert", p => p
                        .HasParameter(n => n.Name)
                        .HasParameter(n => n.Id, x => x.IsInputOutput())
                        .HasParameter(n => n.ParentId));
            },
            """
            CREATE PROCEDURE Node_Insert(@Name nvarchar(max), @Id int OUT, @ParentId int) AS
            BEGIN
                IF @Id IS NULL SET @Id = NEXT VALUE FOR [Numbers];
                INSERT INTO [Nodes] ([Id], [Name], [ParentId]) VALUES (@Id, @Name, @ParentId);
            END
            """);

        using var context = factory.CreateDbContext();
        var nodes = new[]
        {
            new Node { Name = "a", Children = { new Node { Name = "a1" }, new Node { Id = 7, Name = "a2" } } },
            new Node { Id = 5, Name = "b", Children = { new Node { Name = "b1", Children = { new Node { Id = 9, Name = "b11" } } } } },
            new Node { Name = "c", Children = { new Node { Id = 200, Name = "c1" } } },
            new Node { Id = 6, Name = "d" }
        };
        context.AddRange(nodes.AsEnumerable());

        Assert.Equal(9, await SaveAsync(context, async));

        Assert.Equal((5, 7, 9, 200, 6), (nodes[1].Id, nodes[0].Children[1].Id, nodes[1].Children[0].Children[0].Id,
            nodes[2].Children[0].Id, nodes[3].Id));
        Assert.All([nodes[0], nodes[2], nodes[0].Children[0], nodes[1].Children[0]], n => Assert.InRange(n.Id, 100, 103));
        await AssertNodesAsync(factory, "a ", "a1 a", "a2 a", "b ", "b1 b", "b11 b1", "c ", "c1 c", "d ");
        await AssertTrackedAsStoredAsync(context, 9);
    }

    // Each level needs the keys that the outputs of the level above gave, and an update in the last batch needs one too
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Keys_in_output_parameters_get_to_the_next_level(bool async)
    {
        var factory = await CreateNodesFactoryAsync();

        using var context = factory.CreateDbContext();
        var nodes = Enumerable.Range(1, 2)
            .Select(
                i => new Node
                {
                    Name = $"n{i}",
                    Children =
                    {
                        new Node { Name = $"n{i}1", Children = { new Node { Name = $"n{i}11" }, new Node { Name = $"n{i}12" } } },
                        new Node { Name = $"n{i}2" }
                    }
                })
            .ToList();
        context.AddRange(nodes);

        Assert.Equal(10, await SaveAsync(context, async));
        await AssertNodesAsync(
            factory, "n1 ", "n11 n1", "n111 n11", "n112 n11", "n12 n1", "n2 ", "n21 n2", "n211 n21", "n212 n21", "n22 n2");

        // Two new nodes go above old ones, one old node moves, and one is removed
        var top = new Node { Name = "top", Children = { new Node { Name = "middle", Children = { nodes[1] } }, nodes[0] } };
        context.Add(top);
        nodes[0].Children[0].Children[1].ParentId = nodes[1].Id;
        context.Remove(nodes[0].Children[1]);

        Assert.Equal(6, await SaveAsync(context, async));
        await AssertNodesAsync(
            factory, "middle top", "n1 top", "n11 n1", "n111 n11", "n112 n2", "n2 middle", "n21 n2", "n211 n21", "n212 n21", "n22 n2",
            "top ");
        await AssertTrackedAsStoredAsync(context, 11);
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Composite_key_with_one_part_from_an_output_parameter(bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Shelf>(
                    e =>
                    {
                        e.ToTable("Shelves");
                        e.HasKey(s => new { s.Number, s.Store });
                        e.Property(s => s.Store).ValueGeneratedNever();
                        e.Property(s => s.Number).ValueGeneratedOnAdd().UseIdentityColumn(100, 5);
                        e.HasMany(s => s.Books).WithOne().HasForeignKey(k => new { k.ShelfNumber, k.ShelfStore });
                        e.InsertUsingStoredProcedure(
                            "Shelf_Insert", p => p
                                .HasParameter(s => s.Store)
                                .HasParameter(s => s.Title)
                                .HasParameter(s => s.Number, x => x.IsOutput()));
                    });
                b.Entity<Book>(
                    e =>
                    {
                        e.ToTable("Books");
                        e.InsertUsingStoredProcedure(
                            "Book_Insert", p => p
                                .HasParameter(k => k.ShelfStore)
                                .HasParameter(k => k.Id, x => x.IsOutput())
                                .HasParameter(k => k.ShelfNumber)
                                .HasParameter(k => k.Title));
                    });
            },
            """
            CREATE PROCEDURE Shelf_Insert(@Store int, @Title nvarchar(max), @Number int OUT) AS
            BEGIN
                INSERT INTO [Shelves] ([Store], [Title]) VALUES (@Store, @Title);
                SET @Number = SCOPE_IDENTITY();
            END
            GO
            CREATE PROCEDURE Book_Insert(@ShelfStore int, @Id int OUT, @ShelfNumber int, @Title nvarchar(max)) AS
            BEGIN
                INSERT INTO [Books] ([ShelfStore], [ShelfNumber], [Title]) VALUES (@ShelfStore, @ShelfNumber, @Title);
                SET @Id = SCOPE_IDENTITY();
            END
            """);

        using var context = factory.CreateDbContext();
        var shelves = new[] { 2, 1, 2, 0 }
            .Select((s, i) => new Shelf { Store = s, Title = $"s{i}", Books = { new Book { Title = $"s{i}" }, new Book { Title = $"s{i}" } } })
            .ToList();
        context.AddRange(shelves);

        Assert.Equal(12, await SaveAsync(context, async));

        Assert.Equal([100, 105, 110, 115], shelves.Select(s => s.Number).Order());
        Assert.Equal(
            Enumerable.Repeat("s0 s0,s1 s1,s2 s2,s3 s3".Split(','), 2).SelectMany(s => s).Order(),
            await QueryAsync(
                factory,
                """
                SELECT s.[Title] + ' ' + b.[Title] AS [Value] FROM [Books] b
                JOIN [Shelves] s ON s.[Store] = b.[ShelfStore] AND s.[Number] = b.[ShelfNumber] ORDER BY b.[Title]
                """));
        await AssertTrackedAsStoredAsync(context, 12);
    }

    // One procedure for the hierarchy: it has outputs for the values of the other types too
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Save_rows_of_several_TPH_types_with_outputs(bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                ConfigureAnimals(b);
                b.Entity<Animal>(
                    e =>
                    {
                        e.ToTable("Animals");
                        e.InsertUsingStoredProcedure(
                            "Animal_Insert", p => p
                                .HasParameter(nameof(Cat.Purrs), x => x.IsOutput())
                                .HasParameter(a => a.Id, x => x.IsOutput())
                                .HasParameter("Discriminator")
                                .HasParameter(nameof(Dog.Tricks))
                                .HasParameter(a => a.Name)
                                .HasParameter(nameof(Dog.Barks), x => x.IsOutput())
                                .HasParameter(a => a.Revision, x => x.IsOutput())
                                .HasParameter(nameof(Cat.Lives)));
                        e.UpdateUsingStoredProcedure(
                            "Animal_Update", p => p
                                .HasParameter(nameof(Dog.Barks), x => x.IsOutput())
                                .HasParameter(nameof(Dog.Tricks))
                                .HasOriginalValueParameter(a => a.Id)
                                .HasParameter(a => a.Name)
                                .HasParameter(nameof(Cat.Lives))
                                .HasParameter(a => a.Revision, x => x.IsOutput())
                                .HasParameter(nameof(Cat.Purrs), x => x.IsOutput())
                                .HasRowsAffectedParameter());
                        e.DeleteUsingStoredProcedure("Animal_Delete", p => p.HasOriginalValueParameter(a => a.Id));
                    });
            },
            """
            CREATE PROCEDURE Animal_Insert(@Purrs int OUT, @Id int OUT, @Discriminator nvarchar(max), @Tricks int, @Name nvarchar(max),
                @Barks int OUT, @Revision int OUT, @Lives int) AS
            BEGIN
                SET @Purrs = CASE WHEN @Discriminator = N'Cat' THEN @Lives + 1 ELSE -1 END;
                SET @Barks = CASE WHEN @Discriminator = N'Dog' THEN @Tricks + 2 ELSE -2 END;
                SET @Revision = LEN(@Name);
                INSERT INTO [Animals] ([Discriminator], [Purrs], [Tricks], [Name], [Barks], [Revision], [Lives])
                VALUES (@Discriminator, @Purrs, @Tricks, @Name, @Barks, @Revision, @Lives);
                SET @Id = SCOPE_IDENTITY();
            END
            GO
            CREATE PROCEDURE Animal_Update(@Barks int OUT, @Tricks int, @Id int, @Name nvarchar(max), @Lives int, @Revision int OUT,
                @Purrs int OUT, @RowsAffected int OUT) AS
            BEGIN
                UPDATE [Animals] SET [Tricks] = @Tricks, [Name] = @Name, [Lives] = @Lives, [Revision] = [Revision] + 100,
                    [Purrs] = COALESCE(@Lives, -10) + 10, [Barks] = COALESCE(@Tricks, -20) + 20
                WHERE [Id] = @Id;
                SET @RowsAffected = @@ROWCOUNT;
                SELECT @Barks = [Barks], @Purrs = [Purrs], @Revision = [Revision] FROM [Animals] WHERE [Id] = @Id;
            END
            GO
            CREATE PROCEDURE Animal_Delete(@Id int) AS DELETE FROM [Animals] WHERE [Id] = @Id;
            """);

        await SaveAnimalsAsync(factory, async);
    }

    // For a row of the other type, the procedure gets null, and what it gives is ignored
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Save_rows_of_several_TPH_types_with_input_output_parameters(bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Cat>(e => Configure(e.Property(a => a.Purrs), ValueGenerated.OnAdd));
                b.Entity<Dog>(e => Configure(e.Property(a => a.Barks), ValueGenerated.OnAdd));
                b.Entity<Animal>(
                    e =>
                    {
                        e.ToTable("Animals");
                        Configure(e.Property(a => a.Revision), ValueGenerated.OnAddOrUpdate, isToken: true);
                        e.InsertUsingStoredProcedure(
                            "Animal_Insert", p => p
                                .HasParameter(nameof(Dog.Barks), x => x.IsInputOutput())
                                .HasParameter(a => a.Name)
                                .HasParameter(nameof(Cat.Purrs), x => x.IsInputOutput())
                                .HasParameter(nameof(Dog.Tricks))
                                .HasParameter(nameof(Cat.Lives))
                                .HasParameter("Discriminator")
                                .HasParameter(a => a.Revision, x => x.IsInputOutput())
                                .HasParameter(a => a.Id, x => x.IsOutput()));
                        e.UpdateUsingStoredProcedure(
                            "Animal_Update", p => p
                                .HasParameter(nameof(Cat.Lives))
                                .HasParameter(nameof(Cat.Purrs))
                                .HasOriginalValueParameter(a => a.Revision, x => x.IsInputOutput())
                                .HasParameter(a => a.Name)
                                .HasParameter(nameof(Dog.Tricks))
                                .HasParameter(nameof(Dog.Barks))
                                .HasOriginalValueParameter(a => a.Id)
                                .HasRowsAffectedReturnValue());
                    });
            },
            """
            CREATE PROCEDURE Animal_Insert(@Barks int OUT, @Name nvarchar(max), @Purrs int OUT, @Tricks int, @Lives int,
                @Discriminator nvarchar(max), @Revision int OUT, @Id int OUT) AS
            BEGIN
                IF @Discriminator = N'Dog' SET @Barks = COALESCE(@Barks, 10);
                IF @Discriminator = N'Cat' SET @Purrs = COALESCE(@Purrs, 20);
                SET @Revision = COALESCE(@Revision, 1);
                INSERT INTO [Animals] ([Barks], [Name], [Purrs], [Tricks], [Lives], [Discriminator], [Revision])
                VALUES (@Barks, @Name, @Purrs, @Tricks, @Lives, @Discriminator, @Revision);
                SET @Id = SCOPE_IDENTITY();
                IF @Barks IS NULL SET @Barks = -5;
                IF @Purrs IS NULL SET @Purrs = -6;
            END
            GO
            CREATE PROCEDURE Animal_Update(@Lives int, @Purrs int, @Revision int OUT, @Name nvarchar(max), @Tricks int, @Barks int, @Id int) AS
            BEGIN
                UPDATE [Animals] SET [Lives] = @Lives, [Purrs] = @Purrs, [Name] = @Name, [Tricks] = @Tricks, [Barks] = @Barks,
                    @Revision = [Revision] = [Revision] + 1
                WHERE [Id] = @Id AND [Revision] = @Revision;
                RETURN @@ROWCOUNT;
            END
            """);

        static void Configure(PropertyBuilder<int> property, ValueGenerated generated, bool isToken = false)
        {
            property.IsConcurrencyToken(isToken);
            property.Metadata.ValueGenerated = generated;
            property.Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Save);
            property.Metadata.SetValueGenerationStrategy(SqlServerValueGenerationStrategy.None);
        }

        using var context = factory.CreateDbContext();
        var animals = new Animal[]
        {
            new Cat { Name = "c1", Lives = 1 }, new Dog { Name = "d1", Tricks = 2, Barks = 3 }, new Animal { Name = "a1", Revision = 7 },
            new Dog { Name = "d2" }, new Cat { Name = "c2", Purrs = 4, Revision = 8 }
        };
        context.AddRange(animals.AsEnumerable());

        Assert.Equal(5, await SaveAsync(context, async));

        await AssertAnimalsAsync("Cat c1 1 1 20", "Dog d1 1 2 3", "Animal a1 7", "Dog d2 1 0 10", "Cat c2 8 0 4");

        for (var round = 1; round <= 2; round++)
        {
            foreach (var animal in animals)
            {
                animal.Name += "+";
            }

            ((Cat)animals[0]).Purrs--;
            ((Dog)animals[3]).Barks = 0;

            Assert.Equal(5, await SaveAsync(context, async));
        }

        await AssertAnimalsAsync("Cat c1++ 3 1 18", "Dog d1++ 3 2 3", "Animal a1++ 9", "Dog d2++ 3 0 0", "Cat c2++ 10 0 4");
        await AssertTrackedAsStoredAsync(context, 5);

        async Task AssertAnimalsAsync(params string[] expected)
        {
            Assert.Equal(expected, animals.Select(DescribeAnimal));
            using var other = factory.CreateDbContext();
            var stored = await other.Set<Animal>().ToListAsync();
            Assert.Equal(expected, animals.Select(a => DescribeAnimal(stored.Single(s => s.Id == a.Id))));
        }
    }

    // The rows of the derived tables need the keys from the outputs of the base procedure, and have outputs of their own
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Save_rows_of_several_TPT_types_with_outputs(bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                ConfigureAnimals(b);
                b.Entity<Animal>(
                    e =>
                    {
                        e.UseTptMappingStrategy();
                        e.ToTable("Animals");
                        e.InsertUsingStoredProcedure(
                            "Animal_Insert", p => p
                                .HasParameter(a => a.Revision, x => x.IsOutput())
                                .HasParameter(a => a.Name)
                                .HasParameter(a => a.Id, x => x.IsOutput()));
                        e.UpdateUsingStoredProcedure(
                            "Animal_Update", p => p
                                .HasOriginalValueParameter(a => a.Id)
                                .HasParameter(a => a.Name)
                                .HasParameter(a => a.Revision, x => x.IsOutput())
                                .HasRowsAffectedReturnValue());
                        e.DeleteUsingStoredProcedure("Animal_Delete", p => p.HasOriginalValueParameter(a => a.Id));
                    });
                b.Entity<Cat>(
                    e =>
                    {
                        e.ToTable("Cats");
                        e.InsertUsingStoredProcedure(
                            "Cat_Insert", p => p
                                .HasParameter(a => a.Id)
                                .HasParameter(a => a.Lives)
                                .HasParameter(a => a.Purrs, x => x.IsOutput()));
                        e.UpdateUsingStoredProcedure(
                            "Cat_Update", p => p
                                .HasOriginalValueParameter(a => a.Id)
                                .HasParameter(a => a.Lives)
                                .HasParameter(a => a.Purrs, x => x.IsOutput()));
                        e.DeleteUsingStoredProcedure("Cat_Delete", p => p.HasOriginalValueParameter(a => a.Id));
                    });
                b.Entity<Dog>(
                    e =>
                    {
                        e.ToTable("Dogs");
                        e.InsertUsingStoredProcedure(
                            "Dog_Insert", p => p
                                .HasParameter(a => a.Barks, x => x.IsOutput())
                                .HasParameter(a => a.Tricks)
                                .HasParameter(a => a.Id));
                        e.UpdateUsingStoredProcedure(
                            "Dog_Update", p => p
                                .HasRowsAffectedParameter()
                                .HasParameter(a => a.Barks, x => x.IsOutput())
                                .HasParameter(a => a.Tricks)
                                .HasOriginalValueParameter(a => a.Id));
                        e.DeleteUsingStoredProcedure("Dog_Delete", p => p.HasOriginalValueParameter(a => a.Id));
                    });
            },
            """
            CREATE PROCEDURE Animal_Insert(@Revision int OUT, @Name nvarchar(max), @Id int OUT) AS
            BEGIN
                SET @Revision = LEN(@Name);
                INSERT INTO [Animals] ([Name], [Revision]) VALUES (@Name, @Revision);
                SET @Id = SCOPE_IDENTITY();
            END
            GO
            CREATE PROCEDURE Animal_Update(@Id int, @Name nvarchar(max), @Revision int OUT) AS
            BEGIN
                UPDATE [Animals] SET [Name] = @Name, @Revision = [Revision] = [Revision] + 100 WHERE [Id] = @Id;
                RETURN @@ROWCOUNT;
            END
            GO
            CREATE PROCEDURE Animal_Delete(@Id int) AS DELETE FROM [Animals] WHERE [Id] = @Id;
            GO
            CREATE PROCEDURE Cat_Insert(@Id int, @Lives int, @Purrs int OUT) AS
            BEGIN
                SET @Purrs = @Lives + 1;
                INSERT INTO [Cats] ([Id], [Lives], [Purrs]) VALUES (@Id, @Lives, @Purrs);
            END
            GO
            CREATE PROCEDURE Cat_Update(@Id int, @Lives int, @Purrs int OUT) AS
                UPDATE [Cats] SET [Lives] = @Lives, @Purrs = [Purrs] = @Lives + 10 WHERE [Id] = @Id;
            GO
            CREATE PROCEDURE Cat_Delete(@Id int) AS DELETE FROM [Cats] WHERE [Id] = @Id;
            GO
            CREATE PROCEDURE Dog_Insert(@Barks int OUT, @Tricks int, @Id int) AS
            BEGIN
                SET @Barks = @Tricks + 2;
                INSERT INTO [Dogs] ([Id], [Tricks], [Barks]) VALUES (@Id, @Tricks, @Barks);
            END
            GO
            CREATE PROCEDURE Dog_Update(@RowsAffected int OUT, @Barks int OUT, @Tricks int, @Id int) AS
            BEGIN
                UPDATE [Dogs] SET [Tricks] = @Tricks, @Barks = [Barks] = @Tricks + 20 WHERE [Id] = @Id;
                SET @RowsAffected = @@ROWCOUNT;
            END
            GO
            CREATE PROCEDURE Dog_Delete(@Id int) AS DELETE FROM [Dogs] WHERE [Id] = @Id;
            """);

        await SaveAnimalsAsync(factory, async);
    }

    // Each type has its own procedures, with the outputs at other positions, and one type has none
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Save_rows_of_several_TPC_types_with_outputs(bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                ConfigureAnimals(b);
                b.Entity<Animal>(
                    e =>
                    {
                        e.UseTpcMappingStrategy();
                        e.ToTable("Animals");
                        e.Property(a => a.Revision).HasDefaultValue(0);
                        e.InsertUsingStoredProcedure(
                            "Animal_Insert", p => p
                                .HasParameter(a => a.Revision, x => x.IsOutput())
                                .HasParameter(a => a.Name)
                                .HasParameter(a => a.Id, x => x.IsOutput()));
                        e.UpdateUsingStoredProcedure(
                            "Animal_Update", p => p
                                .HasOriginalValueParameter(a => a.Id)
                                .HasParameter(a => a.Name)
                                .HasParameter(a => a.Revision, x => x.IsOutput())
                                .HasRowsAffectedReturnValue());
                    });
                b.Entity<Cat>(
                    e =>
                    {
                        e.ToTable("Cats");
                        e.InsertUsingStoredProcedure(
                            "Cat_Insert", p => p
                                .HasParameter(a => a.Id, x => x.IsOutput())
                                .HasParameter(a => a.Lives)
                                .HasParameter(a => a.Purrs, x => x.IsOutput())
                                .HasParameter(a => a.Name)
                                .HasParameter(a => a.Revision, x => x.IsOutput()));
                        e.UpdateUsingStoredProcedure(
                            "Cat_Update", p => p
                                .HasParameter(a => a.Name)
                                .HasOriginalValueParameter(a => a.Id)
                                .HasParameter(a => a.Lives)
                                .HasParameter(a => a.Purrs, x => x.IsOutput())
                                .HasParameter(a => a.Revision, x => x.IsOutput()));
                    });
                b.Entity<Dog>(
                    e =>
                    {
                        e.ToTable("Dogs");
                        e.InsertUsingStoredProcedure(
                            "Dog_Insert", p => p
                                .HasParameter(a => a.Tricks)
                                .HasParameter(a => a.Name)
                                .HasParameter(a => a.Barks, x => x.IsOutput())
                                .HasResultColumn(a => a.Revision)
                                .HasResultColumn(a => a.Id));
                        e.UpdateUsingStoredProcedure(
                            "Dog_Update", p => p
                                .HasRowsAffectedParameter()
                                .HasParameter(a => a.Barks, x => x.IsOutput())
                                .HasParameter(a => a.Revision, x => x.IsOutput())
                                .HasParameter(a => a.Name)
                                .HasParameter(a => a.Tricks)
                                .HasOriginalValueParameter(a => a.Id));
                    });
            },
            """
            CREATE PROCEDURE Animal_Insert(@Revision int OUT, @Name nvarchar(max), @Id int OUT) AS
            BEGIN
                SET @Id = NEXT VALUE FOR [AnimalSequence];
                SET @Revision = LEN(@Name);
                INSERT INTO [Animals] ([Id], [Name], [Revision]) VALUES (@Id, @Name, @Revision);
            END
            GO
            CREATE PROCEDURE Animal_Update(@Id int, @Name nvarchar(max), @Revision int OUT) AS
            BEGIN
                UPDATE [Animals] SET [Name] = @Name, @Revision = [Revision] = [Revision] + 100 WHERE [Id] = @Id;
                RETURN @@ROWCOUNT;
            END
            GO
            CREATE PROCEDURE Cat_Insert(@Id int OUT, @Lives int, @Purrs int OUT, @Name nvarchar(max), @Revision int OUT) AS
            BEGIN
                SET @Id = NEXT VALUE FOR [AnimalSequence];
                SET @Purrs = @Lives + 1;
                SET @Revision = LEN(@Name);
                INSERT INTO [Cats] ([Id], [Name], [Revision], [Lives], [Purrs]) VALUES (@Id, @Name, @Revision, @Lives, @Purrs);
            END
            GO
            CREATE PROCEDURE Cat_Update(@Name nvarchar(max), @Id int, @Lives int, @Purrs int OUT, @Revision int OUT) AS
                UPDATE [Cats] SET [Name] = @Name, [Lives] = @Lives, @Purrs = [Purrs] = @Lives + 10,
                    @Revision = [Revision] = [Revision] + 100
                WHERE [Id] = @Id;
            GO
            CREATE PROCEDURE Dog_Insert(@Tricks int, @Name nvarchar(max), @Barks int OUT) AS
            BEGIN
                SET @Barks = @Tricks + 2;
                INSERT INTO [Dogs] ([Name], [Revision], [Tricks], [Barks]) OUTPUT INSERTED.[Revision], INSERTED.[Id]
                VALUES (@Name, LEN(@Name), @Tricks, @Barks);
            END
            GO
            CREATE PROCEDURE Dog_Update(@RowsAffected int OUT, @Barks int OUT, @Revision int OUT, @Name nvarchar(max), @Tricks int,
                @Id int) AS
            BEGIN
                UPDATE [Dogs] SET [Name] = @Name, [Tricks] = @Tricks, @Barks = [Barks] = @Tricks + 20,
                    @Revision = [Revision] = [Revision] + 100
                WHERE [Id] = @Id;
                SET @RowsAffected = @@ROWCOUNT;
            END
            """);

        await SaveAnimalsAsync(factory, async);
    }

    private static async Task SaveAnimalsAsync(ContextFactory<DbContext> factory, bool async)
    {
        using var context = factory.CreateDbContext();
        var animals = new Animal[]
        {
            new Dog { Name = "d", Tricks = 10 },
            new Cat { Name = "c1", Lives = 9 },
            new Animal { Name = "abc" },
            new Cat { Name = "c234", Lives = 0 },
            new Dog { Name = "dogs!", Tricks = -2 },
            new Animal { Name = "" }
        };
        context.AddRange(animals.AsEnumerable());

        await SaveAsync(context, async);

        await AssertAnimalsAsync("Dog d 1 10 12", "Cat c1 2 9 10", "Animal abc 3", "Cat c234 4 0 1", "Dog dogs! 5 -2 0", "Animal  0");

        // Changes in the part of the base type, in the part of the derived type, and in both
        animals[0].Name = "D";
        ((Dog)animals[0]).Tricks = 11;
        animals[1].Name = "C1";
        ((Cat)animals[1]).Lives = 8;
        animals[2].Name = "ABC";
        animals[3].Name = "C";
        ((Cat)animals[3]).Lives = -10;
        animals[4].Name = "DOGS";
        ((Dog)animals[4]).Tricks = 1;

        await SaveAsync(context, async);

        await AssertAnimalsAsync("Dog D 101 11 31", "Cat C1 102 8 18", "Animal ABC 103", "Cat C 104 -10 0", "Dog DOGS 105 1 21", "Animal  0");

        context.RemoveRange(animals[0], animals[2], animals[3]);
        animals[1].Name = "last";
        ((Cat)animals[1]).Lives = 1;
        await SaveAsync(context, async);
        animals = [animals[1], animals[4], animals[5]];
        await AssertAnimalsAsync("Cat last 202 1 11", "Dog DOGS 105 1 21", "Animal  0");
        await AssertTrackedAsStoredAsync(context, 3);

        async Task AssertAnimalsAsync(params string[] expected)
        {
            Assert.Equal(expected, animals.Select(DescribeAnimal));
            using var other = factory.CreateDbContext();
            var stored = await other.Set<Animal>().ToListAsync();
            Assert.Equal(animals.Length, stored.Count);
            Assert.Equal(expected, animals.Select(a => DescribeAnimal(stored.Single(s => s.Id == a.Id))));
        }
    }

    private static string DescribeAnimal(Animal animal)
        => $"{animal.GetType().Name} {animal.Name} {animal.Revision}"
            + animal switch
            {
                Cat cat => $" {cat.Lives} {cat.Purrs}",
                Dog dog => $" {dog.Tricks} {dog.Barks}",
                _ => ""
            };

    // Both types have a property 'Size', in columns and parameters of their own
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Save_rows_of_TPH_types_with_a_property_of_the_same_name(bool async)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#662", "An item with the same key has already been added. Key: Size", () => SaveContainersAsync(async));

    private async Task SaveContainersAsync(bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Box>().Property(e => e.Size).HasColumnName("BoxSize");
                b.Entity<Bag>().Property(e => e.Size).HasColumnName("BagSize");
                b.Entity<Container>(
                    e =>
                    {
                        e.ToTable("Containers");
                        e.InsertUsingStoredProcedure(
                            "Container_Insert", p => p
                                .HasParameter(a => a.Id, x => x.IsOutput())
                                .HasParameter("Discriminator")
                                .HasParameter((Box x) => x.Size, x => x.HasName("BoxSize"))
                                .HasParameter((Bag x) => x.Size, x => x.HasName("BagSize")));
                    });
            },
            """
            CREATE PROCEDURE Container_Insert(@Id int OUT, @Discriminator nvarchar(max), @BoxSize int, @BagSize int) AS
            BEGIN
                INSERT INTO [Containers] ([Discriminator], [BoxSize], [BagSize]) VALUES (@Discriminator, @BoxSize, @BagSize);
                SET @Id = SCOPE_IDENTITY();
            END
            """);

        using var context = factory.CreateDbContext();
        context.AddRange(new Box { Size = 1 }, new Bag { Size = 2 }, new Box { Size = 3 });
        Assert.Equal(3, await SaveAsync(context, async));

        Assert.Equal(
            ["Bag  2", "Box 1 ", "Box 3 "],
            await QueryAsync(
                factory, "SELECT CONCAT([Discriminator], ' ', [BoxSize], ' ', [BagSize]) AS [Value] FROM [Containers] ORDER BY [Value]"));
        await AssertTrackedAsStoredAsync(context, 3);
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Owned_collection_and_its_owners_with_outputs(bool async)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Order>(
                e =>
                {
                    e.ToTable("Orders");
                    e.InsertUsingStoredProcedure(
                        "Order_Insert", p => p.HasParameter(o => o.Id, x => x.IsOutput()).HasParameter(o => o.Name));
                    e.OwnsMany(
                        o => o.Lines, l =>
                        {
                            l.ToTable("Lines");
                            l.WithOwner().HasForeignKey("OrderId");
                            l.HasKey("OrderId", "Id");
                            l.Property(x => x.Id).ValueGeneratedOnAdd().UseIdentityColumn();
                            l.Property(x => x.Total).ValueGeneratedOnAddOrUpdate();
                            l.InsertUsingStoredProcedure(
                                "Line_Insert", p => p
                                    .HasParameter(x => x.Total, x => x.IsOutput())
                                    .HasParameter("OrderId")
                                    .HasParameter(x => x.Id, x => x.IsOutput())
                                    .HasParameter(x => x.Count));
                            l.UpdateUsingStoredProcedure(
                                "Line_Update", p => p
                                    .HasOriginalValueParameter("OrderId")
                                    .HasOriginalValueParameter(x => x.Id)
                                    .HasParameter(x => x.Count)
                                    .HasParameter(x => x.Total, x => x.IsOutput())
                                    .HasRowsAffectedReturnValue());
                            l.DeleteUsingStoredProcedure(
                                "Line_Delete", p => p
                                    .HasOriginalValueParameter(x => x.Id)
                                    .HasOriginalValueParameter("OrderId")
                                    .HasRowsAffectedParameter());
                        });
                }),
            """
            CREATE PROCEDURE Order_Insert(@Id int OUT, @Name nvarchar(max)) AS
            BEGIN
                INSERT INTO [Orders] ([Name]) VALUES (@Name);
                SET @Id = SCOPE_IDENTITY();
            END
            GO
            CREATE PROCEDURE Line_Insert(@Total int OUT, @OrderId int, @Id int OUT, @Count int) AS
            BEGIN
                SET @Total = 3 * @Count;
                INSERT INTO [Lines] ([OrderId], [Count], [Total]) VALUES (@OrderId, @Count, @Total);
                SET @Id = SCOPE_IDENTITY();
            END
            GO
            CREATE PROCEDURE Line_Update(@OrderId int, @Id int, @Count int, @Total int OUT) AS
            BEGIN
                UPDATE [Lines] SET [Count] = @Count, @Total = [Total] = 4 * @Count WHERE [OrderId] = @OrderId AND [Id] = @Id;
                RETURN @@ROWCOUNT;
            END
            GO
            CREATE PROCEDURE Line_Delete(@Id int, @OrderId int, @RowsAffected int OUT) AS
            BEGIN
                DELETE FROM [Lines] WHERE [OrderId] = @OrderId AND [Id] = @Id;
                SET @RowsAffected = @@ROWCOUNT;
            END
            """);

        using var context = factory.CreateDbContext();
        var orders = new[]
        {
            new Order { Name = "a", Lines = { new Line { Count = 1 }, new Line { Count = 2 } } },
            new Order { Name = "b" },
            new Order { Name = "c", Lines = { new Line { Count = 3 }, new Line { Count = 0 }, new Line { Count = 5 } } }
        };
        context.AddRange(orders.AsEnumerable());

        Assert.Equal(8, await SaveAsync(context, async));
        await AssertLinesAsync("a 1 3", "a 2 6", "c 0 0", "c 3 9", "c 5 15");

        orders[0].Lines[0].Count = 10;
        orders[0].Lines.RemoveAt(1);
        orders[1].Lines.Add(new Line { Count = 6 });
        orders[2].Lines[2].Count = 50;
        orders[2].Lines[1] = new Line { Count = 7 };

        Assert.Equal(6, await SaveAsync(context, async));
        await AssertLinesAsync("a 10 40", "b 6 18", "c 3 9", "c 50 200", "c 7 21");
        await AssertTrackedAsStoredAsync(context, 8);

        async Task AssertLinesAsync(params string[] expected)
        {
            Assert.Equal(
                expected, orders.SelectMany(o => o.Lines.Select(l => $"{o.Name} {l.Count} {l.Total}")).Order(StringComparer.Ordinal));
            using var other = factory.CreateDbContext();
            var stored = await other.Set<Order>().ToListAsync();
            Assert.Equal(
                orders.SelectMany(o => o.Lines.Select(l => $"{o.Name} {l.Id} {l.Count} {l.Total}")).Order(StringComparer.Ordinal),
                stored.SelectMany(o => o.Lines.Select(l => $"{o.Name} {l.Id} {l.Count} {l.Total}")).Order(StringComparer.Ordinal));
        }
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Join_entities_with_an_output_parameter(bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Tag>().ToTable("Tags");
                b.Entity<Post>(
                    e =>
                    {
                        e.ToTable("Posts");
                        e.HasMany(p => p.Tags).WithMany(t => t.Posts).UsingEntity<PostTag>(
                            r => r.HasOne<Tag>().WithMany().HasForeignKey(j => j.TagId),
                            l => l.HasOne<Post>().WithMany().HasForeignKey(j => j.PostId),
                            j =>
                            {
                                j.ToTable("PostTags");
                                j.Property(x => x.Weight).ValueGeneratedOnAdd().Metadata
                                    .SetValueGenerationStrategy(SqlServerValueGenerationStrategy.None);
                                j.InsertUsingStoredProcedure(
                                    "PostTag_Insert", p => p
                                        .HasParameter(x => x.TagId)
                                        .HasParameter(x => x.Weight, x => x.IsInputOutput())
                                        .HasParameter(x => x.PostId));
                                j.DeleteUsingStoredProcedure(
                                    "PostTag_Delete", p => p
                                        .HasOriginalValueParameter(x => x.TagId)
                                        .HasOriginalValueParameter(x => x.PostId)
                                        .HasRowsAffectedReturnValue());
                            });
                    });
            },
            """
            CREATE PROCEDURE PostTag_Insert(@TagId int, @Weight int OUT, @PostId int) AS
            BEGIN
                SET @Weight = COALESCE(@Weight, 100 * @PostId + @TagId);
                INSERT INTO [PostTags] ([TagId], [PostId], [Weight]) VALUES (@TagId, @PostId, @Weight);
            END
            GO
            CREATE PROCEDURE PostTag_Delete(@TagId int, @PostId int) AS
            BEGIN
                DELETE FROM [PostTags] WHERE [TagId] = @TagId AND [PostId] = @PostId;
                RETURN @@ROWCOUNT;
            END
            """);

        using var context = factory.CreateDbContext();
        var tags = Enumerable.Range(0, 3).Select(_ => new Tag()).ToList();
        var posts = new[] { new Post { Tags = { tags[0], tags[2] } }, new Post { Tags = { tags[1], tags[2] } } };
        context.AddRange(posts.AsEnumerable());

        Assert.Equal(9, await SaveAsync(context, async));
        await AssertWeightsAsync(null);

        posts[0].Tags.Remove(tags[0]);
        posts[0].Tags.Add(tags[1]);
        posts[1].Tags.Add(tags[0]);
        context.ChangeTracker.DetectChanges();
        context.ChangeTracker.Entries<PostTag>().Single(e => e.State == EntityState.Added && e.Entity.PostId == posts[1].Id).Entity.Weight = 7;

        Assert.Equal(3, await SaveAsync(context, async));
        await AssertWeightsAsync((posts[1].Id, tags[0].Id));
        await AssertTrackedAsStoredAsync(context, 10);

        async Task AssertWeightsAsync((int Post, int Tag)? own)
        {
            var joins = context.ChangeTracker.Entries<PostTag>().Select(e => e.Entity).ToList();
            Assert.Equal(posts.Sum(p => p.Tags.Count), joins.Count);
            Assert.All(joins, j => Assert.Equal((j.PostId, j.TagId) == own ? 7 : (100 * j.PostId) + j.TagId, j.Weight));
            Assert.Equal(
                posts.SelectMany(p => p.Tags.Select(t => $"{p.Id} {t.Id} {((p.Id, t.Id) == own ? 7 : (100 * p.Id) + t.Id)}")).Order(),
                await QueryAsync(factory, "SELECT CONCAT([PostId], ' ', [TagId], ' ', [Weight]) AS [Value] FROM [PostTags] ORDER BY [Value]"));
        }
    }

    // Without procedures, this is an update of the row
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public virtual async Task Replace_a_row_by_one_with_the_same_key(bool procedures, bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Label>(
                    e =>
                    {
                        e.ToTable("Labels");
                        e.Property(l => l.Id).ValueGeneratedNever();
                        if (procedures)
                        {
                            e.InsertUsingStoredProcedure(
                                "Label_Insert", p => p
                                    .HasParameter(l => l.Id).HasParameter(l => l.Name).HasParameter(l => l.Text).HasParameter(l => l.Rank));
                            e.UpdateUsingStoredProcedure(
                                "Label_Update", p => p
                                    .HasOriginalValueParameter(l => l.Id).HasParameter(l => l.Name).HasParameter(l => l.Text)
                                    .HasParameter(l => l.Rank));
                            e.DeleteUsingStoredProcedure("Label_Delete", p => p.HasOriginalValueParameter(l => l.Id));
                        }
                    });
            },
            """
            CREATE PROCEDURE Label_Insert(@Id int, @Name nvarchar(max), @Text nvarchar(max), @Rank int) AS
                INSERT INTO [Labels] ([Id], [Name], [Text], [Rank]) VALUES (@Id, @Name, @Text, @Rank);
            GO
            CREATE PROCEDURE Label_Update(@Id int, @Name nvarchar(max), @Text nvarchar(max), @Rank int) AS
                UPDATE [Labels] SET [Name] = @Name, [Text] = @Text, [Rank] = @Rank WHERE [Id] = @Id;
            GO
            CREATE PROCEDURE Label_Delete(@Id int) AS DELETE FROM [Labels] WHERE [Id] = @Id;
            """);

        using var context = factory.CreateDbContext();
        var label = new Label { Id = 3, Name = "old", Text = "old", Rank = 1 };
        context.AddRange(label, new Label { Id = 4, Name = "other" });
        Assert.Equal(2, await SaveAsync(context, async));

        context.Remove(label);
        context.Add(new Label { Id = 3, Name = "new", Rank = 2 });

        if (procedures)
        {
            // A check in debug builds
            await KnownFailure.Run(
                "dotnet/efcore#34274", "Multiple entries/shared identity not supported with stored procedures", ReplaceAsync);
        }
        else
        {
            await ReplaceAsync();
        }

        async Task ReplaceAsync()
        {
            await SaveStepAsync(context, async, "Replacing");

            Assert.Equal(
                ["3 new  2", "4 other  0"],
                await QueryAsync(
                    factory, "SELECT CONCAT([Id], ' ', [Name], ' ', [Text], ' ', [Rank]) AS [Value] FROM [Labels] ORDER BY [Id]"));
            await AssertTrackedAsStoredAsync(context, 2);
        }
    }

    // A value that isn't loaded can't be sent, and the procedure gets its arguments by position. The value in the database must stay.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public virtual async Task Update_an_entity_with_a_property_that_is_not_loaded(bool procedures, bool async)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Label>(
                e =>
                {
                    e.ToTable("Labels");
                    e.Property(l => l.Text).Metadata.IsAutoLoaded = false;
                    if (procedures)
                    {
                        e.UpdateUsingStoredProcedure(
                            "Label_Update", p => p
                                .HasOriginalValueParameter(l => l.Id)
                                .HasParameter(l => l.Text)
                                .HasParameter(l => l.Name)
                                .HasParameter(l => l.Rank));
                    }
                }),
            """
            CREATE PROCEDURE Label_Update(@Id int, @Text nvarchar(max), @Name nvarchar(max), @Rank int = 99) AS
                UPDATE [Labels] SET [Name] = @Name, [Text] = @Text, [Rank] = @Rank WHERE [Id] = @Id;
            """);

        using (var context = factory.CreateDbContext())
        {
            context.AddRange(new Label { Name = "1", Text = "text1", Rank = 1 }, new Label { Name = "2", Text = "text2", Rank = 2 });
            await SaveAsync(context, async);
        }

        using (var context = factory.CreateDbContext())
        {
            foreach (var label in await context.Set<Label>().ToListAsync())
            {
                Assert.Null(label.Text);
                label.Name += "+";
            }

            await SaveAsync(context, async);
        }

        if (procedures)
        {
            await KnownFailure.Run("prolepsis-dotnet/efcore#319", "Actual:   \"1 1+ 99", CheckAsync);
        }
        else
        {
            await CheckAsync();
        }

        async Task CheckAsync()
            => Assert.Equal(
                "1+ text1 1, 2+ text2 2",
                string.Join(
                    ", ",
                    await QueryAsync(factory, "SELECT CONCAT([Name], ' ', [Text], ' ', [Rank]) AS [Value] FROM [Labels] ORDER BY [Id]")));
    }

    // The first call has already returned a key when the second one fails
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Save_again_after_the_second_call_failed(bool async)
    {
        var factory = await CreateNodesFactoryAsync();

        using var context = factory.CreateDbContext();
        var nodes = new[] { "a", "fail", "c" }.Select(n => new Node { Name = n, Children = { new Node { Name = n + "1" } } }).ToList();
        context.AddRange(nodes);

        var exception = await SaveFailsAsync<DbUpdateException>(context, async);

        Assert.Contains("This name fails", exception.InnerException!.Message);
        Assert.All(nodes, n => Assert.Equal((0, null, EntityState.Added), (n.Id, n.Children[0].ParentId, context.Entry(n).State)));
        await AssertNodesAsync(factory);

        nodes[1].Name = "b";

        Assert.Equal(6, await SaveAsync(context, async));
        await AssertNodesAsync(factory, "a ", "a1 a", "b ", "c ", "c1 c", "fail1 b");

        nodes[0].Name = "A";
        nodes[1].Name = "fail";
        nodes[2].Name = "C";
        await SaveFailsAsync<DbUpdateException>(context, async);
        await AssertNodesAsync(factory, "a ", "a1 a", "b ", "c ", "c1 c", "fail1 b");

        nodes[1].Name = "B";
        Assert.Equal(3, await SaveAsync(context, async));
        await AssertNodesAsync(factory, "A ", "a1 A", "B ", "C ", "c1 C", "fail1 B");
        await AssertTrackedAsStoredAsync(context, 6);
    }

    // An application can decide that a missing row is no error. The other rows are saved, and get their values.
    [Theory]
    [InlineData("parameter first", false)]
    [InlineData("parameter first", true)]
    [InlineData("return value", false)]
    [InlineData("result column", true)]
    public virtual async Task Ignore_the_missing_row_of_one_call_with_outputs(string affected, bool async)
    {
        var factory = await CreateDocumentsFactoryAsync(
            twoParameters: false, affected, b => b.AddInterceptors(new IgnoreConcurrencyInterceptor()));

        using var context = factory.CreateDbContext();
        var documents = Enumerable.Range(1, 3).Select(i => new Document { Title = $"d{i}" }).ToList();
        context.AddRange(documents);
        await SaveAsync(context, async);

        using (var other = factory.CreateDbContext())
        {
            await other.Database.ExecuteSqlAsync($"DELETE FROM [Documents] WHERE [Id] = {documents[1].Id}");
        }

        documents.ForEach(d => d.Title += "+");

        await SaveStepAsync(context, async, "Saving");

        Assert.Equal(["d1+", "d3+"], await QueryAsync(factory, "SELECT [Title] AS [Value] FROM [Documents] ORDER BY [Id]"));

        // The next save of the other rows has the right tokens
        context.Entry(documents[1]).State = EntityState.Detached;
        documents.RemoveAt(1);
        documents.ForEach(d => d.Title += "+");
        Assert.Equal(2, await SaveAsync(context, async));
        Assert.Equal(["d1++", "d3++"], await QueryAsync(factory, "SELECT [Title] AS [Value] FROM [Documents] ORDER BY [Id]"));
        await AssertTrackedAsStoredAsync(context, 2);
    }

    // The token of the delete is an input/output parameter: there is nothing to give a value to
    [Theory]
    [InlineData("parameter first", false)]
    [InlineData("parameter last", true)]
    [InlineData("return value", false)]
    [InlineData("return value", true)]
    [InlineData("result column", false)]
    public virtual async Task Remove_rows_with_an_input_output_token(string affected, bool async)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Document>(
                e =>
                {
                    e.ToTable("Documents");
                    e.Property(d => d.Version).IsRowVersion();
                    e.DeleteUsingStoredProcedure(
                        "Document_Delete", p =>
                        {
                            if (affected == "parameter first")
                            {
                                p.HasRowsAffectedParameter();
                            }

                            p.HasOriginalValueParameter(d => d.Version, x => x.IsInputOutput()).HasOriginalValueParameter(d => d.Id);
                            if (affected != "parameter first")
                            {
                                AddRowsAffected(p, affected);
                            }
                        });
                }),
            $"""
            CREATE PROCEDURE Document_Delete({(affected == "parameter first" ? "@RowsAffected int OUT, " : "")}@Version binary(8) OUT,
                @Id int{(affected == "parameter last" ? ", @RowsAffected int OUT" : "")}) AS
            BEGIN
                DELETE FROM [Documents] WHERE [Id] = @Id AND [Version] = @Version;
                {RowsAffectedStatement(affected)}
            END
            """);

        using var context = factory.CreateDbContext();
        var documents = Enumerable.Range(1, 4).Select(i => new Document { Title = $"d{i}" }).ToList();
        context.AddRange(documents);
        await SaveAsync(context, async);

        using (var other = factory.CreateDbContext())
        {
            await other.Database.ExecuteSqlAsync($"UPDATE [Documents] SET [Title] = 'other' WHERE [Id] = {documents[1].Id}");
        }

        context.RemoveRange(documents[0], documents[1], documents[2]);

        if (affected == "result column")
        {
            await KnownFailure.Run("prolepsis-dotnet/efcore#658", NoConcurrencyException, CheckAsync);
        }
        else
        {
            await CheckAsync();
        }

        async Task CheckAsync()
        {
            var entry = await RemovingFailsAsync(context, async);
            Assert.Same(documents[1], entry.Entity);
            Assert.Equal(["d1", "other", "d3", "d4"], await QueryAsync(factory, "SELECT [Title] AS [Value] FROM [Documents] ORDER BY [Id]"));

            entry.OriginalValues.SetValues((await entry.GetDatabaseValuesAsync())!);
            context.Add(new Document { Title = "new" });

            Assert.Equal(4, await SaveAsync(context, async));
            Assert.Equal(["d4", "new"], await QueryAsync(factory, "SELECT [Title] AS [Value] FROM [Documents] ORDER BY [Id]"));
            await AssertTrackedAsStoredAsync(context, 2);
        }
    }

    // The procedure can't get the value. The save can be refused, or give the entity the value of the row, but the two must not differ.
    [Theory]
    [InlineData("key", false)]
    [InlineData("key", true)]
    [InlineData("insert", false)]
    [InlineData("update", false)]
    public virtual async Task Set_a_value_that_only_has_an_output_parameter(string property, bool async)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Label>(
                e =>
                {
                    e.ToTable("Labels");
                    var rank = e.Property(l => l.Rank).Metadata;
                    rank.ValueGenerated = ValueGenerated.OnAddOrUpdate;
                    rank.SetBeforeSaveBehavior(PropertySaveBehavior.Save);
                    rank.SetAfterSaveBehavior(PropertySaveBehavior.Save);
                    e.InsertUsingStoredProcedure(
                        "Label_Insert", p => p
                            .HasParameter(l => l.Id, x => x.IsOutput())
                            .HasParameter(l => l.Name)
                            .HasParameter(l => l.Text)
                            .HasParameter(l => l.Rank, x => x.IsOutput()));
                    e.UpdateUsingStoredProcedure(
                        "Label_Update", p => p
                            .HasOriginalValueParameter(l => l.Id)
                            .HasParameter(l => l.Rank, x => x.IsOutput())
                            .HasParameter(l => l.Name)
                            .HasParameter(l => l.Text));
                }),
            """
            CREATE PROCEDURE Label_Insert(@Id int OUT, @Name nvarchar(max), @Text nvarchar(max), @Rank int OUT) AS
            BEGIN
                SET @Rank = 100 + LEN(@Name);
                INSERT INTO [Labels] ([Name], [Text], [Rank]) VALUES (@Name, @Text, @Rank);
                SET @Id = SCOPE_IDENTITY();
            END
            GO
            CREATE PROCEDURE Label_Update(@Id int, @Rank int OUT, @Name nvarchar(max), @Text nvarchar(max)) AS
            BEGIN
                SET @Rank = 200 + LEN(@Name);
                UPDATE [Labels] SET [Name] = @Name, [Text] = @Text, [Rank] = @Rank WHERE [Id] = @Id;
            END
            """);

        using var context = factory.CreateDbContext();
        var labels = new[] { new Label { Name = "a" }, new Label { Name = "bb" }, new Label { Name = "ccc" } };
        if (property == "key")
        {
            labels[1].Id = 50;
        }
        else if (property == "insert")
        {
            labels[1].Rank = 5;
        }

        context.AddRange(labels.AsEnumerable());

        try
        {
            await SaveAsync(context, async);
        }
        catch (Exception e) when (property != "update" && e is DbUpdateException or InvalidOperationException)
        {
            return;
        }

        if (property == "update")
        {
            Assert.Equal([101, 102, 103], labels.Select(l => l.Rank));
            labels[0].Name = "aaaa";
            labels[1].Rank = 5;

            try
            {
                await SaveAsync(context, async);
            }
            catch (Exception e) when (e is DbUpdateException or InvalidOperationException)
            {
                return;
            }
        }

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#664", property switch
            {
                "key" => "Stored: 1 a 101, 3 bb 102, 2 ccc 103. Tracked: 1 a 101, 50 bb 102, 2 ccc 103.",
                "insert" => "Stored: 1 a 101, 2 bb 102, 3 ccc 103. Tracked: 1 a 101, 2 bb 5, 3 ccc 103.",
                _ => "Stored: 1 aaaa 204, 2 bb 202, 3 ccc 103. Tracked: 1 aaaa 204, 2 bb 5, 3 ccc 103."
            }, async () =>
            {
                var stored = string.Join(
                    ", ",
                    await QueryAsync(factory, "SELECT CONCAT([Id], ' ', [Name], ' ', [Rank]) AS [Value] FROM [Labels] ORDER BY [Name]"));
                var tracked = string.Join(", ", labels.Select(l => $"{l.Id} {l.Name} {l.Rank}"));
                Assert.True(stored == tracked, $"Stored: {stored}. Tracked: {tracked}.");
                await AssertTrackedAsStoredAsync(context, 3);
            });
    }

    // The second call doesn't say how many rows it changed
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task A_call_that_does_not_set_its_rows_affected_parameter(bool async)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Label>(
                e =>
                {
                    e.ToTable("Labels");
                    e.UpdateUsingStoredProcedure(
                        "Label_Update", p => p
                            .HasOriginalValueParameter(l => l.Id).HasParameter(l => l.Name).HasRowsAffectedParameter()
                            .HasParameter(l => l.Text).HasParameter(l => l.Rank));
                }),
            """
            CREATE PROCEDURE Label_Update(@Id int, @Name nvarchar(max), @RowsAffected int OUT, @Text nvarchar(max), @Rank int) AS
            BEGIN
                UPDATE [Labels] SET [Name] = @Name, [Text] = @Text, [Rank] = @Rank WHERE [Id] = @Id;
                IF @Name <> N'silent' SET @RowsAffected = 1;
            END
            """);

        using var context = factory.CreateDbContext();
        var labels = new[] { new Label { Name = "a" }, new Label { Name = "b" }, new Label { Name = "c" } };
        context.AddRange(labels.AsEnumerable());
        await SaveAsync(context, async);

        (labels[0].Name, labels[1].Name, labels[2].Name) = ("A", "silent", "C");

        var exception = await SaveFailsAsync<DbUpdateException>(context, async);

        Assert.IsType<InvalidOperationException>(exception.InnerException);
        Assert.Contains("Label_Update", exception.InnerException.Message);
        Assert.Same(labels[1], Assert.Single(exception.Entries).Entity);
        Assert.Equal(["a", "b", "c"], await QueryAsync(factory, "SELECT [Name] AS [Value] FROM [Labels] ORDER BY [Id]"));

        labels[1].Name = "B";
        Assert.Equal(3, await SaveAsync(context, async));
        Assert.Equal(["A", "B", "C"], await QueryAsync(factory, "SELECT [Name] AS [Value] FROM [Labels] ORDER BY [Id]"));
        await AssertTrackedAsStoredAsync(context, 3);
    }

    // The procedures have the same name and the outputs at other positions, and their calls are in one command
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Procedures_with_the_same_name_in_two_schemas(bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<EarlyNote>(
                    e =>
                    {
                        e.ToTable("A_Notes");
                        e.Property(n => n.Length).ValueGeneratedOnAdd().Metadata
                            .SetValueGenerationStrategy(SqlServerValueGenerationStrategy.None);
                        e.InsertUsingStoredProcedure(
                            "Note_Insert", "one", p => p
                                .HasParameter(n => n.Text)
                                .HasParameter(n => n.Length, x => x.IsOutput())
                                .HasParameter(n => n.Version)
                                .HasParameter(n => n.Id, x => x.IsOutput()));
                    });
                b.Entity<LateNote>(
                    e =>
                    {
                        e.ToTable("Z_Notes");
                        e.Property(n => n.Length).ValueGeneratedOnAdd().Metadata
                            .SetValueGenerationStrategy(SqlServerValueGenerationStrategy.None);
                        e.InsertUsingStoredProcedure(
                            "Note_Insert", "two", p => p
                                .HasParameter(n => n.Id, x => x.IsOutput())
                                .HasParameter(n => n.Version)
                                .HasParameter(n => n.Text)
                                .HasParameter(n => n.Length, x => x.IsOutput()));
                    });
            },
            """
            CREATE SCHEMA one;
            GO
            CREATE SCHEMA two;
            GO
            CREATE PROCEDURE one.Note_Insert(@Text nvarchar(max), @Length int OUT, @Version int, @Id int OUT) AS
            BEGIN
                SET @Length = LEN(@Text);
                INSERT INTO [A_Notes] ([Text], [Version], [Length]) VALUES (@Text, @Version, @Length);
                SET @Id = SCOPE_IDENTITY();
            END
            GO
            CREATE PROCEDURE two.Note_Insert(@Id int OUT, @Version int, @Text nvarchar(max), @Length int OUT) AS
            BEGIN
                SET @Length = 100 + LEN(@Text);
                INSERT INTO [Z_Notes] ([Text], [Version], [Length]) VALUES (@Text, @Version, @Length);
                SET @Id = SCOPE_IDENTITY();
            END
            """);

        using var context = factory.CreateDbContext();
        var late = new[] { new LateNote { Text = "l", Version = 1 }, new LateNote { Text = "ll", Version = 2 } };
        var early = new[] { new EarlyNote { Text = "eee", Version = 3 }, new EarlyNote { Text = "", Version = 4 } };
        context.AddRange(late.AsEnumerable());
        context.AddRange(early.AsEnumerable());

        Assert.Equal(4, await SaveAsync(context, async));

        Assert.Equal(["l 1 101", "ll 2 102"], late.Select(n => $"{n.Text} {n.Version} {n.Length}"));
        Assert.Equal(["eee 3 3", " 4 0"], early.Select(n => $"{n.Text} {n.Version} {n.Length}"));
        Assert.Equal(
            late.Select(n => $"{n.Id} {n.Text}"), await QueryAsync(factory, "SELECT CONCAT([Id], ' ', [Text]) AS [Value] FROM [Z_Notes]"));
        Assert.Equal(
            early.Select(n => $"{n.Id} {n.Text}"), await QueryAsync(factory, "SELECT CONCAT([Id], ' ', [Text]) AS [Value] FROM [A_Notes]"));
        await AssertTrackedAsStoredAsync(context, 4);
    }

    // The procedures have no parameters for the members of the complex property, so the model can't be right: it must be refused, or
    // the values must be saved
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Insert_an_entity_with_a_complex_property(bool async)
    {
        ContextFactory<DbContext> factory;
        try
        {
            factory = await CreateFactoryAsync(
                b => b.Entity<Parcel>(
                    e =>
                    {
                        e.ToTable("Parcels");
                        e.ComplexProperty(p => p.Size);
                        e.InsertUsingStoredProcedure(
                            "Parcel_Insert", p => p.HasParameter(x => x.Id, x => x.IsOutput()).HasParameter(x => x.Name));
                    }),
                """
                CREATE PROCEDURE Parcel_Insert(@Id int OUT, @Name nvarchar(max)) AS
                BEGIN
                    INSERT INTO [Parcels] ([Name], [Size_Width], [Size_Height]) VALUES (@Name, -1, -1);
                    SET @Id = SCOPE_IDENTITY();
                END
                """);
        }
        catch (InvalidOperationException)
        {
            return;
        }

        using var context = factory.CreateDbContext();
        context.AddRange(new Parcel { Name = "a", Size = new Size { Width = 1, Height = 2 } }, new Parcel { Name = "b" });

        // A check in debug builds
        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#663", "Multiple entries/shared identity not supported with stored procedures", async () =>
            {
                await SaveStepAsync(context, async, "Inserting");
                Assert.Equal(
                    ["a 1 2", "b 0 0"],
                    await QueryAsync(factory, "SELECT CONCAT([Name], ' ', [Size_Width], ' ', [Size_Height]) AS [Value] FROM [Parcels]"));
            });
    }

    public static IEnumerable<object[]> OutputTypes
        =>
        [
            ["string"], ["long string"], ["nvarchar(10)"], ["nchar(5)"], ["long varchar"], ["varchar(20)"], ["byte[]"], ["long byte[]"],
            ["varbinary(4)"], ["binary(4)"], ["bool"], ["byte"], ["short"], ["int"], ["long"], ["float"], ["double"], ["decimal"],
            ["decimal(12,5)"], ["money"], ["DateTime"], ["datetime2(3)"], ["datetime"], ["date"], ["DateOnly"], ["TimeOnly"], ["time(2)"],
            ["TimeSpan"], ["DateTimeOffset"], ["datetimeoffset(1)"], ["Guid"], ["enum"], ["enum as string"], ["char"], ["Uri"], ["sbyte"],
            ["ushort"], ["uint"], ["ulong"], ["int[]"], ["converted string"]
        ];

    [Theory, MemberData(nameof(OutputTypes))]
    public virtual Task Output_parameter_of_a_type_on_insert(string type)
        => RunTypeAsync(
            type switch
            {
                "long string" => (LengthIssue, "Row 2 got 4000 characters that end with x instead of 5001 characters that end with y"),
                "long varchar" => (LengthIssue, "Row 2 got 8000 characters that end with x instead of 9001 characters that end with y"),
                "long byte[]" => (LengthIssue, "Row 2 got 8000 bytes that end with 63 instead of 9000 bytes that end with 39"),
                "converted string" => (ConversionIssue, "Row 1 got \"<ab\" instead of \"ab\""),
                _ => FindConversionError(type)
            }, type, new InsertOutputs(this, nulls: false));

    // The value goes in as the original value, and another one comes back, which can be longer or shorter
    [Theory, MemberData(nameof(OutputTypes))]
    public virtual Task Input_output_parameter_of_a_type_on_update(string type)
        => RunTypeAsync(
            type switch
            {
                "long string" => (LengthIssue, "Row 1 got 4000 characters that end with x instead of 5001 characters that end with y"),
                "long varchar" => (LengthIssue, "Row 1 got 8000 characters that end with x instead of 9001 characters that end with y"),
                "long byte[]" => (LengthIssue, "Row 1 got 8000 bytes that end with 63 instead of 9000 bytes that end with 39"),
                "converted string" => (ConversionIssue, "Row 1 got \"<\" instead of \"\""),
                _ => FindConversionError(type)
            }, type, new UpdateInputOutputs(this, nulls: false));

    public static IEnumerable<object[]> NullTypes
        => [["string"], ["byte[]"], ["bool"], ["int"], ["decimal"], ["DateTime"], ["Guid"], ["enum"], ["Uri"]];

    // The first row has a value, so a type that is converted fails for that before it gets to the null
    [Theory, MemberData(nameof(NullTypes))]
    public virtual Task Null_in_an_output_parameter_on_insert(string type)
        => RunTypeAsync(
            FindConversionError(type) is { } conversion
                ? ($"{ConversionIssue}, {NullIssue}", conversion.Error)
                : (NullIssue, FindNullError(type)), type, new InsertOutputs(this, nulls: true));

    // Null goes in and a value comes back, and the other way around. The first row gets the null.
    [Theory, MemberData(nameof(NullTypes))]
    public virtual Task Null_in_an_input_output_parameter_on_update(string type)
        => RunTypeAsync(
            (FindConversionError(type) == null ? NullIssue : $"{NullIssue}, {ConversionIssue}", FindNullError(type)), type,
            new UpdateInputOutputs(this, nulls: true));

    private const string NullIssue = "prolepsis-dotnet/efcore#659";
    private const string ConversionIssue = "prolepsis-dotnet/efcore#660";
    private const string LengthIssue = "prolepsis-dotnet/efcore#661";

    private static Task RunTypeAsync((string Issue, string Error)? failure, string type, ITypeTest test)
        => failure is { } known
            ? KnownFailure.Run(known.Issue, known.Error, () => WithTypeAsync(type, test))
            : WithTypeAsync(type, test);

    // The value of the output parameter isn't converted
    private static (string Issue, string Error)? FindConversionError(string type)
        => FindConversion(type) is var (from, to) ? (ConversionIssue, CastError(from, to)) : null;

    private static (string From, Type To)? FindConversion(string type)
        => type switch
        {
            "enum" => ("System.Int32", typeof(Color?)),
            "enum as string" => ("System.String", typeof(Color?)),
            "char" => ("System.String", typeof(char?)),
            "Uri" => ("System.String", typeof(Uri)),
            "sbyte" => ("System.Int16", typeof(sbyte?)),
            "ushort" => ("System.Int32", typeof(ushort?)),
            "uint" => ("System.Int64", typeof(uint?)),
            "ulong" => ("System.Decimal", typeof(ulong?)),
            "int[]" => ("System.String", typeof(IEnumerable<int>)),
            "DateOnly" => ("System.DateTime", typeof(DateOnly?)),
            "TimeOnly" or "time(2)" => ("System.TimeSpan", typeof(TimeOnly?)),
            _ => null
        };

    private static string FindNullError(string type)
        => CastError(
            "System.DBNull", type switch
            {
                "string" => typeof(string),
                "byte[]" => typeof(byte[]),
                "bool" => typeof(bool?),
                "int" => typeof(int?),
                "decimal" => typeof(decimal?),
                "DateTime" => typeof(DateTime?),
                "Guid" => typeof(Guid?),
                "enum" => typeof(Color?),
                "Uri" => typeof(Uri),
                _ => throw new ArgumentException(type)
            });

    private static string CastError(string from, Type to)
        => $"Unable to cast object of type '{from}' to type '{to}'.";

    private static Task WithTypeAsync(string type, ITypeTest test)
        => type switch
        {
            "string" => test.RunAsync<string?>("nvarchar(max)", "a", ""),
            "long string" => test.RunAsync<string?>("nvarchar(max)", "a", new string('x', 5000) + "y"),
            "nvarchar(10)" => test.RunAsync<string?>("nvarchar(10)", "0123456789", "b "),
            "nchar(5)" => test.RunAsync<string?>("nchar(5)", "abcde", "x    "),
            "long varchar" => test.RunAsync<string?>("varchar(max)", "a", new string('x', 9000) + "y"),
            "varchar(20)" => test.RunAsync<string?>("varchar(20)", "a", "01234567890123456789"),
            "byte[]" => test.RunAsync<byte[]?>("varbinary(max)", [1, 0], []),
            "long byte[]" => test.RunAsync<byte[]?>("varbinary(max)", [1], [.. Enumerable.Range(0, 9000).Select(i => (byte)i)]),
            "varbinary(4)" => test.RunAsync<byte[]?>("varbinary(4)", [1], [1, 2, 3, 0]),
            "binary(4)" => test.RunAsync<byte[]?>("binary(4)", [4, 3, 2, 1], [1, 0, 0, 0]),
            "bool" => test.RunAsync<bool?>("bit", true, false),
            "byte" => test.RunAsync<byte?>("tinyint", 255, 0),
            "short" => test.RunAsync<short?>("smallint", -7, 0),
            "int" => test.RunAsync<int?>("int", -7, 0),
            "long" => test.RunAsync<long?>("bigint", long.MinValue, 0),
            "float" => test.RunAsync<float?>("real", 1.25f, 0),
            "double" => test.RunAsync<double?>("float", 1.1, 0),
            "decimal" => test.RunAsync<decimal?>("decimal(18,2)", 1234567.89m, 0),
            "decimal(12,5)" => test.RunAsync<decimal?>("decimal(12,5)", 1.23456m, -1234567.00001m),
            "money" => test.RunAsync<decimal?>("money", 1.2345m, 0),
            "DateTime" => test.RunAsync<DateTime?>("datetime2", new DateTime(2020, 2, 29, 23, 59, 59, 999).AddTicks(1234), default(DateTime)),
            "datetime2(3)" => test.RunAsync<DateTime?>("datetime2(3)", new DateTime(2020, 2, 29, 23, 59, 59, 999), default(DateTime)),
            "datetime" => test.RunAsync<DateTime?>("datetime", new DateTime(2020, 2, 29, 23, 59, 59, 997), new DateTime(1900, 1, 1)),
            "date" => test.RunAsync<DateTime?>("date", new DateTime(2020, 2, 29), default(DateTime)),
            "DateOnly" => test.RunAsync<DateOnly?>("date", new DateOnly(2020, 2, 29), default(DateOnly)),
            "TimeOnly" => test.RunAsync<TimeOnly?>("time", new TimeOnly(23, 59, 59, 999), default(TimeOnly)),
            "time(2)" => test.RunAsync<TimeOnly?>("time(2)", new TimeOnly(23, 59, 59, 990), default(TimeOnly)),
            "TimeSpan" => test.RunAsync<TimeSpan?>("time", new TimeSpan(0, 23, 59, 59, 999), default(TimeSpan)),
            "DateTimeOffset" => test.RunAsync<DateTimeOffset?>(
                "datetimeoffset", new DateTimeOffset(2020, 2, 29, 23, 59, 59, 999, TimeSpan.FromHours(-8)), default(DateTimeOffset)),
            "datetimeoffset(1)" => test.RunAsync<DateTimeOffset?>(
                "datetimeoffset(1)", new DateTimeOffset(2020, 2, 29, 23, 59, 59, 900, TimeSpan.FromHours(5.5)), default(DateTimeOffset)),
            "Guid" => test.RunAsync<Guid?>("uniqueidentifier", new Guid("0a0b0c0d-1111-2222-3333-444455556666"), Guid.Empty),
            "enum" => test.RunAsync<Color?>("int", Color.Green, Color.Red),
            "enum as string" => test.RunAsync<Color?>("nvarchar(10)", Color.Green, Color.Red, p => p.HasConversion<string>()),
            "char" => test.RunAsync<char?>("nvarchar(1)", 'a', ' '),
            "Uri" => test.RunAsync<Uri?>("nvarchar(max)", new Uri("https://a.b/c"), new Uri("d", UriKind.Relative)),
            "sbyte" => test.RunAsync<sbyte?>("smallint", -128, 0),
            "ushort" => test.RunAsync<ushort?>("int", 65535, 0),
            "uint" => test.RunAsync<uint?>("bigint", uint.MaxValue, 0),
            "ulong" => test.RunAsync<ulong?>("decimal(20,0)", ulong.MaxValue, 0),
            "int[]" => test.RunAsync<int[]?>("nvarchar(max)", [1, 2], []),
            "converted string" => test.RunAsync<string?>("nvarchar(20)", "ab", "", p => p.HasConversion(v => "<" + v, v => v!.Substring(1))),
            _ => throw new ArgumentException(type)
        };

    private interface ITypeTest
    {
        Task RunAsync<T>(string columnType, T first, T second, Action<PropertyBuilder<T>>? configure = null);
    }

    private sealed class InsertOutputs(StoredProcedureSaveSqlServerTest test, bool nulls) : ITypeTest
    {
        public async Task RunAsync<T>(string columnType, T first, T second, Action<PropertyBuilder<T>>? configure = null)
        {
            var factory = await test.CreateFactoryAsync(
                b => b.Entity<Echo<T>>(
                    e =>
                    {
                        ConfigureEcho(e, columnType, configure);
                        e.InsertUsingStoredProcedure(
                            "Echo_Insert", p => p
                                .HasParameter(x => x.Returned, x => x.IsOutput())
                                .HasParameter(x => x.Sent)
                                .HasParameter(x => x.Id, x => x.IsOutput()));
                    }),
                $"""
                CREATE PROCEDURE Echo_Insert(@Returned {columnType} OUT, @Sent {columnType}, @Id int OUT) AS
                BEGIN
                    INSERT INTO [Echoes] ([Sent], [Returned]) VALUES (@Sent, @Sent);
                    SET @Id = SCOPE_IDENTITY();
                    SELECT @Returned = [Returned] FROM [Echoes] WHERE [Id] = @Id;
                END
                """);

            using var context = factory.CreateDbContext();
            T[] values = nulls ? [first, default!, second] : [first, second];
            var rows = values.Select(v => new Echo<T> { Sent = v }).ToArray();
            context.AddRange(rows.AsEnumerable());

            await SaveStepAsync(context, async: false, "Inserting");

            AssertReturned(values, rows);
            await AssertEchoesAsync(factory, values);
            await AssertTrackedAsStoredAsync(context, values.Length);
        }
    }

    private sealed class UpdateInputOutputs(StoredProcedureSaveSqlServerTest test, bool nulls) : ITypeTest
    {
        public async Task RunAsync<T>(string columnType, T first, T second, Action<PropertyBuilder<T>>? configure = null)
        {
            var factory = await test.CreateFactoryAsync(
                b => b.Entity<Echo<T>>(
                    e =>
                    {
                        ConfigureEcho(e, columnType, configure);
                        e.Property(x => x.Returned).Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Save);
                        e.UpdateUsingStoredProcedure(
                            "Echo_Update", p => p
                                .HasOriginalValueParameter(x => x.Returned, x => x.IsInputOutput())
                                .HasParameter(x => x.Sent)
                                .HasRowsAffectedParameter()
                                .HasOriginalValueParameter(x => x.Id));
                    }),
                $"""
                CREATE PROCEDURE Echo_Update(@Returned {columnType} OUT, @Sent {columnType}, @RowsAffected int OUT, @Id int) AS
                BEGIN
                    UPDATE [Echoes] SET [Sent] = @Sent, [Returned] = @Sent
                    WHERE [Id] = @Id AND ([Returned] = @Returned OR ([Returned] IS NULL AND @Returned IS NULL));
                    SET @RowsAffected = @@ROWCOUNT;
                    SELECT @Returned = [Returned] FROM [Echoes] WHERE [Id] = @Id;
                END
                """);

            using var context = factory.CreateDbContext();
            T[] values = nulls ? [first, default!, second] : [first, second];
            T[] others = nulls ? [default!, second, first] : [second, first];
            var rows = values.Select(v => new Echo<T> { Sent = v, Returned = v }).ToArray();
            context.AddRange(rows.AsEnumerable());
            await context.SaveChangesAsync();
            await AssertEchoesAsync(factory, values);

            Send(others);
            await SaveStepAsync(context, async: false, "Updating");

            AssertReturned(others, rows);
            await AssertEchoesAsync(factory, others);

            // The values that came back are the original values of the next save
            Send(values);
            await SaveStepAsync(context, async: false, "Updating again");

            AssertReturned(values, rows);
            await AssertEchoesAsync(factory, values);
            await AssertTrackedAsStoredAsync(context, values.Length);

            void Send(T[] sent)
            {
                for (var i = 0; i < sent.Length; i++)
                {
                    rows[i].Sent = sent[i];
                }
            }
        }
    }

    private static void ConfigureEcho<T>(EntityTypeBuilder<Echo<T>> builder, string columnType, Action<PropertyBuilder<T>>? configure)
    {
        builder.ToTable("Echoes");
        var properties = new[] { builder.Property(x => x.Sent), builder.Property(x => x.Returned) };
        foreach (var property in properties)
        {
            property.HasColumnType(columnType);
            configure?.Invoke(property);
        }

        properties[1].ValueGeneratedOnAddOrUpdate();
    }

    private static void AssertReturned<T>(T[] expected, Echo<T>[] rows)
    {
        for (var i = 0; i < rows.Length; i++)
        {
            Assert.True(
                Equals(DescribeValue(expected[i]), DescribeValue(rows[i].Returned)),
                $"Row {i + 1} got {DescribeValue(rows[i].Returned)} instead of {DescribeValue(expected[i])}");
        }
    }

    private static async Task AssertEchoesAsync<T>(ContextFactory<DbContext> factory, params T[] expected)
    {
        using var context = factory.CreateDbContext();
        var stored = await context.Set<Echo<T>>().OrderBy(e => e.Id).ToListAsync();
        Assert.Equal(expected.Select(e => DescribeValue(e)), stored.Select(e => DescribeValue(e.Sent)));
        Assert.Equal(expected.Select(e => DescribeValue(e)), stored.Select(e => DescribeValue(e.Returned)));
    }

    private static string DescribeValue(object? value)
        => value switch
        {
            string { Length: > 100 } text => $"{text.Length} characters that end with {text[^1]}",
            byte[] { Length: > 100 } bytes => $"{bytes.Length} bytes that end with {bytes[^1]}",
            int[] numbers => $"[{string.Join(", ", numbers)}]",
            decimal number => number.ToString("0.######", CultureInfo.InvariantCulture),
            DateTime time => time.ToString("O"),
            DateTimeOffset time => time.ToString("O"),
            TimeOnly time => time.ToString("O"),
            _ => Format(value)
        };

    private static string Describe(Item item)
        => $"{item.Name} {item.Amount} {item.Doubled} {item.Revision}";

    // The rows that the entities have the keys of, and no other ones
    private static async Task AssertItemsAsync(ContextFactory<DbContext> factory, List<Item> items)
        => Assert.Equal(
            items.OrderBy(i => i.Id).Select(i => $"{i.Id} {Describe(i)}"),
            await QueryAsync(
                factory,
                """
                SELECT CONCAT([Id], ' ', [Name], ' ', [Amount], ' ', [Doubled], ' ', [Revision]) AS [Value] FROM [Items] ORDER BY [Id]
                """));

    private static async Task AssertNodesAsync(ContextFactory<DbContext> factory, params string[] expected)
        => Assert.Equal(
            expected.Order(StringComparer.Ordinal),
            (await QueryAsync(
                factory,
                "SELECT CONCAT(n.[Name], ' ', p.[Name]) AS [Value] FROM [Nodes] n LEFT JOIN [Nodes] p ON p.[Id] = n.[ParentId]"))
            .Order(StringComparer.Ordinal));

    private static async Task<List<string>> QueryAsync(ContextFactory<DbContext> factory, string sql)
    {
        using var context = factory.CreateDbContext();
        return (await context.Database.SqlQueryRaw<Text>(sql).AsAsyncEnumerable().ToListAsync()).Select(t => t.Value).ToList();
    }

    private Task<ContextFactory<DbContext>> CreateItemsFactoryAsync(
        Func<RelationalOptionsExtension, RelationalOptionsExtension>? options = null)
        => CreateFactoryAsync(
            b => ConfigureItem(b, "Items"),
            ItemProcedures("Items"),
            options == null ? null : b => ConfigureRelational(b, options));

    private static void ConfigureItem(ModelBuilder builder, string table, bool insert = true, bool update = true, bool delete = true)
        => builder.Entity<Item>(
            e =>
            {
                e.ToTable(table);
                e.Property(i => i.Doubled).HasComputedColumnSql("2 * [Amount]", stored: true);
                e.Property(i => i.Revision).ValueGeneratedOnAddOrUpdate();
                if (insert)
                {
                    e.InsertUsingStoredProcedure(
                        "Item_Insert", p => p
                            .HasParameter(i => i.Doubled, x => x.IsOutput())
                            .HasParameter(i => i.Name)
                            .HasParameter(i => i.Id, x => x.IsOutput())
                            .HasParameter(i => i.Amount)
                            .HasParameter(i => i.Revision, x => x.IsOutput()));
                }

                if (update)
                {
                    e.UpdateUsingStoredProcedure(
                        "Item_Update", p => p
                            .HasParameter(i => i.Revision, x => x.IsOutput())
                            .HasOriginalValueParameter(i => i.Id)
                            .HasParameter(i => i.Doubled, x => x.IsOutput())
                            .HasParameter(i => i.Amount)
                            .HasParameter(i => i.Name));
                }

                if (delete)
                {
                    e.DeleteUsingStoredProcedure("Item_Delete", p => p.HasOriginalValueParameter(i => i.Id));
                }
            });

    private static string ItemProcedures(string table)
        => $"""
            CREATE PROCEDURE Item_Insert(@Doubled int OUT, @Name nvarchar(max), @Id int OUT, @Amount int, @Revision int OUT) AS
            BEGIN
                INSERT INTO [{table}] ([Name], [Amount], [Revision]) VALUES (@Name, @Amount, @Amount + 1);
                SET @Id = SCOPE_IDENTITY();
                SELECT @Doubled = [Doubled], @Revision = [Revision] FROM [{table}] WHERE [Id] = @Id;
            END
            GO
            CREATE PROCEDURE Item_Update(@Revision int OUT, @Id int, @Doubled int OUT, @Amount int, @Name nvarchar(max)) AS
            BEGIN
                UPDATE [{table}] SET [Name] = @Name, [Amount] = @Amount, [Revision] = @Amount + 2 WHERE [Id] = @Id;
                SELECT @Doubled = [Doubled], @Revision = [Revision] FROM [{table}] WHERE [Id] = @Id;
            END
            GO
            CREATE PROCEDURE Item_Delete(@Id int) AS DELETE FROM [{table}] WHERE [Id] = @Id;
            """;

    private static void AddRowsAffected<TEntity>(StoredProcedureBuilder<TEntity> procedure, string affected)
        where TEntity : class
    {
        switch (affected)
        {
            case "parameter" or "parameter first" or "parameter last":
                procedure.HasRowsAffectedParameter();
                break;
            case "return value":
                procedure.HasRowsAffectedReturnValue();
                break;
            case "result column":
                procedure.HasRowsAffectedResultColumn();
                break;
        }
    }

    private static string RowsAffectedDeclaration(string affected)
        => affected == "parameter" ? ", @RowsAffected int OUT" : "";

    private static string RowsAffectedStatement(string affected)
        => affected switch
        {
            "parameter" or "parameter first" or "parameter last" => "SET @RowsAffected = @@ROWCOUNT;",
            "return value" => "RETURN @@ROWCOUNT;",
            "result column" => "SELECT @@ROWCOUNT;",
            _ => ""
        };

    private Task<ContextFactory<DbContext>> CreateDocumentsFactoryAsync(
        bool twoParameters,
        string affected,
        Action<DbContextOptionsBuilder>? onConfiguring = null)
        => CreateFactoryAsync(
            b => b.Entity<Document>(
                e =>
                {
                    e.ToTable("Documents");
                    e.Property(d => d.Version).IsRowVersion();
                    e.InsertUsingStoredProcedure(
                        "Document_Insert", p => p
                            .HasParameter(d => d.Version, x => x.IsOutput())
                            .HasParameter(d => d.Title)
                            .HasParameter(d => d.Id, x => x.IsOutput()));
                    e.UpdateUsingStoredProcedure(
                        "Document_Update", p =>
                        {
                            if (affected == "parameter first")
                            {
                                p.HasRowsAffectedParameter();
                            }

                            p.HasOriginalValueParameter(d => d.Id);
                            if (twoParameters)
                            {
                                p.HasParameter(d => d.Version, x => x.IsOutput().HasName("NewVersion"))
                                    .HasOriginalValueParameter(d => d.Version, x => x.HasName("Version"));
                            }
                            else
                            {
                                p.HasOriginalValueParameter(d => d.Version, x => x.IsInputOutput());
                            }

                            p.HasParameter(d => d.Title);
                            if (affected != "parameter first")
                            {
                                AddRowsAffected(p, affected);
                            }
                        });
                    e.DeleteUsingStoredProcedure(
                        "Document_Delete", p =>
                        {
                            p.HasOriginalValueParameter(d => d.Version).HasOriginalValueParameter(d => d.Id);
                            AddRowsAffected(p, affected);
                        });
                }),
            $"""
            CREATE PROCEDURE Document_Insert(@Version binary(8) OUT, @Title nvarchar(max), @Id int OUT) AS
            BEGIN
                INSERT INTO [Documents] ([Title]) VALUES (@Title);
                SET @Id = SCOPE_IDENTITY();
                SELECT @Version = [Version] FROM [Documents] WHERE [Id] = @Id;
            END
            GO
            CREATE PROCEDURE Document_Update({(affected == "parameter first" ? "@RowsAffected int OUT, " : "")}@Id int,
                {(twoParameters ? "@NewVersion binary(8) OUT, @Version binary(8)" : "@Version binary(8) OUT")},
                @Title nvarchar(max){(affected == "parameter last" ? ", @RowsAffected int OUT" : "")}) AS
            BEGIN
                UPDATE [Documents] SET [Title] = @Title WHERE [Id] = @Id AND [Version] = @Version;
                DECLARE @Count int = @@ROWCOUNT;
                SELECT {(twoParameters ? "@NewVersion" : "@Version")} = [Version] FROM [Documents] WHERE [Id] = @Id;
                {RowsAffectedStatement(affected).Replace("@@ROWCOUNT", "@Count")}
            END
            GO
            CREATE PROCEDURE Document_Delete(@Version binary(8), @Id int{(affected.StartsWith("parameter", StringComparison.Ordinal) ? ", @RowsAffected int OUT" : "")}) AS
            BEGIN
                DELETE FROM [Documents] WHERE [Id] = @Id AND [Version] = @Version;
                {RowsAffectedStatement(affected)}
            END
            """,
            onConfiguring);

    private static void ConfigureNode(ModelBuilder builder)
        => builder.Entity<Node>(
            e =>
            {
                e.ToTable("Nodes");
                e.HasMany(n => n.Children).WithOne().HasForeignKey(n => n.ParentId);
            });

    private Task<ContextFactory<DbContext>> CreateNodesFactoryAsync()
        => CreateFactoryAsync(
            b =>
            {
                ConfigureNode(b);
                b.Entity<Node>(
                    e =>
                    {
                        e.InsertUsingStoredProcedure(
                            "Node_Insert", p => p
                                .HasParameter(n => n.ParentId)
                                .HasParameter(n => n.Id, x => x.IsOutput())
                                .HasParameter(n => n.Name));
                        e.UpdateUsingStoredProcedure(
                            "Node_Update", p => p
                                .HasParameter(n => n.Name)
                                .HasOriginalValueParameter(n => n.Id)
                                .HasParameter(n => n.ParentId)
                                .HasRowsAffectedParameter());
                        e.DeleteUsingStoredProcedure(
                            "Node_Delete", p => p.HasOriginalValueParameter(n => n.Id).HasRowsAffectedReturnValue());
                    });
            },
            """
            CREATE PROCEDURE Node_Insert(@ParentId int, @Id int OUT, @Name nvarchar(max)) AS
            BEGIN
                IF @Name = N'fail' THROW 50001, N'This name fails', 1;
                INSERT INTO [Nodes] ([Name], [ParentId]) VALUES (@Name, @ParentId);
                SET @Id = SCOPE_IDENTITY();
            END
            GO
            CREATE PROCEDURE Node_Update(@Name nvarchar(max), @Id int, @ParentId int, @RowsAffected int OUT) AS
            BEGIN
                IF @Name = N'fail' THROW 50001, N'This name fails', 1;
                UPDATE [Nodes] SET [Name] = @Name, [ParentId] = @ParentId WHERE [Id] = @Id;
                SET @RowsAffected = @@ROWCOUNT;
            END
            GO
            CREATE PROCEDURE Node_Delete(@Id int) AS
            BEGIN
                DELETE FROM [Nodes] WHERE [Id] = @Id;
                RETURN @@ROWCOUNT;
            END
            """);

    private static void ConfigureAnimals(ModelBuilder builder)
    {
        builder.Entity<Animal>().Property(a => a.Revision).ValueGeneratedOnAddOrUpdate();
        builder.Entity<Cat>().Property(a => a.Purrs).ValueGeneratedOnAddOrUpdate();
        builder.Entity<Dog>().Property(a => a.Barks).ValueGeneratedOnAddOrUpdate();
    }

    private Task<ContextFactory<DbContext>> CreateFactoryAsync(
        Action<ModelBuilder> onModelCreating,
        string procedures,
        Action<DbContextOptionsBuilder>? onConfiguring = null)
        => InitializeNonSharedTest<DbContext>(
            onModelCreating,
            onConfiguring: onConfiguring,
            seed: async context =>
            {
                foreach (var procedure in Regex.Split(procedures, @"^GO\r?$", RegexOptions.Multiline, TimeSpan.FromSeconds(10)))
                {
                    await context.Database.ExecuteSqlRawAsync(procedure);
                }
            });

    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqlServerTestStoreFactory.Instance;

    // Savepoints are not used with MARS, which the test store otherwise turns on at random
    protected override TestStore CreateTestStore()
        => SqlServerTestStore.Create(NonSharedStoreName, multipleActiveResultSets: false);

    private sealed class IgnoreConcurrencyInterceptor : SaveChangesInterceptor
    {
        public override InterceptionResult ThrowingConcurrencyException(ConcurrencyExceptionEventData eventData, InterceptionResult result)
            => InterceptionResult.Suppress();

        public override ValueTask<InterceptionResult> ThrowingConcurrencyExceptionAsync(
            ConcurrencyExceptionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
            => new(InterceptionResult.Suppress());
    }

    private class Text
    {
        public string Value { get; set; } = null!;
    }

    protected class Item
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int Amount { get; set; }
        public int Doubled { get; set; }
        public int Revision { get; set; }
    }

    protected class Label
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? Text { get; set; }
        public int Rank { get; set; }
    }

    protected class Document
    {
        public int Id { get; set; }
        public string? Title { get; set; }
        public byte[] Version { get; set; } = null!;
    }

    protected class EarlyNote
    {
        public int Id { get; set; }
        public string? Text { get; set; }
        public int Version { get; set; }
        public int? Length { get; set; }
    }

    protected class LateNote
    {
        public int Id { get; set; }
        public string? Text { get; set; }
        public int Version { get; set; }
        public int? Length { get; set; }
    }

    protected class Node
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int? ParentId { get; set; }
        public List<Node> Children { get; } = [];
    }

    protected class Shelf
    {
        public int Store { get; set; }
        public int Number { get; set; }
        public string? Title { get; set; }
        public List<Book> Books { get; } = [];
    }

    protected class Book
    {
        public int Id { get; set; }
        public int ShelfStore { get; set; }
        public int ShelfNumber { get; set; }
        public string? Title { get; set; }
    }

    protected class Animal
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int Revision { get; set; }
    }

    protected class Cat : Animal
    {
        public int Lives { get; set; }
        public int Purrs { get; set; }
    }

    protected class Dog : Animal
    {
        public int Tricks { get; set; }
        public int Barks { get; set; }
    }

    protected abstract class Container
    {
        public int Id { get; set; }
    }

    protected class Box : Container
    {
        public int Size { get; set; }
    }

    protected class Bag : Container
    {
        public int Size { get; set; }
    }

    protected class Order
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public List<Line> Lines { get; } = [];
    }

    protected class Line
    {
        public int Id { get; set; }
        public int Count { get; set; }
        public int Total { get; set; }
    }

    protected class Post
    {
        public int Id { get; set; }
        public List<Tag> Tags { get; } = [];
    }

    protected class Tag
    {
        public int Id { get; set; }
        public List<Post> Posts { get; } = [];
    }

    protected class PostTag
    {
        public int PostId { get; set; }
        public int TagId { get; set; }
        public int Weight { get; set; }
    }

    protected class Parcel
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public Size Size { get; set; } = new();
    }

    protected class Size
    {
        public int Width { get; set; }
        public int Height { get; set; }
    }

    protected class Echo<T>
    {
        public int Id { get; set; }
        public T Sent { get; set; } = default!;
        public T Returned { get; set; } = default!;
    }

    protected enum Color
    {
        Red,
        Green
    }
}
