// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Query;

public class AdHocNavigationsQueryInMemoryTest(NonSharedFixture fixture) : AdHocNavigationsQueryTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => InMemoryTestStoreFactory.Instance;

    [Fact]
    public virtual async Task Same_filtered_include_over_a_list_as_queryable_can_be_written_twice()
    {
        var contextFactory = await InitializeNonSharedTest<ContextFilteredInclude>(seed: c => c.SeedAsync());

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#614", "The filters", async () =>
            {
                using var context = contextFactory.CreateDbContext();
                var ids = new List<int> { 11 };

                var blog = await context.Set<ContextFilteredInclude.Blog>()
                    .Include(b => b.Posts.Where(p => ids.AsQueryable().Contains(p.Id))).ThenInclude(p => p.Tags)
                    .Include(b => b.Posts.Where(p => ids.AsQueryable().Contains(p.Id))).ThenInclude(p => p.Comments)
                    .AsNoTracking()
                    .SingleAsync();

                var post = Assert.Single(blog.Posts);
                Assert.Equal(11, post.Id);
                Assert.Single(post.Tags);
                Assert.Single(post.Comments);
            });
    }

    protected class ContextFilteredInclude(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Blog>();

        public Task SeedAsync()
        {
            Add(
                new Blog
                {
                    Id = 1,
                    Posts =
                    [
                        new Post { Id = 11, Tags = [new Tag { Id = 1 }], Comments = [new Comment { Id = 1 }] },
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
}
