// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Moves children between parents in different states and orders, saves, and reads the rows.
/// </summary>
public abstract class ReparentingUpdatesTestBase(NonSharedFixture fixture) : RelationshipUpdatesTestBase(fixture)
{
    protected override string NonSharedStoreName
        => "ReparentingUpdates";

    public enum Change
    {
        Reference,
        Collection,
        ForeignKey,
        EntryReference,
        EntryForeignKey
    }

    [Theory,
     InlineData(Change.Reference, false),
     InlineData(Change.Collection, false),
     InlineData(Change.ForeignKey, false),
     InlineData(Change.EntryReference, false),
     InlineData(Change.EntryForeignKey, false),
     InlineData(Change.Reference, true),
     InlineData(Change.Collection, true),
     InlineData(Change.ForeignKey, true)]
    public virtual Task Move_added_required_child_then_remove_old_parent(Change change, bool detectChanges)
        => !detectChanges && change is not Change.EntryReference and not Change.EntryForeignKey
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#460", "actual rows [20|2 21|2].",
                () => Move_added_required_child_then_remove_old_parentTest(change, detectChanges))
            : Move_added_required_child_then_remove_old_parentTest(change, detectChanges);

    private async Task Move_added_required_child_then_remove_old_parentTest(Change change, bool detectChanges)
    {
        var factory = await InitializeFamilyAsync();

        using (var context = factory.CreateDbContext())
        {
            var parent1 = await LoadParentAsync(context, 1);
            var parent2 = await LoadParentAsync(context, 2);
            var child = new RequiredChild { Id = 50, Note = "new" };
            parent1.Required.Add(child);
            context.ChangeTracker.DetectChanges();
            Assert.Equal(EntityState.Added, context.Entry(child).State);

            Move(context, child, parent1, parent2, change);
            if (detectChanges)
            {
                context.ChangeTracker.DetectChanges();
            }

            context.Remove(parent1);

            await context.SaveChangesAsync();
            AssertRows(["20|2", "21|2", "50|2"], await ReadRowsAsync(context, "RequiredChild", "Id", "ParentId"));
            await VerifySavedAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            // The other children of parent 1 are deleted with it
            AssertRows(["20|2", "21|2", "50|2"], await ReadRowsAsync(context, "RequiredChild", "Id", "ParentId"));
            AssertRows(["2", "3"], await ReadRowsAsync(context, "Parent", "Id"));
        }
    }

    [Theory,
     InlineData(Change.Reference, false),
     InlineData(Change.Collection, false),
     InlineData(Change.ForeignKey, false),
     InlineData(Change.EntryReference, false),
     InlineData(Change.Reference, true),
     InlineData(Change.ForeignKey, true)]
    public virtual Task Move_added_optional_child_then_remove_old_parent(Change change, bool detectChanges)
        => !detectChanges && change is Change.Reference or Change.ForeignKey
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#460", "actual rows [10|null 11|null 20|2 21|2 30|null 50|null].",
                () => Move_added_optional_child_then_remove_old_parentTest(change, detectChanges))
            : Move_added_optional_child_then_remove_old_parentTest(change, detectChanges);

    private async Task Move_added_optional_child_then_remove_old_parentTest(Change change, bool detectChanges)
    {
        var factory = await InitializeFamilyAsync();

        using (var context = factory.CreateDbContext())
        {
            var parent1 = await LoadParentAsync(context, 1);
            var parent2 = await LoadParentAsync(context, 2);
            var child = new OptionalChild { Id = 50, Note = "new" };
            parent1.Optional.Add(child);
            context.ChangeTracker.DetectChanges();

            Move(context, child, parent1, parent2, change);
            if (detectChanges)
            {
                context.ChangeTracker.DetectChanges();
            }

            context.Remove(parent1);

            await context.SaveChangesAsync();
            AssertRows(
                ["10|null", "11|null", "20|2", "21|2", "30|null", "50|2"],
                await ReadRowsAsync(context, "OptionalChild", "Id", "ParentId"));
            await VerifySavedAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(
                ["10|null", "11|null", "20|2", "21|2", "30|null", "50|2"],
                await ReadRowsAsync(context, "OptionalChild", "Id", "ParentId"));
        }
    }

    [Theory,
     InlineData(CascadeTiming.Immediate, true, true),
     InlineData(CascadeTiming.Immediate, true, false),
     InlineData(CascadeTiming.Immediate, false, true),
     InlineData(CascadeTiming.Immediate, false, false),
     InlineData(CascadeTiming.OnSaveChanges, true, true),
     InlineData(CascadeTiming.OnSaveChanges, false, false),
     InlineData(CascadeTiming.Never, true, true),
     InlineData(CascadeTiming.Never, false, false)]
    public virtual Task Move_required_child_to_new_parent_in_two_steps(CascadeTiming timing, bool useCollection, bool addParentFirst)
        // With useCollection and !addParentFirst, the new parent is found with the child already in its collection
        => timing == CascadeTiming.Immediate
            ? KnownFailure.Run(
                useCollection && !addParentFirst ? "prolepsis-dotnet/efcore#481" : "prolepsis-dotnet/efcore#480",
                "actual rows [11|1|b 20|2|c 21|2|d].",
                () => Move_required_child_to_new_parent_in_two_stepsTest(timing, useCollection, addParentFirst))
            : Move_required_child_to_new_parent_in_two_stepsTest(timing, useCollection, addParentFirst);

    private async Task Move_required_child_to_new_parent_in_two_stepsTest(CascadeTiming timing, bool useCollection, bool addParentFirst)
    {
        var factory = await InitializeFamilyAsync();

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.DeleteOrphansTiming = timing;
            var parent1 = await LoadParentAsync(context, 1);
            var child = parent1.Required.Single(e => e.Id == 10);

            parent1.Required.Remove(child);
            context.ChangeTracker.DetectChanges();

            var parent4 = new Parent { Id = 4, Name = "Four" };
            if (addParentFirst)
            {
                context.Add(parent4);
            }

            if (useCollection)
            {
                parent4.Required.Add(child);
            }
            else
            {
                child.Parent = parent4;
            }

            if (!addParentFirst)
            {
                context.Add(parent4);
            }

            context.ChangeTracker.DetectChanges();
            Assert.Equal(4, context.Entry(child).Property(e => e.ParentId).CurrentValue);

            await SaveAndVerifyAsync(context);
            Assert.Same(parent4, child.Parent);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["10|4|a", "11|1|b", "20|2|c", "21|2|d"], await ReadRowsAsync(context, "RequiredChild", "Id", "ParentId", "Note"));
        }
    }

    [Theory, InlineData(true, true), InlineData(true, false), InlineData(false, true), InlineData(false, false)]
    public virtual Task Move_required_child_to_new_parent_found_by_graph(bool loadOldParentFirst, bool async)
        => loadOldParentFirst
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#481", "actual rows [10|1 20|2 21|2].",
                () => Move_required_child_to_new_parent_found_by_graphTest(loadOldParentFirst, async))
            : Move_required_child_to_new_parent_found_by_graphTest(loadOldParentFirst, async);

    private async Task Move_required_child_to_new_parent_found_by_graphTest(bool loadOldParentFirst, bool async)
    {
        var factory = await InitializeFamilyAsync();

        using (var context = factory.CreateDbContext())
        {
            Family family;
            Parent parent1;
            if (loadOldParentFirst)
            {
                parent1 = await LoadParentAsync(context, 1);
                family = await context.Set<Family>().SingleAsync();
            }
            else
            {
                family = await context.Set<Family>().SingleAsync();
                parent1 = await LoadParentAsync(context, 1);
            }

            var child = parent1.Required.Single(e => e.Id == 11);
            parent1.Required.Remove(child);
            var parent4 = new Parent { Id = 4, Name = "Four", Required = { child } };
            family.Parents.Add(parent4);

            await SaveAndVerifyAsync(context, async);
            Assert.Same(parent4, child.Parent);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["10|1", "11|4", "20|2", "21|2"], await ReadRowsAsync(context, "RequiredChild", "Id", "ParentId"));
        }
    }

    [Theory,
     InlineData(Change.Reference, CascadeTiming.Immediate),
     InlineData(Change.Collection, CascadeTiming.Immediate),
     InlineData(Change.EntryReference, CascadeTiming.Immediate),
     InlineData(Change.Reference, CascadeTiming.OnSaveChanges),
     InlineData(Change.Collection, CascadeTiming.OnSaveChanges),
     InlineData(Change.EntryReference, CascadeTiming.OnSaveChanges),
     InlineData(Change.Reference, CascadeTiming.Never),
     InlineData(Change.Collection, CascadeTiming.Never),
     InlineData(Change.EntryReference, CascadeTiming.Never)]
    public virtual async Task Put_required_orphan_back_to_same_parent(Change change, CascadeTiming timing)
    {
        var factory = await InitializeFamilyAsync();

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.DeleteOrphansTiming = timing;
            var parent1 = await LoadParentAsync(context, 1);
            var child = parent1.Required.Single(e => e.Id == 10);

            parent1.Required.Remove(child);
            context.ChangeTracker.DetectChanges();
            Assert.Null(child.Parent);

            switch (change)
            {
                case Change.Reference:
                    child.Parent = parent1;
                    break;
                case Change.Collection:
                    parent1.Required.Add(child);
                    break;
                default:
                    context.Entry(child).Reference(e => e.Parent).CurrentValue = parent1;
                    break;
            }

            context.ChangeTracker.DetectChanges();
            await SaveAndVerifyAsync(context);
            Assert.Same(parent1, child.Parent);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["10|1|a", "11|1|b", "20|2|c", "21|2|d"], await ReadRowsAsync(context, "RequiredChild", "Id", "ParentId", "Note"));
        }
    }

    [Fact]
    public virtual async Task Required_orphan_whose_property_already_has_the_same_foreign_key_value_is_deleted()
    {
        var factory = await InitializeFamilyAsync();

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.DeleteOrphansTiming = CascadeTiming.OnSaveChanges;
            var parent1 = await LoadParentAsync(context, 1);
            var child = parent1.Required.Single(e => e.Id == 10);

            child.Parent = null!;
            context.ChangeTracker.DetectChanges();

            // The property never changed, so EF can't see this
            child.ParentId = 1;

            await SaveAndVerifyAsync(context);
            Assert.Equal(EntityState.Detached, context.Entry(child).State);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["11|1", "20|2", "21|2"], await ReadRowsAsync(context, "RequiredChild", "Id", "ParentId"));
        }
    }

    [Theory, InlineData(CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never)]
    public virtual Task Put_required_orphan_back_by_setting_same_foreign_key_value_with_entry(CascadeTiming timing)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#482",
            "Parent(1).Required has 1 entities [RequiredChild(11)], but the keys give 2 [RequiredChild(10), RequiredChild(11)].",
            () => Put_required_orphan_back_by_setting_same_foreign_key_value_with_entryTest(timing));

    private async Task Put_required_orphan_back_by_setting_same_foreign_key_value_with_entryTest(CascadeTiming timing)
    {
        var factory = await InitializeFamilyAsync();

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.DeleteOrphansTiming = timing;
            var parent1 = await LoadParentAsync(context, 1);
            var child = parent1.Required.Single(e => e.Id == 10);

            child.Parent = null!;
            context.ChangeTracker.DetectChanges();

            context.Entry(child).Property(e => e.ParentId).CurrentValue = 1;

            await context.SaveChangesAsync();
            AssertRows(["10|1", "11|1", "20|2", "21|2"], await ReadRowsAsync(context, "RequiredChild", "Id", "ParentId"));
            await VerifySavedAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["10|1", "11|1", "20|2", "21|2"], await ReadRowsAsync(context, "RequiredChild", "Id", "ParentId"));
        }
    }

    [Theory, InlineData(CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never)]
    public virtual async Task Null_optional_reference_and_set_same_foreign_key_value_again(CascadeTiming timing)
    {
        var factory = await InitializeFamilyAsync();

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.DeleteOrphansTiming = timing;
            var parent1 = await LoadParentAsync(context, 1);
            var child = parent1.Optional.Single(e => e.Id == 10);

            child.Parent = null;
            context.ChangeTracker.DetectChanges();
            Assert.Null(child.ParentId);

            child.ParentId = 1;
            context.ChangeTracker.DetectChanges();
            Assert.Same(parent1, child.Parent);

            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(
                ["10|1", "11|1", "20|2", "21|2", "30|null"], await ReadRowsAsync(context, "OptionalChild", "Id", "ParentId"));
        }
    }

    [Theory, InlineData(true, true), InlineData(true, false), InlineData(false, true), InlineData(false, false)]
    public virtual async Task Swap_children_of_two_collections(bool required, bool detectChangesBetween)
    {
        var factory = await InitializeFamilyAsync();

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.DeleteOrphansTiming = CascadeTiming.OnSaveChanges;
            var parent1 = await LoadParentAsync(context, 1);
            var parent2 = await LoadParentAsync(context, 2);

            if (required)
            {
                Swap(parent1.Required, parent2.Required, context, detectChangesBetween);
            }
            else
            {
                Swap(parent1.Optional, parent2.Optional, context, detectChangesBetween);
            }

            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(
                required ? ["10|2", "11|2", "20|1", "21|1"] : ["10|1", "11|1", "20|2", "21|2"],
                await ReadRowsAsync(context, "RequiredChild", "Id", "ParentId"));
            AssertRows(
                required ? ["10|1", "11|1", "20|2", "21|2", "30|null"] : ["10|2", "11|2", "20|1", "21|1", "30|null"],
                await ReadRowsAsync(context, "OptionalChild", "Id", "ParentId"));
        }

        static void Swap<T>(List<T> first, List<T> second, DbContext context, bool detectChangesBetween)
        {
            var firstItems = first.ToList();
            var secondItems = second.ToList();
            first.Clear();
            second.Clear();
            if (detectChangesBetween)
            {
                context.ChangeTracker.DetectChanges();
            }

            first.AddRange(secondItems);
            second.AddRange(firstItems);
        }
    }

    [Theory, InlineData(true, true), InlineData(true, false), InlineData(false, true), InlineData(false, false)]
    public virtual async Task Move_child_through_two_parents_and_back(bool required, bool detectChanges)
    {
        var factory = await InitializeFamilyAsync();

        using (var context = factory.CreateDbContext())
        {
            var parent1 = await LoadParentAsync(context, 1);
            var parent2 = await LoadParentAsync(context, 2);
            var parent3 = await LoadParentAsync(context, 3);
            IChild child = required ? parent1.Required[0] : parent1.Optional[0];

            MoveAndDetect(parent1, parent2, Change.Reference);
            MoveAndDetect(parent2, parent3, detectChanges ? Change.ForeignKey : Change.Reference);

            // Without detection between the moves, look once while the child is away, so that moving it back is a change
            if (!detectChanges)
            {
                context.ChangeTracker.DetectChanges();
                Assert.Equal(3, context.Entry(child).Property("ParentId").CurrentValue);
            }

            MoveAndDetect(parent3, parent1, Change.Reference);

            context.ChangeTracker.DetectChanges();
            Assert.Same(parent1, required ? ((RequiredChild)child).Parent : ((OptionalChild)child).Parent);

            await SaveAndVerifyAsync(context);

            void MoveAndDetect(Parent from, Parent to, Change change)
            {
                Move(context, child, from, to, change);
                if (detectChanges)
                {
                    context.ChangeTracker.DetectChanges();
                }
            }
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["10|1", "11|1", "20|2", "21|2"], await ReadRowsAsync(context, "RequiredChild", "Id", "ParentId"));
            AssertRows(
                ["10|1", "11|1", "20|2", "21|2", "30|null"], await ReadRowsAsync(context, "OptionalChild", "Id", "ParentId"));
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public virtual async Task Replace_collection_with_instance_that_shares_a_child(bool required)
    {
        var factory = await InitializeFamilyAsync();

        using (var context = factory.CreateDbContext())
        {
            var parent1 = await LoadParentAsync(context, 1);
            var parent2 = await LoadParentAsync(context, 2);

            // 10 stays, 11 goes, 20 comes from the other parent, 40 is new
            if (required)
            {
                parent1.Required = [parent1.Required.Single(e => e.Id == 10), parent2.Required.Single(e => e.Id == 20), new() { Id = 40 }];
            }
            else
            {
                parent1.Optional = [parent1.Optional.Single(e => e.Id == 10), parent2.Optional.Single(e => e.Id == 20), new() { Id = 40 }];
            }

            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(
                required ? ["10|1", "20|1", "21|2", "40|1"] : ["10|1", "11|1", "20|2", "21|2"],
                await ReadRowsAsync(context, "RequiredChild", "Id", "ParentId"));
            AssertRows(
                required
                    ? ["10|1", "11|1", "20|2", "21|2", "30|null"]
                    : ["10|1", "11|null", "20|1", "21|2", "30|null", "40|1"],
                await ReadRowsAsync(context, "OptionalChild", "Id", "ParentId"));
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public virtual async Task Child_twice_in_the_same_list(bool added)
    {
        var factory = await InitializeFamilyAsync();

        using (var context = factory.CreateDbContext())
        {
            var parent1 = await LoadParentAsync(context, 1);
            var parent2 = await LoadParentAsync(context, 2);
            var child = added ? new RequiredChild { Id = 40 } : parent2.Required.Single(e => e.Id == 20);
            parent1.Required.Add(child);
            parent1.Required.Add(child);

            Assert.Equal(1, await context.SaveChangesAsync());

            // Both entries of the list are the same child; taking one out must not cut the relationship
            parent1.Required.Remove(child);
            Assert.Equal(0, await context.SaveChangesAsync());
            await VerifySavedAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(
                added ? ["10|1", "11|1", "20|2", "21|2", "40|1"] : ["10|1", "11|1", "20|1", "21|2"],
                await ReadRowsAsync(context, "RequiredChild", "Id", "ParentId"));
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public virtual async Task New_child_in_collections_of_two_parents_ends_up_consistent(bool detectChangesBetween)
    {
        var factory = await InitializeFamilyAsync();
        int parentId;

        using (var context = factory.CreateDbContext())
        {
            var parent1 = await LoadParentAsync(context, 1);
            var parent2 = await LoadParentAsync(context, 2);
            var child = new OptionalChild { Id = 40 };
            parent1.Optional.Add(child);
            if (detectChangesBetween)
            {
                context.ChangeTracker.DetectChanges();
            }

            parent2.Optional.Add(child);

            await SaveAndVerifyAsync(context);
            parentId = child.ParentId!.Value;
            Assert.Equal(parentId, child.Parent!.Id);
            if (detectChangesBetween)
            {
                Assert.Equal(2, parentId);
            }
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(
                ["10|1", "11|1", "20|2", "21|2", "30|null", $"40|{parentId}"],
                await ReadRowsAsync(context, "OptionalChild", "Id", "ParentId"));
        }
    }

    [Theory,
     InlineData(true, CascadeTiming.Immediate),
     InlineData(false, CascadeTiming.Immediate),
     InlineData(true, CascadeTiming.OnSaveChanges),
     InlineData(false, CascadeTiming.OnSaveChanges)]
    public virtual Task Put_required_one_to_one_dependent_back(bool fromPrincipal, CascadeTiming timing)
        => fromPrincipal
            ? KnownFailure.Run(
                timing == CascadeTiming.Immediate
                    ? "prolepsis-dotnet/efcore#396, prolepsis-dotnet/efcore#125"
                    : "prolepsis-dotnet/efcore#396",
                "actual rows [2|2|s2].",
                () => Put_required_one_to_one_dependent_backTest(fromPrincipal, timing))
            : Put_required_one_to_one_dependent_backTest(fromPrincipal, timing);

    private async Task Put_required_one_to_one_dependent_backTest(bool fromPrincipal, CascadeTiming timing)
    {
        var factory = await InitializeFamilyAsync();

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.DeleteOrphansTiming = timing;
            var parent1 = await context.Set<Parent>().Include(e => e.RequiredSingle).SingleAsync(e => e.Id == 1);
            var single = parent1.RequiredSingle!;

            parent1.RequiredSingle = null;
            context.ChangeTracker.DetectChanges();

            if (fromPrincipal)
            {
                parent1.RequiredSingle = single;
            }
            else
            {
                single.Parent = parent1;
            }

            context.ChangeTracker.DetectChanges();
            await context.SaveChangesAsync();
            AssertRows(["1|1|s1", "2|2|s2"], await ReadRowsAsync(context, "RequiredSingle", "Id", "ParentId", "Note"));
            await VerifySavedAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["1|1|s1", "2|2|s2"], await ReadRowsAsync(context, "RequiredSingle", "Id", "ParentId", "Note"));
        }
    }

    [Theory, InlineData(true, false), InlineData(false, false), InlineData(true, true), InlineData(false, true)]
    public virtual Task Move_orphaned_required_one_to_one_dependent(bool fromPrincipal, bool toNewParent)
        => fromPrincipal || toNewParent
            ? KnownFailure.Run(
                (fromPrincipal, toNewParent) switch
                {
                    (true, false) => "prolepsis-dotnet/efcore#125",
                    (true, true) => "prolepsis-dotnet/efcore#125, prolepsis-dotnet/efcore#480",
                    _ => "prolepsis-dotnet/efcore#480"
                },
                "actual rows [2|2|s2].",
                () => Move_orphaned_required_one_to_one_dependentTest(fromPrincipal, toNewParent))
            : Move_orphaned_required_one_to_one_dependentTest(fromPrincipal, toNewParent);

    private async Task Move_orphaned_required_one_to_one_dependentTest(bool fromPrincipal, bool toNewParent)
    {
        var factory = await InitializeFamilyAsync();

        using (var context = factory.CreateDbContext())
        {
            var parent1 = await context.Set<Parent>().Include(e => e.RequiredSingle).SingleAsync(e => e.Id == 1);
            var target = toNewParent
                ? context.Add(new Parent { Id = 4, Name = "Four" }).Entity
                : await context.Set<Parent>().Include(e => e.RequiredSingle).SingleAsync(e => e.Id == 3);
            var single = parent1.RequiredSingle!;

            parent1.RequiredSingle = null;
            context.ChangeTracker.DetectChanges();

            if (fromPrincipal)
            {
                target.RequiredSingle = single;
            }
            else
            {
                single.Parent = target;
            }

            context.ChangeTracker.DetectChanges();
            await context.SaveChangesAsync();
            AssertRows(
                [toNewParent ? "1|4|s1" : "1|3|s1", "2|2|s2"], await ReadRowsAsync(context, "RequiredSingle", "Id", "ParentId", "Note"));
            await VerifySavedAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(
                [toNewParent ? "1|4|s1" : "1|3|s1", "2|2|s2"], await ReadRowsAsync(context, "RequiredSingle", "Id", "ParentId", "Note"));
        }
    }

    [Fact]
    public virtual Task Deleted_principal_stays_deleted_when_its_reference_is_set()
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#125", "The deleted parent is now Modified.",
            () => Deleted_principal_stays_deleted_when_its_reference_is_setTest());

    private async Task Deleted_principal_stays_deleted_when_its_reference_is_setTest()
    {
        var factory = await InitializeFamilyAsync();

        using (var context = factory.CreateDbContext())
        {
            var parent3 = await context.Set<Parent>().Include(e => e.OptionalSingle).SingleAsync(e => e.Id == 3);
            var single = await context.Set<OptionalSingle>().SingleAsync(e => e.Id == 3);
            Assert.Null(single.ParentId);

            context.Remove(parent3);
            parent3.OptionalSingle = single;
            context.ChangeTracker.DetectChanges();

            Assert.True(
                context.Entry(parent3).State == EntityState.Deleted, $"The deleted parent is now {context.Entry(parent3).State}.");
            await context.SaveChangesAsync();

            Assert.Equal(EntityState.Detached, context.Entry(parent3).State);
            Assert.Equal(EntityState.Unchanged, context.Entry(single).State);
            Assert.Null(single.ParentId);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["1", "2"], await ReadRowsAsync(context, "Parent", "Id"));
            AssertRows(["1|1", "2|2", "3|null"], await ReadRowsAsync(context, "OptionalSingle", "Id", "ParentId"));
        }
    }

    [Theory,
     InlineData(CascadeTiming.Immediate, DeleteBehavior.Restrict),
     InlineData(CascadeTiming.OnSaveChanges, DeleteBehavior.Restrict),
     InlineData(CascadeTiming.Never, DeleteBehavior.Restrict),
     InlineData(CascadeTiming.Never, DeleteBehavior.Cascade)]
    public virtual Task Null_required_reference_after_principal_was_detached_throws(CascadeTiming timing, DeleteBehavior deleteBehavior)
        => timing != CascadeTiming.Immediate
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#483", "Saved without an exception, rows are now [11|1 20|2 21|2].",
                () => Null_required_reference_after_principal_was_detached_throwsTest(timing, deleteBehavior))
            : Null_required_reference_after_principal_was_detached_throwsTest(timing, deleteBehavior);

    private async Task Null_required_reference_after_principal_was_detached_throwsTest(CascadeTiming timing, DeleteBehavior deleteBehavior)
    {
        var factory = await InitializeFamilyAsync(deleteBehavior);

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.DeleteOrphansTiming = timing;
            context.ChangeTracker.CascadeDeleteTiming = CascadeTiming.OnSaveChanges;
            var parent1 = await LoadParentAsync(context, 1);
            var child = parent1.Required.Single(e => e.Id == 10);

            context.Entry(parent1).State = EntityState.Detached;
            Assert.Equal(EntityState.Unchanged, context.Entry(child).State);
            child.Parent = null!;

            // Neither the behavior nor the timing allows EF to delete the child by itself
            var exception = await Record.ExceptionAsync(() => context.SaveChangesAsync());
            if (exception == null)
            {
                var rows = await ReadRowsAsync(context, "RequiredChild", "Id", "ParentId");
                Assert.Fail($"Saved without an exception, rows are now [{string.Join(" ", rows)}].");
            }

            Assert.Equal(
                CoreStrings.RelationshipConceptualNullSensitive(nameof(Parent), nameof(RequiredChild), "{ParentId: 1}"),
                Assert.IsType<InvalidOperationException>(exception).Message);
        }

        using (var context = factory.CreateDbContext())
        {
            AssertRows(["10|1", "11|1", "20|2", "21|2"], await ReadRowsAsync(context, "RequiredChild", "Id", "ParentId"));
        }
    }

    protected Task<ContextFactory<DbContext>> InitializeFamilyAsync(DeleteBehavior requiredBehavior = DeleteBehavior.Cascade)
        => InitializeAsync(
            mb =>
            {
                mb.Entity<Family>().Property(e => e.Id).ValueGeneratedNever();
                mb.Entity<Parent>(b =>
                {
                    b.ToTable("Parent");
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.HasMany(e => e.Required).WithOne(e => e.Parent).HasForeignKey(e => e.ParentId).OnDelete(requiredBehavior);
                    b.HasMany(e => e.Optional).WithOne(e => e.Parent).HasForeignKey(e => e.ParentId);
                    b.HasOne(e => e.RequiredSingle).WithOne(e => e.Parent).HasForeignKey<RequiredSingle>(e => e.ParentId);
                    b.HasOne(e => e.OptionalSingle).WithOne(e => e.Parent).HasForeignKey<OptionalSingle>(e => e.ParentId)
                        .OnDelete(DeleteBehavior.SetNull);
                });
                mb.Entity<RequiredChild>(b =>
                {
                    b.ToTable("RequiredChild");
                    b.Property(e => e.Id).ValueGeneratedNever();
                });
                mb.Entity<OptionalChild>(b =>
                {
                    b.ToTable("OptionalChild");
                    b.Property(e => e.Id).ValueGeneratedNever();
                });
                mb.Entity<RequiredSingle>(b =>
                {
                    b.ToTable("RequiredSingle");
                    b.Property(e => e.Id).ValueGeneratedNever();
                });
                mb.Entity<OptionalSingle>(b =>
                {
                    b.ToTable("OptionalSingle");
                    b.Property(e => e.Id).ValueGeneratedNever();
                });
            },
            async context =>
            {
                context.Add(
                    new Family
                    {
                        Id = 1,
                        Parents =
                        {
                            new Parent
                            {
                                Id = 1,
                                Name = "One",
                                Required = { new() { Id = 10, Note = "a" }, new() { Id = 11, Note = "b" } },
                                Optional = { new() { Id = 10 }, new() { Id = 11 } },
                                RequiredSingle = new() { Id = 1, Note = "s1" },
                                OptionalSingle = new() { Id = 1 }
                            },
                            new Parent
                            {
                                Id = 2,
                                Name = "Two",
                                Required = { new() { Id = 20, Note = "c" }, new() { Id = 21, Note = "d" } },
                                Optional = { new() { Id = 20 }, new() { Id = 21 } },
                                RequiredSingle = new() { Id = 2, Note = "s2" },
                                OptionalSingle = new() { Id = 2 }
                            },
                            new Parent { Id = 3 }
                        }
                    });
                context.Add(new OptionalChild { Id = 30 });
                context.Add(new OptionalSingle { Id = 3 });
                await context.SaveChangesAsync();
            });

    protected static Task<Parent> LoadParentAsync(DbContext context, int id)
        => context.Set<Parent>().Include(e => e.Required).Include(e => e.Optional).AsSplitQuery().SingleAsync(e => e.Id == id);

    protected static void Move(DbContext context, IChild child, Parent from, Parent to, Change change)
    {
        switch (change, child)
        {
            case (Change.Reference, RequiredChild required):
                required.Parent = to;
                break;
            case (Change.Reference, OptionalChild optional):
                optional.Parent = to;
                break;
            case (Change.Collection, RequiredChild required):
                from.Required.Remove(required);
                to.Required.Add(required);
                break;
            case (Change.Collection, OptionalChild optional):
                from.Optional.Remove(optional);
                to.Optional.Add(optional);
                break;
            case (Change.ForeignKey, RequiredChild required):
                required.ParentId = to.Id;
                break;
            case (Change.ForeignKey, OptionalChild optional):
                optional.ParentId = to.Id;
                break;
            case (Change.EntryReference, _):
                context.Entry(child).Reference("Parent").CurrentValue = to;
                break;
            case (Change.EntryForeignKey, _):
                context.Entry(child).Property("ParentId").CurrentValue = to.Id;
                break;
        }
    }

    protected interface IChild;

    protected class Family
    {
        public int Id { get; set; }
        public List<Parent> Parents { get; } = [];
    }

    protected class Parent
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public List<RequiredChild> Required { get; set; } = [];
        public List<OptionalChild> Optional { get; set; } = [];
        public RequiredSingle? RequiredSingle { get; set; }
        public OptionalSingle? OptionalSingle { get; set; }
    }

    protected class RequiredChild : IChild
    {
        public int Id { get; set; }
        public string? Note { get; set; }
        public int ParentId { get; set; }
        public Parent Parent { get; set; } = null!;
    }

    protected class OptionalChild : IChild
    {
        public int Id { get; set; }
        public string? Note { get; set; }
        public int? ParentId { get; set; }
        public Parent? Parent { get; set; }
    }

    protected class RequiredSingle
    {
        public int Id { get; set; }
        public string? Note { get; set; }
        public int ParentId { get; set; }
        public Parent Parent { get; set; } = null!;
    }

    protected class OptionalSingle
    {
        public int Id { get; set; }
        public int? ParentId { get; set; }
        public Parent? Parent { get; set; }
    }
}
