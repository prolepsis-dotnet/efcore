// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.EntityFrameworkCore.ChangeTracking.Internal;
using Microsoft.EntityFrameworkCore.InMemory.Query.Internal;
using Microsoft.EntityFrameworkCore.InMemory.Storage.Internal;

namespace Microsoft.EntityFrameworkCore.Query;

/// <summary>
///     A provider can override <see cref="QueryContext.StartTracking" /> to track the entities later, and return null until then.
///     The MongoDB provider does. The query must then return the instances that it created.
/// </summary>
public class DeferredTrackingInMemoryTest
{
    [Theory, InlineData(false), InlineData(true)]
    public async Task Tracking_query_returns_entities_when_StartTracking_returns_null(bool async)
    {
        using var context = await CreateSeededContext();

        var query = context.Blogs.OrderBy(b => b.Id);
        var blogs = async ? await query.ToListAsync() : query.ToList();

        Assert.Equal(["One", "Two"], blogs.Select(b => b.Name));
        Assert.IsType<SpecialBlog>(blogs[1]);
        Assert.Empty(context.ChangeTracker.Entries());
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Tracking_query_for_several_entities_returns_them_when_StartTracking_returns_null(bool async)
    {
        using var context = await CreateSeededContext();

        var query = from b in context.Blogs
                    join p in context.Set<Post>() on b.Id equals p.BlogId into posts
                    from p in posts.DefaultIfEmpty()
                    orderby b.Id
                    select new { Blog = b, Post = p };
        var results = async ? await query.ToListAsync() : query.ToList();

        Assert.Equal(["One", "Two"], results.Select(r => r.Blog.Name));
        Assert.Equal("Post", results[0].Post.Title);
        Assert.Null(results[1].Post);
        Assert.Empty(context.ChangeTracker.Entries());
    }

    private static async Task<BlogContext> CreateSeededContext()
    {
        var name = Guid.NewGuid().ToString();
        using (var context = new BlogContext(name))
        {
            context.AddRange(
                new Blog { Id = 1, Name = "One" },
                new SpecialBlog { Id = 2, Name = "Two" },
                new Post { Id = 1, BlogId = 1, Title = "Post" });
            await context.SaveChangesAsync();
        }

        return new BlogContext(name);
    }

    private class BlogContext(string name) : DbContext
    {
        public DbSet<Blog> Blogs
            => Set<Blog>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder
                .UseInMemoryDatabase(name)
                .ReplaceService<IQueryContextFactory, DeferredTrackingQueryContextFactory>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Blog>().Property(b => b.Id).ValueGeneratedNever();
            modelBuilder.Entity<SpecialBlog>();
            modelBuilder.Entity<Post>().Property(p => p.Id).ValueGeneratedNever();
        }
    }

    private class Blog
    {
        public int Id { get; set; }
        public string Name { get; set; } = null!;
    }

    private class SpecialBlog : Blog;

    private class Post
    {
        public int Id { get; set; }
        public int BlogId { get; set; }
        public string Title { get; set; } = null!;
    }

    private class DeferredTrackingQueryContextFactory(QueryContextDependencies dependencies, IInMemoryStoreProvider storeProvider)
        : InMemoryQueryContextFactory(dependencies, storeProvider)
    {
        private readonly IInMemoryStoreProvider _storeProvider = storeProvider;

        public override QueryContext Create()
            => new DeferredTrackingQueryContext(Dependencies, _storeProvider.Store);
    }

    private class DeferredTrackingQueryContext(QueryContextDependencies dependencies, IInMemoryStore store)
        : InMemoryQueryContext(dependencies, store)
    {
        public override InternalEntityEntry StartTracking(IEntityType entityType, object entity, in ISnapshot snapshot)
            => null!;
    }
}
