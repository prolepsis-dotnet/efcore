// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     What happens between <c>SaveChanges(acceptAllChangesOnSuccess: false)</c> and <c>AcceptAllChanges</c> or the next save, with
///     keys that the database generates, and graphs that are taken out of the context and added again.
/// </summary>
public abstract class AcceptLaterOrderUpdatesTestBase(NonSharedFixture fixture) : RelationshipUpdatesTestBase(fixture)
{
    protected override string NonSharedStoreName
        => "AcceptLaterOrderUpdates";

    // The tests have transactions of their own, so nothing is retried
    protected override DbContextOptionsBuilder AddNonSharedOptions(DbContextOptionsBuilder builder)
    {
        var options = base.AddNonSharedOptions(builder);
        ((IDbContextOptionsBuilderInfrastructure)options).AddOrUpdateExtension(
            RelationalOptionsExtension.Extract(options.Options)
                .WithExecutionStrategyFactory(d => new NonRetryingExecutionStrategy(d)));

        return options;
    }

    private const string Seeded = "seed{p0()[]}";
    private const string Mine = "mine{p1(c1,c2)[L1] p2()[] header info}";
    private const string Other = "other{p1(c1,c2)[L1] p2()[] header info}";

    public static IEnumerable<object[]> RollbackData
        => from detect in new[] { true, false }
           from existing in new[] { false, true }
           from again in new[] { "save", "save and accept later" }
           from keysTaken in new[] { false, true }
           select new object[] { detect, existing, again, keysTaken };

    // Save without accepting in a transaction, roll back, and save again. The second save detects the changes while the context
    // still has the values of the first one, or nothing detects them. Another user may take the rolled back keys meanwhile; without
    // that, a database that reuses them gives them out again.
    [Theory, MemberData(nameof(RollbackData))]
    public virtual async Task Save_again_after_rollback_without_accepting(bool detect, bool existing, string again, bool keysTaken)
    {
        var factory = await InitializeBlogs();

        await Marked(
            RollbackFailure(detect, existing, again, keysTaken),
            () => SaveAgainAfterRollback(factory, detect, existing, again, keysTaken));
    }

    protected virtual (string Issue, string Error)? RollbackFailure(bool detect, bool existing, string again, bool keysTaken)
        => null;

    private async Task SaveAgainAfterRollback(
        ContextFactory<DbContext> factory,
        bool detect,
        bool existing,
        string again,
        bool keysTaken)
    {
        using var context = factory.CreateDbContext();
        Blog blog;
        if (existing)
        {
            // The blog is stored already, its new posts need the key that is generated for the first of them
            blog = await context.Set<Blog>().Include(e => e.Posts).SingleAsync();
            var added = NewBlog("mine");
            blog.Posts.AddRange(added.Posts);
        }
        else
        {
            blog = NewBlog("mine");
            context.Add(blog);
        }

        using (var transaction = await context.Database.BeginTransactionAsync())
        {
            await context.SaveChangesAsync(acceptAllChangesOnSuccess: false);
            await transaction.RollbackAsync();
        }

        context.ChangeTracker.AutoDetectChangesEnabled = detect;

        if (keysTaken)
        {
            using var other = factory.CreateDbContext();
            other.Add(NewBlog("other"));
            await other.SaveChangesAsync();
        }

        if (again == "save")
        {
            await SaveOrFailAsync(context, acceptAllChanges: true);
        }
        else
        {
            using var transaction = await context.Database.BeginTransactionAsync();
            await SaveOrFailAsync(context, acceptAllChanges: false);
            await transaction.CommitAsync();
            context.ChangeTracker.AcceptAllChanges();
        }

        await AssertStored(
            factory,
            keysTaken ? Other : null,
            existing ? "seed{p0()[] p1(c1,c2)[L1] p2()[]}" : Mine,
            existing ? null : Seeded);
        await VerifySavedAsync(context);
    }

    public static IEnumerable<object[]> ChangeAfterSaveData
        => from change in new[]
           {
               "move a comment", "add a comment", "link a label", "remove a comment", "new post"
           }
           from existing in new[] { false, true }
           select new object[] { change, existing };

    // Save without accepting, then change the relationships of the new rows, roll back and save again.
    [Theory, MemberData(nameof(ChangeAfterSaveData))]
    public virtual async Task Relationships_changed_before_rollback_are_saved_with_the_new_keys(string change, bool existing)
    {
        var factory = await InitializeBlogs();

        var failure = ChangeAfterSaveFailure(change, existing);
        await Marked(
            failure == null ? null : ("prolepsis-dotnet/efcore#518", failure),
            () => ChangeRelationshipsBeforeRollback(factory, change, existing));
    }

    // A dependent that is new to the context after the first save, or that is given another principal by navigation, gets the
    // principal's key as a store-generated value. The next save discards those values and there is no temporary value under them, so
    // the foreign key is 0.
    protected virtual string? ChangeAfterSaveFailure(string change, bool existing)
        => (change, existing) switch
        {
            ("move a comment" or "add a comment", _) => "Saving failed for Comment(PostId=0): foreign key",
            ("link a label", _) => "Saving failed for LabelPost(LabelsId=0, PostsId=0): foreign key",
            ("new post", false) => "Saving failed for Post(BlogId=0): foreign key",
            _ => null
        };

    private async Task ChangeRelationshipsBeforeRollback(ContextFactory<DbContext> factory, string change, bool existing)
    {
        using var context = factory.CreateDbContext();
        Blog blog;
        var added = NewBlog("mine");
        var post1 = added.Posts[0];
        var post2 = added.Posts[1];
        if (existing)
        {
            blog = await context.Set<Blog>().Include(e => e.Posts).SingleAsync();
            blog.Posts.AddRange(added.Posts);
        }
        else
        {
            blog = added;
            context.Add(blog);
        }

        var first = post1.Comments[0];
        var posts = "p1(c1,c2)[L1] p2()[]";
        using (var transaction = await context.Database.BeginTransactionAsync())
        {
            await context.SaveChangesAsync(acceptAllChangesOnSuccess: false);

            switch (change)
            {
                case "move a comment":
                    post1.Comments.Remove(first);
                    post2.Comments.Add(first);
                    posts = "p1(c2)[L1] p2(c1)[]";
                    break;
                case "add a comment":
                    post2.Comments.Add(new Comment { Text = "c3" });
                    posts = "p1(c1,c2)[L1] p2(c3)[]";
                    break;
                case "link a label":
                    post2.Labels.Add(post1.Labels[0]);
                    posts = "p1(c1,c2)[L1] p2()[L1]";
                    break;
                case "remove a comment":
                    context.Remove(first);
                    posts = "p1(c2)[L1] p2()[]";
                    break;
                default:
                    blog.Posts.Add(new Post { Title = "p3", Comments = [new Comment { Text = "c3" }] });
                    posts = "p1(c1,c2)[L1] p2()[] p3(c3)[]";
                    break;
            }

            context.ChangeTracker.DetectChanges();
            await transaction.RollbackAsync();
        }

        using (var other = factory.CreateDbContext())
        {
            other.Add(NewBlog("other"));
            await other.SaveChangesAsync();
        }

        await SaveOrFailAsync(context, acceptAllChanges: true);

        await AssertStored(
            factory,
            Other,
            existing ? "seed{p0()[] " + posts + "}" : "mine{" + posts + " header info}",
            existing ? null : Seeded);
        await VerifySavedAsync(context);
    }

    // Whether the database gives a key that was rolled back to the next row
    protected virtual bool ReusesRolledBackKeys
        => false;

    // The application copied the key of a post that was rolled back afterwards, and EF Core saves the value that was set. The database
    // refuses it, or it is the key of another post by now.
    [Theory, InlineData(false, false), InlineData(false, true), InlineData(true, false), InlineData(true, true)]
    public virtual async Task Foreign_key_that_was_copied_before_rollback_is_saved_as_it_is(bool move, bool existing)
    {
        var factory = await InitializeBlogs();

        using var context = factory.CreateDbContext();
        var added = NewBlog("mine");
        if (existing)
        {
            (await context.Set<Blog>().Include(e => e.Posts).SingleAsync()).Posts.AddRange(added.Posts);
        }
        else
        {
            context.Add(added);
        }

        var comment = move ? added.Posts[0].Comments[0] : new Comment { Text = "c3" };
        int copiedKey;
        using (var transaction = await context.Database.BeginTransactionAsync())
        {
            await context.SaveChangesAsync(acceptAllChangesOnSuccess: false);

            copiedKey = context.Entry(added.Posts[1]).Property(e => e.Id).CurrentValue;
            if (move)
            {
                context.Entry(comment).Property(e => e.PostId).CurrentValue = copiedKey;
            }
            else
            {
                comment.PostId = copiedKey;
                context.Add(comment);
            }

            context.ChangeTracker.DetectChanges();
            await transaction.RollbackAsync();
        }

        using (var other = factory.CreateDbContext())
        {
            other.Add(NewBlog("other"));
            await other.SaveChangesAsync();
        }

        if (ReusesRolledBackKeys)
        {
            await SaveOrFailAsync(context, acceptAllChanges: true);

            var posts = move ? "p1(c2)[L1] p2()[]" : "p1(c1,c2)[L1] p2()[]";
            await AssertStored(
                factory,
                $"other{{p1(c1,c2)[L1] p2({comment.Text})[] header info}}",
                existing ? "seed{p0()[] " + posts + "}" : "mine{" + posts + " header info}",
                existing ? null : Seeded);
        }
        else
        {
            var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

            Assert.Contains("FK_Comment_Post_PostId", exception.InnerException!.Message);
            Assert.Equal(
                copiedKey, exception.Entries.Single(e => e.Entity == comment).Property(nameof(Comment.PostId)).CurrentValue);
            await AssertStored(factory, Other, Seeded);
        }
    }

    public static IEnumerable<object[]> AcceptData
        => from read in new[] { "nothing", "DetectChanges", "Entry" }
           from change in new[] { "add", "modify and delete" }
           select new object[] { read, change };

    [Theory, MemberData(nameof(AcceptData))]
    public virtual async Task Accept_after_the_context_was_read(string read, string change)
    {
        var factory = await InitializeBlogs();

        await AcceptAfterRead(factory, read, change);
    }

    private async Task AcceptAfterRead(ContextFactory<DbContext> factory, string read, string change)
    {
        using var context = factory.CreateDbContext();
        Blog blog;
        string expected;
        if (change == "add")
        {
            blog = NewBlog("mine");
            context.Add(blog);
            expected = Mine;
        }
        else
        {
            blog = await context.Set<Blog>().Include(e => e.Posts).SingleAsync();
            context.Remove(blog.Posts.Single());
            blog.Posts.Add(NewBlog("mine").Posts[0]);
            blog.Header = new Header();
            blog.Info = new BlogInfo { Text = "info" };
            expected = "seed{p1(c1,c2)[L1] header info}";
        }

        await context.SaveChangesAsync(acceptAllChangesOnSuccess: false);
        Read(context, blog, read);
        context.ChangeTracker.AcceptAllChanges();

        await AssertStored(factory, expected, change == "add" ? Seeded : null);
        await VerifySavedAsync(context);
    }

    public static IEnumerable<object[]> QueryBeforeAcceptData
        => from query in new[] { "Find", "query by title", "all with posts", "Find post", "Find with Guid key" }
           from async in new[] { false, true }
           select new object[] { query, async };

    // The new rows are read in the transaction that inserted them, before the changes are accepted.
    [Theory, MemberData(nameof(QueryBeforeAcceptData))]
    public virtual async Task Query_between_save_and_accept_returns_the_tracked_instance(string query, bool async)
    {
        var factory = await InitializeBlogs();

        await QueryBeforeAccept(factory, query, async);
    }

    private async Task QueryBeforeAccept(ContextFactory<DbContext> factory, string query, bool async)
    {
        using var context = factory.CreateDbContext();
        var blog = NewBlog("mine");
        var sticker = new Sticker { Name = "mine" };
        context.AddRange(blog, sticker);

        using (var transaction = await context.Database.BeginTransactionAsync())
        {
            if (async)
            {
                await context.SaveChangesAsync(acceptAllChangesOnSuccess: false);
            }
            else
            {
                context.SaveChanges(acceptAllChangesOnSuccess: false);
            }

            var blogId = (int)context.Entry(blog).Property(e => e.Id).CurrentValue;
            object? found;
            object expected = blog;
            switch (query)
            {
                case "Find":
                    found = async ? await context.FindAsync<Blog>(blogId) : context.Find<Blog>(blogId);
                    break;
                case "query by title":
                    found = async
                        ? await context.Set<Blog>().SingleAsync(e => e.Title == "mine")
                        : context.Set<Blog>().Single(e => e.Title == "mine");
                    break;
                case "all with posts":
                    var blogs = context.Set<Blog>().Include(e => e.Posts).Where(e => e.Title == "mine");
                    found = async ? (await blogs.ToListAsync()).Single() : blogs.ToList().Single();
                    break;
                case "Find post":
                    expected = blog.Posts[0];
                    var postId = (int)context.Entry(expected).Property("Id").CurrentValue!;
                    found = async ? await context.FindAsync<Post>(postId) : context.Find<Post>(postId);
                    break;
                default:
                    expected = sticker;
                    found = async ? await context.FindAsync<Sticker>(sticker.Id) : context.Find<Sticker>(sticker.Id);
                    break;
            }

            Assert.True(ReferenceEquals(expected, found), $"Another instance of the {expected.GetType().Name} was returned.");
            await transaction.CommitAsync();
        }

        context.ChangeTracker.AcceptAllChanges();
        await AssertStored(factory, Mine, Seeded);
        await VerifySavedAsync(context);
    }

    public static IEnumerable<object[]> QueryBeforeRollbackData
        => from entity in new[] { "blog", "sticker" }
           from query in new[] { "nothing", "Find", "query by name" }
           from async in new[] { false, true }
           select new object[] { entity, query, async };

    // As above, but the transaction is rolled back. The new row has no dependents, so that only the query can matter.
    [Theory, MemberData(nameof(QueryBeforeRollbackData))]
    public virtual async Task New_row_that_was_queried_before_rollback_is_saved_again(string entity, string query, bool async)
    {
        var factory = await InitializeBlogs();

        await Marked(QueryBeforeRollbackFailure(entity, query, async), () => QueryBeforeRollback(factory, entity, query, async));
    }

    // The query makes the Added entry Unchanged, as if the row were stored for good. Find does not query: it finds the entity in
    // the context.
    protected virtual (string Issue, string Error)? QueryBeforeRollbackFailure(string entity, string query, bool async)
        => query == "query by name" ? ("prolepsis-dotnet/efcore#123", "0 rows were saved after the rollback.") : null;

    private async Task QueryBeforeRollback(ContextFactory<DbContext> factory, string entity, string query, bool async)
    {
        using var context = factory.CreateDbContext();
        var blog = new Blog { Title = "mine" };
        var sticker = new Sticker { Name = "mine" };
        context.Add(entity == "blog" ? blog : (object)sticker);

        using (var transaction = await context.Database.BeginTransactionAsync())
        {
            await context.SaveChangesAsync(acceptAllChangesOnSuccess: false);

            if (query != "nothing")
            {
                object? found;
                if (entity == "blog")
                {
                    var blogId = (int)context.Entry(blog).Property(e => e.Id).CurrentValue;
                    found = query == "Find"
                        ? async ? await context.FindAsync<Blog>(blogId) : context.Find<Blog>(blogId)
                        : async
                            ? await context.Set<Blog>().SingleAsync(e => e.Title == "mine")
                            : context.Set<Blog>().Single(e => e.Title == "mine");
                }
                else
                {
                    found = query == "Find"
                        ? async ? await context.FindAsync<Sticker>(sticker.Id) : context.Find<Sticker>(sticker.Id)
                        : async
                            ? await context.Set<Sticker>().SingleAsync(e => e.Name == "mine")
                            : context.Set<Sticker>().Single(e => e.Name == "mine");
                }

                Assert.True(ReferenceEquals(entity == "blog" ? blog : (object)sticker, found), "Another instance was returned.");
            }

            await transaction.RollbackAsync();
        }

        var saved = async ? await context.SaveChangesAsync() : context.SaveChanges();
        Assert.True(saved == 1, $"{saved} rows were saved after the rollback.");

        await AssertStored(factory, entity == "blog" ? "mine{}" : null, Seeded);
        using (var newContext = factory.CreateDbContext())
        {
            (Guid, string?)[] stickers = entity == "blog" ? [] : [(sticker.Id, "mine")];
            Assert.Equal(stickers, (await newContext.Set<Sticker>().ToListAsync()).Select(e => (e.Id, e.Name)));
        }

        await VerifySavedAsync(context);
    }

    public static IEnumerable<object[]> AgainData
        => from way in new[]
           {
               "root removed", "root detached", "root detached and detected", "post removed", "comment detached", "cleared",
               "failed save, cleared, another context", "failed save, detached"
           }
           from between in new[] { "nothing", "comment added", "comment added and detected" }
           // The save that fails detects the changes anyway
           where between != "comment added" || !way.StartsWith("failed", StringComparison.Ordinal)
           select new object[] { way, between };

    [Theory, MemberData(nameof(AgainData))]
    public virtual async Task New_graph_is_taken_out_and_added_again(string way, string between)
    {
        var factory = await InitializeBlogs();

        await TakeOutAndAddAgain(factory, way, between);
    }

    private async Task TakeOutAndAddAgain(ContextFactory<DbContext> factory, string way, string between)
    {
        using var first = factory.CreateDbContext();
        var context = first;
        var blog = NewBlog("mine");
        context.Add(blog);
        var expected = Mine;
        if (between != "nothing")
        {
            blog.Posts[1].Comments.Add(new Comment { Text = "c3" });
            expected = "mine{p1(c1,c2)[L1] p2(c3)[] header info}";
            if (between == "comment added and detected")
            {
                context.ChangeTracker.DetectChanges();
            }
        }

        var post = blog.Posts[0];
        DbContext? second = null;
        switch (way)
        {
            case "root removed":
                context.Remove(blog);
                context.Add(blog);
                break;
            case "root detached":
                context.Entry(blog).State = EntityState.Detached;
                context.Add(blog);
                break;
            case "root detached and detected":
                context.Entry(blog).State = EntityState.Detached;
                context.ChangeTracker.DetectChanges();
                context.Add(blog);
                break;
            case "post removed":
                context.Remove(post);
                context.ChangeTracker.DetectChanges();
                if (!blog.Posts.Contains(post))
                {
                    blog.Posts.Insert(0, post);
                }

                context.Add(post);
                break;
            case "comment detached":
                var comment = post.Comments[0];
                context.Entry(comment).State = EntityState.Detached;
                context.ChangeTracker.DetectChanges();
                if (!post.Comments.Contains(comment))
                {
                    post.Comments.Add(comment);
                }

                context.Add(comment);
                break;
            case "cleared":
                context.ChangeTracker.Clear();
                context.Add(blog);
                break;
            default:
                // A row with the same title makes the save fail
                var duplicate = new Blog { Title = "seed" };
                context.Add(duplicate);
                await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
                if (way == "failed save, detached")
                {
                    context.Entry(duplicate).State = EntityState.Detached;
                    context.Entry(blog).State = EntityState.Detached;
                    context.Add(blog);
                }
                else
                {
                    context.ChangeTracker.Clear();
                    second = factory.CreateDbContext();
                    context = second;
                    context.Add(blog);
                }

                break;
        }

        await SaveOrFailAsync(context, acceptAllChanges: true);

        await AssertStored(factory, expected, Seeded);
        await VerifySavedAsync(context);
        second?.Dispose();
    }

    private static Task Marked((string Issue, string Error)? failure, Func<Task> test)
        => failure == null ? test() : KnownFailure.Run(failure.Value.Issue, failure.Value.Error, test);

    private static void Read(DbContext context, Blog blog, string read)
    {
        switch (read)
        {
            case "DetectChanges":
                context.ChangeTracker.DetectChanges();
                break;
            case "Entry":
                // Detects the changes of this entry only
                _ = context.Entry(blog).State;
                break;
        }
    }

    private static async Task SaveOrFailAsync(DbContext context, bool acceptAllChanges)
    {
        try
        {
            await context.SaveChangesAsync(acceptAllChanges);
        }
        catch (DbUpdateException e)
        {
            // Each entry with its foreign keys, and the name of the constraint where the database says which one is broken
            var message = (e.InnerException ?? e).Message;
            var constraint = Regex.Match(message, "FK_[A-Za-z_]+").Value;
            Assert.Fail(
                $"Saving failed for {string.Join(", ", e.Entries.Select(DescribeForeignKeys).Order(StringComparer.Ordinal))}: "
                + (message.Contains("FOREIGN KEY", StringComparison.Ordinal) ? ("foreign key " + constraint).TrimEnd() : message));
        }
    }

    private static string DescribeForeignKeys(EntityEntry entry)
    {
        var values = entry.Metadata.GetForeignKeys()
            .SelectMany(k => k.Properties)
            .Select(p => entry.Property(p.Name))
            .Select(p => $"{p.Metadata.Name}={(p.CurrentValue is int and < 0 ? "temporary" : p.CurrentValue)}")
            .Order(StringComparer.Ordinal)
            .ToList();

        return entry.Metadata.ShortName() + (values.Count == 0 ? "" : $"({string.Join(", ", values)})");
    }

    // Each blog as "title{post(comments)[labels] header info}", so that the generated keys don't matter
    private static async Task AssertStored(ContextFactory<DbContext> factory, params string?[] expected)
    {
        using var context = factory.CreateDbContext();
        var blogs = await context.Set<Blog>().AsNoTracking()
            .Include(e => e.Posts).ThenInclude(e => e.Comments)
            .Include(e => e.Posts).ThenInclude(e => e.Labels)
            .Include(e => e.Header)
            .AsSplitQuery()
            .ToListAsync();

        var stored = blogs.Select(b => b.Title + "{"
                + string.Join(
                    " ",
                    b.Posts.OrderBy(p => p.Title, StringComparer.Ordinal).Select(p => p.Title + "("
                            + string.Join(",", p.Comments.Select(c => c.Text).Order(StringComparer.Ordinal)) + ")["
                            + string.Join(",", p.Labels.Select(l => l.Name).Order(StringComparer.Ordinal)) + "]")
                        .Concat(b.Header == null ? [] : ["header"])
                        .Concat(b.Info == null ? [] : [b.Info.Text!]))
                + "}")
            .Order(StringComparer.Ordinal);

        var expectedText = string.Join(" ", expected.Where(e => e != null).Order(StringComparer.Ordinal));
        var storedText = string.Join(" ", stored);
        Assert.True(expectedText == storedText, $"Stored {storedText}");

        // Rows that no blog leads to would not be seen above
        var comments = await context.Set<Comment>().CountAsync();
        var commentsExpected = expected.Sum(e => e == null ? 0 : Regex.Count(e, "c[0-9]"));
        Assert.True(comments == commentsExpected, $"{comments} comments are stored.");
    }

    private static Blog NewBlog(string title)
    {
        var label = new Label { Name = "L1" };

        return new Blog
        {
            Title = title,
            Posts =
            [
                new Post
                {
                    Title = "p1",
                    Comments = [new Comment { Text = "c1" }, new Comment { Text = "c2" }],
                    Labels = [label]
                },
                new Post { Title = "p2" }
            ],
            Header = new Header(),
            Info = new BlogInfo { Text = "info" }
        };
    }

    private async Task<ContextFactory<DbContext>> InitializeBlogs()
        => await InitializeAsync(
            modelBuilder =>
            {
                // The principals' tables sort after their dependents', so that the order of the commands never hides a key that the
                // context did not pass on
                modelBuilder.Entity<Label>().ToTable("ZLabel");
                modelBuilder.Entity<Blog>(b =>
                {
                    b.ToTable("ZBlog");
                    b.HasIndex(e => e.Title).IsUnique();
                    b.OwnsOne(e => e.Info, i => i.ToTable("BlogInfo"));
                    b.HasOne(e => e.Header).WithOne().HasForeignKey<Header>(e => e.BlogId);
                });
                modelBuilder.Entity<Post>().HasMany(e => e.Labels).WithMany(e => e.Posts);
                modelBuilder.Entity<Comment>();
                modelBuilder.Entity<Sticker>();
            },
            seed: async context =>
            {
                context.Add(new Blog { Title = "seed", Posts = [new Post { Title = "p0" }] });
                await context.SaveChangesAsync();
            });

    public class Blog
    {
        public int Id { get; set; }
        public string? Title { get; set; }
        public List<Post> Posts { get; set; } = [];
        public Header? Header { get; set; }
        public BlogInfo? Info { get; set; }
    }

    public class BlogInfo
    {
        public string? Text { get; set; }
    }

    public class Header
    {
        public long Id { get; set; }
        public int BlogId { get; set; }
    }

    public class Post
    {
        public int Id { get; set; }
        public string? Title { get; set; }
        public int BlogId { get; set; }
        public Blog? Blog { get; set; }
        public List<Comment> Comments { get; set; } = [];
        public List<Label> Labels { get; set; } = [];
    }

    public class Comment
    {
        public long Id { get; set; }
        public string? Text { get; set; }
        public int PostId { get; set; }
    }

    public class Label
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public List<Post> Posts { get; set; } = [];
    }

    public class Sticker
    {
        public Guid Id { get; set; }
        public string? Name { get; set; }
    }
}
