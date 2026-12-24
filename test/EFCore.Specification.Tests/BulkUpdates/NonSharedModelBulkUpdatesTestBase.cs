// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.BulkUpdates;

public abstract class NonSharedModelBulkUpdatesTestBase(NonSharedFixture fixture)
    : NonSharedModelTestBase(fixture), IClassFixture<NonSharedFixture>
{
    protected override string NonSharedStoreName
        => "NonSharedModelBulkUpdatesTests";

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Delete_aggregate_root_when_eager_loaded_owned_collection(bool async)
    {
        var contextFactory =
            await InitializeNonSharedTest<Context28671>(onModelCreating: mb => mb.Entity<Owner>().Ignore(e => e.OwnedReference));
        await AssertDelete(
            async, contextFactory.CreateDbContext,
            context => context.Set<Owner>(), rowsAffectedCount: 0);
    }

    // Composing the OrderBy().Skip() operators causes the query to not be natively translatable as a simple DELETE (in most databases),
    // causing a subquery pushdown (WHERE Id IN (...)).
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Delete_with_owned_collection_and_non_natively_translatable_query(bool async)
    {
        var contextFactory =
            await InitializeNonSharedTest<Context28671>(onModelCreating: mb => mb.Entity<Owner>().Ignore(e => e.OwnedReference));
        await AssertDelete(
            async, contextFactory.CreateDbContext,
            context => context.Set<Owner>().OrderBy(o => o.Title).Skip(1), rowsAffectedCount: 0);
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Delete_aggregate_root_when_table_sharing_with_owned(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<Context28671>();
        await AssertDelete(
            async, contextFactory.CreateDbContext,
            context => context.Set<Owner>(), rowsAffectedCount: 0);
    }

    [Theory, MemberData(nameof(IsAsyncData))] // #33937, #33946
    public virtual async Task Replace_ColumnExpression_in_column_setter(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<Context28671>();

        await AssertUpdate(
            async,
            contextFactory.CreateDbContext,
            ss => ss.Set<Owner>().SelectMany(e => e.OwnedCollections),
            s => s.SetProperty(o => o.Value, "SomeValue"),
            rowsAffectedCount: 0);
    }

    protected class Context28671(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Owner>(b =>
            {
                b.OwnsOne(e => e.OwnedReference);
                b.OwnsMany(e => e.OwnedCollections);
            });
    }

    public class Owner
    {
        public int Id { get; set; }
        public string? Title { get; set; }

        public OwnedReference? OwnedReference { get; set; }
        public List<OwnedCollection> OwnedCollections { get; set; } = null!;
    }

    public class OwnedReference
    {
        public int Number { get; set; }
        public string? Value { get; set; }
    }

    public class OwnedCollection
    {
        public string? Value { get; set; }
    }

    public class OtherReference
    {
        public int Id { get; set; }
        public int Number { get; set; }
        public string? Title { get; set; }
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Update_non_owned_property_on_entity_with_owned(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<Context28671>(
            onModelCreating: mb => mb.Entity<Owner>().OwnsOne(o => o.OwnedReference));

        await AssertUpdate(
            async,
            contextFactory.CreateDbContext,
            ss => ss.Set<Owner>(),
            s => s.SetProperty(o => o.Title, "SomeValue"),
            rowsAffectedCount: 0);
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Update_non_owned_property_on_entity_with_owned2(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<Context28671>(
            onModelCreating: mb => mb.Entity<Owner>().OwnsOne(o => o.OwnedReference));

        await AssertUpdate(
            async,
            contextFactory.CreateDbContext,
            ss => ss.Set<Owner>(),
            s => s.SetProperty(o => o.Title, o => o.Title + "_Suffix"),
            rowsAffectedCount: 0);
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Update_non_owned_property_on_entity_with_owned_in_join(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<Context28671>(
            onModelCreating: mb => mb.Entity<Owner>().OwnsOne(o => o.OwnedReference));

        await AssertUpdate(
            async,
            contextFactory.CreateDbContext,
            ss => ss.Set<Owner>().Join(ss.Set<Owner>(), o => o.Id, i => i.Id, (o, i) => new { Outer = o, Inner = i }),
            s => s.SetProperty(t => t.Outer.Title, "NewValue"),
            rowsAffectedCount: 0);
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Update_owned_and_non_owned_properties_with_table_sharing(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<Context28671>(
            onModelCreating: mb => mb.Entity<Owner>().OwnsOne(o => o.OwnedReference));

        await AssertUpdate(
            async,
            contextFactory.CreateDbContext,
            ss => ss.Set<Owner>(),
            s => s
                .SetProperty(o => o.Title, o => o.OwnedReference!.Number.ToString())
                .SetProperty(o => o.OwnedReference!.Number, o => o.Title!.Length),
            rowsAffectedCount: 0);
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Delete_entity_with_auto_include(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<Context30572>();
        await AssertDelete(async, contextFactory.CreateDbContext, ss => ss.Set<Context30572_Principal>(), rowsAffectedCount: 0);
    }

    protected class Context30572(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Context30572_Principal>().Navigation(o => o.Dependent).AutoInclude();
    }

    public class Context30572_Principal
    {
        public int Id { get; set; }
        public string? Title { get; set; }

        public Context30572_Dependent? Dependent { get; set; }
    }

    public class Context30572_Dependent
    {
        public int Id { get; set; }

        public int Number { get; set; }
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Delete_predicate_based_on_optional_navigation(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<Context28745>();
        await AssertDelete(
            async, contextFactory.CreateDbContext,
            context => context.Posts.Where(p => p.Blog!.Title!.StartsWith("Arthur")), rowsAffectedCount: 1);
    }

    protected class Context28745(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Blog> Blogs
            => Set<Blog>();

        public DbSet<Post> Posts
            => Set<Post>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Blog>()
                .HasData(new Blog { Id = 1, Title = "Arthur" }, new Blog { Id = 2, Title = "Brice" });

            modelBuilder.Entity<Post>()
                .HasData(
                    new { Id = 1, BlogId = 1 },
                    new { Id = 2, BlogId = 2 },
                    new { Id = 3, BlogId = 2 });
        }
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Update_with_alias_uniquification_in_setter_subquery(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<Context31078>();
        await AssertUpdate(
            async,
            contextFactory.CreateDbContext,
            ss => ss.Orders.Where(o => o.Id == 1)
                .Select(o => new { Order = o, Total = o.OrderProducts.Sum(op => op.Amount) }),
            s => s.SetProperty(x => x.Order.Total, x => x.Total),
            rowsAffectedCount: 1);
    }

    protected class Context31078(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Order> Orders
            => Set<Order>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Order>(b =>
            {
                b.Property(o => o.Id).ValueGeneratedNever();
                b.HasData(new Order { Id = 1 });
            });

            modelBuilder.Entity<OrderProduct>(b =>
            {
                b.Property(op => op.Id).ValueGeneratedNever();
                b.HasData(
                    new OrderProduct { Id = 1, Amount = 8 },
                    new OrderProduct { Id = 2, Amount = 9 });
            });
        }
    }

    public class Order
    {
        public int Id { get; set; }
        public int Total { get; set; }
        public ICollection<OrderProduct> OrderProducts { get; set; } = [];
    }

    public class OrderProduct
    {
        public int Id { get; set; }
        public int Amount { get; set; }
    }

    // A null key doesn't match anything in a LINQ join, not even another null.
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Update_with_join_on_nullable_key(bool async)
        => AssertUpdateWithNullableKeys(
            async,
            context => context.Blogs.Join(context.Posts, b => b.OwnerId, p => p.AuthorId, (b, p) => new { Blog = b, Post = p }),
            s => s.SetProperty(x => x.Blog.Name, "New"),
            expectedNames: ["New", "Old", "New", "Old"]);

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Update_with_join_on_nullable_key_and_setter_from_other_table(bool async)
        => AssertUpdateWithNullableKeys(
            async,
            context => context.Blogs.Join(context.Posts, b => b.OwnerId, p => p.AuthorId, (b, p) => new { Blog = b, Post = p }),
            s => s.SetProperty(x => x.Blog.Name, x => x.Post.Title),
            expectedNames: ["P1", "Old", "P3", "Old"]);

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Update_with_join_on_nullable_key_when_target_is_inner(bool async)
        => AssertUpdateWithNullableKeys(
            async,
            context => context.Posts.Join(context.Blogs, p => p.AuthorId, b => b.OwnerId, (p, b) => new { Blog = b, Post = p }),
            s => s.SetProperty(x => x.Blog.Name, "New"),
            expectedNames: ["New", "Old", "New", "Old"]);

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Update_with_two_joins_on_nullable_key(bool async)
        => AssertUpdateWithNullableKeys(
            async,
            context => context.Blogs
                .Join(context.Posts, b => b.OwnerId, p => p.AuthorId, (b, p) => new { Blog = b, Post = p })
                .Join(context.Posts, x => x.Blog.Lang, p => p.Lang, (x, p) => new { x.Blog, x.Post, OtherPost = p }),
            s => s.SetProperty(x => x.Blog.Name, "New"),
            expectedNames: ["New", "Old", "Old", "Old"]);

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Update_with_join_to_subquery_on_nullable_key(bool async)
        => AssertUpdateWithNullableKeys(
            async,
            context => context.Blogs
                .Join(
                    context.Posts.OrderBy(p => p.Id).Take(3), b => b.OwnerId, p => p.AuthorId, (b, p) => new { Blog = b, Post = p }),
            s => s.SetProperty(x => x.Blog.Name, "New"),
            expectedNames: ["New", "Old", "New", "Old"]);

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Update_with_join_and_left_join_on_nullable_keys(bool async)
        => AssertUpdateWithNullableKeys(
            async,
            context => context.Blogs
                .Join(context.Posts, b => b.OwnerId, p => p.AuthorId, (b, p) => new { Blog = b, Post = p })
                .LeftJoin(context.Posts, x => x.Post.Lang, p => p.Lang, (x, p) => new { x.Blog, x.Post, OtherPost = p }),
            s => s.SetProperty(x => x.Blog.Name, "New"),
            expectedNames: ["New", "Old", "New", "Old"]);

    // The join key doesn't match when it is null, but the C# equality on Lang does (blog 3).
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Update_with_join_on_nullable_key_and_equality_on_nullable_columns_in_Where(bool async)
        => AssertUpdateWithNullableKeys(
            async,
            context => context.Blogs
                .Join(context.Posts, b => b.OwnerId, p => p.AuthorId, (b, p) => new { Blog = b, Post = p })
                .Where(x => x.Blog.Lang == x.Post.Lang),
            s => s.SetProperty(x => x.Blog.Name, "New"),
            expectedNames: ["New", "Old", "New", "Old"]);

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Update_with_left_join_on_nullable_key(bool async)
        => AssertUpdateWithNullableKeys(
            async,
            context => context.Blogs
                .LeftJoin(context.Posts, b => b.OwnerId, p => p.AuthorId, (b, p) => new { Blog = b, Post = p })
                .Where(x => x.Post != null),
            s => s.SetProperty(x => x.Blog.Name, "New"),
            expectedNames: ["New", "Old", "New", "Old"]);

    // Anonymous types are equal when their members are, so null does match null here.
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Update_with_join_on_anonymous_nullable_key(bool async)
        => AssertUpdateWithNullableKeys(
            async,
            context => context.Blogs
                .Join(
                    context.Posts, b => new { Key = b.OwnerId }, p => new { Key = p.AuthorId }, (b, p) => new { Blog = b, Post = p }),
            s => s.SetProperty(x => x.Blog.Name, "New"),
            expectedNames: ["New", "New", "New", "Old"]);

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Update_with_join_on_composite_nullable_key(bool async)
        => AssertUpdateWithNullableKeys(
            async,
            context => context.Blogs
                .Join(
                    context.Posts,
                    b => new { Key = b.OwnerId, b.Lang },
                    p => new { Key = p.AuthorId, p.Lang },
                    (b, p) => new { Blog = b, Post = p }),
            s => s.SetProperty(x => x.Blog.Name, "New"),
            expectedNames: ["New", "New", "New", "Old"]);

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Update_with_join_on_composite_key_with_one_nullable_part(bool async)
        => AssertUpdateWithNullableKeys(
            async,
            context => context.Blogs
                .Join(
                    context.Posts,
                    b => new { Key = b.OwnerId, b.Id },
                    p => new { Key = p.AuthorId, p.Id },
                    (b, p) => new { Blog = b, Post = p }),
            s => s.SetProperty(x => x.Blog.Name, "New"),
            expectedNames: ["New", "New", "New", "Old"]);

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Update_with_cross_join_and_equality_on_nullable_columns(bool async)
        => AssertUpdateWithNullableKeys(
            async,
            context => context.Blogs
                .SelectMany(b => context.Posts, (b, p) => new { Blog = b, Post = p })
                .Where(x => x.Blog.OwnerId == x.Post.AuthorId),
            s => s.SetProperty(x => x.Blog.Name, "New"),
            expectedNames: ["New", "New", "New", "Old"]);

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Update_with_two_joins_on_anonymous_nullable_keys_and_OR_in_Where(bool async)
        => AssertUpdateWithNullableKeys(
            async,
            context => context.Blogs
                .Join(
                    context.Posts, b => new { Key = b.OwnerId }, p => new { Key = p.AuthorId }, (b, p) => new { Blog = b, Post = p })
                .Join(
                    context.Posts, x => new { x.Blog.Lang }, p => new { p.Lang }, (x, p) => new { x.Blog, x.Post, OtherPost = p })
                .Where(x => x.Blog.Id == 2 || x.Blog.OwnerId == 30),
            s => s.SetProperty(x => x.Blog.Name, "New"),
            expectedNames: ["Old", "New", "New", "Old"]);

    // The expected rows come from the query itself, since it doesn't match null to null here, unlike LINQ to Objects.
    // See https://github.com/prolepsis-dotnet/efcore/issues/77.
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Update_with_SelectMany_filtered_by_equality_on_nullable_columns_updates_rows_returned_by_query(bool async)
    {
        var contextFactory = await InitializeNullableKeysTest();

        await TestHelpers.ExecuteWithStrategyInTransactionAsync(
            contextFactory.CreateDbContext, UseTransaction,
            async context =>
            {
                var query = context.Blogs.SelectMany(
                    b => context.Posts.Where(p => p.AuthorId == b.OwnerId), (b, p) => new { Blog = b, Post = p });
                var expectedIds = await query.Select(x => x.Blog.Id).ToListAsync();
                Assert.NotEmpty(expectedIds);

                var rowsAffected = async
                    ? await query.ExecuteUpdateAsync(s => s.SetProperty(x => x.Blog.Name, "New"))
                    : query.ExecuteUpdate(s => s.SetProperty(x => x.Blog.Name, "New"));

                var updatedIds = await context.Blogs.Where(b => b.Name == "New").Select(b => b.Id).ToListAsync();
                Assert.Equal(expectedIds.Order(), updatedIds.Order());
                Assert.Equal(expectedIds.Count, rowsAffected);
            });
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Delete_with_join_on_nullable_key(bool async)
    {
        var contextFactory = await InitializeNullableKeysTest();

        await TestHelpers.ExecuteWithStrategyInTransactionAsync(
            contextFactory.CreateDbContext, UseTransaction,
            async context =>
            {
                Assert.Equal([1, 2, 3, 4], await context.Blogs.OrderBy(b => b.Id).Select(b => b.Id).ToListAsync());

                var query = context.Blogs.Join(context.Posts, b => b.OwnerId, p => p.AuthorId, (b, p) => b);
                Assert.Equal(2, async ? await query.ExecuteDeleteAsync() : query.ExecuteDelete());

                Assert.Equal([2, 4], await context.Blogs.OrderBy(b => b.Id).Select(b => b.Id).ToListAsync());
            });
    }

    // Nothing reads the principal, but its join must be kept: the left join can't come first in the FROM clause.
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Update_with_unused_join_to_required_principal_and_uncorrelated_left_join(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<RequiredPrincipalContext>(
            seed: async context =>
            {
                context.AddRange(
                    new RequiredPrincipalContext.Blog { Id = 1 },
                    new RequiredPrincipalContext.Post { Id = 1, Title = "Old", BlogId = 1 },
                    new RequiredPrincipalContext.Post { Id = 2, Title = "Old", BlogId = 1 },
                    new RequiredPrincipalContext.Setting { Id = 1, Value = 10, Name = "Ten" });
                await context.SaveChangesAsync();
            });

        int? value = 10;

        await TestHelpers.ExecuteWithStrategyInTransactionAsync(
            contextFactory.CreateDbContext, UseTransaction,
            async context =>
            {
                Assert.Equal(["Old", "Old"], await context.Posts.OrderBy(p => p.Id).Select(p => p.Title).ToListAsync());

                var query = context.Posts
                    .Join(context.Blogs, p => p.BlogId, b => b.Id, (p, b) => new { Post = p, Blog = b })
                    .LeftJoin(context.Settings, x => value, s => s.Value, (x, s) => new { x.Post, x.Blog, Setting = s });
                var rowsAffected = async
                    ? await query.ExecuteUpdateAsync(s => s.SetProperty(x => x.Post.Title, x => x.Setting!.Name ?? "New"))
                    : query.ExecuteUpdate(s => s.SetProperty(x => x.Post.Title, x => x.Setting!.Name ?? "New"));

                Assert.Equal(["Ten", "Ten"], await context.Posts.OrderBy(p => p.Id).Select(p => p.Title).ToListAsync());
                Assert.Equal(2, rowsAffected);
            });
    }

    protected class RequiredPrincipalContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Blog> Blogs
            => Set<Blog>();

        public DbSet<Post> Posts
            => Set<Post>();

        public DbSet<Setting> Settings
            => Set<Setting>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Blog>().Property(b => b.Id).ValueGeneratedNever();
            modelBuilder.Entity<Post>().Property(p => p.Id).ValueGeneratedNever();
            modelBuilder.Entity<Post>().HasOne<Blog>().WithMany().HasForeignKey(p => p.BlogId);
            modelBuilder.Entity<Setting>().Property(s => s.Id).ValueGeneratedNever();
        }

        public class Blog
        {
            public int Id { get; set; }
        }

        public class Post
        {
            public int Id { get; set; }
            public string Title { get; set; } = null!;
            public int BlogId { get; set; }
        }

        public class Setting
        {
            public int Id { get; set; }
            public int? Value { get; set; }
            public string? Name { get; set; }
        }
    }

    protected async Task AssertUpdateWithNullableKeys<TResult>(
        bool async,
        Func<NullableKeysContext, IQueryable<TResult>> query,
        Action<UpdateSettersBuilder<TResult>> setPropertyCalls,
        string[] expectedNames,
        Action<DbContextOptionsBuilder>? onConfiguring = null)
        where TResult : class
    {
        var contextFactory = await InitializeNullableKeysTest(onConfiguring);

        await TestHelpers.ExecuteWithStrategyInTransactionAsync(
            contextFactory.CreateDbContext, UseTransaction,
            async context =>
            {
                Assert.Equal(["Old", "Old", "Old", "Old"], await context.Blogs.OrderBy(b => b.Id).Select(b => b.Name).ToListAsync());

                var processedQuery = query(context);
                var rowsAffected = async
                    ? await processedQuery.ExecuteUpdateAsync(setPropertyCalls)
                    : processedQuery.ExecuteUpdate(setPropertyCalls);

                Assert.Equal(expectedNames, await context.Blogs.OrderBy(b => b.Id).Select(b => b.Name).ToListAsync());
                Assert.Equal(expectedNames.Count(n => n != "Old"), rowsAffected);
            });
    }

    private Task<ContextFactory<NullableKeysContext>> InitializeNullableKeysTest(Action<DbContextOptionsBuilder>? onConfiguring = null)
        => InitializeNonSharedTest<NullableKeysContext>(
            onConfiguring: onConfiguring,
            seed: async context =>
            {
                context.AddRange(
                    new NullableKeysContext.Blog { Id = 1, OwnerId = 10, Lang = "en" },
                    new NullableKeysContext.Blog { Id = 2, OwnerId = null, Lang = "en" },
                    new NullableKeysContext.Blog { Id = 3, OwnerId = 30, Lang = null },
                    new NullableKeysContext.Blog { Id = 4, OwnerId = 40, Lang = "fr" },
                    new NullableKeysContext.Post { Id = 1, Title = "P1", AuthorId = 10, Lang = "en" },
                    new NullableKeysContext.Post { Id = 2, Title = "P2", AuthorId = null, Lang = "en" },
                    new NullableKeysContext.Post { Id = 3, Title = "P3", AuthorId = 30, Lang = null });
                await context.SaveChangesAsync();
            });

    protected class NullableKeysContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Blog> Blogs
            => Set<Blog>();

        public DbSet<Post> Posts
            => Set<Post>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Blog>().Property(b => b.Id).ValueGeneratedNever();
            modelBuilder.Entity<Post>().Property(p => p.Id).ValueGeneratedNever();
        }

        public class Blog
        {
            public int Id { get; set; }
            public string Name { get; set; } = "Old";
            public int? OwnerId { get; set; }
            public string? Lang { get; set; }
        }

        public class Post
        {
            public int Id { get; set; }
            public string Title { get; set; } = null!;
            public int? AuthorId { get; set; }
            public string? Lang { get; set; }
        }
    }

    public class Blog
    {
        public int Id { get; set; }
        public string? Title { get; set; }
        public int Rating { get; set; }
        public DateTime CreationTimestamp { get; set; }

        public virtual ICollection<Post> Posts { get; } = [];
    }

    public class Post
    {
        public int Id { get; set; }
        public virtual Blog? Blog { get; set; }
    }

    #region HelperMethods

    public Task AssertDelete<TContext, TResult>(
        bool async,
        Func<TContext> contextCreator,
        Func<TContext, IQueryable<TResult>> query,
        int rowsAffectedCount)
        where TContext : DbContext
        => TestHelpers.ExecuteWithStrategyInTransactionAsync(
            contextCreator, UseTransaction,
            async context =>
            {
                var processedQuery = query(context);

                var result = async
                    ? await processedQuery.ExecuteDeleteAsync()
                    : processedQuery.ExecuteDelete();

                Assert.Equal(rowsAffectedCount, result);
            });

    public Task AssertUpdate<TContext, TResult>(
        bool async,
        Func<TContext> contextCreator,
        Func<TContext, IQueryable<TResult>> query,
        Action<UpdateSettersBuilder<TResult>> setPropertyCalls,
        int rowsAffectedCount)
        where TResult : class
        where TContext : DbContext
        => TestHelpers.ExecuteWithStrategyInTransactionAsync(
            contextCreator, UseTransaction,
            async context =>
            {
                var processedQuery = query(context);

                var result = async
                    ? await processedQuery.ExecuteUpdateAsync(setPropertyCalls)
                    : processedQuery.ExecuteUpdate(setPropertyCalls);

                Assert.Equal(rowsAffectedCount, result);
            });

    public abstract void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction);

    #endregion
}
