// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Microsoft.EntityFrameworkCore.Query;

#nullable disable

public abstract class AdHocIssuesQueryRelationalTestBase(NonSharedFixture fixture)
    : NonSharedModelTestBase(fixture), IClassFixture<NonSharedFixture>
{
    protected override string NonSharedStoreName
        => "AdHocIssuesQueryTest";

    #region Join_does_not_match_a_null_key_with_a_null_parameter

    [Fact]
    public virtual async Task Join_does_not_match_a_null_key_with_a_null_parameter()
    {
        var contextFactory = await InitializeNonSharedTest<ContextNullJoinKey>(seed: c => c.SeedAsync());

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#88", "Collection: [1]", async () =>
            {
                using var context = contextFactory.CreateDbContext();
                int? owner = null;

                var result = await context.Set<ContextNullJoinKey.Blog>()
                    .Join(context.Set<ContextNullJoinKey.Post>(), b => b.OwnerId, p => owner, (b, p) => b.Id)
                    .ToListAsync();

                Assert.Empty(result);
            });
    }

    protected class ContextNullJoinKey(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Blog>().Property(e => e.Id).ValueGeneratedNever();
            modelBuilder.Entity<Post>().Property(e => e.Id).ValueGeneratedNever();
        }

        public Task SeedAsync()
        {
            AddRange(new Blog { Id = 1 }, new Post { Id = 1 });
            return SaveChangesAsync();
        }

        public class Blog
        {
            public int Id { get; set; }
            public int? OwnerId { get; set; }
        }

        public class Post
        {
            public int Id { get; set; }
        }
    }

    #endregion

    #region ExecuteUpdate_applies_the_value_converter_to_a_condition

    [Fact]
    public virtual async Task ExecuteUpdate_applies_the_value_converter_to_a_condition()
    {
        var contextFactory = await InitializeNonSharedTest<ContextConvertedSetter>(seed: c => c.SeedAsync());

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#91", "Actual:   \"1\"", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    await context.Set<ContextConvertedSetter.Product>()
                        .ExecuteUpdateAsync(s => s.SetProperty(p => p.Active, p => p.Stock > 0));
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    var stored = await context.Database.SqlQueryRaw<string>("SELECT Active AS Value FROM Products").SingleAsync();

                    Assert.Equal("Y", stored);
                }
            });
    }

    protected class ContextConvertedSetter(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Product>(
                b =>
                {
                    b.ToTable("Products");
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.Property(e => e.Active).HasConversion(new BoolToStringConverter("N", "Y"));
                });

        public Task SeedAsync()
        {
            Add(new Product { Id = 1, Stock = 5 });
            return SaveChangesAsync();
        }

        public class Product
        {
            public int Id { get; set; }
            public int Stock { get; set; }
            public bool Active { get; set; }
        }
    }

    #endregion

    #region Conditional_with_a_null_check_and_a_negated_comparison_keeps_rows_with_null

    [Fact]
    public virtual async Task Conditional_with_a_null_check_and_a_negated_comparison_keeps_rows_with_null()
    {
        var contextFactory = await InitializeNonSharedTest<ContextNegatedComparison>(seed: c => c.SeedAsync());

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#247", "Actual:   [null, 21]", async () =>
            {
                using var context = contextFactory.CreateDbContext();

                var result = await context.Set<ContextNegatedComparison.Item>()
                    .OrderBy(i => i.Id)
                    .Select(i => i.Amount != null && !(i.Discount > 5) ? i.Amount + 1 : null)
                    .ToListAsync();

                Assert.Equal([11, 21], result);
            });
    }

    protected class ContextNegatedComparison(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Item>().Property(e => e.Id).ValueGeneratedNever();

        public Task SeedAsync()
        {
            AddRange(new Item { Id = 1, Amount = 10 }, new Item { Id = 2, Amount = 20, Discount = 3 });
            return SaveChangesAsync();
        }

        public class Item
        {
            public int Id { get; set; }
            public int? Amount { get; set; }
            public int? Discount { get; set; }
        }
    }

    #endregion

    #region Query_over_a_list_as_queryable_uses_its_current_content

    [Fact]
    public virtual async Task Query_over_a_list_as_queryable_uses_its_current_content()
    {
        var contextFactory = await InitializeNonSharedTest<ContextQueryableList>(seed: c => c.SeedAsync());

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#279", "Actual:   [1, 2]", async () =>
            {
                var allowed = new List<int> { 1, 2 };

                Assert.Equal([1, 2], await GetAllowedIds());
                allowed.Remove(2);
                Assert.Equal([1], await GetAllowedIds());

                async Task<List<int>> GetAllowedIds()
                {
                    using var context = contextFactory.CreateDbContext();

                    return await context.Set<ContextQueryableList.Order>()
                        .Where(o => allowed.AsQueryable().Contains(o.Id))
                        .Select(o => o.Id)
                        .OrderBy(i => i)
                        .ToListAsync();
                }
            });
    }

    protected class ContextQueryableList(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Order>().Property(e => e.Id).ValueGeneratedNever();

        public Task SeedAsync()
        {
            AddRange(new Order { Id = 1 }, new Order { Id = 2 });
            return SaveChangesAsync();
        }

        public class Order
        {
            public int Id { get; set; }
        }
    }

    #endregion
}
