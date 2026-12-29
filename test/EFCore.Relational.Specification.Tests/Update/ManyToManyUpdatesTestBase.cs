// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Changes links several times before saving, changes them through the join entity, and reads the join rows.
/// </summary>
public abstract class ManyToManyUpdatesTestBase(NonSharedFixture fixture) : RelationshipUpdatesTestBase(fixture)
{
    protected override string NonSharedStoreName
        => "ManyToManyUpdates";

    public enum JoinKind
    {
        SharedType,
        PairKey,
        OwnKey
    }

    // Links after seeding: post 1 has tags 1 and 2, post 2 has tag 2, post 3 has none
    private static readonly string[] SeededLinks = ["1|1", "1|2", "2|2"];

    [Theory,
     InlineData(JoinKind.SharedType, false),
     InlineData(JoinKind.SharedType, true),
     InlineData(JoinKind.PairKey, false),
     InlineData(JoinKind.PairKey, true),
     InlineData(JoinKind.OwnKey, false),
     InlineData(JoinKind.OwnKey, true)]
    public virtual Task Remove_link_and_add_it_again_before_saving(JoinKind kind, bool addFromOtherEnd)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#264", "actual rows [1|1 2|2].",
            () => Remove_link_and_add_it_again_before_savingTest(kind, addFromOtherEnd));

    private async Task Remove_link_and_add_it_again_before_savingTest(JoinKind kind, bool addFromOtherEnd)
    {
        var factory = await InitializePostsAsync(kind);

        using (var context = factory.CreateDbContext())
        {
            var post = await LoadPostAsync(context, 1);
            var tag = post.Tags.Single(e => e.Id == 2);

            post.Tags.Remove(tag);
            context.ChangeTracker.DetectChanges();
            Assert.DoesNotContain(post, tag.Posts);

            if (addFromOtherEnd)
            {
                tag.Posts.Add(post);
            }
            else
            {
                post.Tags.Add(tag);
            }

            await context.SaveChangesAsync();
            AssertRows(SeededLinks, await ReadRowsAsync(context, "PostTag", "PostId", "TagId"));
            await VerifySavedAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(SeededLinks, await ReadRowsAsync(context, "PostTag", "PostId", "TagId"));
            Assert.Equal([1, 2], (await LoadPostAsync(context, 1)).Tags.Select(e => e.Id).Order());
        }
    }

    [Theory, InlineData(JoinKind.SharedType), InlineData(JoinKind.PairKey), InlineData(JoinKind.OwnKey)]
    public virtual async Task Remove_link_and_add_it_again_without_detecting_changes_saves_nothing(JoinKind kind)
    {
        var factory = await InitializePostsAsync(kind);

        using (var context = factory.CreateDbContext())
        {
            var post = await LoadPostAsync(context, 1);
            var tag = post.Tags.Single(e => e.Id == 2);
            post.Tags.Remove(tag);
            post.Tags.Add(tag);

            Assert.Equal(0, await context.SaveChangesAsync());
            await VerifySavedAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(SeededLinks, await ReadRowsAsync(context, "PostTag", "PostId", "TagId"));
        }
    }

    [Theory, InlineData(JoinKind.SharedType), InlineData(JoinKind.PairKey), InlineData(JoinKind.OwnKey)]
    public virtual async Task Remove_link_save_and_add_it_again(JoinKind kind)
    {
        var factory = await InitializePostsAsync(kind);

        using (var context = factory.CreateDbContext())
        {
            var post = await LoadPostAsync(context, 1);
            var tag = post.Tags.Single(e => e.Id == 2);

            for (var i = 0; i < 2; i++)
            {
                post.Tags.Remove(tag);
                await SaveAndVerifyAsync(context, async: i == 0);
                AssertRows(["1|1", "2|2"], await ReadRowsAsync(context, "PostTag", "PostId", "TagId"));

                tag.Posts.Add(post);
                await SaveAndVerifyAsync(context, async: i == 0);
                AssertRows(SeededLinks, await ReadRowsAsync(context, "PostTag", "PostId", "TagId"));
            }
        }
    }

    [Theory, InlineData(JoinKind.SharedType), InlineData(JoinKind.PairKey), InlineData(JoinKind.OwnKey)]
    public virtual async Task Add_remove_and_add_new_link_before_saving(JoinKind kind)
    {
        var factory = await InitializePostsAsync(kind);

        using (var context = factory.CreateDbContext())
        {
            var post = await LoadPostAsync(context, 3);
            var tag = await context.Set<Tag>().Include(e => e.Posts).SingleAsync(e => e.Id == 1);

            post.Tags.Add(tag);
            context.ChangeTracker.DetectChanges();
            tag.Posts.Remove(post);
            context.ChangeTracker.DetectChanges();
            Assert.Empty(post.Tags);
            post.Tags.Add(tag);

            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["1|1", "1|2", "2|2", "3|1"], await ReadRowsAsync(context, "PostTag", "PostId", "TagId"));
        }
    }

    [Theory, InlineData(JoinKind.PairKey), InlineData(JoinKind.OwnKey)]
    public virtual Task Payload_survives_removing_and_adding_the_link_again(JoinKind kind)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#264", "actual rows [1|1|n11 2|2|n22].",
            () => Payload_survives_removing_and_adding_the_link_againTest(kind));

    private async Task Payload_survives_removing_and_adding_the_link_againTest(JoinKind kind)
    {
        var factory = await InitializePostsAsync(kind);

        using (var context = factory.CreateDbContext())
        {
            var post = await LoadPostAsync(context, 1);
            var tag = post.Tags.Single(e => e.Id == 2);
            post.Tags.Remove(tag);
            context.ChangeTracker.DetectChanges();
            post.Tags.Add(tag);
            await context.SaveChangesAsync();
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["1|1|n11", "1|2|n12", "2|2|n22"], await ReadRowsAsync(context, "PostTag", "PostId", "TagId", "Note"));
        }
    }

    public enum JoinChange
    {
        ForeignKey,
        Reference,
        EntryForeignKey
    }

    [Theory, InlineData(JoinChange.ForeignKey), InlineData(JoinChange.Reference), InlineData(JoinChange.EntryForeignKey)]
    public virtual Task Point_join_entity_to_another_tag(JoinChange change)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#469", "Post(1).Tags has 2 entities [Tag(1), Tag(2)], but the keys give 2 [Tag(1), Tag(3)].",
            () => Point_join_entity_to_another_tagTest(change));

    private async Task Point_join_entity_to_another_tagTest(JoinChange change)
    {
        var factory = await InitializePostsAsync(JoinKind.OwnKey);

        using (var context = factory.CreateDbContext())
        {
            var post = await LoadPostAsync(context, 1);
            var tag2 = post.Tags.Single(e => e.Id == 2);
            var tag3 = await context.Set<Tag>().Include(e => e.Posts).SingleAsync(e => e.Id == 3);
            var join = context.ChangeTracker.Entries<PostTag>().Select(e => e.Entity).Single(e => e is { PostId: 1, TagId: 2 });

            switch (change)
            {
                case JoinChange.ForeignKey:
                    join.TagId = 3;
                    break;
                case JoinChange.Reference:
                    join.Tag = tag3;
                    break;
                default:
                    context.Entry(join).Property(e => e.TagId).CurrentValue = 3;
                    break;
            }

            await context.SaveChangesAsync();
            AssertRows(["1|1|n11", "1|3|n12", "2|2|n22"], await ReadRowsAsync(context, "PostTag", "PostId", "TagId", "Note"));

            await VerifySavedAsync(context);
            Assert.Same(tag3, join.Tag);
            Assert.DoesNotContain(post, tag2.Posts);
            Assert.Contains(post, tag3.Posts);
        }
    }

    // EF Core doesn't support duplicates in a collection navigation, so the tag goes with the first of the two rows
    [Theory, InlineData(true), InlineData(false)]
    public virtual async Task Delete_one_of_two_join_rows_for_the_same_pair_takes_the_tag_out_of_the_collection(bool save)
    {
        var factory = await InitializePostsAsync(JoinKind.OwnKey);
        await AddDuplicateLinkAsync(factory);

        using (var context = factory.CreateDbContext())
        {
            var post = await LoadPostAsync(context, 1);
            Assert.Equal(["1", "2"], TagIds(post));

            context.Remove(context.ChangeTracker.Entries<PostTag>().Select(e => e.Entity).Single(e => e.Note == "duplicate"));
            if (!save)
            {
                Assert.Equal(["1", "2"], TagIds(post));
            }

            await context.SaveChangesAsync();
            Assert.Equal(["1"], TagIds(post));
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["1|1|n11", "1|2|n12", "2|2|n22"], await ReadRowsAsync(context, "PostTag", "PostId", "TagId", "Note"));
            Assert.Equal(["1", "2"], TagIds(await LoadPostAsync(context, 1)));
        }
    }

    // EF Core doesn't support duplicates in a collection navigation, so only one of the two rows is deleted
    [Fact]
    public virtual async Task Remove_tag_that_is_linked_by_two_join_rows_keeps_one_of_them()
    {
        var factory = await InitializePostsAsync(JoinKind.OwnKey);
        await AddDuplicateLinkAsync(factory);

        using (var context = factory.CreateDbContext())
        {
            var post = await LoadPostAsync(context, 1);
            post.Tags.Remove(post.Tags.Single(e => e.Id == 2));
            await context.SaveChangesAsync();
            Assert.Equal(["1"], TagIds(post));
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["1|1", "1|2", "2|2"], await ReadRowsAsync(context, "PostTag", "PostId", "TagId"));
            Assert.Equal(["1", "2"], TagIds(await LoadPostAsync(context, 1)));
        }
    }

    [Theory, InlineData(JoinKind.SharedType), InlineData(JoinKind.PairKey), InlineData(JoinKind.OwnKey)]
    public virtual Task Reset_IsModified_with_new_link_keeps_tracked_links_like_the_rows(JoinKind kind)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#632", "1 links are tracked as saved, but there are 0 rows.",
            () => Reset_IsModified_with_new_link_keeps_tracked_links_like_the_rowsTest(kind));

    private async Task Reset_IsModified_with_new_link_keeps_tracked_links_like_the_rowsTest(JoinKind kind)
    {
        var factory = await InitializePostsAsync(kind);

        using (var context = factory.CreateDbContext())
        {
            var post = await LoadPostAsync(context, 3);
            var tag = await context.Set<Tag>().SingleAsync(e => e.Id == 1);
            post.Tags.Add(tag);

            var collection = context.Entry(post).Collection(e => e.Tags);
            context.ChangeTracker.DetectChanges();
            Assert.True(collection.IsModified);
            collection.IsModified = false;
            Assert.False(collection.IsModified);

            // Whether the link is saved or not: a link tracked as saved must have a row
            await context.SaveChangesAsync();
            var tracked = context.ChangeTracker.Entries()
                .Count(e => e.Metadata.FindProperty("TagId") != null && (int)e.Property("PostId").CurrentValue! == 3);
            var rows = (await ReadRowsAsync(context, "PostTag", "PostId", "TagId")).Count(r => r.StartsWith('3'));
            Assert.True(rows == tracked, $"{tracked} links are tracked as saved, but there are {rows} rows.");
        }
    }

    [Theory, InlineData(JoinKind.SharedType), InlineData(JoinKind.PairKey), InlineData(JoinKind.OwnKey)]
    public virtual Task Reset_IsModified_with_removed_link_keeps_the_row(JoinKind kind)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#485", "Post(1).Tags has 1 entities [Tag(1)], but the keys give 2 [Tag(1), Tag(2)].",
            () => Reset_IsModified_with_removed_link_keeps_the_rowTest(kind));

    private async Task Reset_IsModified_with_removed_link_keeps_the_rowTest(JoinKind kind)
    {
        var factory = await InitializePostsAsync(kind);

        using (var context = factory.CreateDbContext())
        {
            var post = await LoadPostAsync(context, 1);
            post.Tags.Remove(post.Tags.Single(e => e.Id == 2));
            context.ChangeTracker.DetectChanges();

            context.Entry(post).Collection(e => e.Tags).IsModified = false;
            Assert.Equal(0, await context.SaveChangesAsync());
            AssertRows(SeededLinks, await ReadRowsAsync(context, "PostTag", "PostId", "TagId"));

            // The link is tracked as saved again, so the collection must have the tag again
            await VerifySavedAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(SeededLinks, await ReadRowsAsync(context, "PostTag", "PostId", "TagId"));
        }
    }

    [Theory, InlineData(JoinKind.SharedType), InlineData(JoinKind.PairKey), InlineData(JoinKind.OwnKey)]
    public virtual async Task Move_all_links_to_another_post(JoinKind kind)
    {
        var factory = await InitializePostsAsync(kind);

        using (var context = factory.CreateDbContext())
        {
            var post1 = await LoadPostAsync(context, 1);
            var post2 = await LoadPostAsync(context, 2);

            // Tag 2 is already on post 2
            var tags = post1.Tags.ToList();
            post1.Tags.Clear();
            foreach (var tag in tags.Where(t => !post2.Tags.Contains(t)))
            {
                post2.Tags.Add(tag);
            }

            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["2|1", "2|2"], await ReadRowsAsync(context, "PostTag", "PostId", "TagId"));
        }
    }

    [Theory,
     InlineData(JoinKind.SharedType, true),
     InlineData(JoinKind.PairKey, true),
     InlineData(JoinKind.OwnKey, true),
     InlineData(JoinKind.PairKey, false)]
    public virtual async Task Delete_post_without_loading_its_links(JoinKind kind, bool attach)
    {
        var factory = await InitializePostsAsync(kind);

        using (var context = factory.CreateDbContext())
        {
            var post = attach ? new Post { Id = 1 } : await context.Set<Post>().SingleAsync(e => e.Id == 1);
            context.Remove(post);
            Assert.Equal(1, await context.SaveChangesAsync());
            Assert.Empty(context.ChangeTracker.Entries());
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["2|2"], await ReadRowsAsync(context, "PostTag", "PostId", "TagId"));
            AssertRows(["1", "2", "3"], await ReadRowsAsync(context, "Tag", "Id"));
        }
    }

    [Theory,
     InlineData(JoinKind.SharedType, true),
     InlineData(JoinKind.PairKey, true),
     InlineData(JoinKind.OwnKey, true),
     InlineData(JoinKind.SharedType, false),
     InlineData(JoinKind.PairKey, false),
     InlineData(JoinKind.OwnKey, false)]
    public virtual async Task Delete_post_and_add_a_link_to_it_in_the_same_save(JoinKind kind, bool linkFirst)
    {
        var factory = await InitializePostsAsync(kind);

        using (var context = factory.CreateDbContext())
        {
            var post = await LoadPostAsync(context, 2);
            var tag = await context.Set<Tag>().Include(e => e.Posts).SingleAsync(e => e.Id == 1);

            if (linkFirst)
            {
                post.Tags.Add(tag);
                context.ChangeTracker.DetectChanges();
            }

            context.Remove(post);

            if (!linkFirst)
            {
                post.Tags.Add(tag);
            }

            await context.SaveChangesAsync();
            Assert.Equal(EntityState.Detached, context.Entry(post).State);
            Assert.Equal(0, await context.SaveChangesAsync());
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["1|1", "1|2"], await ReadRowsAsync(context, "PostTag", "PostId", "TagId"));
            AssertRows(["1", "3"], await ReadRowsAsync(context, "Post", "Id"));
        }
    }

    [Theory, InlineData(JoinKind.SharedType), InlineData(JoinKind.PairKey), InlineData(JoinKind.OwnKey)]
    public virtual async Task Delete_both_ends_of_a_link(JoinKind kind)
    {
        var factory = await InitializePostsAsync(kind);

        using (var context = factory.CreateDbContext())
        {
            var post = await LoadPostAsync(context, 1);
            var tag = post.Tags.Single(e => e.Id == 2);
            context.RemoveRange(post, tag);
            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            // The link between post 2 and tag 2 wasn't loaded; the database deletes it
            AssertRows([], await ReadRowsAsync(context, "PostTag", "PostId", "TagId"));
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public virtual async Task Links_to_an_alternate_key(bool detectChangesBetween)
    {
        var factory = await InitializeAsync(
            mb =>
            {
                ConfigureEnds(mb);
                mb.Entity<Post>().Ignore(e => e.PostTags);
                mb.Entity<Tag>().HasAlternateKey(e => e.Code);
                mb.Entity<Post>().HasMany(e => e.Tags).WithMany(e => e.Posts).UsingEntity<Dictionary<string, object>>(
                    "PostTag",
                    r => r.HasOne<Tag>().WithMany().HasPrincipalKey(e => e.Code).HasForeignKey("TagCode"),
                    l => l.HasOne<Post>().WithMany().HasForeignKey("PostId"));
            },
            context =>
            {
                var tags = new[] { new Tag { Id = 1, Code = "ä'1" }, new Tag { Id = 2, Code = "" }, new Tag { Id = 3, Code = "c" } };
                context.AddRange(tags);
                context.AddRange(new Post { Id = 1, Tags = { tags[0], tags[1] } }, new Post { Id = 2, Tags = { tags[1] } });
                return context.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            var post1 = await LoadPostAsync(context, 1);
            var post2 = await LoadPostAsync(context, 2);
            var tag3 = await context.Set<Tag>().SingleAsync(e => e.Id == 3);
            var empty = post2.Tags.Single();

            post1.Tags.Remove(empty);
            if (detectChangesBetween)
            {
                context.ChangeTracker.DetectChanges();
            }

            post1.Tags.Add(tag3);
            post2.Tags.Add(post1.Tags.Single(e => e.Id == 1));
            await SaveAndVerifyAsync(context);

            context.Remove(post1.Tags.Single(e => e.Id == 1));
            await SaveAndVerifyAsync(context);
            Assert.Equal([3], post1.Tags.Select(e => e.Id));
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["1|c", "2|"], await ReadRowsAsync(context, "PostTag", "PostId", "TagCode"));
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public virtual async Task Remove_link_whose_join_entity_has_dependents(bool loadDependents)
    {
        var factory = await InitializeAsync(
            mb =>
            {
                ConfigurePosts(mb, JoinKind.PairKey);
                mb.Entity<PostTag>().HasMany(e => e.Remarks).WithOne().HasForeignKey(e => new { e.PostId, e.TagId });
                mb.Entity<Remark>().ToTable("Remark").Property(e => e.Id).ValueGeneratedNever();
            },
            async context =>
            {
                await SeedPostsAsync(context, JoinKind.PairKey);
                context.AddRange(
                    new Remark { Id = 1, PostId = 1, TagId = 1 },
                    new Remark { Id = 2, PostId = 1, TagId = 2 },
                    new Remark { Id = 3, PostId = 1, TagId = 2 },
                    new Remark { Id = 4, PostId = 2, TagId = 2 });
                await context.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            if (loadDependents)
            {
                await context.Set<Remark>().LoadAsync();
            }

            var post = await LoadPostAsync(context, 1);
            post.Tags.Remove(post.Tags.Single(e => e.Id == 2));
            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["1|1|1", "4|2|2"], await ReadRowsAsync(context, "Remark", "Id", "PostId", "TagId"));
            AssertRows(["1|1", "2|2"], await ReadRowsAsync(context, "PostTag", "PostId", "TagId"));
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public virtual Task Self_reference_with_link_to_itself(bool removeAndAddAgain)
        => removeAndAddAgain
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#264", "actual rows [2|1 2|2].",
                () => Self_reference_with_link_to_itselfTest(removeAndAddAgain))
            : Self_reference_with_link_to_itselfTest(removeAndAddAgain);

    private async Task Self_reference_with_link_to_itselfTest(bool removeAndAddAgain)
    {
        var factory = await InitializeAsync(
            mb =>
            {
                mb.Entity<Node>(b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.HasMany(e => e.To).WithMany(e => e.From).UsingEntity<Dictionary<string, object>>(
                        "Edge",
                        r => r.HasOne<Node>().WithMany().HasForeignKey("ToId").OnDelete(DeleteBehavior.ClientCascade),
                        l => l.HasOne<Node>().WithMany().HasForeignKey("FromId").OnDelete(DeleteBehavior.ClientCascade));
                });
            },
            context =>
            {
                var node1 = new Node { Id = 1 };
                var node2 = new Node { Id = 2 };
                node1.To.Add(node1);
                node1.To.Add(node2);
                node2.To.Add(node1);
                context.AddRange(node1, node2);
                return context.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["1|1", "1|2", "2|1"], await ReadRowsAsync(context, "Edge", "FromId", "ToId"));

            var nodes = await context.Set<Node>().Include(e => e.To).OrderBy(e => e.Id).ToListAsync();
            nodes[0].To.Remove(nodes[0]);
            nodes[0].To.Remove(nodes[1]);
            nodes[1].To.Add(nodes[1]);

            if (removeAndAddAgain)
            {
                context.ChangeTracker.DetectChanges();
                nodes[0].To.Add(nodes[0]);
            }

            await context.SaveChangesAsync();
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(
                removeAndAddAgain ? ["1|1", "2|1", "2|2"] : ["2|1", "2|2"], await ReadRowsAsync(context, "Edge", "FromId", "ToId"));
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public virtual Task Unidirectional_link_removed_and_added_again(bool detectChanges)
        => detectChanges
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#264", "actual rows [1|2 2|2].",
                () => Unidirectional_link_removed_and_added_againTest(detectChanges))
            : Unidirectional_link_removed_and_added_againTest(detectChanges);

    private async Task Unidirectional_link_removed_and_added_againTest(bool detectChanges)
    {
        var factory = await InitializeAsync(
            mb =>
            {
                ConfigureEnds(mb);
                mb.Entity<Post>().Ignore(e => e.PostTags);
                mb.Entity<Tag>().Ignore(e => e.Posts);
                mb.Entity<Post>().HasMany(e => e.Tags).WithMany().UsingEntity<Dictionary<string, object>>(
                    "PostTag",
                    r => r.HasOne<Tag>().WithMany().HasForeignKey("TagId"),
                    l => l.HasOne<Post>().WithMany().HasForeignKey("PostId"));
            },
            context => SeedPostsAsync(context, JoinKind.SharedType));

        using (var context = factory.CreateDbContext())
        {
            var post = await context.Set<Post>().Include(e => e.Tags).SingleAsync(e => e.Id == 1);
            var tag = post.Tags.Single(e => e.Id == 1);
            post.Tags.Remove(tag);
            if (detectChanges)
            {
                context.ChangeTracker.DetectChanges();
            }

            post.Tags.Add(tag);
            await context.SaveChangesAsync();
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(SeededLinks, await ReadRowsAsync(context, "PostTag", "PostId", "TagId"));
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public virtual Task Replace_join_entity_for_the_same_pair(bool removeByCollection)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#486", "Post(1).Tags has 1 entities [Tag(1)], but the keys give 2 [Tag(1), Tag(2)].",
            () => Replace_join_entity_for_the_same_pairTest(removeByCollection));

    private async Task Replace_join_entity_for_the_same_pairTest(bool removeByCollection)
    {
        var factory = await InitializePostsAsync(JoinKind.PairKey);

        using (var context = factory.CreateDbContext())
        {
            var post = await LoadPostAsync(context, 1);
            var tag = post.Tags.Single(e => e.Id == 2);
            if (removeByCollection)
            {
                post.Tags.Remove(tag);
                context.ChangeTracker.DetectChanges();
            }
            else
            {
                context.Remove(context.ChangeTracker.Entries<PostTag>().Single(e => e.Entity is { PostId: 1, TagId: 2 }).Entity);
            }

            context.Add(new PostTag { Post = post, Tag = tag, Note = "second" });
            await SaveAndVerifyAsync(context);
            Assert.Contains(tag, post.Tags);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["1|1|n11", "1|2|second", "2|2|n22"], await ReadRowsAsync(context, "PostTag", "PostId", "TagId", "Note"));
        }
    }

    protected Task<ContextFactory<DbContext>> InitializePostsAsync(JoinKind kind)
        => InitializeAsync(mb => ConfigurePosts(mb, kind), context => SeedPostsAsync(context, kind));

    private static async Task AddDuplicateLinkAsync(ContextFactory<DbContext> factory)
    {
        using var context = factory.CreateDbContext();
        context.Add(new PostTag { PostId = 1, TagId = 2, Note = "duplicate" });
        await context.SaveChangesAsync();
    }

    private static async Task SeedPostsAsync(DbContext context, JoinKind kind)
    {
        var tags = new[] { new Tag { Id = 1 }, new Tag { Id = 2 }, new Tag { Id = 3 } };
        var posts = new[] { new Post { Id = 1 }, new Post { Id = 2 }, new Post { Id = 3 } };
        context.AddRange(tags);
        context.AddRange(posts);
        if (kind == JoinKind.SharedType)
        {
            posts[0].Tags.Add(tags[0]);
            posts[0].Tags.Add(tags[1]);
            posts[1].Tags.Add(tags[1]);
        }
        else
        {
            context.AddRange(
                new PostTag { PostId = 1, TagId = 1, Note = "n11" },
                new PostTag { PostId = 1, TagId = 2, Note = "n12" },
                new PostTag { PostId = 2, TagId = 2, Note = "n22" });
        }

        await context.SaveChangesAsync();
    }

    private static void ConfigureEnds(ModelBuilder mb)
    {
        mb.Entity<Post>().ToTable("Post").Property(e => e.Id).ValueGeneratedNever();
        mb.Entity<Tag>().ToTable("Tag").Property(e => e.Id).ValueGeneratedNever();
    }

    private static void ConfigurePosts(ModelBuilder mb, JoinKind kind)
    {
        ConfigureEnds(mb);

        var many = mb.Entity<Post>().HasMany(e => e.Tags).WithMany(e => e.Posts);
        if (kind == JoinKind.SharedType)
        {
            mb.Entity<Post>().Ignore(e => e.PostTags);
            many.UsingEntity<Dictionary<string, object>>(
                "PostTag",
                r => r.HasOne<Tag>().WithMany().HasForeignKey("TagId"),
                l => l.HasOne<Post>().WithMany().HasForeignKey("PostId"));
            return;
        }

        many.UsingEntity<PostTag>(
            r => r.HasOne(e => e.Tag).WithMany().HasForeignKey(e => e.TagId),
            l => l.HasOne(e => e.Post).WithMany(e => e.PostTags).HasForeignKey(e => e.PostId),
            b =>
            {
                b.ToTable("PostTag");
                b.Ignore(e => e.Remarks);
                if (kind == JoinKind.PairKey)
                {
                    b.HasKey(e => new { e.PostId, e.TagId });
                    b.Ignore(e => e.Id);
                }
                else
                {
                    b.HasKey(e => e.Id);
                }
            });
    }

    private static List<string> TagIds(Post post)
        => post.Tags.Select(e => Format(e.Id)).Order().ToList();

    protected static Task<Post> LoadPostAsync(DbContext context, int id)
        => context.Set<Post>().Include(e => e.Tags).SingleAsync(e => e.Id == id);

    protected class Post
    {
        public int Id { get; set; }
        public List<Tag> Tags { get; } = [];
        public List<PostTag> PostTags { get; } = [];
    }

    protected class Tag
    {
        public int Id { get; set; }
        public string Code { get; set; } = "none";
        public List<Post> Posts { get; } = [];
    }

    protected class PostTag
    {
        public Guid Id { get; set; }
        public int PostId { get; set; }
        public int TagId { get; set; }
        public string? Note { get; set; }
        public Post Post { get; set; } = null!;
        public Tag Tag { get; set; } = null!;
        public List<Remark> Remarks { get; } = [];
    }

    protected class Remark
    {
        public int Id { get; set; }
        public int PostId { get; set; }
        public int TagId { get; set; }
    }

    protected class Node
    {
        public int Id { get; set; }
        public List<Node> To { get; } = [];
        public List<Node> From { get; } = [];
    }
}
