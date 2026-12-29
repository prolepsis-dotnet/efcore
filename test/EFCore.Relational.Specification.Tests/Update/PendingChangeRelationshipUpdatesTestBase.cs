// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Queries, loads, attaches and resets while relationship changes are waiting to be saved.
/// </summary>
public abstract class PendingChangeRelationshipUpdatesTestBase(NonSharedFixture fixture) : RelationshipUpdatesTestBase(fixture)
{
    protected override string NonSharedStoreName
        => "PendingChangeRelationshipUpdates";

    public enum Pending
    {
        MoveByForeignKey,
        MoveByReference,
        MoveByCollection,
        RemoveFromCollection,
        Delete
    }

    public enum ReadBy
    {
        IncludeQuery,
        CollectionLoad
    }

    // After seeding: blog 1 has posts 10 and 11, blog 2 has post 20, blog 3 has none
    [Theory,
     InlineData(Pending.MoveByForeignKey, ReadBy.IncludeQuery, true),
     InlineData(Pending.MoveByForeignKey, ReadBy.IncludeQuery, false),
     InlineData(Pending.MoveByReference, ReadBy.IncludeQuery, false),
     InlineData(Pending.MoveByCollection, ReadBy.IncludeQuery, false),
     InlineData(Pending.RemoveFromCollection, ReadBy.IncludeQuery, true),
     InlineData(Pending.RemoveFromCollection, ReadBy.IncludeQuery, false),
     InlineData(Pending.Delete, ReadBy.IncludeQuery, true),
     InlineData(Pending.MoveByForeignKey, ReadBy.CollectionLoad, true),
     InlineData(Pending.MoveByForeignKey, ReadBy.CollectionLoad, false),
     InlineData(Pending.MoveByReference, ReadBy.CollectionLoad, false),
     InlineData(Pending.RemoveFromCollection, ReadBy.CollectionLoad, true),
     InlineData(Pending.Delete, ReadBy.CollectionLoad, true)]
    public virtual async Task Reading_collections_again_keeps_pending_relationship_changes(Pending pending, ReadBy readBy, bool detected)
    {
        var factory = await InitializeBlogsAsync(DeleteBehavior.ClientSetNull);

        using (var context = factory.CreateDbContext())
        {
            var blogs = await context.Set<Blog>().OrderBy(e => e.Id).ToListAsync();
            var posts = await context.Set<Post>().OrderBy(e => e.Id).ToListAsync();
            var post = posts[0];
            var (one, two) = (blogs[0], blogs[1]);

            switch (pending)
            {
                case Pending.MoveByForeignKey:
                    post.BlogId = 2;
                    break;
                case Pending.MoveByReference:
                    post.Blog = two;
                    break;
                case Pending.MoveByCollection:
                    two.Posts.Add(post);
                    break;
                case Pending.RemoveFromCollection:
                    one.Posts.Remove(post);
                    break;
                default:
                    context.Remove(post);
                    break;
            }

            if (detected)
            {
                context.ChangeTracker.DetectChanges();
            }

            // The database still has the post in blog 1
            if (readBy == ReadBy.IncludeQuery)
            {
                await context.Set<Blog>().Include(e => e.Posts).ToListAsync();
            }
            else
            {
                await context.Entry(one).Collection(e => e.Posts).LoadAsync();
                await context.Entry(two).Collection(e => e.Posts).LoadAsync();
            }

            await context.SaveChangesAsync();

            string[] expected = pending switch
            {
                Pending.RemoveFromCollection => ["10|null", "11|1", "20|2"],
                Pending.Delete => ["11|1", "20|2"],
                _ => ["10|2", "11|1", "20|2"]
            };
            AssertRows(expected, await ReadRowsAsync(context, "Post", "Id", "BlogId"));
            await VerifySavedAsync(context);
        }
    }

    public enum ForeignKeyChange
    {
        Another,
        Null,
        SameValue
    }

    [Theory,
     InlineData(ForeignKeyChange.Another, false),
     InlineData(ForeignKeyChange.Another, true),
     InlineData(ForeignKeyChange.Null, false),
     InlineData(ForeignKeyChange.Null, true),
     InlineData(ForeignKeyChange.SameValue, false)]
    public virtual async Task Load_reference_after_foreign_key_changed(ForeignKeyChange change, bool detected)
    {
        var factory = await InitializeBlogsAsync(DeleteBehavior.ClientSetNull);

        using (var context = factory.CreateDbContext())
        {
            // No blog is tracked, so the reference of the post isn't loaded
            var post = await context.Set<Post>().SingleAsync(e => e.Id == 10);
            int? target = change switch
            {
                ForeignKeyChange.Another => 2,
                ForeignKeyChange.Null => null,
                _ => 1
            };
            post.BlogId = target;
            if (detected)
            {
                context.ChangeTracker.DetectChanges();
            }

            await context.Entry(post).Reference(e => e.Blog).LoadAsync();

            // The load follows the key that the post has now
            Assert.Equal(target, post.BlogId);
            Assert.Equal(target, post.Blog?.Id);

            await SaveAndVerifyAsync(context);
            AssertRows(
                [$"10|{Format(target)}", "11|1", "20|2"], await ReadRowsAsync(context, "Post", "Id", "BlogId"));
        }
    }

    public enum LazyChange
    {
        MoveOut,
        MoveIn,
        Delete,
        ForeignKeyThenReference
    }

    [Theory,
     InlineData(LazyChange.MoveOut, true),
     InlineData(LazyChange.MoveOut, false),
     InlineData(LazyChange.MoveIn, true),
     InlineData(LazyChange.MoveIn, false),
     InlineData(LazyChange.Delete, true),
     InlineData(LazyChange.ForeignKeyThenReference, true),
     InlineData(LazyChange.ForeignKeyThenReference, false)]
    public virtual async Task Lazy_loading_while_a_change_is_pending(LazyChange change, bool detected)
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<LazyBlog>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<LazyPost>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<LazyPost>().HasOne(e => e.Blog).WithMany(e => e.Posts).HasForeignKey(e => e.BlogId);
            },
            async c =>
            {
                c.Add(new LazyBlog { Id = 1, Posts = { new LazyPost { Id = 10 }, new LazyPost { Id = 11 } } });
                c.Add(new LazyBlog { Id = 2, Posts = { new LazyPost { Id = 20 } } });
                await c.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            // Posts first and blogs later, so that nothing is marked as loaded
            var post = await context.Set<LazyPost>().SingleAsync(e => e.Id == 10);
            var blogs = change == LazyChange.ForeignKeyThenReference
                ? []
                : await context.Set<LazyBlog>().OrderBy(e => e.Id).ToListAsync();

            switch (change)
            {
                case LazyChange.MoveOut:
                case LazyChange.MoveIn:
                case LazyChange.ForeignKeyThenReference:
                    post.BlogId = 2;
                    break;
                default:
                    context.Remove(post);
                    break;
            }

            if (detected)
            {
                context.ChangeTracker.DetectChanges();
            }

            // Reading the property loads it
            var loaded = change switch
            {
                LazyChange.MoveIn => blogs[1].Posts,
                LazyChange.ForeignKeyThenReference => null,
                _ => blogs[0].Posts
            };
            var blog = change == LazyChange.ForeignKeyThenReference ? post.Blog : null;
            context.ChangeTracker.DetectChanges();

            switch (change)
            {
                case LazyChange.MoveOut:
                    Assert.Equal([11], loaded!.Select(e => e.Id).Order());
                    break;
                case LazyChange.MoveIn:
                    Assert.Equal([10, 20], loaded!.Select(e => e.Id).Order());
                    break;
                case LazyChange.ForeignKeyThenReference:
                    Assert.Equal(2, blog?.Id);
                    break;
                default:
                    // A deleted entity stays in the navigations until the delete is saved
                    Assert.Equal([10, 11], loaded!.Select(e => e.Id).Order());
                    Assert.Equal(EntityState.Deleted, context.Entry(post).State);
                    break;
            }

            await context.SaveChangesAsync();
            if (change == LazyChange.Delete)
            {
                Assert.Equal([11], loaded!.Select(e => e.Id));
            }

            AssertRows(
                change == LazyChange.Delete ? ["11|1", "20|2"] : ["10|2", "11|1", "20|2"],
                await ReadRowsAsync(context, "LazyPost", "Id", "BlogId"));
            await VerifySavedAsync(context);
        }
    }

    [Theory,
     InlineData(DeleteBehavior.ClientSetNull, CascadeTiming.Immediate, true),
     InlineData(DeleteBehavior.ClientSetNull, CascadeTiming.OnSaveChanges, true),
     InlineData(DeleteBehavior.ClientSetNull, CascadeTiming.Immediate, false),
     InlineData(DeleteBehavior.ClientCascade, CascadeTiming.Immediate, true),
     InlineData(DeleteBehavior.ClientCascade, CascadeTiming.OnSaveChanges, true),
     InlineData(DeleteBehavior.ClientCascade, CascadeTiming.Immediate, false),
     InlineData(DeleteBehavior.Cascade, CascadeTiming.Immediate, true)]
    public virtual async Task Dependent_queried_after_principal_was_removed_is_handled_like_one_tracked_before(
        DeleteBehavior behavior,
        CascadeTiming timing,
        bool hasCollection)
    {
        var factory = await InitializeBlogsAsync(behavior, hasCollection);

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.CascadeDeleteTiming = timing;
            var blog = await context.Set<Blog>().SingleAsync(e => e.Id == 1);
            context.Remove(blog);
            await context.Set<Post>().ToListAsync();

            await context.SaveChangesAsync();

            AssertRows(
                behavior == DeleteBehavior.ClientSetNull ? ["10|null", "11|null", "20|2"] : ["20|2"],
                await ReadRowsAsync(context, "Post", "Id", "BlogId"));
            await VerifySavedAsync(context);
        }
    }

    public enum RemoveBy
    {
        Remove,
        EntryState
    }

    [Theory,
     InlineData(Pending.MoveByForeignKey, false, RemoveBy.Remove),
     InlineData(Pending.MoveByReference, false, RemoveBy.Remove),
     InlineData(Pending.MoveByCollection, false, RemoveBy.Remove),
     InlineData(Pending.MoveByForeignKey, true, RemoveBy.Remove),
     InlineData(Pending.MoveByReference, true, RemoveBy.Remove),
     InlineData(Pending.MoveByCollection, true, RemoveBy.Remove),
     InlineData(Pending.MoveByForeignKey, false, RemoveBy.EntryState),
     InlineData(Pending.MoveByReference, false, RemoveBy.EntryState),
     InlineData(Pending.MoveByCollection, true, RemoveBy.EntryState)]
    public virtual Task Dependent_removed_after_an_undetected_move_is_deleted(Pending pending, bool required, RemoveBy removeBy)
    {
        Func<Task> test = () => Dependent_removed_after_an_undetected_move_is_deletedTest(pending, required, removeBy);

        // Entry() detects a changed foreign key or reference of the post itself before the state is set, Remove() doesn't
        return pending == Pending.MoveByCollection || (pending == Pending.MoveByReference && removeBy == RemoveBy.Remove)
            ? KnownFailure.Run("prolepsis-dotnet/efcore#488", "The removed post is Modified after detecting changes.", test)
            : test();
    }

    private async Task Dependent_removed_after_an_undetected_move_is_deletedTest(Pending pending, bool required, RemoveBy removeBy)
    {
        var factory = await InitializeBlogsAsync(required ? DeleteBehavior.Cascade : DeleteBehavior.ClientSetNull, required: required);

        using (var context = factory.CreateDbContext())
        {
            var blogs = await context.Set<Blog>().Include(e => e.Posts).OrderBy(e => e.Id).ToListAsync();
            var post = blogs[0].Posts.Single(e => e.Id == 10);
            switch (pending)
            {
                case Pending.MoveByForeignKey:
                    post.BlogId = 2;
                    break;
                case Pending.MoveByReference:
                    post.Blog = blogs[1];
                    break;
                default:
                    blogs[1].Posts.Add(post);
                    break;
            }

            if (removeBy == RemoveBy.Remove)
            {
                context.Remove(post);
            }
            else
            {
                context.Entry(post).State = EntityState.Deleted;
            }

            // The last thing said about the post is that it is deleted
            context.ChangeTracker.DetectChanges();
            var state = context.Entry(post).State;
            Assert.True(state == EntityState.Deleted, $"The removed post is {state} after detecting changes.");

            await SaveAndVerifyAsync(context);
            Assert.Equal(EntityState.Detached, context.Entry(post).State);
            Assert.All(blogs, b => Assert.DoesNotContain(post, b.Posts));
            AssertRows(["11|1", "20|2"], await ReadRowsAsync(context, "Post", "Id", "BlogId"));
        }
    }

    public enum WhileDetached
    {
        ForeignKeyAndReference,
        ReferenceOnly,
        ForeignKeyAndNullReference
    }

    public enum TrackAgain
    {
        Modified,
        Update,
        Unchanged
    }

    [Theory,
     InlineData(WhileDetached.ForeignKeyAndReference, TrackAgain.Modified),
     InlineData(WhileDetached.ForeignKeyAndReference, TrackAgain.Update),
     InlineData(WhileDetached.ForeignKeyAndReference, TrackAgain.Unchanged),
     InlineData(WhileDetached.ReferenceOnly, TrackAgain.Modified),
     InlineData(WhileDetached.ReferenceOnly, TrackAgain.Unchanged),
     InlineData(WhileDetached.ForeignKeyAndNullReference, TrackAgain.Modified),
     InlineData(WhileDetached.ForeignKeyAndNullReference, TrackAgain.Unchanged)]
    public virtual Task Dependent_tracked_again_after_changes_while_detached(WhileDetached change, TrackAgain trackAgain)
    {
        Func<Task> test = () => Dependent_tracked_again_after_changes_while_detachedTest(change, trackAgain);

        // Detaching leaves the post in the collection of blog 1, and Update() makes a new entry that doesn't know it
        return trackAgain == TrackAgain.Update
            ? KnownFailure.Run(
                "dotnet/efcore#30147", "Blog(1).Posts has 2 entities [Post(10), Post(11)], but the keys give 1 [Post(11)].", test)
            : test();
    }

    private async Task Dependent_tracked_again_after_changes_while_detachedTest(WhileDetached change, TrackAgain trackAgain)
    {
        var factory = await InitializeBlogsAsync(DeleteBehavior.ClientSetNull);

        using (var context = factory.CreateDbContext())
        {
            var blogs = await context.Set<Blog>().Include(e => e.Posts).OrderBy(e => e.Id).ToListAsync();
            var post = blogs[0].Posts.Single(e => e.Id == 10);
            var entry = context.Entry(post);
            entry.State = EntityState.Detached;

            switch (change)
            {
                case WhileDetached.ForeignKeyAndReference:
                    post.BlogId = 2;
                    post.Blog = blogs[1];
                    break;
                case WhileDetached.ReferenceOnly:
                    post.Blog = blogs[1];
                    break;
                default:
                    post.BlogId = 2;
                    post.Blog = null;
                    break;
            }

            if (trackAgain == TrackAgain.Update)
            {
                context.Update(post);
            }
            else
            {
                entry.State = trackAgain == TrackAgain.Modified ? EntityState.Modified : EntityState.Unchanged;
            }

            context.ChangeTracker.DetectChanges();
            Assert.Equal(2, post.BlogId);
            AssertNavigationsMatchKeys(context);

            // A later move must find the post where the entry now says it is
            post.BlogId = 3;
            await SaveAndVerifyAsync(context);
            Assert.Same(blogs[2], post.Blog);
            Assert.Equal([post], blogs[2].Posts);
            AssertRows(["10|3", "11|1", "20|2"], await ReadRowsAsync(context, "Post", "Id", "BlogId"));
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public virtual Task Reset_IsModified_of_collection_with_added_moved_and_deleted_dependents(bool onNewParent)
    {
        Func<Task> test = () => Reset_IsModified_of_collection_with_added_moved_and_deleted_dependentsTest(onNewParent);

        return onNewParent
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#495",
                "Setting IsModified failed: Collection was modified; enumeration operation may not execute.",
                test)
            : test();
    }

    private async Task Reset_IsModified_of_collection_with_added_moved_and_deleted_dependentsTest(bool onNewParent)
    {
        var factory = await InitializeBlogsAsync(DeleteBehavior.ClientSetNull);

        using (var context = factory.CreateDbContext())
        {
            var blogs = await context.Set<Blog>().Include(e => e.Posts).OrderBy(e => e.Id).ToListAsync();
            var one = blogs[0];
            var moved = blogs[1].Posts.Single();
            var added = new Post { Id = 30 };
            var edited = one.Posts.Single(e => e.Id == 11);
            var deleted = one.Posts.Single(e => e.Id == 10);

            one.Posts.Add(moved);
            one.Posts.Add(added);
            edited.Title = "edited";
            context.Remove(deleted);
            context.ChangeTracker.DetectChanges();

            var exception = Record.Exception(
                () => context.Entry(onNewParent ? one : blogs[1]).Collection(e => e.Posts).IsModified = false);
            Assert.True(exception == null, $"Setting IsModified failed: {exception?.Message}");

            // Only foreign keys of saved rows are taken back, and only for the dependents that the collection holds
            var blogId = onNewParent ? 2 : 1;
            Assert.Equal(blogId, moved.BlogId);
            Assert.Equal(EntityState.Added, context.Entry(added).State);
            Assert.Equal(EntityState.Deleted, context.Entry(deleted).State);

            await SaveAndVerifyAsync(context);
            Assert.Same(blogs[blogId - 1], moved.Blog);
            AssertRows(
                ["11|1|edited", $"20|{blogId}|null", "30|1|null"],
                await ReadRowsAsync(context, "Post", "Id", "BlogId", "Title"));
        }
    }

    [Theory,
     InlineData(true, true),
     InlineData(true, false),
     InlineData(false, true),
     InlineData(false, false)]
    public virtual async Task Reset_IsModified_of_one_to_one_reference(bool fromDependent, bool addedDependent)
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Blog>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Blog>().Ignore(e => e.Posts);
                b.Entity<Cover>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Cover>().HasOne(e => e.Blog).WithOne(e => e.Cover).HasForeignKey<Cover>(e => e.BlogId);
                b.Ignore<Post>();
            },
            async c =>
            {
                c.Add(new Blog { Id = 1, Cover = new Cover { Id = 10 } });
                c.Add(new Blog { Id = 2 });
                await c.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            var blogs = await context.Set<Blog>().Include(e => e.Cover).OrderBy(e => e.Id).ToListAsync();
            var (one, two) = (blogs[0], blogs[1]);
            var cover = addedDependent ? new Cover { Id = 20 } : one.Cover!;
            if (fromDependent)
            {
                cover.Blog = two;
                if (addedDependent)
                {
                    context.Add(cover);
                }
            }
            else
            {
                two.Cover = cover;
            }

            context.ChangeTracker.DetectChanges();

            if (fromDependent)
            {
                context.Entry(cover).Reference(e => e.Blog).IsModified = false;
            }
            else
            {
                context.Entry(two).Reference(e => e.Cover).IsModified = false;
            }

            // A new row has no value to go back to; a saved one gets its foreign key back
            Assert.Equal(addedDependent ? 2 : 1, cover.BlogId);
            await SaveAndVerifyAsync(context);
            AssertRows(
                addedDependent ? ["10|1", "20|2"] : ["10|1"], await ReadRowsAsync(context, "Cover", "Id", "BlogId"));
        }
    }

    public enum MarkedNavigation
    {
        Collection,
        Reference
    }

    [Theory, InlineData(MarkedNavigation.Collection), InlineData(MarkedNavigation.Reference)]
    public virtual async Task Set_IsModified_of_navigation_writes_the_foreign_key_again(MarkedNavigation navigation)
    {
        var factory = await InitializeBlogsAsync(DeleteBehavior.ClientSetNull);

        using (var context = factory.CreateDbContext())
        {
            var blog = await context.Set<Blog>().Include(e => e.Posts).SingleAsync(e => e.Id == 1);
            var post = blog.Posts.Single(e => e.Id == 10);

            using (var other = factory.CreateDbContext())
            {
                var stored = await other.Set<Post>().ToListAsync();
                stored.ForEach(e => e.BlogId = 3);
                await other.SaveChangesAsync();
            }

            if (navigation == MarkedNavigation.Collection)
            {
                context.Entry(blog).Collection(e => e.Posts).IsModified = true;
                Assert.True(context.Entry(blog).Collection(e => e.Posts).IsModified);
                Assert.Equal(2, await context.SaveChangesAsync());
            }
            else
            {
                context.Entry(post).Reference(e => e.Blog).IsModified = true;
                Assert.True(context.Entry(post).Reference(e => e.Blog).IsModified);
                Assert.Equal(1, await context.SaveChangesAsync());
            }

            AssertRows(
                navigation == MarkedNavigation.Collection ? ["10|1", "11|1", "20|3"] : ["10|1", "11|3", "20|3"],
                await ReadRowsAsync(context, "Post", "Id", "BlogId"));
        }
    }

    public enum Removal
    {
        Remove,
        EntryDetached
    }

    // A new blog gets a new post and takes post 10, and is then removed again before anything is saved
    [Theory,
     InlineData(Removal.Remove, CascadeTiming.Immediate, true),
     InlineData(Removal.Remove, CascadeTiming.OnSaveChanges, true),
     InlineData(Removal.Remove, CascadeTiming.Immediate, false),
     InlineData(Removal.EntryDetached, CascadeTiming.Immediate, false),
     InlineData(Removal.Remove, CascadeTiming.OnSaveChanges, false),
     InlineData(Removal.EntryDetached, CascadeTiming.OnSaveChanges, false)]
    public virtual async Task Remove_new_principal_that_has_new_and_moved_dependents(
        Removal removal,
        CascadeTiming timing,
        bool required)
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Blog>().Ignore(e => e.Cover);
                b.Entity<Post>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Post>().HasOne(e => e.Blog).WithMany(e => e.Posts).HasForeignKey(e => e.BlogId)
                    .IsRequired(required);
            },
            async c =>
            {
                c.Add(new Blog { Posts = { new Post { Id = 10 } } });
                await c.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.CascadeDeleteTiming = timing;
            context.ChangeTracker.DeleteOrphansTiming = timing;
            var old = await context.Set<Blog>().Include(e => e.Posts).SingleAsync();
            var moved = old.Posts.Single();
            var added = new Post { Id = 30 };
            var blog = new Blog { Posts = { added } };
            context.Add(blog);
            blog.Posts.Add(moved);
            context.ChangeTracker.DetectChanges();

            if (removal == Removal.Remove)
            {
                context.Remove(blog);
            }
            else
            {
                context.Entry(blog).State = EntityState.Detached;
            }

            await context.SaveChangesAsync();

            // Both posts belong to the new blog when it is taken away. With Remove, Cascade deletes required posts. Optional
            // ones get no blog, also when detaching: post 10 left the old blog, and the new one doesn't exist.
            // Detaching with a required relationship is in the next test.
            AssertRows(required ? [] : ["10|null", "30|null"], await ReadRowsAsync(context, "Post", "Id", "BlogId"));
            AssertRows([$"{old.Id}"], await ReadRowsAsync(context, "Blog", "Id"));
            await VerifySavedAsync(context);
        }
    }

    public enum NoCascade
    {
        DetachedWithCascade,
        CascadeNever,
        Restrict
    }

    // Post 10 is saved in blog 1 and then moved to blog 2, which is new or saved. Blog 2 is then removed or detached in a way
    // that doesn't allow EF to delete post 10, so its row must still be there, whether saving succeeds or throws
    [Theory,
     InlineData(true, Removal.EntryDetached, NoCascade.DetachedWithCascade, CascadeTiming.Immediate),
     InlineData(true, Removal.EntryDetached, NoCascade.DetachedWithCascade, CascadeTiming.OnSaveChanges),
     InlineData(false, Removal.EntryDetached, NoCascade.DetachedWithCascade, CascadeTiming.Immediate),
     InlineData(false, Removal.EntryDetached, NoCascade.DetachedWithCascade, CascadeTiming.OnSaveChanges),
     InlineData(true, Removal.Remove, NoCascade.CascadeNever, CascadeTiming.Never),
     InlineData(true, Removal.EntryDetached, NoCascade.CascadeNever, CascadeTiming.Never),
     InlineData(true, Removal.Remove, NoCascade.Restrict, CascadeTiming.Immediate),
     InlineData(true, Removal.EntryDetached, NoCascade.Restrict, CascadeTiming.Immediate),
     InlineData(true, Removal.Remove, NoCascade.Restrict, CascadeTiming.OnSaveChanges),
     InlineData(true, Removal.EntryDetached, NoCascade.Restrict, CascadeTiming.OnSaveChanges)]
    public virtual Task Taking_away_a_principal_without_allowed_cascade_keeps_the_stored_dependent(
        bool newPrincipal,
        Removal removal,
        NoCascade noCascade,
        CascadeTiming timing)
    {
        Func<Task> test = () => Taking_away_a_principal_without_allowed_cascade_keeps_the_stored_dependentTest(
            newPrincipal, removal, noCascade, timing);

        // With a new principal, the dependent is deleted although Never and Restrict rule that out, and although detaching deletes
        // nothing
        return newPrincipal
            ? KnownFailure.Run("prolepsis-dotnet/efcore#483", "Expected rows [10|1], actual rows [].", test)
            : test();
    }

    private async Task Taking_away_a_principal_without_allowed_cascade_keeps_the_stored_dependentTest(
        bool newPrincipal,
        Removal removal,
        NoCascade noCascade,
        CascadeTiming timing)
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Blog>().Ignore(e => e.Cover);
                b.Entity<Post>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Post>().HasOne(e => e.Blog).WithMany(e => e.Posts).HasForeignKey(e => e.BlogId).IsRequired()
                    .OnDelete(noCascade == NoCascade.Restrict ? DeleteBehavior.Restrict : DeleteBehavior.Cascade);
            },
            async c =>
            {
                c.Add(new Blog { Posts = { new Post { Id = 10 } } });
                c.Add(new Blog());
                await c.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.CascadeDeleteTiming = timing;
            context.ChangeTracker.DeleteOrphansTiming = timing;
            var blogs = await context.Set<Blog>().Include(e => e.Posts).OrderBy(e => e.Id).ToListAsync();
            var (old, other) = (blogs[0], blogs[1]);
            var moved = old.Posts.Single();
            var blog = newPrincipal ? context.Add(new Blog()).Entity : other;
            blog.Posts.Add(moved);
            context.ChangeTracker.DetectChanges();

            if (removal == Removal.Remove)
            {
                context.Remove(blog);
            }
            else
            {
                context.Entry(blog).State = EntityState.Detached;
            }

            // Saving may refuse the change, so what matters is what is stored afterwards
            var exception = await Record.ExceptionAsync(() => context.SaveChangesAsync());
            Assert.True(exception is null or InvalidOperationException or DbUpdateException, exception?.ToString());

            // Detaching a saved blog with Immediate stops tracking its posts too, so the move is never saved; with
            // OnSaveChanges the post stays tracked. A new blog has no row, so the post can only be where it was
            var expected = !newPrincipal && timing == CascadeTiming.OnSaveChanges ? other.Id : old.Id;
            AssertRows([$"10|{expected}"], await ReadRowsAsync(context, "Post", "Id", "BlogId"));
            AssertRows([$"{old.Id}", $"{other.Id}"], await ReadRowsAsync(context, "Blog", "Id"));

            // Not VerifySavedAsync: detaching leaves the navigations to the detached blog in place
            if (exception == null)
            {
                Assert.All(context.ChangeTracker.Entries(), e => Assert.Equal(EntityState.Unchanged, e.State));
                Assert.Equal(0, await context.SaveChangesAsync());
            }
        }
    }

    public enum ReferenceChange
    {
        Moved,
        Nulled,
        Added
    }

    [Theory,
     InlineData(ReferenceChange.Moved, false),
     InlineData(ReferenceChange.Moved, true),
     InlineData(ReferenceChange.Nulled, false),
     InlineData(ReferenceChange.Added, false),
     InlineData(ReferenceChange.Added, true)]
    public virtual async Task Reset_IsModified_of_reference_in_one_to_many(ReferenceChange change, bool required)
    {
        var factory = await InitializeBlogsAsync(required ? DeleteBehavior.Cascade : DeleteBehavior.ClientSetNull, required: required);

        using (var context = factory.CreateDbContext())
        {
            var blogs = await context.Set<Blog>().Include(e => e.Posts).OrderBy(e => e.Id).ToListAsync();
            var (one, two) = (blogs[0], blogs[1]);
            var post = change == ReferenceChange.Added ? new Post { Id = 30 } : one.Posts.Single(e => e.Id == 10);
            post.Blog = change == ReferenceChange.Nulled ? null : two;
            if (change == ReferenceChange.Added)
            {
                context.Add(post);
            }

            context.ChangeTracker.DetectChanges();
            Assert.NotEqual(1, post.BlogId);

            context.Entry(post).Reference(e => e.Blog).IsModified = false;

            // A new post has no key to go back to
            var expected = change == ReferenceChange.Added ? 2 : 1;
            Assert.Equal(expected, post.BlogId);
            context.ChangeTracker.DetectChanges();
            Assert.Same(blogs[expected - 1], post.Blog);
            AssertNavigationsMatchKeys(context);

            await SaveAndVerifyAsync(context);
            AssertRows(
                change == ReferenceChange.Added ? ["10|1", "11|1", "20|2", "30|2"] : ["10|1", "11|1", "20|2"],
                await ReadRowsAsync(context, "Post", "Id", "BlogId"));
        }
    }

    public enum GivenNewParentBy
    {
        ForeignKey,
        Reference,
        Collection,
        EntryForeignKey
    }

    // Blog 1 is removed first, and only then is one of its posts given to blog 2
    [Theory,
     InlineData(GivenNewParentBy.ForeignKey, CascadeTiming.Immediate, true),
     InlineData(GivenNewParentBy.Reference, CascadeTiming.Immediate, true),
     InlineData(GivenNewParentBy.Collection, CascadeTiming.Immediate, true),
     InlineData(GivenNewParentBy.EntryForeignKey, CascadeTiming.Immediate, true),
     InlineData(GivenNewParentBy.ForeignKey, CascadeTiming.OnSaveChanges, true),
     InlineData(GivenNewParentBy.Reference, CascadeTiming.OnSaveChanges, true),
     InlineData(GivenNewParentBy.Collection, CascadeTiming.OnSaveChanges, true),
     InlineData(GivenNewParentBy.ForeignKey, CascadeTiming.Immediate, false),
     InlineData(GivenNewParentBy.Reference, CascadeTiming.Immediate, false),
     InlineData(GivenNewParentBy.Collection, CascadeTiming.Immediate, false)]
    public virtual Task Dependent_given_a_new_parent_after_its_principal_was_removed_is_kept(
        GivenNewParentBy by,
        CascadeTiming timing,
        bool required)
    {
        Func<Task> test = () => Dependent_given_a_new_parent_after_its_principal_was_removed_is_keptTest(by, timing, required);

        // The post is already marked as deleted when its foreign key is set. A navigation brings it back, the key doesn't
        return required
            && timing == CascadeTiming.Immediate
            && by is GivenNewParentBy.ForeignKey or GivenNewParentBy.EntryForeignKey
                ? KnownFailure.Run("prolepsis-dotnet/efcore#627", "Expected rows [10|2 20|2], actual rows [20|2].", test)
                : test();
    }

    private async Task Dependent_given_a_new_parent_after_its_principal_was_removed_is_keptTest(
        GivenNewParentBy by,
        CascadeTiming timing,
        bool required)
    {
        var factory = await InitializeBlogsAsync(required ? DeleteBehavior.Cascade : DeleteBehavior.ClientSetNull, required: required);

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.CascadeDeleteTiming = timing;
            var blogs = await context.Set<Blog>().Include(e => e.Posts).OrderBy(e => e.Id).ToListAsync();
            var (one, two) = (blogs[0], blogs[1]);
            var post = one.Posts.Single(e => e.Id == 10);
            context.Remove(one);

            switch (by)
            {
                case GivenNewParentBy.ForeignKey:
                    post.BlogId = 2;
                    break;
                case GivenNewParentBy.Reference:
                    post.Blog = two;
                    break;
                case GivenNewParentBy.Collection:
                    two.Posts.Add(post);
                    break;
                default:
                    context.Entry(post).Property(e => e.BlogId).CurrentValue = 2;
                    break;
            }

            await context.SaveChangesAsync();

            AssertRows(
                required ? ["10|2", "20|2"] : ["10|2", "11|null", "20|2"],
                await ReadRowsAsync(context, "Post", "Id", "BlogId"));
            Assert.Same(two, post.Blog);
            await VerifySavedAsync(context);
        }
    }

    // The new parent is told about the child, and the old parent is removed before anything detects it
    [Theory,
     InlineData(Pending.MoveByCollection, CascadeTiming.Immediate, true),
     InlineData(Pending.MoveByCollection, CascadeTiming.OnSaveChanges, true),
     InlineData(Pending.MoveByCollection, CascadeTiming.Immediate, false),
     InlineData(Pending.MoveByReference, CascadeTiming.Immediate, true),
     InlineData(Pending.MoveByForeignKey, CascadeTiming.Immediate, true)]
    public virtual async Task Saved_dependent_moved_without_detection_survives_removal_of_its_old_principal(
        Pending pending,
        CascadeTiming timing,
        bool required)
    {
        var factory = await InitializeBlogsAsync(required ? DeleteBehavior.Cascade : DeleteBehavior.ClientSetNull, required: required);

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.CascadeDeleteTiming = timing;
            var blogs = await context.Set<Blog>().Include(e => e.Posts).OrderBy(e => e.Id).ToListAsync();
            var (one, two) = (blogs[0], blogs[1]);
            var post = one.Posts.Single(e => e.Id == 10);

            switch (pending)
            {
                case Pending.MoveByForeignKey:
                    post.BlogId = 2;
                    break;
                case Pending.MoveByReference:
                    post.Blog = two;
                    break;
                default:
                    two.Posts.Add(post);
                    break;
            }

            context.Remove(one);
            await context.SaveChangesAsync();

            AssertRows(
                required ? ["10|2", "20|2"] : ["10|2", "11|null", "20|2"],
                await ReadRowsAsync(context, "Post", "Id", "BlogId"));
            Assert.Same(two, post.Blog);
            await VerifySavedAsync(context);
        }
    }

    private Task<ContextFactory<DbContext>> InitializeBlogsAsync(
        DeleteBehavior behavior,
        bool hasCollection = true,
        bool required = false)
        => InitializeAsync(
            b =>
            {
                b.Entity<Blog>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Blog>().Ignore(e => e.Cover);
                b.Entity<Post>().Property(e => e.Id).ValueGeneratedNever();
                if (!hasCollection)
                {
                    b.Entity<Blog>().Ignore(e => e.Posts);
                }

                b.Entity<Post>().HasOne(e => e.Blog).WithMany(hasCollection ? nameof(Blog.Posts) : null)
                    .HasForeignKey(e => e.BlogId).IsRequired(required).OnDelete(behavior);
            },
            async c =>
            {
                c.AddRange(new Blog { Id = 1 }, new Blog { Id = 2 }, new Blog { Id = 3 });
                c.AddRange(new Post { Id = 10, BlogId = 1 }, new Post { Id = 11, BlogId = 1 }, new Post { Id = 20, BlogId = 2 });
                await c.SaveChangesAsync();
            });

    protected class Blog
    {
        public int Id { get; set; }
        public List<Post> Posts { get; set; } = [];
        public Cover? Cover { get; set; }
    }

    protected class Post
    {
        public int Id { get; set; }
        public string? Title { get; set; }
        public int? BlogId { get; set; }
        public Blog? Blog { get; set; }
    }

    protected class Cover
    {
        public int Id { get; set; }
        public int? BlogId { get; set; }
        public Blog? Blog { get; set; }
    }

    protected class LazyBlog
    {
        private readonly ILazyLoader? _loader;
        private List<LazyPost> _posts = [];

        public LazyBlog()
        {
        }

        private LazyBlog(ILazyLoader loader)
            => _loader = loader;

        public int Id { get; set; }

        public List<LazyPost> Posts
        {
            get
            {
                _loader?.Load(this);
                return _posts;
            }
            set => _posts = value;
        }
    }

    protected class LazyPost
    {
        private readonly ILazyLoader? _loader;
        private LazyBlog? _blog;

        public LazyPost()
        {
        }

        private LazyPost(ILazyLoader loader)
            => _loader = loader;

        public int Id { get; set; }
        public int? BlogId { get; set; }

        public LazyBlog? Blog
        {
            get
            {
                _loader?.Load(this);
                return _blog;
            }
            set => _blog = value;
        }
    }
}
