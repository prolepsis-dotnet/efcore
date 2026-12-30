// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections;
using System.Collections.Immutable;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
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

    #region Same_filtered_include_with_a_database_function_can_be_written_twice

    [Fact]
    public virtual async Task Same_filtered_include_with_a_database_function_can_be_written_twice()
    {
        var contextFactory = await InitializeNonSharedTest<ContextFilteredInclude>(seed: c => c.SeedAsync());

        // The query is right when the queryable is only made once.
        var kept = new List<int> { 11 }.AsQueryable();
        await Check(q => q
            .Include(b => b.Posts.Where(p => ContextFilteredInclude.IsIn(p.Id, kept))).ThenInclude(p => p.Tags)
            .Include(b => b.Posts.Where(p => ContextFilteredInclude.IsIn(p.Id, kept))).ThenInclude(p => p.Comments));

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#614", "The filters", async () =>
            {
                var ids = new List<int> { 11 };
                await Check(q => q
                    .Include(b => b.Posts.Where(p => ContextFilteredInclude.IsIn(p.Id, ids.AsQueryable()))).ThenInclude(p => p.Tags)
                    .Include(b => b.Posts.Where(p => ContextFilteredInclude.IsIn(p.Id, ids.AsQueryable()))).ThenInclude(p => p.Comments));
            });

        async Task Check(Func<IQueryable<ContextFilteredInclude.Blog>, IQueryable<ContextFilteredInclude.Blog>> include)
        {
            using var context = contextFactory.CreateDbContext();

            var blog = await include(context.Set<ContextFilteredInclude.Blog>()).AsNoTracking().SingleAsync();

            var post = Assert.Single(blog.Posts);
            Assert.Equal(11, post.Id);
            Assert.Single(post.Tags);
            Assert.Single(post.Comments);
        }
    }

    protected class ContextFilteredInclude(DbContextOptions options) : DbContext(options)
    {
        public static bool IsIn(int id, IQueryable<int> ids)
            => throw new NotSupportedException();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Blog>().Property(e => e.Id).ValueGeneratedNever();
            modelBuilder.Entity<Post>().Property(e => e.Id).ValueGeneratedNever();

            var function = modelBuilder.HasDbFunction(typeof(ContextFilteredInclude).GetMethod(nameof(IsIn))!);
            function.HasParameter("ids").HasStoreType("nvarchar(max)");
            function.HasTranslation(
                args => new InExpression(
                    args[0],
                    ((IEnumerable<int>)((SqlConstantExpression)args[1]).Value!)
                    .Select(i => (SqlExpression)new SqlConstantExpression(i, args[0].TypeMapping)).ToList(),
                    typeMapping: null!));
        }

        public Task SeedAsync()
        {
            Add(
                new Blog
                {
                    Id = 1,
                    Posts =
                    [
                        new Post { Id = 11, Tags = [new Tag()], Comments = [new Comment()] },
                        new Post { Id = 12 }
                    ]
                });
            return SaveChangesAsync();
        }

        public class Blog
        {
            public int Id { get; set; }
            public List<Post> Posts { get; set; } = [];
        }

        public class Post
        {
            public int Id { get; set; }
            public List<Tag> Tags { get; set; } = [];
            public List<Comment> Comments { get; set; } = [];
        }

        public class Tag
        {
            public int Id { get; set; }
        }

        public class Comment
        {
            public int Id { get; set; }
        }
    }

    #endregion

    #region Changing_a_long_array_of_filter_names_changes_the_ignored_filters

    [Fact]
    public virtual async Task Changing_a_long_array_of_filter_names_changes_the_ignored_filters()
    {
        var contextFactory = await InitializeNonSharedTest<ContextNamedFilters>(seed: c => c.SeedAsync());
        var names = new[] { "Tenant", "a", "b", "c", "d", "e", "f", "g", "h" };

        Assert.Equal([1, 3], await GetIds());
        names[0] = "Deleted";
        Assert.Equal([1, 2], await GetIds());

        async Task<List<int>> GetIds()
        {
            using var context = contextFactory.CreateDbContext();

            return await context.Set<ContextNamedFilters.Blog>()
                .IgnoreQueryFilters(names)
                .Select(b => b.Id)
                .OrderBy(i => i)
                .ToListAsync();
        }
    }

    [Fact]
    public virtual async Task Changing_filter_names_does_not_change_a_query_that_was_built_before()
    {
        var contextFactory = await InitializeNonSharedTest<ContextNamedFilters>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();

        var list = new List<string> { "Deleted" };
        var queryWithList = context.Set<ContextNamedFilters.Blog>().IgnoreQueryFilters(list).Select(b => b.Id).OrderBy(i => i);
        list.Add("Tenant");

        var array = new[] { "Deleted" };
        var queryWithArray = context.Set<ContextNamedFilters.Blog>().IgnoreQueryFilters(array).Select(b => b.Id).OrderBy(i => i);
        array[0] = "Tenant";

        Assert.Equal([1, 2], await queryWithList.ToListAsync());
        Assert.Equal([1, 2], await queryWithArray.ToListAsync());
        Assert.Equal(
            [1, 2, 3],
            await context.Set<ContextNamedFilters.Blog>().IgnoreQueryFilters(list).Select(b => b.Id).OrderBy(i => i).ToListAsync());
    }

    [Fact]
    public virtual async Task Filter_names_can_be_in_a_collection_that_cannot_be_copied()
    {
        var contextFactory = await InitializeNonSharedTest<ContextNamedFilters>(seed: c => c.SeedAsync());

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#638", "CopyTo isn't supported.", async () =>
            {
                using var context = contextFactory.CreateDbContext();

                Assert.Equal(
                    [1, 2],
                    await context.Set<ContextNamedFilters.Blog>()
                        .IgnoreQueryFilters(new FilterNamesWithoutCopyTo("Deleted"))
                        .Select(b => b.Id)
                        .OrderBy(i => i)
                        .ToListAsync());
            });
    }

    private class FilterNamesWithoutCopyTo(params string[] names) : ICollection<string>, IReadOnlyCollection<string>
    {
        public int Count
            => names.Length;

        public bool IsReadOnly
            => true;

        public bool Contains(string item)
            => names.Contains(item);

        public void CopyTo(string[] array, int arrayIndex)
            => throw new NotSupportedException("CopyTo isn't supported.");

        public void Add(string item)
            => throw new NotSupportedException();

        public bool Remove(string item)
            => throw new NotSupportedException();

        public void Clear()
            => throw new NotSupportedException();

        public IEnumerator<string> GetEnumerator()
            => names.AsEnumerable().GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator()
            => GetEnumerator();
    }

    protected class ContextNamedFilters(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Blog>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.HasQueryFilter("Tenant", e => e.Tenant == 1);
                    b.HasQueryFilter("Deleted", e => !e.Deleted);
                });

        public Task SeedAsync()
        {
            AddRange(
                new Blog { Id = 1, Tenant = 1 },
                new Blog { Id = 2, Tenant = 1, Deleted = true },
                new Blog { Id = 3, Tenant = 2 });
            return SaveChangesAsync();
        }

        public class Blog
        {
            public int Id { get; set; }
            public int Tenant { get; set; }
            public bool Deleted { get; set; }
        }
    }

    #endregion

    #region Constants_in_cached_queries

    [Fact]
    public virtual async Task Changing_a_long_static_array_changes_the_rows_that_ExecuteDelete_keeps()
    {
        var contextFactory = await InitializeNonSharedTest<ContextCachedConstants>(seed: c => c.SeedAsync());

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#612", "Actual:   [1, 2, 3]", async () =>
            {
                await DeleteOthers();
                Assert.Equal([1, 2, 3], await GetIds());

                using (var context = contextFactory.CreateDbContext())
                {
                    context.Add(new ContextCachedConstants.Item { Id = 10, Key = [10], Code = new("c10") });
                    await context.SaveChangesAsync();
                }

                ContextCachedConstants.LongArray[0] = 10;
                await DeleteOthers();
                Assert.Equal([2, 3, 10], await GetIds());
            });

        async Task DeleteOthers()
        {
            using var context = contextFactory.CreateDbContext();
            await context.Set<ContextCachedConstants.Item>().Where(i => !ContextCachedConstants.LongArray.Contains(i.Id))
                .ExecuteDeleteAsync();
        }

        async Task<List<int>> GetIds()
        {
            using var context = contextFactory.CreateDbContext();
            return await context.Set<ContextCachedConstants.Item>().Select(i => i.Id).OrderBy(i => i).ToListAsync();
        }
    }

    [Fact]
    public virtual async Task Changing_an_array_in_a_static_array_changes_the_result()
    {
        var contextFactory = await InitializeNonSharedTest<ContextCachedConstants>(seed: c => c.SeedAsync());

        Assert.Equal([1, 2], await GetIds());
        ContextCachedConstants.NestedArray[0][0] = 3;
        Assert.Equal([2, 3], await GetIds());

        async Task<List<int>> GetIds()
        {
            using var context = contextFactory.CreateDbContext();
            return await context.Set<ContextCachedConstants.Item>().Where(i => ContextCachedConstants.NestedArray.Contains(i.Key))
                .Select(i => i.Id).OrderBy(i => i).ToListAsync();
        }
    }

    [Fact]
    public virtual async Task List_and_array_with_equal_items_keep_their_own_values()
    {
        var contextFactory = await InitializeNonSharedTest<ContextCachedConstants>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();

        // Equal, because both are the same instant.
        var utc = new DateTimeOffset(2020, 1, 1, 8, 0, 0, TimeSpan.Zero);
        var plus2 = new DateTimeOffset(2020, 1, 1, 10, 0, 0, TimeSpan.FromHours(2));

        var values = await context.Set<ContextCachedConstants.Item>().Where(i => i.Id < 0).Select(i => i.First)
            .Concat(new List<DateTimeOffset> { utc }).Concat(new[] { plus2 }).ToListAsync();

        Assert.Equal([0, 2], values.Select(v => v.Offset.Hours).Order());
    }

    [Fact]
    public virtual async Task ExecuteUpdate_stores_a_list_and_an_array_with_equal_items()
    {
        var contextFactory = await InitializeNonSharedTest<ContextCachedConstants>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();

        var utc = new DateTimeOffset(2020, 1, 1, 8, 0, 0, TimeSpan.Zero);
        var plus2 = new DateTimeOffset(2020, 1, 1, 10, 0, 0, TimeSpan.FromHours(2));

        await context.Set<ContextCachedConstants.Item>().Where(i => i.Id == 1)
            .ExecuteUpdateAsync(
                s => s.SetProperty(i => i.Starts, new List<DateTimeOffset> { utc }).SetProperty(i => i.Ends, new[] { plus2 }));

        var item = await context.Set<ContextCachedConstants.Item>().SingleAsync(i => i.Id == 1);

        Assert.Equal(TimeSpan.Zero, Assert.Single(item.Starts).Offset);
        Assert.Equal(TimeSpan.FromHours(2), Assert.Single(item.Ends).Offset);
    }

    [Fact]
    public virtual async Task Long_static_array_can_start_with_an_item_without_a_hash_code()
    {
        var contextFactory = await InitializeNonSharedTest<ContextCachedConstants>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();

        Assert.Equal(
            [2, 3],
            await context.Set<ContextCachedConstants.Item>().Where(i => ContextCachedConstants.Codes.Contains(i.Code))
                .Select(i => i.Id).OrderBy(i => i).ToListAsync());
    }

    [Fact]
    public virtual async Task Default_ImmutableArray_can_be_an_argument_of_a_client_method()
    {
        var contextFactory = await InitializeNonSharedTest<ContextCachedConstants>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();

        Assert.Equal(
            [true, true, true],
            await context.Set<ContextCachedConstants.Item>()
                .Select(i => ContextCachedConstants.IsDefault(ContextCachedConstants.DefaultImmutableArray)).ToListAsync());
    }

    [Fact]
    public virtual async Task Array_with_two_dimensions_can_be_an_argument_of_a_client_method()
    {
        var contextFactory = await InitializeNonSharedTest<ContextCachedConstants>(seed: c => c.SeedAsync());

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#565", "Array was not a one-dimensional array", async () =>
            {
                using var context = contextFactory.CreateDbContext();

                Assert.Equal(
                    [10, 20, 30],
                    await context.Set<ContextCachedConstants.Item>().OrderBy(i => i.Id)
                        .Select(i => ContextCachedConstants.GetValue(ContextCachedConstants.Matrix, i.Id)).ToListAsync());
            });
    }

    [Fact]
    public virtual async Task Query_over_a_kept_queryable_uses_the_current_content_of_its_list()
    {
        var contextFactory = await InitializeNonSharedTest<ContextCachedConstants>(seed: c => c.SeedAsync());

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#559", "Actual:   [1]", async () =>
            {
                var list = new List<int> { 1 };
                var allowed = list.AsQueryable();

                Assert.Equal([1], await GetIds());
                list.Add(2);
                Assert.Equal([1, 2], await GetIds());

                async Task<List<int>> GetIds()
                {
                    using var context = contextFactory.CreateDbContext();
                    return await context.Set<ContextCachedConstants.Item>().Where(i => allowed.Contains(i.Id))
                        .Select(i => i.Id).OrderBy(i => i).ToListAsync();
                }
            });
    }

    [Fact]
    public virtual async Task ExecuteUpdate_stores_two_DateTimeOffsets_for_the_same_instant()
    {
        var contextFactory = await InitializeNonSharedTest<ContextCachedConstants>(seed: c => c.SeedAsync());

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#560", "Actual:   02:00:00", async () =>
            {
                var first = new DateTimeOffset(2020, 1, 1, 10, 0, 0, TimeSpan.FromHours(2));
                var second = new DateTimeOffset(2020, 1, 1, 8, 0, 0, TimeSpan.Zero);

                using var context = contextFactory.CreateDbContext();
                await context.Set<ContextCachedConstants.Item>().Where(i => i.Id == 1)
                    .ExecuteUpdateAsync(s => s.SetProperty(i => i.First, first).SetProperty(i => i.Second, second));

                var item = await context.Set<ContextCachedConstants.Item>().SingleAsync(i => i.Id == 1);

                Assert.Equal(TimeSpan.FromHours(2), item.First.Offset);
                Assert.Equal(TimeSpan.Zero, item.Second.Offset);
            });
    }

    [Fact]
    public virtual async Task ExecuteUpdate_stores_two_collection_objects_with_the_same_items()
    {
        var contextFactory = await InitializeNonSharedTest<ContextCachedConstants>(seed: c => c.SeedAsync());

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#280", "Actual:   \"home\"", async () =>
            {
                var home = new ContextCachedConstants.Route("home");
                var work = new ContextCachedConstants.Route("work");

                using var context = contextFactory.CreateDbContext();
                await context.Set<ContextCachedConstants.Item>().Where(i => i.Id == 1)
                    .ExecuteUpdateAsync(s => s.SetProperty(i => i.Outward, home).SetProperty(i => i.Return, work));

                var item = await context.Set<ContextCachedConstants.Item>().SingleAsync(i => i.Id == 1);

                Assert.Equal("home", item.Outward.Name);
                Assert.Equal("work", item.Return.Name);
            });
    }

    [Fact]
    public virtual async Task Lambda_parameters_without_names_are_told_apart()
    {
        var contextFactory = await InitializeNonSharedTest<ContextCachedConstants>(seed: c => c.SeedAsync());

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#561", "Actual:   [1, 1, 1]", async () =>
            {
                Assert.Equal([1, 1, 1], await GetIds(first: true));
                Assert.Equal([1, 2, 3], await GetIds(first: false));

                async Task<List<int>> GetIds(bool first)
                {
                    var a = Expression.Parameter(typeof(ContextCachedConstants.Item));
                    var b = Expression.Parameter(typeof(ContextCachedConstants.Item));
                    var selector = Expression.Lambda<Func<ContextCachedConstants.Item, ContextCachedConstants.Item, int>>(
                        Expression.Property(first ? a : b, nameof(ContextCachedConstants.Item.Id)), a, b);

                    using var context = contextFactory.CreateDbContext();
                    var items = context.Set<ContextCachedConstants.Item>();
                    var ids = await items.Where(i => i.Id == 1).Join(items, i => 1, i => 1, selector).ToListAsync();
                    return ids.Order().ToList();
                }
            });
    }

    protected class ContextCachedConstants(DbContextOptions options) : DbContext(options)
    {
        // Each is used by one test only, because the test changes it.
        public static readonly int[] LongArray = [1, 2, 3, 4, 5, 6, 7, 8, 9];
        public static readonly byte[][] NestedArray = [[1], [2]];
        public static readonly int[,] Matrix = { { 10, 20, 30 } };
        public static readonly ImmutableArray<int> DefaultImmutableArray = default;

        public static readonly Code[] Codes =
            [default, new("c2"), new("c3"), new("c4"), new("c5"), new("c6"), new("c7"), new("c8"), new("c9")];

        public static bool IsDefault(ImmutableArray<int> array)
            => array.IsDefault;

        public static int GetValue(int[,] matrix, int id)
            => matrix[0, id - 1];

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Item>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();

                    var comparer = new ValueComparer<Route>((x, y) => x.Name == y.Name, r => r.Name.GetHashCode());
                    b.Property(e => e.Outward).HasConversion(r => r.Name, n => new Route(n), comparer);
                    b.Property(e => e.Return).HasConversion(r => r.Name, n => new Route(n), comparer);
                    b.Property(e => e.Code).HasConversion(c => c.Value, v => new Code(v));
                    b.PrimitiveCollection(e => e.Starts);
                    b.PrimitiveCollection(e => e.Ends);
                });

        public Task SeedAsync()
        {
            AddRange(
                new Item { Id = 1, Key = [1], Code = new("c1") },
                new Item { Id = 2, Key = [2], Code = new("c2") },
                new Item { Id = 3, Key = [3], Code = new("c3") });
            return SaveChangesAsync();
        }

        public class Item
        {
            public int Id { get; set; }
            public byte[] Key { get; set; }
            public DateTimeOffset First { get; set; }
            public DateTimeOffset Second { get; set; }
            public Route Outward { get; set; } = new("");
            public Route Return { get; set; } = new("");
            public Code Code { get; set; }
            public IList<DateTimeOffset> Starts { get; set; } = [];
            public IList<DateTimeOffset> Ends { get; set; } = [];
        }

        // The default value has no hash code: GetHashCode throws.
        public readonly struct Code(string value) : IEquatable<Code>
        {
            public string Value { get; } = value;

            public bool Equals(Code other)
                => Value == other.Value;

            public override bool Equals(object obj)
                => obj is Code other && Equals(other);

            public override int GetHashCode()
                => Value.GetHashCode();
        }

        public class Route(string name) : IEnumerable<string>
        {
            public string Name { get; } = name;

            public IEnumerator<string> GetEnumerator()
                => Enumerable.Empty<string>().GetEnumerator();

            IEnumerator IEnumerable.GetEnumerator()
                => GetEnumerator();
        }
    }

    #endregion

    #region Conditional_with_a_null_check_over_a_comparison

    [Fact]
    public virtual async Task Conditional_bool_over_a_comparison_is_null_for_null()
    {
        var contextFactory = await InitializeNonSharedTest<ContextNullableBool>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var items = context.Set<ContextNullableBool.Item>().OrderBy(i => i.Id);

        Assert.Equal(
            [null, false, true], await items.Select(i => i.Score != null ? (bool?)(i.Score > 5) : null).ToListAsync());
        Assert.Equal(
            [null, false, true], await items.Select(i => i.Score == null ? null : (bool?)(i.Score > 5)).ToListAsync());
        Assert.Equal(
            [null, true, false], await items.Select(i => i.Score != null ? (bool?)!(i.Score > 5) : null).ToListAsync());
        Assert.Equal(
            [null, false, true],
            await items.Select(i => i.Score != null && i.Name != null ? (bool?)(i.Score > 5 && i.Name == "b") : null).ToListAsync());
        Assert.Equal(
            [null, false, true],
            await items.Select(i => i.Score != null && i.Name != null ? (bool?)(i.Score > i.Name.Length + 4) : null).ToListAsync());
    }

    [Fact]
    public virtual async Task Conditional_bool_over_a_comparison_in_a_filter()
    {
        var contextFactory = await InitializeNonSharedTest<ContextNullableBool>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var items = context.Set<ContextNullableBool.Item>().OrderBy(i => i.Id);
        bool?[] nullOrTrue = [null, true];

        Assert.Equal(
            [1], await items.Where(i => (i.Score != null ? (bool?)(i.Score > 5) : null) == null).Select(i => i.Id).ToListAsync());
        Assert.Equal(
            [2], await items.Where(i => (i.Score != null ? (bool?)(i.Score > 5) : null) == false).Select(i => i.Id).ToListAsync());
        Assert.Equal(
            [1, 3],
            await items.Where(i => nullOrTrue.Contains(i.Score != null ? (bool?)(i.Score > 5) : null)).Select(i => i.Id).ToListAsync());
        Assert.Equal([3], await items.Where(i => i.Score != null && i.Score > 5).Select(i => i.Id).ToListAsync());
    }

    [Fact]
    public virtual async Task ExecuteUpdate_stores_null_for_a_conditional_bool_over_a_comparison()
    {
        var contextFactory = await InitializeNonSharedTest<ContextNullableBool>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var items = context.Set<ContextNullableBool.Item>();

        await items.ExecuteUpdateAsync(s => s.SetProperty(i => i.High, i => i.Score != null ? (bool?)(i.Score > 5) : null));

        Assert.Equal([null, false, true], await items.OrderBy(i => i.Id).Select(i => i.High).ToListAsync());
    }

    [Fact]
    public virtual async Task Conditional_text_with_a_null_check_in_a_list_with_null()
    {
        var contextFactory = await InitializeNonSharedTest<ContextNullableBool>(seed: c => c.SeedAsync());

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#596", "Actual:   [2]", async () =>
            {
                using var context = contextFactory.CreateDbContext();
                string[] list = [null, "a!"];

                Assert.Equal(
                    [1, 2],
                    await context.Set<ContextNullableBool.Item>().OrderBy(i => i.Id)
                        .Where(i => list.Contains(i.Name != null ? i.Name + "!" : null)).Select(i => i.Id).ToListAsync());
            });
    }

    protected class ContextNullableBool(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Item>().Property(e => e.Id).ValueGeneratedNever();

        public Task SeedAsync()
        {
            AddRange(new Item { Id = 1 }, new Item { Id = 2, Score = 3, Name = "a" }, new Item { Id = 3, Score = 8, Name = "b" });
            return SaveChangesAsync();
        }

        public class Item
        {
            public int Id { get; set; }
            public int Group { get; set; }
            public int? Score { get; set; }
            public string Name { get; set; }
            public bool? High { get; set; }
        }
    }

    #endregion

    #region Index_into_a_JSON_list_from_another_table

    [Fact]
    public virtual async Task Query_with_an_index_into_a_JSON_list_from_another_table()
    {
        var contextFactory = await InitializeNonSharedTest<ContextJsonIndex>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();

        // Only the first item has a step with more than one point in the phase of its owner.
        var matching = context.Set<ContextJsonIndex.Item>().Where(i => i.Phases[i.Owner.Phase].Steps.Any(s => s.Points > 1));

        Assert.Equal([1], await matching.Select(i => i.Id).ToListAsync());
        Assert.Equal(["Bob"], await matching.Select(i => i.Reviewer.Name).ToListAsync());
    }

    [Fact]
    public virtual async Task Query_with_an_index_into_a_JSON_list_from_a_subquery()
    {
        var contextFactory = await InitializeNonSharedTest<ContextJsonIndex>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var items = context.Set<ContextJsonIndex.Item>();

        Assert.Equal(
            [1],
            await context.Set<ContextJsonIndex.Person>().OrderBy(p => p.Id).Take(9)
                .Where(p => items.Any(i => i.Owner.Id == p.Id && i.Phases[p.Phase].Steps.Any(s => s.Points > 1)))
                .Select(p => p.Id).ToListAsync());
    }

    [Fact]
    public virtual async Task ExecuteUpdate_with_an_index_into_a_JSON_list_from_another_table()
    {
        var contextFactory = await InitializeNonSharedTest<ContextJsonIndex>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();

        await context.Set<ContextJsonIndex.Item>().Where(i => i.Phases[i.Owner.Phase].Steps.Any(s => s.Points > 1))
            .Select(i => i.Reviewer).ExecuteUpdateAsync(s => s.SetProperty(r => r.Name, "changed"));

        Assert.Equal(
            ["Ann", "changed"], await context.Set<ContextJsonIndex.Person>().OrderBy(p => p.Id).Select(p => p.Name).ToListAsync());
    }

    [Fact]
    public virtual async Task Inline_collection_with_an_index_into_a_JSON_list_from_another_table()
    {
        var contextFactory = await InitializeNonSharedTest<ContextJsonIndex>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var items = context.Set<ContextJsonIndex.Item>();

        // Bob reviews the first item, which has a step with more than one point in the phase of its owner. Ann reviews the second one, which
        // has such a step in the phase of its reviewer only.
        Assert.Equal(
            [0, 2],
            await context.Set<ContextJsonIndex.Person>().OrderBy(p => p.Id)
                .Select(p => new[]
                {
                    p.Phase, items.Count(i => i.Phases[i.Owner.Phase].Steps.Any(s => s.Points > 1) && i.Reviewer.Name == p.Name)
                }.Sum())
                .ToListAsync());
    }

    [Fact]
    public virtual async Task ExecuteUpdate_with_an_index_into_a_JSON_list_in_an_inline_collection()
    {
        var contextFactory = await InitializeNonSharedTest<ContextJsonIndex>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var items = context.Set<ContextJsonIndex.Item>();

        await context.Set<ContextJsonIndex.Person>()
            .Where(p => new[]
            {
                p.Phase, items.Count(i => i.Phases[i.Owner.Phase].Steps.Any(s => s.Points > 1) && i.Reviewer.Name == p.Name)
            }.Sum() == 2)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Name, "changed"));

        Assert.Equal(
            ["Ann", "changed"], await context.Set<ContextJsonIndex.Person>().OrderBy(p => p.Id).Select(p => p.Name).ToListAsync());
    }

    [Fact]
    public virtual async Task Index_into_a_JSON_list_that_counts_a_part_of_an_inline_collection()
    {
        var contextFactory = await InitializeNonSharedTest<ContextJsonIndex>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var items = context.Set<ContextJsonIndex.Item>().OrderBy(i => i.Id);

        // Only the order of the inline collection is used, not its values. The phases have 5 points and 1 point.
        Assert.Equal(
            [1, 1],
            await items.Select(i => i.Phases[new[] { i.Id, i.Owner.Phase }.Take(1).Count()].Steps.Sum(s => s.Points)).ToListAsync());
        Assert.Equal(
            [5, 5],
            await items.Select(i => i.Phases[new[] { i.Id, i.Owner.Phase }.Skip(1).Any() ? 0 : 1].Steps.Sum(s => s.Points)).ToListAsync());
    }

    [Fact]
    public virtual async Task First_item_of_a_group_after_a_filter_with_an_index_into_a_JSON_list()
    {
        var contextFactory = await InitializeNonSharedTest<ContextJsonIndex>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var matching = context.Set<ContextJsonIndex.Item>().Where(i => i.Phases[i.Owner.Phase].Steps.Any(s => s.Points > 1));

        Assert.Equal(
            [1], await matching.GroupBy(i => i.Owner.Name).Select(g => g.OrderBy(i => i.Id).First().Id).ToListAsync());
    }

    [Fact]
    public virtual async Task ExecuteDelete_with_an_order_and_an_index_into_a_JSON_list()
    {
        var contextFactory = await InitializeNonSharedTest<ContextJsonIndex>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var items = context.Set<ContextJsonIndex.Item>();

        // The first item has such a step in the phase of its owner, the second one only in the phase of its reviewer.
        await items.Where(i => i.Phases[i.Owner.Phase].Steps.Any(s => s.Points > 1))
            .OrderBy(i => i.Reviewer.Name).Take(5).ExecuteDeleteAsync();

        Assert.Equal([2], await items.Select(i => i.Id).ToListAsync());
    }

    [Fact]
    public virtual async Task Index_into_a_JSON_list_from_a_property_with_a_value_converter()
    {
        var contextFactory = await InitializeNonSharedTest<ContextJsonIndex>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var items = context.Set<ContextJsonIndex.Item>();

        // Only the first item has a step with more than one point in the phase of its owner.
        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#650", "Actual:   []", async () => Assert.Equal(
                [1], await items.Where(i => i.Phases[i.Owner.ConvertedPhase].Steps.Any(s => s.Points > 1)).Select(i => i.Id).ToListAsync()));

        // The second item is the only one with a step with one point in its own phase.
        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#650", "Actual:   [1]", async () => Assert.Equal(
                [2], await items.Where(i => i.Phases[i.ConvertedPhase].Steps.Any(s => s.Points == 1))
                    .GroupBy(i => i.Owner.Name).Select(g => g.OrderBy(i => i.Id).First().Id).ToListAsync()));

        // The step with one point is in the phase of the owner of the second item.
        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#650", "Actual:   [2]", async () =>
            {
                await items.Where(i => i.Phases[i.Owner.ConvertedPhase].Steps.Any(s => s.Points == 1)).ExecuteDeleteAsync();

                Assert.Equal([1], await items.Select(i => i.Id).ToListAsync());
            });
    }

    protected class ContextJsonIndex(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Person>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.Property(e => e.ConvertedPhase).HasConversion(v => v + 1, v => v - 1);
                });
            modelBuilder.Entity<Item>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.Property(e => e.ConvertedPhase).HasConversion(v => v + 1, v => v - 1);
                    b.HasOne(e => e.Owner).WithMany().IsRequired().OnDelete(DeleteBehavior.NoAction);
                    b.HasOne(e => e.Reviewer).WithMany().OnDelete(DeleteBehavior.SetNull);
                    b.ComplexCollection(e => e.Phases, p => p.ToJson());
                });
        }

        public Task SeedAsync()
        {
            var ann = new Person { Id = 1, Name = "Ann", Phase = 0, ConvertedPhase = 0 };
            var bob = new Person { Id = 2, Name = "Bob", Phase = 1, ConvertedPhase = 1 };
            AddRange(
                new Item { Id = 1, ConvertedPhase = 0, Owner = ann, Reviewer = bob, Phases = CreatePhases() },
                new Item { Id = 2, ConvertedPhase = 1, Owner = bob, Reviewer = ann, Phases = CreatePhases() });
            return SaveChangesAsync();

            static List<Phase> CreatePhases()
                => [new Phase { Steps = [new Step { Points = 5 }] }, new Phase { Steps = [new Step { Points = 1 }] }];
        }

        public class Person
        {
            public int Id { get; set; }
            public string Name { get; set; }
            public int Phase { get; set; }
            public int ConvertedPhase { get; set; }
        }

        public class Item
        {
            public int Id { get; set; }
            public int ConvertedPhase { get; set; }
            public Person Owner { get; set; }
            public Person Reviewer { get; set; }
            public List<Phase> Phases { get; set; }
        }

        public class Phase
        {
            public List<Step> Steps { get; set; }
        }

        public class Step
        {
            public int Points { get; set; }
        }
    }

    #endregion

    #region Inline_collection_reads_a_column_through_a_navigation

    [Fact]
    public virtual async Task ExecuteDelete_finds_its_rows_with_an_inline_collection_that_reads_another_navigation()
    {
        var contextFactory = await InitializeNonSharedTest<ContextInlineCollectionColumns>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();

        // Points is 1 and the level of the author is 10, so no post matches. The level of the reviewer is 20.
        await context.Set<ContextInlineCollectionColumns.Post>()
            .Where(p => new[] { p.Points, p.Author.Level }.Sum() == 21)
            .Select(p => p.Reviewer).Where(r => r.Name != "x").ExecuteDeleteAsync();

        Assert.Equal(["Ann", "Bob"], await context.Set<ContextInlineCollectionColumns.Person>().Select(p => p.Name).Order().ToListAsync());
    }

    [Fact]
    public virtual async Task ExecuteUpdate_finds_its_rows_with_an_inline_collection_that_reads_another_navigation()
    {
        var contextFactory = await InitializeNonSharedTest<ContextInlineCollectionColumns>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();

        var posts = context.Set<ContextInlineCollectionColumns.Post>();
        var people = context.Set<ContextInlineCollectionColumns.Person>().Select(p => p.Name).Order();

        await posts.Where(p => new[] { p.Points, p.Author.Level }.Sum() == 21).Select(p => p.Reviewer)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Name, "changed"));
        Assert.Equal(["Ann", "Bob"], await people.ToListAsync());

        await posts.Where(p => new[] { p.Points, p.Author.Level }.Sum() == 11).Select(p => p.Reviewer)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Name, "changed"));
        Assert.Equal(["Ann", "changed"], await people.ToListAsync());
    }

    [Fact]
    public virtual async Task Query_finds_its_rows_with_an_inline_collection_that_reads_another_navigation()
    {
        var contextFactory = await InitializeNonSharedTest<ContextInlineCollectionColumns>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var posts = context.Set<ContextInlineCollectionColumns.Post>();

        Assert.Empty(
            await posts.Where(p => new[] { p.Points, p.Author.Level }.Sum() == 21).Select(p => p.Reviewer.Name).ToListAsync());
        Assert.Equal(
            ["Bob"], await posts.Where(p => new[] { p.Points, p.Author.Level }.Sum() == 11).Select(p => p.Reviewer.Name).ToListAsync());
        Assert.Equal(
            [true], await posts.Select(p => new[] { (int?)p.Author.Level ?? -1 }.All(i => i > 0)).ToListAsync());
        Assert.Equal([-1], await posts.Select(p => new[] { p.Points, p.Author.Level }.Max(i => -i)).ToListAsync());
    }

    [Fact]
    public virtual async Task Only_the_order_of_an_inline_collection_is_used()
    {
        var contextFactory = await InitializeNonSharedTest<ContextInlineCollectionColumns>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();

        Assert.Equal(
            [1], await context.Set<ContextInlineCollectionColumns.Post>()
                .Select(p => new[] { p.Points, p.Author.Level }.Skip(1).Count()).ToListAsync());
    }

    [Theory, InlineData(0, 0), InlineData(0, 1), InlineData(1, 0), InlineData(1, 1), InlineData(1, 5), InlineData(3, 1)]
    public virtual async Task Only_the_order_of_a_parameter_collection_is_used(int skip, int take)
    {
        var contextFactory = await InitializeNonSharedTest<ContextInlineCollectionColumns>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var posts = context.Set<ContextInlineCollectionColumns.Post>();
        int[] ids = [1, 2, 3];
        int?[] idsWithNull = [null, 2, null];
        int[] noIds = [];
        var page = ids.Skip(skip).Take(take).Count();

        // The filter doesn't read the items of the list.
        Assert.Equal(
            [page], await posts.Select(p => ids.Where(i => p.Points > 0).Skip(skip).Take(take).Count()).ToListAsync());
        Assert.Equal(
            [page > 0], await posts.Select(p => ids.Where(i => p.Points > 0).Skip(skip).Take(take).Any()).ToListAsync());
        Assert.Equal(
            [page], await posts.Select(p => idsWithNull.Where(i => p.Points > 0).Skip(skip).Take(take).Count()).ToListAsync());
        Assert.Equal(
            [0], await posts.Select(p => noIds.Where(i => p.Points > 0).Skip(skip).Take(take).Count()).ToListAsync());
        Assert.Equal(
            [page], await posts.Select(p => EF.Constant(ids).Where(i => p.Points > 0).Skip(skip).Take(take).Count()).ToListAsync());
        Assert.Equal(
            [ids.Skip(skip).Count()], await posts.Select(p => ids.Where(i => p.Points > 0).Skip(skip).Count()).ToListAsync());
        Assert.Equal(
            [ids.Take(take).Count()], await posts.Select(p => ids.Where(i => p.Points > 0).Take(take).Count()).ToListAsync());
    }

    [Fact]
    public virtual async Task Only_the_order_of_a_parameter_collection_is_used_in_ExecuteUpdate()
    {
        var contextFactory = await InitializeNonSharedTest<ContextInlineCollectionColumns>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var posts = context.Set<ContextInlineCollectionColumns.Post>();
        int[] ids = [1, 2, 3];

        await posts.Where(p => ids.Where(i => p.Points > 0).Skip(1).Count() == 2)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Points, p => ids.Where(i => p.Points > 0).Skip(1).Count() + 5));

        Assert.Equal([7], await posts.Select(p => p.Points).ToListAsync());
    }

    [Fact]
    public virtual async Task Only_the_order_of_a_parameter_collection_is_used_with_a_value_converter_in_the_filter()
    {
        var contextFactory = await InitializeNonSharedTest<ContextInlineCollectionColumns>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var posts = context.Set<ContextInlineCollectionColumns.Post>();
        int[] ids = [1, 2, 3];

        // The level and the converted level of the author are both 10, but the converted level is 1000 in the database.
        await KnownFailure.Run(
            "dotnet/efcore#35515", "Actual:   [2]", async () => Assert.Equal(
                [0], await posts.Select(p => ids.Where(i => p.Author.Level < p.Author.ConvertedLevel).Skip(1).Count()).ToListAsync()));

        await KnownFailure.Run(
            "dotnet/efcore#35515", "Actual:   []", async () =>
            {
                await posts.Where(p => ids.Where(i => p.Author.Level < p.Author.ConvertedLevel).Skip(1).Any()).ExecuteDeleteAsync();

                Assert.Equal([1], await posts.Select(p => p.Id).ToListAsync());
            });
    }

    [Fact]
    public virtual async Task Inline_collection_that_mixes_columns_with_and_without_a_value_converter()
    {
        var contextFactory = await InitializeNonSharedTest<ContextInlineCollectionColumns>(seed: c => c.SeedAsync());
        using var context = contextFactory.CreateDbContext();
        var posts = context.Set<ContextInlineCollectionColumns.Post>();

        // The converted level is 10, and 1000 in the database.
        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#575", "Actual:   [1001]", async () => Assert.Equal(
                [11], await posts.Select(p => new[] { p.Points, p.Author.ConvertedLevel }.Sum()).ToListAsync()));

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#575", "Actual:   []", async () =>
            {
                await posts.Where(p => new[] { p.Points, p.Author.ConvertedLevel }.Sum() > 100).ExecuteDeleteAsync();

                Assert.Equal([1], await posts.Select(p => p.Id).ToListAsync());
            });
    }

    protected class ContextInlineCollectionColumns(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Person>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.Property(e => e.ConvertedLevel).HasConversion(v => v * 100, v => v / 100);
                });
            modelBuilder.Entity<Post>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.HasOne(e => e.Author).WithMany().OnDelete(DeleteBehavior.NoAction);
                    b.HasOne(e => e.Reviewer).WithMany().IsRequired().OnDelete(DeleteBehavior.NoAction);
                });
        }

        public Task SeedAsync()
        {
            var ann = new Person { Id = 1, Name = "Ann", Level = 10, ConvertedLevel = 10 };
            var bob = new Person { Id = 2, Name = "Bob", Level = 20, ConvertedLevel = 20 };
            AddRange(ann, bob, new Post { Id = 1, Points = 1, Author = ann, Reviewer = bob });
            return SaveChangesAsync();
        }

        public class Person
        {
            public int Id { get; set; }
            public string Name { get; set; }
            public int Level { get; set; }
            public int ConvertedLevel { get; set; }
        }

        public class Post
        {
            public int Id { get; set; }
            public int Points { get; set; }
            public int AuthorId { get; set; }
            public Person Author { get; set; }
            public int? ReviewerId { get; set; }
            public Person Reviewer { get; set; }
        }
    }

    #endregion
}
