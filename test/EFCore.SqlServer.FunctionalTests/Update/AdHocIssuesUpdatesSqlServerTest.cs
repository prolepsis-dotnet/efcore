// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Data.SqlTypes;

namespace Microsoft.EntityFrameworkCore.Update;

public class AdHocIssuesUpdatesSqlServerTest(NonSharedFixture fixture) : AdHocIssuesUpdatesRelationalTestBase(fixture)
{
    public override Task Changed_list_in_owned_JSON_type_configured_with_Property_can_be_read_back()
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#299", "Invalid token type: 'Null'",
            () => base.Changed_list_in_owned_JSON_type_configured_with_Property_can_be_read_back());

    #region Seeded_non_ASCII_text_in_json_column_is_kept

    [ConditionalFact(typeof(SqlServerTestEnvironment), nameof(SqlServerTestEnvironment.IsJsonTypeSupported))]
    public virtual async Task Seeded_non_ASCII_text_in_json_column_is_kept()
    {
        var contextFactory = await InitializeNonSharedTest<JsonSeedContext>(
            onConfiguring: b => b.UseSqlServerCompatibilityLevel(170));

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#113", """{"a":"??"}""", async () =>
            {
                using var context = contextFactory.CreateDbContext();
                Assert.Equal("{\"a\":\"\u65E5\u672C\"}", (await context.Products.SingleAsync()).Json);
            });
    }

    protected class JsonSeedContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Product> Products
            => Set<Product>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Product>(b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.Property(e => e.Json).HasColumnType("json");
                b.HasData(new Product { Id = 1, Json = "{\"a\":\"\u65E5\u672C\"}" });
            });

        public class Product
        {
            public int Id { get; set; }
            public string Json { get; set; } = "";
        }
    }

    #endregion

    #region Vector_that_was_not_loaded

    [ConditionalFact(typeof(SqlServerTestEnvironment), nameof(SqlServerTestEnvironment.IsVectorTypeSupported))]
    public virtual async Task Clearing_vector_stores_null()
    {
        var contextFactory = await InitializeVectorTest();

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#316", "Value of type 'Nullable<SqlVector<float>>' has a value", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    (await context.Documents.SingleAsync()).Embedding = null;
                    await context.SaveChangesAsync();
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    Assert.Null(await context.Documents.Select(e => e.Embedding).SingleAsync());
                }
            });
    }

    [ConditionalFact(typeof(SqlServerTestEnvironment), nameof(SqlServerTestEnvironment.IsVectorTypeSupported))]
    public virtual async Task Vector_that_was_not_loaded_is_not_written_by_Update()
    {
        var contextFactory = await InitializeVectorTest();

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#318", "Value of type 'Nullable<SqlVector<float>>' does not have a value", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    var document = await context.Documents.SingleAsync();
                    context.Entry(document).Property(e => e.Embedding).IsModified = false;
                    document.Name = "New";
                    context.Update(document);
                    await context.SaveChangesAsync();
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    Assert.NotNull(await context.Documents.Select(e => e.Embedding).SingleAsync());
                }
            });
    }

    private Task<ContextFactory<VectorContext>> InitializeVectorTest()
        => InitializeNonSharedTest<VectorContext>(
            onConfiguring: b => b.UseSqlServerCompatibilityLevel(170),
            seed: async c =>
            {
                c.Add(new VectorContext.Document { Embedding = new SqlVector<float>(new float[] { 1, 2, 3 }) });
                await c.SaveChangesAsync();
            });

    protected class VectorContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Document> Documents
            => Set<Document>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Document>().Property(e => e.Embedding).HasColumnType("vector(3)");

        public class Document
        {
            public int Id { get; set; }
            public string? Name { get; set; }
            public SqlVector<float>? Embedding { get; set; }
        }
    }

    #endregion

    #region Temporal_table_keeps_values_of_properties_named_like_period_columns

    [Fact]
    public virtual Task Temporal_table_keeps_values_of_properties_named_like_period_columns()
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#321", "Actual:   9999-12-31T23:59:59", async () =>
            {
                ContextFactory<TemporalContext> contextFactory;
                try
                {
                    contextFactory = await InitializeNonSharedTest<TemporalContext>();
                }
                catch (InvalidOperationException)
                {
                    // Refusing the model, as 10.0 did, is right too
                    return;
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    context.Add(new TemporalContext.Subscription { PeriodEnd = new DateTime(2020, 12, 31) });
                    await context.SaveChangesAsync();
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    Assert.Equal(new DateTime(2020, 12, 31), (await context.Subscriptions.SingleAsync()).PeriodEnd);
                }
            });

    protected class TemporalContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Subscription> Subscriptions
            => Set<Subscription>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Subscription>().ToTable(t => t.IsTemporal());

        public class Subscription
        {
            public int Id { get; set; }
            public DateTime PeriodStart { get; set; }
            public DateTime PeriodEnd { get; set; }
        }
    }

    #endregion

    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqlServerTestStoreFactory.Instance;
}
