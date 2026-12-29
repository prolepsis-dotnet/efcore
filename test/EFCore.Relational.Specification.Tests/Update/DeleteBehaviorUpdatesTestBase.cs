// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     What each delete behavior does with tracked and untracked dependents, in the context and in the rows.
/// </summary>
public abstract class DeleteBehaviorUpdatesTestBase(NonSharedFixture fixture) : RelationshipUpdatesTestBase(fixture)
{
    protected override string NonSharedStoreName
        => "DeleteBehaviorUpdates";

    [Theory,
     InlineData(DeleteBehavior.ClientSetNull, CascadeTiming.Immediate),
     InlineData(DeleteBehavior.Restrict, CascadeTiming.Immediate),
     InlineData(DeleteBehavior.NoAction, CascadeTiming.Immediate),
     InlineData(DeleteBehavior.SetNull, CascadeTiming.Immediate),
     InlineData(DeleteBehavior.Cascade, CascadeTiming.Immediate),
     InlineData(DeleteBehavior.ClientCascade, CascadeTiming.Immediate),
     InlineData(DeleteBehavior.Restrict, CascadeTiming.OnSaveChanges),
     InlineData(DeleteBehavior.NoAction, CascadeTiming.OnSaveChanges),
     InlineData(DeleteBehavior.Cascade, CascadeTiming.OnSaveChanges),
     InlineData(DeleteBehavior.ClientCascade, CascadeTiming.OnSaveChanges)]
    public virtual async Task Delete_principal_with_tracked_optional_dependents(DeleteBehavior behavior, CascadeTiming timing)
    {
        var factory = await InitializeOptionalAsync(behavior);

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.CascadeDeleteTiming = timing;
            var principal = await context.Set<Principal>().Include(e => e.Optional).SingleAsync(e => e.Id == 1);
            context.Remove(principal);
            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(
                behavior is DeleteBehavior.Cascade or DeleteBehavior.ClientCascade
                    ? ["12|2", "13|null"]
                    : ["10|null", "11|null", "12|2", "13|null"],
                await ReadRowsAsync(context, "OptionalDependent", "Id", "PrincipalId"));
        }
    }

    [Theory,
     InlineData(DeleteBehavior.ClientSetNull),
     InlineData(DeleteBehavior.Restrict),
     InlineData(DeleteBehavior.NoAction),
     InlineData(DeleteBehavior.SetNull),
     InlineData(DeleteBehavior.Cascade),
     InlineData(DeleteBehavior.ClientCascade),
     InlineData(DeleteBehavior.ClientNoAction)]
    public virtual async Task Delete_principal_with_untracked_optional_dependents(DeleteBehavior behavior)
    {
        var factory = await InitializeOptionalAsync(behavior);

        using (var context = factory.CreateDbContext())
        {
            var principal = await context.Set<Principal>().SingleAsync(e => e.Id == 1);
            context.Remove(principal);

            if (behavior is DeleteBehavior.SetNull or DeleteBehavior.Cascade)
            {
                await SaveAndVerifyAsync(context);
            }
            else
            {
                await Assert.ThrowsAsync<DbUpdateException>(async () => await context.SaveChangesAsync());
                Assert.Equal(EntityState.Deleted, context.Entry(principal).State);
            }
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(
                behavior switch
                {
                    DeleteBehavior.Cascade => ["12|2", "13|null"],
                    DeleteBehavior.SetNull => ["10|null", "11|null", "12|2", "13|null"],
                    _ => ["10|1", "11|1", "12|2", "13|null"]
                },
                await ReadRowsAsync(context, "OptionalDependent", "Id", "PrincipalId"));
        }
    }

    [Theory,
     InlineData(DeleteBehavior.ClientSetNull),
     InlineData(DeleteBehavior.Restrict),
     InlineData(DeleteBehavior.NoAction),
     InlineData(DeleteBehavior.SetNull),
     InlineData(DeleteBehavior.Cascade),
     InlineData(DeleteBehavior.ClientCascade),
     InlineData(DeleteBehavior.ClientNoAction),
     InlineData(DeleteBehavior.ClientSetDefault)]
    public virtual async Task Sever_optional_dependents(DeleteBehavior behavior)
    {
        var factory = await InitializeOptionalAsync(behavior);

        using (var context = factory.CreateDbContext())
        {
            var principal = await context.Set<Principal>().Include(e => e.Optional).SingleAsync(e => e.Id == 1);
            var first = principal.Optional.Single(e => e.Id == 10);
            first.Principal = null;
            principal.Optional.Remove(principal.Optional.Single(e => e.Id == 11));
            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(
                ["10|null", "11|null", "12|2", "13|null"], await ReadRowsAsync(context, "OptionalDependent", "Id", "PrincipalId"));
        }
    }

    [Theory,
     InlineData(DeleteBehavior.Cascade, false),
     InlineData(DeleteBehavior.ClientCascade, false),
     InlineData(DeleteBehavior.ClientSetNull, false),
     InlineData(DeleteBehavior.Restrict, false),
     InlineData(DeleteBehavior.NoAction, false),
     InlineData(DeleteBehavior.ClientNoAction, false),
     InlineData(DeleteBehavior.Cascade, true),
     InlineData(DeleteBehavior.ClientCascade, true),
     InlineData(DeleteBehavior.ClientSetNull, true),
     InlineData(DeleteBehavior.Restrict, true),
     InlineData(DeleteBehavior.NoAction, true)]
    public virtual async Task Delete_principal_or_sever_with_tracked_required_dependents(DeleteBehavior behavior, bool sever)
    {
        var factory = await InitializeRequiredAsync(behavior);
        var cascades = behavior is DeleteBehavior.Cascade or DeleteBehavior.ClientCascade;

        using (var context = factory.CreateDbContext())
        {
            // The exception comes when saving, not in Remove
            context.ChangeTracker.CascadeDeleteTiming = CascadeTiming.OnSaveChanges;
            context.ChangeTracker.DeleteOrphansTiming = CascadeTiming.OnSaveChanges;

            var principal = await context.Set<Principal>().Include(e => e.Required).SingleAsync(e => e.Id == 1);
            if (sever)
            {
                principal.Required.Clear();
            }
            else
            {
                context.Remove(principal);
            }

            if (cascades)
            {
                await SaveAndVerifyAsync(context);
            }
            else if (behavior == DeleteBehavior.ClientNoAction)
            {
                await Assert.ThrowsAsync<DbUpdateException>(async () => await context.SaveChangesAsync());
            }
            else
            {
                Assert.Equal(
                    CoreStrings.RelationshipConceptualNullSensitive(
                        nameof(Principal), nameof(RequiredDependent), "{PrincipalId: 1}"),
                    (await Assert.ThrowsAsync<InvalidOperationException>(async () => await context.SaveChangesAsync())).Message);
            }
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(
                cascades ? ["12|2"] : ["10|1", "11|1", "12|2"],
                await ReadRowsAsync(context, "RequiredDependent", "Id", "PrincipalId"));
            AssertRows(
                cascades && !sever ? ["0", "2", "3"] : ["0", "1", "2", "3"], await ReadRowsAsync(context, "Principal", "Id"));
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public virtual Task SetDefault_uses_the_database_default_for_tracked_dependents_too(bool tracked)
        => tracked
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#374", "actual rows [10|0 11|0 12|2].",
                () => SetDefault_uses_the_database_default_for_tracked_dependents_tooTest(tracked))
            : SetDefault_uses_the_database_default_for_tracked_dependents_tooTest(tracked);

    private async Task SetDefault_uses_the_database_default_for_tracked_dependents_tooTest(bool tracked)
    {
        // Principals 0 and 3 exist, so that a wrong value would be saved without an error
        var factory = await InitializeRequiredAsync(DeleteBehavior.SetDefault, b => b.Property(e => e.PrincipalId).HasDefaultValue(3));

        using (var context = factory.CreateDbContext())
        {
            var principals = context.Set<Principal>().Where(e => e.Id == 1);
            var principal = tracked ? await principals.Include(e => e.Required).SingleAsync() : await principals.SingleAsync();
            context.Remove(principal);
            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["10|3", "11|3", "12|2"], await ReadRowsAsync(context, "RequiredDependent", "Id", "PrincipalId"));
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public virtual Task SetDefault_uses_the_database_default_for_nullable_foreign_key(bool tracked)
        => tracked
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#374", "actual rows [10|1 11|1 12|null 13|3].",
                () => SetDefault_uses_the_database_default_for_nullable_foreign_keyTest(tracked))
            : SetDefault_uses_the_database_default_for_nullable_foreign_keyTest(tracked);

    private async Task SetDefault_uses_the_database_default_for_nullable_foreign_keyTest(bool tracked)
    {
        var factory = await InitializeOptionalAsync(DeleteBehavior.SetDefault, b => b.Property(e => e.PrincipalId).HasDefaultValue(3));

        using (var context = factory.CreateDbContext())
        {
            var principals = context.Set<Principal>().Where(e => e.Id == 2);
            var principal = tracked ? await principals.Include(e => e.Optional).SingleAsync() : await principals.SingleAsync();
            context.Remove(principal);
            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            // 13 got the default when it was inserted without a value
            AssertRows(["10|1", "11|1", "12|3", "13|3"], await ReadRowsAsync(context, "OptionalDependent", "Id", "PrincipalId"));
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public virtual async Task ClientSetDefault_sets_the_sentinel(bool sever)
    {
        // The sentinel is 0, and principal 0 exists
        var factory = await InitializeRequiredAsync(DeleteBehavior.ClientSetDefault);

        using (var context = factory.CreateDbContext())
        {
            var principal = await context.Set<Principal>().Include(e => e.Required).SingleAsync(e => e.Id == 1);
            if (sever)
            {
                principal.Required.Clear();
            }
            else
            {
                context.Remove(principal);
            }

            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["10|0", "11|0", "12|2"], await ReadRowsAsync(context, "RequiredDependent", "Id", "PrincipalId"));
        }
    }

    [Theory, InlineData(true, true), InlineData(true, false), InlineData(false, true), InlineData(false, false)]
    public virtual Task ClientSetDefault_with_foreign_key_that_overlaps_the_primary_key(bool sever, bool sharedPartFirst)
        => sever
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#487", "The property 'TenantItem.TenantId' is part of a key and so cannot be modified",
                () => ClientSetDefault_with_foreign_key_that_overlaps_the_primary_keyTest(sever, sharedPartFirst))
            : ClientSetDefault_with_foreign_key_that_overlaps_the_primary_keyTest(sever, sharedPartFirst);

    private async Task ClientSetDefault_with_foreign_key_that_overlaps_the_primary_keyTest(bool sever, bool sharedPartFirst)
    {
        var factory = await InitializeAsync(
            mb =>
            {
                mb.Entity<TenantOwner>(b =>
                {
                    b.HasKey(e => new { e.TenantId, e.Id });
                    b.Property(e => e.Id).ValueGeneratedNever();
                });
                mb.Entity<TenantItem>(b =>
                {
                    b.ToTable("TenantItem");
                    b.HasKey(e => new { e.TenantId, e.Id });
                    b.Property(e => e.Id).ValueGeneratedNever();
                    var many = b.HasOne(e => e.Owner).WithMany(e => e.Items);
                    if (sharedPartFirst)
                    {
                        many.HasForeignKey(e => new { e.TenantId, e.OwnerId }).HasPrincipalKey(e => new { e.TenantId, e.Id })
                            .OnDelete(DeleteBehavior.ClientSetDefault);
                    }
                    else
                    {
                        many.HasForeignKey(e => new { e.OwnerId, e.TenantId }).HasPrincipalKey(e => new { e.Id, e.TenantId })
                            .OnDelete(DeleteBehavior.ClientSetDefault);
                    }
                });
            },
            context =>
            {
                context.AddRange(
                    new TenantOwner { TenantId = 7, Id = 0 },
                    new TenantOwner { TenantId = 7, Id = 1, Items = { new() { Id = 1 }, new() { Id = 2 } } },
                    new TenantOwner { TenantId = 8, Id = 1, Items = { new() { Id = 1 } } });
                return context.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            var owner = await context.Set<TenantOwner>().Include(e => e.Items).SingleAsync(e => e.TenantId == 7 && e.Id == 1);
            if (sever)
            {
                owner.Items.Clear();
            }
            else
            {
                context.Remove(owner);
            }

            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            // The tenant is part of the key and stays
            AssertRows(["7|1|0", "7|2|0", "8|1|1"], await ReadRowsAsync(context, "TenantItem", "TenantId", "Id", "OwnerId"));
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public virtual async Task ClientNoAction_without_constraint_leaves_the_foreign_key(bool required)
    {
        var factory = required
            ? await InitializeRequiredAsync(DeleteBehavior.ClientNoAction, constrained: false)
            : await InitializeOptionalAsync(DeleteBehavior.ClientNoAction, constrained: false);

        using (var context = factory.CreateDbContext())
        {
            var principal = await context.Set<Principal>().Include(e => e.Required).Include(e => e.Optional).SingleAsync(e => e.Id == 1);
            context.Remove(principal);
            await SaveAndVerifyAsync(context);
            Assert.Equal(2, context.ChangeTracker.Entries().Count());
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["0", "2", "3"], await ReadRowsAsync(context, "Principal", "Id"));
            AssertRows(
                required ? ["10|1", "11|1", "12|2"] : ["10|1", "11|1", "12|2", "13|null"],
                await ReadRowsAsync(context, required ? "RequiredDependent" : "OptionalDependent", "Id", "PrincipalId"));
        }
    }

    [Theory,
     InlineData(true, CascadeTiming.Immediate),
     InlineData(false, CascadeTiming.Immediate),
     InlineData(true, CascadeTiming.OnSaveChanges),
     InlineData(false, CascadeTiming.OnSaveChanges)]
    public virtual Task Undo_delete_of_principal(bool required, CascadeTiming timing)
        => !required && timing == CascadeTiming.Immediate
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#623",
                "Principal(1).Optional has 2 entities [OptionalDependent(10), OptionalDependent(11)], but the keys give 0 [].",
                () => Undo_delete_of_principalTest(required, timing))
            : Undo_delete_of_principalTest(required, timing);

    private async Task Undo_delete_of_principalTest(bool required, CascadeTiming timing)
    {
        var factory = required
            ? await InitializeRequiredAsync(DeleteBehavior.Cascade)
            : await InitializeOptionalAsync(DeleteBehavior.ClientSetNull);
        List<string> expected;

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.CascadeDeleteTiming = timing;
            var principal = await context.Set<Principal>().Include(e => e.Required).Include(e => e.Optional).SingleAsync(e => e.Id == 1);
            context.Remove(principal);
            context.Entry(principal).State = EntityState.Unchanged;

            await SaveAndVerifyAsync(context);

            // Not defined which dependents come back; but the context and the rows must agree
            expected = context.ChangeTracker.Entries().Where(e => e.Entity is not Principal)
                .Select(e => Format(e.Property("Id").CurrentValue) + "|" + Format(e.Property("PrincipalId").CurrentValue)).ToList();
            if (timing == CascadeTiming.OnSaveChanges)
            {
                Assert.Equal(["10|1", "11|1"], expected.Order());
            }
        }

        using (var context = factory.CreateDbContext())
        {
            var rows = await ReadRowsAsync(context, required ? "RequiredDependent" : "OptionalDependent", "Id", "PrincipalId");
            AssertRows(expected.Order().ToArray(), rows.Where(r => r.StartsWith("10") || r.StartsWith("11")).ToList());

            // Whatever comes back, the dependents of nobody and of another principal are left alone
            AssertRows(required ? ["12|2"] : ["12|2", "13|null"], rows.Where(r => r.StartsWith("12") || r.StartsWith("13")).ToList());
            AssertRows(["0", "1", "2", "3"], await ReadRowsAsync(context, "Principal", "Id"));
        }
    }

    [Theory,
     InlineData(3, CascadeTiming.Immediate),
     InlineData(2, CascadeTiming.Immediate),
     InlineData(1, CascadeTiming.Immediate),
     InlineData(3, CascadeTiming.OnSaveChanges),
     InlineData(2, CascadeTiming.OnSaveChanges)]
    public virtual async Task Delete_over_three_levels_with_cascade_and_set_null(int loadedLevels, CascadeTiming timing)
    {
        var factory = await InitializeAsync(
            mb =>
            {
                mb.Entity<Top>().ToTable("Top").Property(e => e.Id).ValueGeneratedNever();
                mb.Entity<Middle>().ToTable("Middle").Property(e => e.Id).ValueGeneratedNever();
                mb.Entity<Bottom>().ToTable("Bottom").Property(e => e.Id).ValueGeneratedNever();
                mb.Entity<Top>().HasMany(e => e.Middles).WithOne().HasForeignKey(e => e.TopId).OnDelete(DeleteBehavior.Cascade);
                mb.Entity<Middle>().HasMany(e => e.Bottoms).WithOne().HasForeignKey(e => e.MiddleId).OnDelete(DeleteBehavior.SetNull);
            },
            context =>
            {
                context.AddRange(
                    new Top
                    {
                        Id = 1,
                        Middles = { new() { Id = 1, Bottoms = { new() { Id = 1 }, new() { Id = 2 } } }, new() { Id = 2 } }
                    },
                    new Top { Id = 2, Middles = { new() { Id = 3, Bottoms = { new() { Id = 3 } } } } });
                return context.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.CascadeDeleteTiming = timing;
            IQueryable<Top> query = context.Set<Top>();
            query = loadedLevels switch
            {
                3 => query.Include(e => e.Middles).ThenInclude(e => e.Bottoms),
                2 => query.Include(e => e.Middles),
                _ => query
            };

            context.Remove(await query.SingleAsync(e => e.Id == 1));
            await SaveAndVerifyAsync(context);
            Assert.Equal(loadedLevels == 3 ? 2 : 0, context.ChangeTracker.Entries().Count());
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["2"], await ReadRowsAsync(context, "Top", "Id"));
            AssertRows(["3|2"], await ReadRowsAsync(context, "Middle", "Id", "TopId"));
            AssertRows(["1|null", "2|null", "3|3"], await ReadRowsAsync(context, "Bottom", "Id", "MiddleId"));
        }
    }

    [Theory,
     InlineData(true, CascadeTiming.Immediate),
     InlineData(false, CascadeTiming.Immediate),
     InlineData(true, CascadeTiming.OnSaveChanges),
     InlineData(false, CascadeTiming.OnSaveChanges)]
    public virtual async Task Delete_root_of_diamond_where_one_path_cascades(bool leftCascades, CascadeTiming timing)
    {
        // The leaf is required on one side and optional on the other, in both orders of the foreign keys
        var factory = await InitializeAsync(
            mb =>
            {
                mb.Entity<DiamondRoot>().Property(e => e.Id).ValueGeneratedNever();
                mb.Entity<DiamondLeft>().ToTable("DiamondLeft").Property(e => e.Id).ValueGeneratedNever();
                mb.Entity<DiamondRight>().ToTable("DiamondRight").Property(e => e.Id).ValueGeneratedNever();
                mb.Entity<DiamondRoot>().HasMany(e => e.Lefts).WithOne().HasForeignKey(e => e.RootId).IsRequired();
                mb.Entity<DiamondRoot>().HasMany(e => e.Rights).WithOne().HasForeignKey(e => e.RootId).IsRequired();
                mb.Entity<DiamondLeaf>(b =>
                {
                    b.ToTable("DiamondLeaf");
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.HasOne(e => e.Left).WithMany(e => e.Leaves).HasForeignKey(e => e.LeftId)
                        .OnDelete(leftCascades ? DeleteBehavior.ClientCascade : DeleteBehavior.ClientSetNull);
                    b.HasOne(e => e.Right).WithMany(e => e.Leaves).HasForeignKey(e => e.RightId)
                        .OnDelete(leftCascades ? DeleteBehavior.ClientSetNull : DeleteBehavior.ClientCascade);
                });
            },
            async context =>
            {
                var left = new DiamondLeft { Id = 1 };
                var right = new DiamondRight { Id = 1 };
                context.AddRange(
                    new DiamondRoot { Id = 1, Lefts = { left }, Rights = { right } },
                    new DiamondRoot { Id = 2, Lefts = { new() { Id = 2 } }, Rights = { new() { Id = 2 } } });
                await context.SaveChangesAsync();
                context.AddRange(
                    new DiamondLeaf { Id = 1, LeftId = 1, RightId = 1 },
                    new DiamondLeaf { Id = 2, LeftId = 2, RightId = 1 },
                    new DiamondLeaf { Id = 3, LeftId = 1, RightId = 2 },
                    new DiamondLeaf { Id = 4, LeftId = 2, RightId = 2 });
                await context.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.CascadeDeleteTiming = timing;
            await context.Set<DiamondLeaf>().Include(e => e.Left).Include(e => e.Right).LoadAsync();
            context.Remove(await context.Set<DiamondRoot>().SingleAsync(e => e.Id == 1));
            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(
                leftCascades ? ["2|2|null", "4|2|2"] : ["3|null|2", "4|2|2"],
                await ReadRowsAsync(context, "DiamondLeaf", "Id", "LeftId", "RightId"));
            AssertRows(["2"], await ReadRowsAsync(context, "DiamondLeft", "Id"));
            AssertRows(["2"], await ReadRowsAsync(context, "DiamondRight", "Id"));
        }
    }

    [Theory, InlineData(CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges)]
    public virtual async Task Cascade_in_tree_of_the_same_type(CascadeTiming timing)
    {
        var factory = await InitializeTreeAsync(DeleteBehavior.ClientCascade);

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.CascadeDeleteTiming = timing;
            var nodes = await context.Set<TreeNode>().ToListAsync();
            context.Remove(nodes.Single(e => e.Id == 2));
            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["1|null", "3|1", "6|3"], await ReadRowsAsync(context, "TreeNode", "Id", "ParentId"));
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public virtual Task Swap_parent_and_child_in_tree(bool deleteOldRoot)
        => deleteOldRoot
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#488", "actual rows [1|2 2|4 3|null 4|null 5|2 6|3].",
                () => Swap_parent_and_child_in_treeTest(deleteOldRoot))
            : Swap_parent_and_child_in_treeTest(deleteOldRoot);

    private async Task Swap_parent_and_child_in_treeTest(bool deleteOldRoot)
    {
        var factory = await InitializeTreeAsync(DeleteBehavior.ClientSetNull);

        using (var context = factory.CreateDbContext())
        {
            // 1 <- 2 <- 4 becomes 4 <- 2 <- 1
            var nodes = (await context.Set<TreeNode>().ToListAsync()).ToDictionary(e => e.Id);
            nodes[4].Parent = null;
            nodes[2].Parent = nodes[4];
            nodes[1].Parent = nodes[2];
            if (deleteOldRoot)
            {
                context.Remove(nodes[1]);
            }

            await SaveAndVerifyAsync(context);
            Assert.Equal([2], nodes[4].Children.Select(e => e.Id));
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(
                deleteOldRoot
                    ? ["2|4", "3|null", "4|null", "5|2", "6|3"]
                    : ["1|2", "2|4", "3|1", "4|null", "5|2", "6|3"],
                await ReadRowsAsync(context, "TreeNode", "Id", "ParentId"));
        }
    }

    [Fact]
    public virtual async Task Move_subtree_and_delete_the_node_between()
    {
        var factory = await InitializeTreeAsync(DeleteBehavior.ClientCascade);

        using (var context = factory.CreateDbContext())
        {
            var nodes = (await context.Set<TreeNode>().ToListAsync()).ToDictionary(e => e.Id);
            nodes[6].Children.Add(nodes[4]);
            nodes[2].Children.Remove(nodes[4]);
            context.Remove(nodes[2]);
            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["1|null", "3|1", "4|6", "6|3"], await ReadRowsAsync(context, "TreeNode", "Id", "ParentId"));
        }
    }

    [Fact]
    public virtual async Task Node_that_is_its_own_parent()
    {
        var factory = await InitializeTreeAsync(DeleteBehavior.ClientSetNull);

        using (var context = factory.CreateDbContext())
        {
            var node = new TreeNode { Id = 9 };
            node.Parent = node;
            context.Add(node);
            await SaveAndVerifyAsync(context);
            Assert.Equal(9, node.ParentId);
            Assert.Same(node, node.Children.Single());

            var other = await context.Set<TreeNode>().SingleAsync(e => e.Id == 6);
            node.Parent = other;
            other.Parent = other;
            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(
                ["1|null", "2|1", "3|1", "4|2", "5|2", "6|6", "9|6"], await ReadRowsAsync(context, "TreeNode", "Id", "ParentId"));
            context.Remove(await context.Set<TreeNode>().SingleAsync(e => e.Id == 9));
            await SaveAndVerifyAsync(context);
        }
    }

    [Theory, InlineData(true, false), InlineData(false, false), InlineData(true, true), InlineData(false, true)]
    public virtual async Task Set_collection_to_null_and_delete_principal(bool required, bool detectChangesBetween)
    {
        var factory = required
            ? await InitializeRequiredAsync(DeleteBehavior.ClientCascade)
            : await InitializeOptionalAsync(DeleteBehavior.ClientSetNull);

        using (var context = factory.CreateDbContext())
        {
            var principal = await context.Set<Principal>().Include(e => e.Required).Include(e => e.Optional).SingleAsync(e => e.Id == 1);
            principal.Required = null!;
            principal.Optional = null!;
            if (detectChangesBetween)
            {
                context.ChangeTracker.DetectChanges();
            }

            context.Remove(principal);
            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["0", "2", "3"], await ReadRowsAsync(context, "Principal", "Id"));
            AssertRows(
                required ? ["12|2"] : ["10|null", "11|null", "12|2", "13|null"],
                await ReadRowsAsync(context, required ? "RequiredDependent" : "OptionalDependent", "Id", "PrincipalId"));
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public virtual async Task Delete_principal_after_child_was_moved_in_by_entry_without_auto_detect_changes(bool required)
    {
        var factory = required
            ? await InitializeRequiredAsync(DeleteBehavior.ClientCascade)
            : await InitializeOptionalAsync(DeleteBehavior.ClientSetNull);

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.AutoDetectChangesEnabled = false;
            var principal = await context.Set<Principal>().Include(e => e.Required).Include(e => e.Optional).SingleAsync(e => e.Id == 1);
            object moved = required
                ? await context.Set<RequiredDependent>().SingleAsync(e => e.Id == 12)
                : await context.Set<OptionalDependent>().SingleAsync(e => e.Id == 12);
            context.Entry(moved).Property("PrincipalId").CurrentValue = 1;

            context.Remove(principal);
            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(
                required ? [] : ["10|null", "11|null", "12|null", "13|null"],
                await ReadRowsAsync(context, required ? "RequiredDependent" : "OptionalDependent", "Id", "PrincipalId"));
        }
    }

    private Task<ContextFactory<DbContext>> InitializeOptionalAsync(
        DeleteBehavior behavior,
        Action<EntityTypeBuilder<OptionalDependent>>? configure = null,
        bool constrained = true)
        => InitializeAsync(
            mb =>
            {
                ConfigurePrincipal(mb);
                mb.Entity<RequiredDependent>().HasOne<Principal>().WithMany(e => e.Required).HasForeignKey(e => e.PrincipalId);
                mb.Entity<OptionalDependent>(b =>
                {
                    b.HasOne(e => e.Principal).WithMany(e => e.Optional).HasForeignKey(e => e.PrincipalId).OnDelete(behavior)
                        .IsConstrained(constrained);
                    configure?.Invoke(b);
                });
            },
            async context =>
            {
                context.AddRange(new Principal { Id = 0 }, new Principal { Id = 1 }, new Principal { Id = 2 }, new Principal { Id = 3 });
                await context.SaveChangesAsync();
                context.AddRange(
                    new OptionalDependent { Id = 10, PrincipalId = 1 },
                    new OptionalDependent { Id = 11, PrincipalId = 1 },
                    new OptionalDependent { Id = 12, PrincipalId = 2 },
                    new OptionalDependent { Id = 13 });
                await context.SaveChangesAsync();
            });

    private Task<ContextFactory<DbContext>> InitializeRequiredAsync(
        DeleteBehavior behavior,
        Action<EntityTypeBuilder<RequiredDependent>>? configure = null,
        bool constrained = true)
        => InitializeAsync(
            mb =>
            {
                ConfigurePrincipal(mb);
                mb.Entity<OptionalDependent>().HasOne(e => e.Principal).WithMany(e => e.Optional).HasForeignKey(e => e.PrincipalId);
                mb.Entity<RequiredDependent>(b =>
                {
                    b.HasOne<Principal>().WithMany(e => e.Required).HasForeignKey(e => e.PrincipalId).OnDelete(behavior)
                        .IsConstrained(constrained);
                    configure?.Invoke(b);
                });
            },
            async context =>
            {
                context.AddRange(new Principal { Id = 0 }, new Principal { Id = 1 }, new Principal { Id = 2 }, new Principal { Id = 3 });
                await context.SaveChangesAsync();
                context.AddRange(
                    new RequiredDependent { Id = 10, PrincipalId = 1 },
                    new RequiredDependent { Id = 11, PrincipalId = 1 },
                    new RequiredDependent { Id = 12, PrincipalId = 2 });
                await context.SaveChangesAsync();
            });

    private static void ConfigurePrincipal(ModelBuilder mb)
    {
        mb.Entity<Principal>().ToTable("Principal").Property(e => e.Id).ValueGeneratedNever();
        mb.Entity<OptionalDependent>().ToTable("OptionalDependent").Property(e => e.Id).ValueGeneratedNever();
        mb.Entity<RequiredDependent>().ToTable("RequiredDependent").Property(e => e.Id).ValueGeneratedNever();
    }

    // 1 has 2 and 3, 2 has 4 and 5, 3 has 6
    private Task<ContextFactory<DbContext>> InitializeTreeAsync(DeleteBehavior behavior)
        => InitializeAsync(
            mb => mb.Entity<TreeNode>(b =>
            {
                b.ToTable("TreeNode");
                b.Property(e => e.Id).ValueGeneratedNever();
                b.HasOne(e => e.Parent).WithMany(e => e.Children).HasForeignKey(e => e.ParentId).OnDelete(behavior);
            }),
            context =>
            {
                context.Add(
                    new TreeNode
                    {
                        Id = 1,
                        Children =
                        {
                            new() { Id = 2, Children = { new() { Id = 4 }, new() { Id = 5 } } },
                            new() { Id = 3, Children = { new() { Id = 6 } } }
                        }
                    });
                return context.SaveChangesAsync();
            });

    protected class Principal
    {
        public int Id { get; set; }
        public List<OptionalDependent> Optional { get; set; } = [];
        public List<RequiredDependent> Required { get; set; } = [];
    }

    protected class OptionalDependent
    {
        public int Id { get; set; }
        public int? PrincipalId { get; set; }
        public Principal? Principal { get; set; }
    }

    protected class RequiredDependent
    {
        public int Id { get; set; }
        public int PrincipalId { get; set; }
    }

    protected class TenantOwner
    {
        public int TenantId { get; set; }
        public int Id { get; set; }
        public List<TenantItem> Items { get; } = [];
    }

    protected class TenantItem
    {
        public int TenantId { get; set; }
        public int Id { get; set; }
        public int OwnerId { get; set; }
        public TenantOwner Owner { get; set; } = null!;
    }

    protected class Top
    {
        public int Id { get; set; }
        public List<Middle> Middles { get; } = [];
    }

    protected class Middle
    {
        public int Id { get; set; }
        public int TopId { get; set; }
        public List<Bottom> Bottoms { get; } = [];
    }

    protected class Bottom
    {
        public int Id { get; set; }
        public int? MiddleId { get; set; }
    }

    protected class DiamondRoot
    {
        public int Id { get; set; }
        public List<DiamondLeft> Lefts { get; } = [];
        public List<DiamondRight> Rights { get; } = [];
    }

    protected class DiamondLeft
    {
        public int Id { get; set; }
        public int RootId { get; set; }
        public List<DiamondLeaf> Leaves { get; } = [];
    }

    protected class DiamondRight
    {
        public int Id { get; set; }
        public int RootId { get; set; }
        public List<DiamondLeaf> Leaves { get; } = [];
    }

    protected class DiamondLeaf
    {
        public int Id { get; set; }
        public int? LeftId { get; set; }
        public DiamondLeft? Left { get; set; }
        public int? RightId { get; set; }
        public DiamondRight? Right { get; set; }
    }

    protected class TreeNode
    {
        public int Id { get; set; }
        public int? ParentId { get; set; }
        public TreeNode? Parent { get; set; }
        public List<TreeNode> Children { get; } = [];
    }
}
