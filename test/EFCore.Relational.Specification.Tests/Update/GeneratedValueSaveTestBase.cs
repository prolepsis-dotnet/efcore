// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// ReSharper disable MethodHasAsyncOverload

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Values that the database generates, and how they get back to the entities.
/// </summary>
public abstract class GeneratedValueSaveTestBase(NonSharedFixture fixture) : SavingTestBase(fixture)
{
    /// <summary>
    ///     A collation that isn't the default one of the database.
    /// </summary>
    protected abstract string OtherCollation { get; }

    public static IEnumerable<object[]> CollatedKeyData
        => from rows in new[] { 1, 3, 4, 5 }
           from collated in new[] { false, true }
           from async in new[] { false, true }
           select new object[] { rows, collated, async };

    [Theory, MemberData(nameof(CollatedKeyData))]
    public virtual async Task Insert_rows_with_a_string_key_into_a_table_with_a_trigger(int rows, bool collated, bool async)
    {
        string[] keys = ["a", "b", "c", "d", "e"];
        var factory = await CreateFactoryAsync(
            b => b.Entity<Product>(
                e =>
                {
                    // Only the declaration of the trigger is needed, which changes the SQL that is used
                    e.ToTable("Products", t => t.HasTrigger("TR_Products"));
                    e.Metadata.SetAnnotation("Sqlite:UseSqlReturningClause", false);
                    e.HasKey(p => p.Code);
                    var code = e.Property(p => p.Code).HasMaxLength(10);
                    if (collated)
                    {
                        code.UseCollation(OtherCollation);
                    }

                    e.Property(p => p.Doubled).HasComputedColumnSql("Amount * 2", stored: true);
                }));

        using var context = factory.CreateDbContext();

        // The keys and amounts are in a different order, so that a mixed up result can be seen
        var products = Enumerable.Range(0, rows).Select(i => new Product { Code = keys[i], Amount = 100 - (7 * i) }).ToList();
        context.AddRange(products);

        // The keys go to a table variable, which gets the collation of the database, and are then compared with the column
        var error = collated && rows >= 4 && !IsSqlite(context) ? "Cannot resolve the collation conflict" : null;

        await (error == null ? Body() : KnownFailure.Run("dotnet/efcore#7172", error, Body));

        async Task Body()
        {
            Assert.Equal(rows, await SaveAsync(context, async));

            Assert.All(products, p => Assert.Equal(2 * p.Amount, p.Doubled));
            await AssertTrackedAsStoredAsync(context, expectedEntries: rows);
        }
    }

    public static IEnumerable<object[]> OptionalComplexData
        => from level in new int?[] { null, 0, 7 }
           from update in new[] { false, true }
           select new object?[] { level, update };

    [Theory, MemberData(nameof(OptionalComplexData))]
    public virtual async Task Save_an_optional_complex_value_that_has_a_database_default(int? level, bool update)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Card>(
                e =>
                {
                    e.ToTable("Cards");
                    e.Property(c => c.Id).ValueGeneratedNever();
                    e.ComplexProperty(c => c.Details, d => d.Property(x => x.Level).HasDefaultValue(5));
                }));

        // The value that is used only for a new row, where the property isn't set
        var expected = level == null ? "-" : $"n {(level == 0 && !update ? 5 : level)}";

        // An update starts with a row where the value is missing, unless it is the value that is missing at the end. The row is
        // written with SQL, so that only the update is tested.
        if (update)
        {
            using var context = factory.CreateDbContext();
            await context.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"Cards\" (\"Id\", \"Name\", \"Details_Note\", \"Details_Level\") VALUES (1, 'a', "
                + (level == null ? "'s', 3)" : "NULL, NULL)"));
        }

        // Two problems when a missing value is inserted: the column is left out, so the database writes its default into the row,
        // and the generated value can't be written back into the object that is missing.
        var error = level == null && !update ? "Save threw NullReferenceException; stored ' 5', expected '-'" : null;

        await (error == null ? Body() : KnownFailure.Run("prolepsis-dotnet/efcore#140, prolepsis-dotnet/efcore#516", error, Body));

        async Task Body()
        {
            using var context = factory.CreateDbContext();
            var details = level == null ? null : new CardDetails { Note = "n", Level = level.Value };
            Card card;
            if (update)
            {
                card = await context.Set<Card>().SingleAsync();
                card.Details = details;
            }
            else
            {
                card = new Card { Id = 1, Name = "a", Details = details };
                context.Add(card);
            }

            // The row is committed before the values are accepted, so the store can be read after an exception too
            var exception = Record.Exception(() => context.SaveChanges());

            using (var other = factory.CreateDbContext())
            {
                var stored = Describe((await other.Set<Card>().SingleAsync()).Details);
                Assert.True(
                    exception == null && stored == expected,
                    $"Save threw {exception?.GetType().Name ?? "nothing"}; stored '{stored}', expected '{expected}'");
            }

            Assert.Equal(expected, Describe(card.Details));
            Assert.False(context.ChangeTracker.HasChanges());
            Assert.Equal(0, context.SaveChanges());
        }

        static string Describe(CardDetails? details)
            => details == null ? "-" : $"{details.Note} {details.Level}";
    }

    [Theory]
    [InlineData(typeof(byte), false)]
    [InlineData(typeof(byte), true)]
    [InlineData(typeof(sbyte), false)]
    [InlineData(typeof(sbyte), true)]
    [InlineData(typeof(short), false)]
    [InlineData(typeof(short), true)]
    [InlineData(typeof(ushort), false)]
    [InlineData(typeof(ushort), true)]
    [InlineData(typeof(int), false)]
    [InlineData(typeof(int), true)]
    [InlineData(typeof(uint), false)]
    [InlineData(typeof(uint), true)]
    [InlineData(typeof(long), false)]
    [InlineData(typeof(long), true)]
    [InlineData(typeof(ulong), false)]
    [InlineData(typeof(ulong), true)]
    [InlineData(typeof(char), false)]
    [InlineData(typeof(char), true)]
    public virtual Task Track_a_new_entity_and_a_stored_one_whose_key_looks_temporary(Type keyType, bool newFirst)
        // A temporary value is only a placeholder, so it must not clash with the key of a row of the database
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#629", "cannot be tracked because another instance with the key value",
            () => keyType switch
            {
                _ when keyType == typeof(byte) => TrackBothAsync<byte>(v => (byte)(v - 1), newFirst),
                _ when keyType == typeof(sbyte) => TrackBothAsync<sbyte>(v => (sbyte)(v + 1), newFirst),
                _ when keyType == typeof(short) => TrackBothAsync<short>(v => (short)(v + 1), newFirst),
                _ when keyType == typeof(ushort) => TrackBothAsync<ushort>(v => (ushort)(v + 1), newFirst),
                _ when keyType == typeof(int) => TrackBothAsync<int>(v => v + 1, newFirst),
                _ when keyType == typeof(uint) => TrackBothAsync<uint>(v => v + 1, newFirst),
                _ when keyType == typeof(long) => TrackBothAsync<long>(v => v + 1, newFirst),
                _ when keyType == typeof(ulong) => TrackBothAsync<ulong>(v => v + 1, newFirst),
                _ => TrackBothAsync<char>(v => (char)(v - 1), newFirst)
            });

    private async Task TrackBothAsync<TKey>(Func<TKey, TKey> nextTemporaryValue, bool newFirst)
        where TKey : struct
    {
        if (typeof(TKey) == typeof(char) && IsSqliteStore)
        {
            Assert.Skip("SQLite can't generate values for a column of text");
        }

        var factory = await CreateFactoryAsync(
            b => b.Entity<Numbered<TKey>>(
                e =>
                {
                    e.ToTable("Numbered");
                    e.Property(n => n.Id).ValueGeneratedOnAdd();
                }));

        using var context = factory.CreateDbContext();

        // A first entity shows where the temporary values are
        var first = context.Add(new Numbered<TKey> { Name = "first" });
        var firstValue = first.Property(n => n.Id).CurrentValue;
        first.State = EntityState.Detached;

        var added = new Numbered<TKey> { Name = "new" };
        var stored = new Numbered<TKey> { Id = nextTemporaryValue(firstValue), Name = "stored" };
        if (newFirst)
        {
            context.Add(added);
            context.Attach(stored);
        }
        else
        {
            context.Attach(stored);
            context.Add(added);
        }

        Assert.Equal(EntityState.Added, context.Entry(added).State);
        Assert.Equal(EntityState.Unchanged, context.Entry(stored).State);
    }

    private Task<ContextFactory<DbContext>> CreateFactoryAsync(Action<ModelBuilder> onModelCreating)
        => InitializeNonSharedTest<DbContext>(onModelCreating);

    protected class Product
    {
        public string Code { get; set; } = null!;
        public int Amount { get; set; }
        public int Doubled { get; set; }
    }

    protected class Numbered<TKey>
    {
        public TKey Id { get; set; } = default!;
        public string? Name { get; set; }
    }

    protected class Card
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public CardDetails? Details { get; set; }
    }

    protected class CardDetails
    {
        public string Note { get; set; } = null!;
        public int Level { get; set; }
    }
}
