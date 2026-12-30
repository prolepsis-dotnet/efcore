// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Microsoft.EntityFrameworkCore.Query;

#nullable disable

public class AdHocIssuesQuerySqlServerTest(NonSharedFixture fixture) : AdHocIssuesQueryRelationalTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqlServerTestStoreFactory.Instance;

    #region Conditional_bool_over_a_comparison

    // Accepted limits of the fix for prolepsis-dotnet/efcore#245, listed in prolepsis-dotnet/efcore#645: these were right while the
    // conditional gave false for null.

    [Fact]
    public virtual async Task Conditional_bool_over_a_comparison_as_group_key_with_a_collection_for_each_group()
    {
        var contextFactory = await InitializeNonSharedTest<ContextNullableBool>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var groups = context.Set<ContextNullableBool.Item>().GroupBy(i => i.Score != null ? (bool?)(i.Score > 5) : null);

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#645", "Actual:   [2, 3]", async () =>
            {
                var ids = await groups.Select(g => g.Select(i => i.Id).ToList()).ToListAsync();

                Assert.Equal([1, 2, 3], ids.SelectMany(i => i).Order().ToList());
            });

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#645", "Actual:   [null, 2, 3]", async () =>
            {
                var items = await groups.Select(g => g.OrderBy(i => i.Id).First()).ToListAsync();

                Assert.Equal([1, 2, 3], items.Select(i => i?.Id).Order().ToList());
            });
    }

    [Fact]
    public virtual async Task Conditional_bool_over_a_comparison_in_a_distinct_count_of_a_group()
    {
        var contextFactory = await InitializeNonSharedTest<ContextNullableBool>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();

        // The scores are null and 8, so the values are null and true
        var groups = context.Set<ContextNullableBool.Item>().Where(i => i.Id != 2).GroupBy(i => i.Group);

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#645", "Actual:   [1]", async () => Assert.Equal(
                [2],
                await groups.Select(g => g.Select(i => i.Score != null ? (bool?)(i.Score > 5) : null).Distinct().Count()).ToListAsync()));

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#645", "Actual:   [1]", async () => Assert.Equal(
                [2L],
                await groups.Select(g => g.Select(i => i.Score != null ? (bool?)(i.Score > 5) : null).Distinct().LongCount())
                    .ToListAsync()));

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#645", "Actual:   []", async () => Assert.Equal(
                [0],
                await groups.Where(g => g.Select(i => i.Score != null ? (bool?)(i.Score > 5) : null).Distinct().Count() > 1)
                    .Select(g => g.Key).ToListAsync()));
    }

    [Fact]
    public virtual async Task Conditional_bool_over_a_comparison_in_Convert()
    {
        var contextFactory = await InitializeNonSharedTest<ContextNullableBool>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var items = context.Set<ContextNullableBool.Item>().OrderBy(i => i.Id);

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#645", "Cannot read the Value property of a Nullable object that has no value", async () => Assert.Equal(
                [0, 0, 1], await items.Select(i => Convert.ToInt32(i.Score != null ? (bool?)(i.Score > 5) : null)).ToListAsync()));

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#645", "Cannot read the Value property of a Nullable object that has no value", async () => Assert.Equal(
                [false, false, true],
                await items.Select(i => Convert.ToBoolean(i.Score != null ? (bool?)(i.Score > 5) : null)).ToListAsync()));

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#645", "Actual:   [2]", async () => Assert.Equal(
                [1, 2],
                await items.Where(i => Convert.ToInt32(i.Score != null ? (bool?)(i.Score > 5) : null) == 0).Select(i => i.Id)
                    .ToListAsync()));

        // Items 1 and 3: the average of 0 and 1
        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#645", "Actual:   1", async () => Assert.Equal(
                0.5,
                await context.Set<ContextNullableBool.Item>().Where(i => i.Id != 2)
                    .AverageAsync(i => Convert.ToInt32(i.Score != null ? (bool?)(i.Score > 5) : null))));
    }

    [Fact]
    public virtual async Task Conditional_bool_over_a_comparison_as_key_of_a_final_GroupBy()
    {
        var contextFactory = await InitializeNonSharedTest<ContextNullableBool>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#645", "Cannot read the Value property of a Nullable object that has no value", async () =>
            {
                var groups = await context.Set<ContextNullableBool.Item>().GroupBy(i => i.Score != null ? (bool?)(i.Score > 5) : null)
                    .ToListAsync();

                Assert.Equal([null, false, true], groups.Select(g => g.Key).Order().ToList());
            });
    }

    [Fact]
    public virtual async Task Conditional_bool_over_a_comparison_in_a_list_with_null_and_relational_nulls()
    {
        var contextFactory = await InitializeNonSharedTest<ContextNullableBool>(
            onConfiguring: b => new SqlServerDbContextOptionsBuilder(b).UseRelationalNulls(), seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        bool?[] nullOrFalse = [null, false];

        // With this option null isn't equal to null, so item 1 isn't found
        Assert.Equal(
            [2],
            await context.Set<ContextNullableBool.Item>()
                .Where(i => nullOrFalse.Contains(i.Score != null ? (bool?)(i.Score > 5) : null)).Select(i => i.Id).ToListAsync());
    }

    [Fact]
    public virtual async Task Conditional_bool_over_a_comparison_in_nested_conditionals()
    {
        var contextFactory = await InitializeNonSharedTest<ContextNullableBool>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var items = context.Set<ContextNullableBool.Item>().OrderBy(i => i.Id);

        // The null check and the comparison take two levels, and SQL Server allows ten
        Assert.Equal([null, false, true], await items.Select(NestedConditionals(8)).ToListAsync());

        var exception = await Assert.ThrowsAsync<SqlException>(() => items.Select(NestedConditionals(9)).ToListAsync());
        Assert.Contains("Case expressions may only be nested to level 10.", exception.Message);

        static Expression<Func<ContextNullableBool.Item, bool?>> NestedConditionals(int levels)
        {
            Expression<Func<ContextNullableBool.Item, bool?>> conditional = i => i.Score != null ? (bool?)(i.Score > 5) : null;
            var body = conditional.Body;
            for (var level = 1; level <= levels; level++)
            {
                body = Expression.Condition(
                    Expression.GreaterThan(
                        Expression.Property(conditional.Parameters[0], nameof(ContextNullableBool.Item.Id)), Expression.Constant(-level)),
                    body,
                    Expression.Constant(level % 2 == 0, typeof(bool?)));
            }

            return Expression.Lambda<Func<ContextNullableBool.Item, bool?>>(body, conditional.Parameters);
        }
    }

    [Fact]
    public virtual async Task Null_check_of_a_conditional_bool_over_a_comparison_that_SQL_Server_cannot_do()
    {
        var contextFactory = await InitializeNonSharedTest<ContextIncomparable>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var items = context.Set<ContextIncomparable.Item>().OrderBy(i => i.Id);

        var exception = await Assert.ThrowsAsync<SqlException>(
            () => items.Where(i => (i.Name != null && i.Code != null ? (bool?)(i.Name == i.Code) : null) != null).ToListAsync());
        Assert.Contains("Cannot resolve the collation conflict", exception.Message);

        exception = await Assert.ThrowsAsync<SqlException>(
            () => items.Where(i => (i.Answer != null ? (bool?)(i.Answer == i.Flag) : null) != null).ToListAsync());
        Assert.Contains("Conversion failed when converting the nvarchar value", exception.Message);
    }

    protected class ContextIncomparable(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Item>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.Property(e => e.Name).UseCollation("Latin1_General_CI_AS");
                    b.Property(e => e.Code).UseCollation("Latin1_General_BIN2");
                    b.Property(e => e.Answer).HasConversion(new BoolToStringConverter("N", "Y"));
                });

        public Task SeedAsync()
        {
            AddRange(new Item { Id = 1 }, new Item { Id = 2, Name = "a", Code = "a", Answer = true, Flag = true });
            return SaveChangesAsync();
        }

        public class Item
        {
            public int Id { get; set; }
            public string Name { get; set; }
            public string Code { get; set; }
            public bool? Answer { get; set; }
            public bool Flag { get; set; }
        }
    }

    #endregion

    #region ExecuteDelete_over_a_navigation

    [Fact]
    public virtual async Task ExecuteDelete_over_an_optional_navigation_deletes_the_related_row()
    {
        var contextFactory = await InitializeNonSharedTest<ContextDeleteNavigation>(seed: c => c.SeedAsync());

        using (var context = contextFactory.CreateDbContext())
        {
            await context.Set<ContextDeleteNavigation.Post>().Where(p => p.Id == 1).Select(p => p.Reviewer).ExecuteDeleteAsync();
        }

        using (var context = contextFactory.CreateDbContext())
        {
            Assert.Equal([2], await context.Set<ContextDeleteNavigation.Reviewer>().Select(r => r.Id).ToListAsync());
        }
    }

    [Fact]
    public virtual async Task ExecuteDelete_over_a_navigation_to_a_table_named_as_its_alias_deletes_only_the_related_row()
    {
        var contextFactory = await InitializeNonSharedTest<ContextDeleteNavigation>(seed: c => c.SeedAsync());

        using (var context = contextFactory.CreateDbContext())
        {
            await context.Set<ContextDeleteNavigation.Post>().Where(p => p.Id == 1).Select(p => p.Editor).ExecuteDeleteAsync();
        }

        using (var context = contextFactory.CreateDbContext())
        {
            Assert.Equal([2], await context.Set<ContextDeleteNavigation.Editor>().Select(e => e.Id).ToListAsync());
        }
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

    [Fact]
    public virtual async Task ExecuteDelete_with_an_index_into_a_JSON_list_from_another_table()
    {
        var contextFactory = await InitializeNonSharedTest<ContextJsonIndex>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var items = context.Set<ContextJsonIndex.Item>();
        await items.Where(i => i.Id == 1).ExecuteDeleteAsync();

        // The second item has no such step in the phase of its owner, but it has one in the phase of its reviewer.
        await items.Where(i => i.Phases[i.Owner.Phase].Steps.Any(s => s.Points > 1))
            .Select(i => i.Reviewer).Where(r => r.Name != "x").ExecuteDeleteAsync();

        Assert.Equal(["Ann", "Bob"], await context.Set<ContextJsonIndex.Person>().Select(p => p.Name).Order().ToListAsync());
    }

    // SQLite doesn't translate these queries, because it has no APPLY
    [Fact]
    public virtual async Task DefaultIfEmpty_and_a_projection_over_an_inline_collection_that_reads_a_navigation()
    {
        var contextFactory = await InitializeNonSharedTest<ContextInlineCollectionColumns>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();

        await KnownFailure.Run(
            "dotnet/efcore#38813", "Actual:   [null]", async () => Assert.Equal(
                [new { Id = 1, Value = (int?)null }], await context.Set<ContextInlineCollectionColumns.Post>()
                    .SelectMany(p => new[] { p.Points, p.Author.Level }.Where(v => v > 100).Select(v => (int?)v).DefaultIfEmpty()
                        .Select(v => new { p.Id, Value = v })).ToListAsync()));
    }

    [Fact]
    public virtual async Task DefaultIfEmpty_and_a_projection_over_a_JSON_list_with_an_index_from_another_table()
    {
        var contextFactory = await InitializeNonSharedTest<ContextJsonIndex>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();

        await KnownFailure.Run(
            "dotnet/efcore#38813", "Actual:   [{ Id = 1, Value = 5 }, null]", async () => Assert.Equal(
                [new { Id = 1, Value = (int?)5 }, new { Id = 2, Value = (int?)null }],
                await context.Set<ContextJsonIndex.Item>().OrderBy(i => i.Id)
                    .SelectMany(i => i.Phases[i.Owner.Phase].Steps.Where(s => s.Points > 1).Select(s => (int?)s.Points).DefaultIfEmpty()
                        .Select(v => new { i.Id, Value = v })).ToListAsync()));
    }

    // Without a condition on the target, nothing but the delete itself needs the join to it. If the join to the author or the owner were
    // removed as well, the target would get its alias, and the condition would read the wrong person.
    // The reviewer is optional in these tests, because the join for a required navigation is never removed when it follows another join.
    [Fact]
    public virtual async Task ExecuteDelete_without_a_condition_on_its_target_reads_an_inline_collection_from_the_right_table()
    {
        var contextFactory = await InitializeNonSharedTest<ContextOptionalReviewer>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();

        await context.Set<ContextInlineCollectionColumns.Post>()
            .Where(p => new[] { p.Points, p.Author.Level }.Sum() == 21).Select(p => p.Reviewer).ExecuteDeleteAsync();

        Assert.Equal(["Ann", "Bob"], await context.Set<ContextInlineCollectionColumns.Person>().Select(p => p.Name).Order().ToListAsync());
    }

    [Fact]
    public virtual async Task ExecuteDelete_without_a_condition_on_its_target_reads_a_JSON_index_from_the_right_table()
    {
        var contextFactory = await InitializeNonSharedTest<ContextJsonIndex>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var items = context.Set<ContextJsonIndex.Item>();
        await items.Where(i => i.Id == 1).ExecuteDeleteAsync();

        await items.Where(i => i.Phases[i.Owner.Phase].Steps.Any(s => s.Points > 1)).Select(i => i.Reviewer).ExecuteDeleteAsync();

        Assert.Equal(["Ann", "Bob"], await context.Set<ContextJsonIndex.Person>().Select(p => p.Name).Order().ToListAsync());
    }

    [Fact]
    public virtual async Task ExecuteDelete_without_a_condition_on_its_target_and_with_a_value_converter()
    {
        var contextFactory = await InitializeNonSharedTest<ContextJsonIndex>(seed: c => c.SeedAsync());
        using (var context = contextFactory.CreateDbContext())
        {
            var items = context.Set<ContextJsonIndex.Item>();
            await items.Where(i => i.Id == 2).ExecuteDeleteAsync();

            // The first item has no such step in the phase of its owner, but it has one in the next phase.
            await KnownFailure.Run(
                "prolepsis-dotnet/efcore#650", "Actual:   [\"Ann\"]", async () =>
                {
                    await items.Where(i => i.Phases[i.Owner.ConvertedPhase].Steps.Any(s => s.Points == 1)).Select(i => i.Reviewer)
                        .ExecuteDeleteAsync();

                    Assert.Equal(["Ann", "Bob"], await context.Set<ContextJsonIndex.Person>().Select(p => p.Name).Order().ToListAsync());
                });
        }

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#575", "Actual:   [\"Ann\"]", ()
                => DeleteNoReviewerAsync(posts => posts.Where(p => new[] { p.Points, p.Author.ConvertedLevel }.Sum() > 100)));

        await KnownFailure.Run(
            "dotnet/efcore#35515", "Actual:   [\"Ann\"]", ()
                => DeleteNoReviewerAsync(posts => posts.Where(p => p.Author.Level < p.Author.ConvertedLevel)));

        // The level and the converted level of the author are both 10, so neither condition finds a post.
        async Task DeleteNoReviewerAsync(
            Func<IQueryable<ContextInlineCollectionColumns.Post>, IQueryable<ContextInlineCollectionColumns.Post>> filter)
        {
            var optionalContextFactory = await InitializeNonSharedTest<ContextOptionalReviewer>(seed: c => c.SeedAsync());
            using var context = optionalContextFactory.CreateDbContext();

            await filter(context.Set<ContextInlineCollectionColumns.Post>()).Select(p => p.Reviewer).ExecuteDeleteAsync();

            Assert.Equal(
                ["Ann", "Bob"], await context.Set<ContextInlineCollectionColumns.Person>().Select(p => p.Name).Order().ToListAsync());
        }
    }

    // Without the JSON functions, a list with more values than a query can have parameters is written as constants.
    [Theory, InlineData(0, 3), InlineData(1, 0), InlineData(2997, 5)]
    public virtual async Task Only_the_order_of_a_big_parameter_collection_is_used_without_JSON_functions(int skip, int take)
    {
        var contextFactory = await InitializeNonSharedTest<ContextInlineCollectionColumns>(
            onConfiguring: b => b.UseSqlServerCompatibilityLevel(120), seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var ids = Enumerable.Range(1, 3000).ToArray();

        Assert.Equal(
            [ids.Skip(skip).Take(take).Count()], await context.Set<ContextInlineCollectionColumns.Post>()
                .Select(p => ids.Where(i => p.Points > 0).Skip(skip).Take(take).Count()).ToListAsync());
    }

    // SQLite doesn't translate this query, because it has no APPLY
    [Fact]
    public virtual async Task Only_the_order_of_a_parameter_collection_is_used_with_DefaultIfEmpty_in_a_projected_list()
    {
        var contextFactory = await InitializeNonSharedTest<ContextInlineCollectionColumns>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        int[] ids = [1, 2, 3];

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#705", "Actual:   []", async () => Assert.Equal(
                [0], await context.Set<ContextInlineCollectionColumns.Post>()
                    .Select(p => ids.Where(i => p.Points > 100).Skip(1).Select(i => p.Points).DefaultIfEmpty().ToList()).SingleAsync()));
    }

    protected class ContextOptionalReviewer(DbContextOptions options) : ContextInlineCollectionColumns(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<Post>().HasOne(e => e.Reviewer).WithMany().IsRequired(false).OnDelete(DeleteBehavior.SetNull);
        }
    }
}
