// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.ChangeTracking;

public class EntryServicePropertyTest
{
    private readonly string _databaseName = EntryTestContext.NewDatabaseName();

    public enum Leave
    {
        Detach,
        Clear,
        DeleteAndSave
    }

    public static IEnumerable<object[]> LeaveData
        => from leave in Enum.GetValues<Leave>()
           from way in new[] { "same entry", "same context", "other context", "other context after Dispose" }
           where leave != Leave.Clear || way != "same entry"
           select new object[] { leave, way };

    [Theory, MemberData(nameof(LeaveData))]
    public void Services_are_removed_and_set_again_when_the_entity_is_tracked_again(Leave leave, string way)
    {
        Seed();
        var context = EntryTestContext.Create(Model, _databaseName);
        var parent = context.Set<Parent>().Single(e => e.Id == 1);
        var entry = context.Entry(parent);
        Assert.Same(context, parent.Context);
        Assert.Same(entry.Metadata, parent.EntityType);
        Assert.NotNull(parent.Loader);

        switch (leave)
        {
            case Leave.Detach:
                entry.State = EntityState.Detached;
                break;
            case Leave.Clear:
                context.ChangeTracker.Clear();
                break;
            case Leave.DeleteAndSave:
                context.Remove(parent);
                context.SaveChanges();
                using (var otherContext = EntryTestContext.Create(Model, _databaseName))
                {
                    otherContext.Add(new Parent { Id = 1, Name = "Parent" });
                    otherContext.SaveChanges();
                }

                break;
        }

        Assert.Null(parent.Context);
        Assert.Null(parent.EntityType);

        // Nothing happens for an entity that is not tracked
        parent.Loader!.Load(parent, nameof(Parent.Children));
        Assert.Empty(parent.Children);

        var newContext = context;
        if (way.StartsWith("other", StringComparison.Ordinal))
        {
            newContext = EntryTestContext.Create(Model, _databaseName);
        }

        if (way == "other context after Dispose")
        {
            context.Dispose();
        }

        if (way == "same entry")
        {
            entry.State = EntityState.Unchanged;
        }
        else
        {
            newContext.Attach(parent);
        }

        Assert.Same(newContext, parent.Context);
        Assert.Same(newContext.Entry(parent).Metadata, parent.EntityType);
        Assert.False(newContext.Entry(parent).Collection(e => e.Children).IsLoaded);

        parent.Loader!.Load(parent, nameof(Parent.Children));

        Assert.Equal([10, 11], parent.Children.Select(e => e.Id).Order());
        Assert.True(newContext.Entry(parent).Collection(e => e.Children).IsLoaded);
        Assert.Equal(0, newContext.SaveChanges());

        newContext.Dispose();
        context.Dispose();
    }

    [Theory,
     InlineData(EntityState.Unchanged),
     InlineData(EntityState.Modified),
     InlineData(EntityState.Added),
     InlineData(EntityState.Deleted)]
    public void Services_are_set_for_every_state(EntityState state)
    {
        using var context = EntryTestContext.Create(Model, _databaseName);
        var parent = new Parent { Id = 1 };
        var entry = context.Entry(parent);
        Assert.Null(parent.Context);

        entry.State = state;

        Assert.Same(context, parent.Context);
        Assert.Same(entry.Metadata, parent.EntityType);
        Assert.NotNull(parent.Loader);

        foreach (var next in Enum.GetValues<EntityState>().Where(s => s != EntityState.Detached))
        {
            entry.State = next;
            Assert.Same(context, parent.Context);
            Assert.NotNull(parent.Loader);
        }

        entry.State = EntityState.Detached;
        Assert.Null(parent.Context);
        Assert.Null(parent.EntityType);
    }

    [Fact]
    public void Loaded_navigation_is_not_loaded_again_after_tracking_again()
    {
        Seed();
        Parent parent;
        using (var context = EntryTestContext.Create(Model, _databaseName))
        {
            parent = context.Set<Parent>().Single(e => e.Id == 1);
            parent.Loader!.Load(parent, nameof(Parent.Children));
            Assert.Equal(2, parent.Children.Count);
        }

        using (var context = EntryTestContext.Create(Model, _databaseName))
        {
            context.Attach(parent);
            Assert.True(context.Entry(parent).Collection(e => e.Children).IsLoaded);
            Assert.Equal(3, context.ChangeTracker.Entries().Count());

            parent.Children.Clear();
            parent.Loader!.Load(parent, nameof(Parent.Children));
            Assert.Empty(parent.Children);

            context.Entry(parent).Collection(e => e.Children).IsLoaded = false;
            context.ChangeTracker.Clear();
            context.Attach(parent);
            parent.Loader!.Load(parent, nameof(Parent.Children));
            Assert.Equal([10, 11], parent.Children.Select(e => e.Id).Order());
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Loader_keeps_working_when_the_context_that_tracked_the_entity_before_is_disposed_or_cleared(bool dispose)
    {
        Seed();

        EntryTestContext.KnownFailureIf(
            dispose,
            "prolepsis-dotnet/efcore#475",
            "An attempt was made to lazy-load navigation 'Parent.Children' after the associated DbContext was disposed", () =>
            {
                var first = EntryTestContext.Create(Model, _databaseName);
                var parent = first.Set<Parent>().Single(e => e.Id == 1);
                first.Entry(parent).State = EntityState.Detached;

                using var second = EntryTestContext.Create(Model, _databaseName);
                second.Attach(parent);

                if (dispose)
                {
                    first.Dispose();
                }
                else
                {
                    first.ChangeTracker.Clear();
                }

                Assert.Same(second, parent.Context);
                parent.Loader!.Load(parent, nameof(Parent.Children));
                Assert.Equal(2, parent.Children.Count);
                first.Dispose();
            });
    }

    [Fact]
    public async Task Service_properties_are_not_values_of_the_entity()
    {
        Seed();
        using var context = EntryTestContext.Create(Model, _databaseName);
        var parent = context.Set<Parent>().Single(e => e.Id == 1);
        var entry = context.Entry(parent);
        var loader = parent.Loader;

        Assert.Equal(["Id", "Name"], entry.Properties.Select(p => p.Metadata.Name));

        parent.Name = "Changed";
        await entry.ReloadAsync();
        Assert.Equal("Parent", parent.Name);
        Assert.Same(context, parent.Context);
        Assert.Same(loader, parent.Loader);

        entry.CurrentValues.SetValues(new Parent { Id = 1, Name = "Other" });
        Assert.Equal("Other", parent.Name);
        Assert.Same(context, parent.Context);
        Assert.Same(loader, parent.Loader);
        Assert.Equal(1, context.SaveChanges());
        Assert.Equal(EntityState.Unchanged, entry.State);
        Assert.Equal("Other", entry.Property(e => e.Name).OriginalValue);
        Assert.Equal(0, context.SaveChanges());

        using var newContext = EntryTestContext.Create(Model, _databaseName);
        Assert.Equal(
            [(1, "Other"), (2, null)],
            newContext.Set<Parent>().OrderBy(e => e.Id).ToList().Select(e => (e.Id, e.Name)));
    }

    // Nothing is promised for an entry that was taken before Clear
    [Fact]
    public void Entry_obtained_before_clearing_the_tracker_keeps_its_state()
    {
        using var context = EntryTestContext.Create(Model, _databaseName);
        var entry = context.Attach(new Parent { Id = 1 });

        context.ChangeTracker.Clear();

        Assert.Equal(EntityState.Detached, context.Entry(entry.Entity).State);
        Assert.Equal(EntityState.Unchanged, entry.State);
    }

    private void Seed()
        => EntryTestContext.Seed(
            Model, _databaseName,
            new Parent { Id = 1, Name = "Parent" },
            new Parent { Id = 2 },
            new Child { Id = 10, ParentId = 1 },
            new Child { Id = 11, ParentId = 1 },
            new Child { Id = 20, ParentId = 2 });

    private static readonly IModel Model = EntryTestContext.BuildModel(
        b =>
        {
            b.Entity<Parent>().Property(e => e.Id).ValueGeneratedNever();
            b.Entity<Child>().Property(e => e.Id).ValueGeneratedNever();
        });

    private class Parent
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public List<Child> Children { get; set; } = [];

        public DbContext? Context { get; set; }
        public ILazyLoader? Loader { get; set; }
        public IEntityType? EntityType { get; set; }
    }

    private class Child
    {
        public int Id { get; set; }
        public int ParentId { get; set; }
    }
}
