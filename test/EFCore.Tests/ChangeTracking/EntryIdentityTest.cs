// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.ComponentModel.DataAnnotations.Schema;

namespace Microsoft.EntityFrameworkCore.ChangeTracking;

public class EntryIdentityTest
{
    private readonly string _databaseName = EntryTestContext.NewDatabaseName();

    public static IEnumerable<object[]> ConflictData
        => from action in new[] { "Add", "Attach", "Update", "State" }
           from alternateKey in new[] { false, true }
           select new object[] { action, alternateKey };

    [Theory, MemberData(nameof(ConflictData))]
    public void Context_can_be_used_after_an_identity_conflict(string action, bool alternateKey)
    {
        EntryTestContext.Seed(KeysModel, _databaseName, NewKeys(1));

        KnownFailure.Run(
            "dotnet/efcore#29060", "Entries after the conflict: 2", () =>
            {
                using (var context = EntryTestContext.Create(KeysModel, _databaseName))
                {
                    var local = context.Set<ManyKeys>().Local;
                    var tracked = context.Set<ManyKeys>().Single();
                    var refused = NewKeys(alternateKey ? 2 : 1);
                    refused.Name = "Refused";
                    refused.Second = alternateKey ? tracked.Second : 99;

                    CauseConflict(context, action, refused);

                    Assert.Equal(EntityState.Detached, context.Entry(refused).State);
                    var count = context.ChangeTracker.Entries().Count();
                    Assert.True(count == 1, $"Entries after the conflict: {count}");
                    Assert.Same(tracked, Assert.Single(context.ChangeTracker.Entries()).Entity);
                    Assert.Same(tracked, Assert.Single(local));
                    Assert.Single(local);
                    Assert.False(context.ChangeTracker.HasChanges());
                    Assert.Same(tracked, context.Find<ManyKeys>(1));

                    tracked.Name = "Changed";
                    context.Add(NewKeys(3));
                    Assert.Equal(2, context.SaveChanges());
                    Assert.Equal(0, context.SaveChanges());
                }

                using (var context = EntryTestContext.Create(KeysModel, _databaseName))
                {
                    Assert.Equal(["Changed", "Name3"], context.Set<ManyKeys>().Select(e => e.Name).ToList().Order());
                }
            });
    }

    [Theory, InlineData("Add"), InlineData("Attach"), InlineData("Update"), InlineData("State")]
    public void Key_of_an_entity_refused_for_another_key_can_be_used(string action)
        => KnownFailure.Run(
            "dotnet/efcore#29060", "Actual:   ManyKeys {Id: 2} Detached", () =>
            {
                using var context = EntryTestContext.Create(KeysModel, _databaseName);
                context.Attach(NewKeys(1));

                // The primary key is new, the alternate key is not
                var refused = NewKeys(2);
                refused.Third = NewKeys(1).Third;
                CauseConflict(context, action, refused);

                Assert.Null(context.Set<ManyKeys>().Local.FindEntry(2));

                var good = NewKeys(2);
                var entry = context.Attach(good);
                Assert.Equal(EntityState.Unchanged, entry.State);
                Assert.Same(good, context.Find<ManyKeys>(2));
            });

    private static void CauseConflict(DbContext context, string action, ManyKeys refused)
        => Assert.StartsWith(
            CoreStrings.IdentityConflict(nameof(ManyKeys), "")[..40],
            Assert.Throws<InvalidOperationException>(
                () =>
                {
                    switch (action)
                    {
                        case "Add":
                            context.Add(refused);
                            break;
                        case "Attach":
                            context.Attach(refused);
                            break;
                        case "Update":
                            context.Update(refused);
                            break;
                        default:
                            context.Entry(refused).State = EntityState.Modified;
                            break;
                    }
                }).Message);

    [Fact]
    public void Entity_with_four_keys_is_found_by_each_key_until_it_is_detached_or_cleared()
    {
        using var context = EntryTestContext.Create(KeysModel, _databaseName);
        var one = context.Attach(NewKeys(1)).Entity;
        var two = context.Attach(NewKeys(2)).Entity;
        AssertFound(1, one);
        AssertFound(2, two);

        context.Entry(one).State = EntityState.Detached;
        AssertFound(1, null);
        AssertFound(2, two);

        var newOne = context.Attach(NewKeys(1)).Entity;
        AssertFound(1, newOne);

        context.ChangeTracker.Clear();
        AssertFound(1, null);
        AssertFound(2, null);

        // Each key belongs to another entity than before
        var mixed = NewKeys(1);
        mixed.Second = NewKeys(2).Second;
        mixed.Third = NewKeys(2).Third;
        context.Attach(mixed);
        Assert.Same(mixed, Find(nameof(ManyKeys.Second), NewKeys(2).Second));
        Assert.Same(mixed, Find(nameof(ManyKeys.Third), NewKeys(2).Third));
        Assert.Same(mixed, Find(nameof(ManyKeys.Fourth), NewKeys(1).Fourth));
        Assert.Null(Find(nameof(ManyKeys.Fourth), NewKeys(2).Fourth));

        void AssertFound(int id, ManyKeys? expected)
        {
            Assert.Same(expected, Find(nameof(ManyKeys.Id), id));
            Assert.Same(expected, Find(nameof(ManyKeys.Second), NewKeys(id).Second));
            Assert.Same(expected, Find(nameof(ManyKeys.Third), NewKeys(id).Third));
            Assert.Same(expected, Find(nameof(ManyKeys.Fourth), NewKeys(id).Fourth));
        }

        ManyKeys? Find<T>(string property, T value)
            => context.Set<ManyKeys>().Local.FindEntry(property, value)?.Entity;
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Added_entity_with_four_keys_is_found_by_its_changed_keys(bool throughEntry)
    {
        using (var context = EntryTestContext.Create(KeysModel, _databaseName))
        {
            var one = context.Add(NewKeys(1)).Entity;
            var entry = context.Entry(one);
            if (throughEntry)
            {
                entry.Property(e => e.Second).CurrentValue = 100;
                entry.Property(e => e.Third).CurrentValue = "";
                entry.Property(e => e.Fourth).CurrentValue = DateOnly.MaxValue;
            }
            else
            {
                one.Second = 100;
                one.Third = "";
                one.Fourth = DateOnly.MaxValue;
                context.ChangeTracker.DetectChanges();
            }

            var local = context.Set<ManyKeys>().Local;
            Assert.Same(one, local.FindEntry(nameof(ManyKeys.Second), 100L)!.Entity);
            Assert.Same(one, local.FindEntry(nameof(ManyKeys.Third), "")!.Entity);
            Assert.Same(one, local.FindEntry(nameof(ManyKeys.Fourth), DateOnly.MaxValue)!.Entity);
            Assert.Null(local.FindEntry(nameof(ManyKeys.Second), NewKeys(1).Second));
            Assert.Null(local.FindEntry(nameof(ManyKeys.Third), NewKeys(1).Third));
            Assert.Null(local.FindEntry(nameof(ManyKeys.Fourth), NewKeys(1).Fourth));

            Assert.Equal(1, context.SaveChanges());
            Assert.Equal(0, context.SaveChanges());

            // The old values are free again
            context.Add(new ManyKeys { Id = 3, Second = NewKeys(1).Second, Third = NewKeys(1).Third, Fourth = NewKeys(1).Fourth });
            Assert.Equal(1, context.SaveChanges());
            Assert.Equal(0, context.SaveChanges());
            Assert.All(context.ChangeTracker.Entries(), e => Assert.Equal(EntityState.Unchanged, e.State));
            Assert.Equal(100, entry.Property(e => e.Second).OriginalValue);
            Assert.Equal("", entry.Property(e => e.Third).OriginalValue);
            Assert.Equal(DateOnly.MaxValue, entry.Property(e => e.Fourth).OriginalValue);
        }

        using (var context = EntryTestContext.Create(KeysModel, _databaseName))
        {
            Assert.Equal(
                [(1, 100L, "", DateOnly.MaxValue, "Name1"), (3, 10L, "k1", new DateOnly(2000, 1, 1), null)],
                context.Set<ManyKeys>().OrderBy(e => e.Id).ToList().Select(e => (e.Id, e.Second, e.Third, e.Fourth, e.Name)));
        }
    }

    public static IEnumerable<object[]> InterceptorData
        => from preserve in new[] { false, true }
           from original in new[] { false, true }
           from modified in new[] { false, true }
           select new object[] { preserve, original, modified };

    [Theory, MemberData(nameof(InterceptorData))]
    public void Updating_interceptor_copies_complex_values(bool preserveModifiedValues, bool updateOriginalValues, bool modified)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#449",
            preserveModifiedValues && modified
                ? "Expected: 0" + Environment.NewLine + "Actual:   1"
                : "Expected: \"New\"" + Environment.NewLine + (modified ? "Actual:   \"Mine\"" : "Actual:   \"Street\""), () =>
            {
                using var context = EntryTestContext.Create(
                    CustomerModel, _databaseName,
                    new UpdatingIdentityResolutionInterceptor(preserveModifiedValues, updateOriginalValues));
                var tracked = NewCustomer();
                var entry = context.Attach(tracked);
                if (modified)
                {
                    tracked.Name = "Mine";
                    tracked.Address.Street = "Mine";
                    context.ChangeTracker.DetectChanges();
                }

                var duplicate = NewCustomer();
                duplicate.Name = "New";
                duplicate.Address = new Address { Street = "New", Number = 0 };
                duplicate.Optional = null;
                context.Attach(duplicate);

                var keep = preserveModifiedValues && modified;
                Assert.Equal(keep ? "Mine" : "New", tracked.Name);
                Assert.Equal(updateOriginalValues ? "New" : "Name", entry.Property(e => e.Name).OriginalValue);

                Assert.Equal(keep ? "Mine" : "New", tracked.Address.Street);
                Assert.Equal(0, tracked.Address.Number);
                Assert.Null(tracked.Optional);
                Assert.Equal(
                    updateOriginalValues ? "New" : "Street", entry.ComplexProperty(e => e.Address).Property(e => e.Street).OriginalValue);
            });

    [Theory, InlineData(0), InlineData(1), InlineData(3)]
    public void Updating_interceptor_copies_complex_collections(int count)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#449", count == 0 ? "[\"Old0\", \"Old1\"]" : "Actual:   \"Old0\"", () =>
            {
                var model = EntryTestContext.BuildModel(
                    b =>
                    {
                        b.Entity<WithAddresses>().Property(e => e.Id).ValueGeneratedNever();
                        b.Entity<WithAddresses>().ComplexCollection(e => e.Addresses);
                    });
                using var context = EntryTestContext.Create(model, _databaseName, new UpdatingIdentityResolutionInterceptor());
                var tracked = Create(2, "Old");
                var entry = context.Attach(tracked);

                context.Attach(Create(count, "New"));

                Assert.Equal(Enumerable.Range(0, count).Select(i => "New" + i), tracked.Addresses.Select(a => a.Street));
                Assert.Equal(EntityState.Modified, entry.State);

                static WithAddresses Create(int count, string street)
                    => new() { Id = 1, Addresses = [.. Enumerable.Range(0, count).Select(i => new Address { Street = street + i, Number = i })] };
            });

    [Theory, InlineData(false), InlineData(true)]
    public void Updating_interceptor_does_not_overwrite_shadow_values_that_the_new_instance_does_not_have(bool updateOriginalValues)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#477", "Expected: 7" + Environment.NewLine + "Actual:   0", () =>
            {
                using var context = EntryTestContext.Create(
                    CustomerModel, _databaseName, new UpdatingIdentityResolutionInterceptor(updateOriginalValues: updateOriginalValues));
                var tracked = NewCustomer();
                var entry = context.Entry(tracked);
                entry.Property("Shadow").CurrentValue = 7;
                entry.State = EntityState.Unchanged;

                context.Attach(NewCustomer());

                Assert.Equal(7, entry.Property("Shadow").CurrentValue);
                Assert.Equal(7, entry.Property("Shadow").OriginalValue);
                Assert.Equal(EntityState.Unchanged, entry.State);
            });

    [Theory, InlineData(false), InlineData(true)]
    public void Updating_interceptor_does_not_overwrite_a_value_that_is_not_loaded_in_the_new_instance(bool trackedIsLoaded)
        => EntryTestContext.KnownFailureIf(
            trackedIsLoaded, "prolepsis-dotnet/efcore#477", "Expected: \"Notes\"", () =>
            {
                // Without the shadow property, which the interceptor overwrites too: that is the test above
                using var context = EntryTestContext.Create(
                    CustomerModelWithoutShadow, _databaseName, new UpdatingIdentityResolutionInterceptor());
                var tracked = NewCustomer();
                tracked.Notes = trackedIsLoaded ? "Notes" : null;
                var entry = context.Attach(tracked);
                Assert.Equal(trackedIsLoaded, entry.Property(e => e.Notes).IsLoaded);

                context.Attach(NewCustomer());

                Assert.Equal(trackedIsLoaded ? "Notes" : null, tracked.Notes);
                Assert.Equal(trackedIsLoaded, entry.Property(e => e.Notes).IsLoaded);
                Assert.False(entry.Property(e => e.Notes).IsModified);
                Assert.Equal(EntityState.Unchanged, entry.State);
            });

    public static IEnumerable<object[]> DuplicateData
        => from async in new[] { false, true }
           from range in new[] { false, true }
           from equal in new[] { false, true }
           select new object[] { async, range, equal };

    [Theory, MemberData(nameof(DuplicateData))]
    public Task Interceptor_sees_every_duplicate(bool async, bool range, bool equal)
        => EntryTestContext.KnownFailureIf(
            async && equal,
            "prolepsis-dotnet/efcore#478",
            "Expected: 2" + Environment.NewLine + "Actual:   1", async () =>
            {
                var interceptor = new RecordingInterceptor();
                var model = EntryTestContext.BuildModel(
                    b =>
                    {
                        b.Entity<Part>().Property(e => e.Id).ValueGeneratedNever();
                        b.Entity<Machine>().Property(e => e.Id).ValueGeneratedNever();
                        b.Entity<Factory>().Property(e => e.Id).ValueGeneratedNever();
                    });
                using var context = EntryTestContext.Create(model, _databaseName, interceptor);
                var tracked = context.Attach(new Part { Id = 1 }).Entity;

                var first = new Part { Id = 1 };
                var second = new Part { Id = 1, NotMapped = equal ? null : "Not equal" };
                Assert.Equal(equal, first.Equals(second));
                var factory = new Factory { Id = 1, Machines = [new Machine { Id = 1, Part = first }, new Machine { Id = 2, Part = second }] };

                if (async)
                {
                    if (range)
                    {
                        await context.AddRangeAsync(factory);
                    }
                    else
                    {
                        await context.AddAsync(factory);
                    }
                }
                else if (range)
                {
                    context.AddRange(factory);
                }
                else
                {
                    context.Add(factory);
                }

                Assert.Equal(2, interceptor.NewEntities.Count);
                Assert.Same(first, interceptor.NewEntities[0]);
                Assert.Same(second, interceptor.NewEntities[1]);
                Assert.All(factory.Machines, m => Assert.Same(tracked, m.Part));
                Assert.All(factory.Machines, m => Assert.Equal(1, m.PartId));
                Assert.Equal(4, context.ChangeTracker.Entries().Count());
            });

    private class RecordingInterceptor : IIdentityResolutionInterceptor
    {
        public List<object> NewEntities { get; } = [];

        public void UpdateTrackedInstance(
            IdentityResolutionInterceptionData interceptionData,
            EntityEntry existingEntry,
            object newEntity)
            => NewEntities.Add(newEntity);
    }

    [Fact]
    public void Entities_that_are_equal_but_have_different_keys_are_tracked_and_saved()
    {
        var model = EntryTestContext.BuildModel(b => b.Entity<AlwaysEqual>().Property(e => e.Id).ValueGeneratedNever());
        using (var context = EntryTestContext.Create(model, _databaseName))
        {
            var first = new AlwaysEqual { Id = 1, Name = "1" };
            var second = new AlwaysEqual { Id = 2, Name = "2" };
            Assert.Equal(first, second);
            context.AddRange(first, second);

            Assert.Equal(2, context.ChangeTracker.Entries().Count());
            Assert.Equal(2, context.SaveChanges());

            second.Name = "Changed";
            Assert.True(context.ChangeTracker.HasChanges());
            Assert.Equal(EntityState.Unchanged, context.Entry(first).State);
            Assert.Equal(EntityState.Modified, context.Entry(second).State);
            context.Entry(first).State = EntityState.Detached;
            Assert.Same(second, Assert.Single(context.ChangeTracker.Entries()).Entity);
            Assert.Equal(1, context.SaveChanges());
            Assert.Equal(0, context.SaveChanges());
        }

        using (var context = EntryTestContext.Create(model, _databaseName))
        {
            Assert.Equal(["1", "Changed"], context.Set<AlwaysEqual>().Select(e => e.Name).ToList().Order());
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Local_view_of_a_shared_type_set_has_only_its_own_entities(bool dictionary)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#479", "Entities in the local view of set A: 2", () =>
            {
                if (dictionary)
                {
                    Test(id => new Dictionary<string, object> { ["Id"] = id }, b => b.IndexerProperty<int>("Id").ValueGeneratedNever());
                }
                else
                {
                    Test(id => new Tag { Id = id }, b => b.Property<int>("Id").ValueGeneratedNever());
                }

                void Test<TEntity>(Func<int, TEntity> create, Action<EntityTypeBuilder> build)
                    where TEntity : class
                {
                    var model = EntryTestContext.BuildModel(
                        b =>
                        {
                            build(b.SharedTypeEntity<TEntity>("A"));
                            build(b.SharedTypeEntity<TEntity>("B"));
                        });
                    using var context = EntryTestContext.Create(model, _databaseName + dictionary);
                    var a = context.Set<TEntity>("A");
                    var b = context.Set<TEntity>("B");
                    var a1 = create(1);
                    var b1 = create(1);
                    var b2 = create(2);
                    a.Attach(a1);
                    b.Attach(b1);
                    var count = a.Local.Count();
                    Assert.True(count == 1, $"Entities in the local view of set A: {count}");
                    Assert.Same(a1, Assert.Single(a.Local));
                    Assert.Same(b1, Assert.Single(b.Local));

                    b.Attach(b2);
                    Assert.Single(a.Local);
                    Assert.Equal(1, a.Local.Count);
                    Assert.Equal(2, b.Local.Count);
                    Assert.DoesNotContain(b1, a.Local);

                    a.Local.Clear();
                    Assert.Equal(EntityState.Deleted, a.Entry(a1).State);
                    Assert.Equal(EntityState.Unchanged, b.Entry(b1).State);
                    Assert.Equal(EntityState.Unchanged, b.Entry(b2).State);
                }
            });

    [Theory, InlineData(false), InlineData(true)]
    public void List_of_the_local_view_taken_after_Clear_has_the_new_entities(bool bindingList)
    {
        using var context = EntryTestContext.Create(KeysModel, _databaseName);
        var set = context.Set<ManyKeys>();
        set.Attach(NewKeys(1));
        var oldList = GetList();
        Assert.Single(oldList);

        context.ChangeTracker.Clear();

        var newList = GetList();
        Assert.Empty(newList);
        var two = set.Attach(NewKeys(2)).Entity;
        Assert.Same(two, Assert.Single(newList));
        Assert.Equal(1, set.Local.Count);

        newList.Remove(two);
        Assert.Equal(EntityState.Deleted, context.Entry(two).State);
        newList.Add(NewKeys(3));
        Assert.Equal(2, context.ChangeTracker.Entries().Count());
        Assert.Equal(1, set.Local.Count);

        IList<ManyKeys> GetList()
            => bindingList ? set.Local.ToBindingList() : set.Local.ToObservableCollection();
    }

    // Nothing is promised for a list that was taken before Clear
    [Fact]
    public void List_of_the_local_view_taken_before_Clear_still_adds_to_the_context()
    {
        using var context = EntryTestContext.Create(KeysModel, _databaseName);
        var set = context.Set<ManyKeys>();
        set.Attach(NewKeys(1));
        var oldList = set.Local.ToObservableCollection();

        context.ChangeTracker.Clear();
        var added = NewKeys(2);
        oldList.Add(added);

        var entry = Assert.Single(context.ChangeTracker.Entries());
        Assert.Same(added, entry.Entity);
        Assert.Equal(EntityState.Added, entry.State);
    }

    [Fact]
    public void Cleared_context_saves_only_later_changes()
    {
        EntryTestContext.Seed(KeysModel, _databaseName, NewKeys(1), NewKeys(2), NewKeys(3));

        using (var context = EntryTestContext.Create(KeysModel, _databaseName))
        {
            var events = 0;
            context.ChangeTracker.StateChanged += (_, _) => events++;
            var all = context.Set<ManyKeys>().OrderBy(e => e.Id).ToList();
            all[0].Name = "Lost";
            context.Remove(all[1]);
            context.Add(NewKeys(4));
            context.ChangeTracker.DetectChanges();
            var eventsBefore = events;

            context.ChangeTracker.Clear();

            Assert.Equal(eventsBefore, events);
            Assert.False(context.ChangeTracker.HasChanges());
            Assert.Equal(0, context.SaveChanges());

            var again = context.Set<ManyKeys>().OrderBy(e => e.Id).ToList();
            Assert.Equal(3, again.Count);
            Assert.NotSame(all[0], again[0]);
            Assert.Equal("Name1", again[0].Name);
            again[0].Name = "Saved";
            context.Remove(again[2]);
            context.Add(NewKeys(4));
            Assert.Equal(3, context.SaveChanges());
            Assert.Equal(0, context.SaveChanges());
        }

        using (var context = EntryTestContext.Create(KeysModel, _databaseName))
        {
            Assert.Equal(["Name2", "Name4", "Saved"], context.Set<ManyKeys>().Select(e => e.Name).ToList().Order());
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Graph_can_be_tracked_after_the_callback_threw(bool clear)
    {
        var model = EntryTestContext.BuildModel(
            b =>
            {
                b.Entity<Order>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Line>().Property(e => e.Id).ValueGeneratedNever();
            });

        using var context = EntryTestContext.Create(model, _databaseName);
        var order = new Order { Id = 1, Lines = [new Line { Id = 1 }, new Line { Id = 2 }, new Line { Id = 3 }] };

        Assert.Equal(
            "Stop",
            Assert.Throws<NotImplementedException>(
                () => context.ChangeTracker.TrackGraph(
                    order, n =>
                    {
                        if (n.Entry.Entity is Line { Id: 2 })
                        {
                            throw new NotImplementedException("Stop");
                        }

                        n.Entry.State = EntityState.Added;
                    })).Message);

        // What was reached before the callback threw is tracked, and nothing else
        var tracked = context.ChangeTracker.Entries().ToList();
        Assert.Equal(2, tracked.Count);
        Assert.Contains(tracked, e => ReferenceEquals(e.Entity, order));
        Assert.Contains(tracked, e => ReferenceEquals(e.Entity, order.Lines[0]));
        Assert.All(tracked, e => Assert.Equal(EntityState.Added, e.State));

        if (clear)
        {
            context.ChangeTracker.Clear();
        }
        else
        {
            foreach (var entry in context.ChangeTracker.Entries().ToList())
            {
                entry.State = EntityState.Detached;
            }

            Assert.False(context.ChangeTracker.HasChanges());
        }

        context.ChangeTracker.TrackGraph(order, n => n.Entry.State = EntityState.Added);

        Assert.Equal(4, context.ChangeTracker.Entries().Count());
        Assert.All(order.Lines, l => Assert.Equal((1, order), (l.OrderId, l.Order)));
        Assert.Equal(4, context.SaveChanges());
        Assert.Equal(0, context.SaveChanges());

        using var newContext = EntryTestContext.Create(model, _databaseName);
        Assert.Equal([1, 2, 3], newContext.Set<Line>().Where(l => l.OrderId == 1).Select(l => l.Id).ToList().Order());
    }

    [Fact]
    public void Binary_foreign_key_replaced_by_equal_content_keeps_the_relationship()
    {
        // Values of this type are compared by reference, keys by content
        var model = EntryTestContext.BuildModel(b => b.Entity<BinaryDependent>().HasOne(e => e.Principal).WithMany(e => e.Dependents));
        EntryTestContext.Seed(
            model, _databaseName,
            new BinaryPrincipal { Id = [1, 2] }, new BinaryPrincipal { Id = [] },
            new BinaryDependent { Id = 1, PrincipalId = [1, 2] });

        using (var context = EntryTestContext.Create(model, _databaseName))
        {
            var principals = context.Set<BinaryPrincipal>().ToList();
            var principal = principals.Single(e => e.Id.Length == 2);
            var empty = principals.Single(e => e.Id.Length == 0);
            var dependent = context.Set<BinaryDependent>().Single();
            Assert.Same(principal, dependent.Principal);

            dependent.PrincipalId = [1, 2];
            context.ChangeTracker.DetectChanges();
            Assert.Same(principal, dependent.Principal);
            Assert.Same(dependent, Assert.Single(principal.Dependents));
            context.SaveChanges();
            Assert.Equal(0, context.SaveChanges());

            dependent.PrincipalId = [];
            context.ChangeTracker.DetectChanges();
            Assert.Same(empty, dependent.Principal);
            Assert.Empty(principal.Dependents);
            Assert.Equal(1, context.SaveChanges());

            dependent.PrincipalId = null;
            context.ChangeTracker.DetectChanges();
            Assert.Null(dependent.Principal);
            Assert.Empty(empty.Dependents);
            Assert.Equal(1, context.SaveChanges());
            Assert.Equal(0, context.SaveChanges());
        }

        using (var context = EntryTestContext.Create(model, _databaseName))
        {
            Assert.Null(context.Set<BinaryDependent>().Single().PrincipalId);
        }
    }

    [Fact]
    public void Foreign_key_that_differs_only_in_case_keeps_the_relationship_when_the_comparer_ignores_case()
    {
        var comparer = new ValueComparer<string>(
            (l, r) => string.Equals(l, r, StringComparison.OrdinalIgnoreCase),
            v => StringComparer.OrdinalIgnoreCase.GetHashCode(v));
        var model = EntryTestContext.BuildModel(
            b =>
            {
                b.Entity<TextPrincipal>().Property(e => e.Id).Metadata.SetValueComparer(comparer);
                b.Entity<TextDependent>().Property(e => e.PrincipalId).Metadata.SetValueComparer(comparer);
            });

        using var context = EntryTestContext.Create(model, _databaseName);
        var principal = context.Attach(new TextPrincipal { Id = "a" }).Entity;
        var other = context.Attach(new TextPrincipal { Id = "b" }).Entity;
        var dependent = context.Attach(new TextDependent { Id = 1, PrincipalId = "A" }).Entity;
        Assert.Same(principal, dependent.Principal);
        Assert.Same(principal, context.Find<TextPrincipal>("A"));

        dependent.PrincipalId = "a";
        Assert.False(context.ChangeTracker.HasChanges());
        Assert.Same(principal, dependent.Principal);

        dependent.PrincipalId = "B";
        Assert.True(context.ChangeTracker.HasChanges());
        Assert.Same(other, dependent.Principal);
        Assert.Equal("B", dependent.PrincipalId);
    }

    private class BinaryPrincipal
    {
        public byte[] Id { get; set; } = null!;
        public List<BinaryDependent> Dependents { get; set; } = [];
    }

    private class BinaryDependent
    {
        public int Id { get; set; }
        public byte[]? PrincipalId { get; set; }
        public BinaryPrincipal? Principal { get; set; }
    }

    private class TextPrincipal
    {
        public string Id { get; set; } = null!;
    }

    private class TextDependent
    {
        public int Id { get; set; }
        public string? PrincipalId { get; set; }
        public TextPrincipal? Principal { get; set; }
    }

    private static readonly IModel KeysModel = EntryTestContext.BuildModel(BuildKeys);

    private static void BuildKeys(ModelBuilder modelBuilder)
        => modelBuilder.Entity<ManyKeys>(
            b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.HasAlternateKey(e => e.Second);
                b.HasAlternateKey(e => e.Third);
                b.HasAlternateKey(e => e.Fourth);
            });

    private static ManyKeys NewKeys(int id)
        => new()
        {
            Id = id,
            Second = id * 10L,
            Third = "k" + id,
            Fourth = new DateOnly(2000, 1, id),
            Name = "Name" + id
        };

    private static readonly IModel CustomerModel = BuildCustomerModel(shadow: true);

    private static readonly IModel CustomerModelWithoutShadow = BuildCustomerModel(shadow: false);

    private static IModel BuildCustomerModel(bool shadow)
        => EntryTestContext.BuildModel(
            b => b.Entity<Customer>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    if (shadow)
                    {
                        b.Property<int>("Shadow");
                    }

                    b.Property(e => e.Notes).Metadata.IsAutoLoaded = false;
                    b.ComplexProperty(e => e.Address);
                    b.ComplexProperty(e => e.Optional);
                }));

    private static Customer NewCustomer()
        => new()
        {
            Id = 1,
            Name = "Name",
            Address = new Address { Street = "Street", Number = 1 },
            Optional = new Address { Street = "Optional", Number = 2 }
        };

    private class ManyKeys
    {
        public int Id { get; set; }
        public long Second { get; set; }
        public string Third { get; set; } = null!;
        public DateOnly Fourth { get; set; }
        public string? Name { get; set; }
    }

    private class Customer
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? Notes { get; set; }
        public Address Address { get; set; } = null!;
        public Address? Optional { get; set; }
    }

    private class WithAddresses
    {
        public int Id { get; set; }
        public List<Address> Addresses { get; set; } = [];
    }

    private class Address
    {
        public string? Street { get; set; }
        public int Number { get; set; }
    }

    private class Factory
    {
        public int Id { get; set; }
        public List<Machine> Machines { get; set; } = [];
    }

    private class Machine
    {
        public int Id { get; set; }
        public int PartId { get; set; }
        public Part Part { get; set; } = null!;
    }

    private record Part
    {
        public int Id { get; set; }

        [NotMapped]
        public string? NotMapped { get; set; }
    }

    private class AlwaysEqual
    {
        public int Id { get; set; }
        public string? Name { get; set; }

        public override bool Equals(object? obj)
            => obj is AlwaysEqual;

        public override int GetHashCode()
            => 0;
    }

    private class Tag
    {
        public int Id { get; set; }
    }

    private class Order
    {
        public int Id { get; set; }
        public List<Line> Lines { get; set; } = [];
    }

    private class Line
    {
        public int Id { get; set; }
        public int OrderId { get; set; }
        public Order? Order { get; set; }
    }
}
