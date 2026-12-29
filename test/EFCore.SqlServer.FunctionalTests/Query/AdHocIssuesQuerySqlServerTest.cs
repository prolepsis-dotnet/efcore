// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Query;

#nullable disable

public class AdHocIssuesQuerySqlServerTest(NonSharedFixture fixture) : AdHocIssuesQueryRelationalTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqlServerTestStoreFactory.Instance;

    #region Conditional_bool_over_a_comparison_is_null_for_null

    [Fact]
    public virtual async Task Conditional_bool_over_a_comparison_is_null_for_null()
    {
        var contextFactory = await InitializeNonSharedTest<ContextNullableBool>(seed: c => c.SeedAsync());

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#245", "Actual:   [False, True]", async () =>
            {
                using var context = contextFactory.CreateDbContext();

                var result = await context.Set<ContextNullableBool.Item>()
                    .OrderBy(i => i.Id)
                    .Select(i => i.Score != null ? (bool?)(i.Score > 5) : null)
                    .ToListAsync();

                Assert.Equal([null, true], result);
            });
    }

    protected class ContextNullableBool(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Item>().Property(e => e.Id).ValueGeneratedNever();

        public Task SeedAsync()
        {
            AddRange(new Item { Id = 1 }, new Item { Id = 2, Score = 8 });
            return SaveChangesAsync();
        }

        public class Item
        {
            public int Id { get; set; }
            public int? Score { get; set; }
        }
    }

    #endregion

    #region ExecuteDelete_over_a_navigation

    [Fact]
    public virtual async Task ExecuteDelete_over_an_optional_navigation_deletes_the_related_row()
    {
        var contextFactory = await InitializeNonSharedTest<ContextDeleteNavigation>(seed: c => c.SeedAsync());

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#251", "Invalid object name 'r'", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    await context.Set<ContextDeleteNavigation.Post>().Where(p => p.Id == 1).Select(p => p.Reviewer).ExecuteDeleteAsync();
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    Assert.Equal([2], await context.Set<ContextDeleteNavigation.Reviewer>().Select(r => r.Id).ToListAsync());
                }
            });
    }

    [Fact]
    public virtual async Task ExecuteDelete_over_a_navigation_to_a_table_named_as_its_alias_deletes_only_the_related_row()
    {
        var contextFactory = await InitializeNonSharedTest<ContextDeleteNavigation>(seed: c => c.SeedAsync());

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#251", "Actual:   []", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    await context.Set<ContextDeleteNavigation.Post>().Where(p => p.Id == 1).Select(p => p.Editor).ExecuteDeleteAsync();
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    Assert.Equal([2], await context.Set<ContextDeleteNavigation.Editor>().Select(e => e.Id).ToListAsync());
                }
            });
    }

    protected class ContextDeleteNavigation(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Post>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.HasOne(e => e.Reviewer).WithMany().OnDelete(DeleteBehavior.SetNull);
                    b.HasOne(e => e.Editor).WithMany().IsRequired();
                });
            modelBuilder.Entity<Reviewer>().Property(e => e.Id).ValueGeneratedNever();
            modelBuilder.Entity<Editor>(
                b =>
                {
                    b.ToTable("E");
                    b.Property(e => e.Id).ValueGeneratedNever();
                });
        }

        public Task SeedAsync()
        {
            AddRange(
                new Post { Id = 1, Reviewer = new Reviewer { Id = 1 }, Editor = new Editor { Id = 1 } },
                new Post { Id = 2, Reviewer = new Reviewer { Id = 2 }, Editor = new Editor { Id = 2 } });
            return SaveChangesAsync();
        }

        public class Post
        {
            public int Id { get; set; }
            public Reviewer Reviewer { get; set; }
            public Editor Editor { get; set; }
        }

        public class Reviewer
        {
            public int Id { get; set; }
        }

        public class Editor
        {
            public int Id { get; set; }
        }
    }

    #endregion
}
