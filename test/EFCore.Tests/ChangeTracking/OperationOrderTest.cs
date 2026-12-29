// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.ChangeTracking;

/// <summary>
///     Sequences of operations on the change tracker, where an earlier step can leave something behind that shows only later.
/// </summary>
public class OperationOrderTest
{
    private readonly string _databaseName = EntryTestContext.NewDatabaseName();

    public static IEnumerable<object[]> TakeBackData
        => from how in new[] { "value", "foreign key", "reference", "collection" }
           from takeBack in new[] { "Unchanged", "IsModified", "Reload", "SetValues", "Modified" }
           from later in new[] { "none", "another property" }
           from timing in new[] { CascadeTiming.OnSaveChanges, CascadeTiming.Never }
           where takeBack != "Modified" || later == "another property"
           select new object[] { how, takeBack, later, timing };

    // A required value is set to null and the save is still to come. The change is taken back, and then something else is changed.
    [Theory, MemberData(nameof(TakeBackData))]
    public void Change_after_a_required_null_was_taken_back_keeps_the_row(
        string how,
        string takeBack,
        string later,
        CascadeTiming timing)
    {
        var model = SeedOwnerWithItem();

        // When the null was made through a navigation, the keys come back but the navigations don't
        EntryTestContext.KnownFailureIf(
            how is "reference" or "collection", "prolepsis-dotnet/efcore#623", "Owner: null, items: 0.",
            () => TakeBack(model, how, takeBack, later, timing));
    }

    private IModel SeedOwnerWithItem()
    {
        var model = EntryTestContext.BuildModel(
            b =>
            {
                b.Entity<Owner>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Item>(
                    b =>
                    {
                        b.Property(e => e.Id).ValueGeneratedNever();
                        b.Property(e => e.Rank).ValueGeneratedNever();
                        b.HasOne(e => e.Owner).WithMany(e => e.Items).HasForeignKey(e => e.OwnerId).IsRequired();
                    });
            });
        EntryTestContext.Seed(model, _databaseName, new Owner { Id = 7, Items = [new Item { Id = 1, Rank = 3, Name = "item" }] });

        return model;
    }

    private void TakeBack(IModel model, string how, string takeBack, string later, CascadeTiming timing)
    {
        using var context = EntryTestContext.Create(model, _databaseName);
        context.ChangeTracker.CascadeDeleteTiming = timing;
        context.ChangeTracker.DeleteOrphansTiming = timing;
        var owner = context.Set<Owner>().Include(e => e.Items).Single();
        var item = owner.Items.Single();
        var entry = context.Entry(item);
        var changed = how == "value" ? nameof(Item.Rank) : nameof(Item.OwnerId);

        SetRequiredNull(context, owner, item, how);

        switch (takeBack)
        {
            case "Unchanged":
                entry.State = EntityState.Unchanged;
                break;
            case "IsModified":
                entry.Property(changed).IsModified = false;
                break;
            case "Reload":
                entry.Reload();
                break;
            case "SetValues":
                entry.CurrentValues.SetValues(entry.OriginalValues);
                break;
            default:
                // Taken back as with "Unchanged". After the later change, the whole entity is then set to Modified.
                entry.State = EntityState.Unchanged;
                break;
        }

        var name = "item";
        if (later == "another property")
        {
            name = "changed";
            item.Name = name;
            if (takeBack == "Modified")
            {
                entry.State = EntityState.Modified;
            }
        }

        context.SaveChanges();

        using var newContext = EntryTestContext.Create(model, _databaseName);
        var stored = newContext.Set<Item>().SingleOrDefault();
        var storedText = stored == null ? "no row" : $"{stored.OwnerId} {stored.Rank} {stored.Name}";
        Assert.True(storedText == $"7 3 {name}", $"Stored: {storedText}");

        Assert.Equal(EntityState.Unchanged, entry.State);
        Assert.Equal((7, 3, name), (item.OwnerId, item.Rank, item.Name));
        Assert.Equal(7, entry.Property(e => e.OwnerId).OriginalValue);
        Assert.Equal(3, entry.Property(e => e.Rank).OriginalValue);
        Assert.Equal(name, entry.Property(e => e.Name).OriginalValue);
        Assert.Equal(0, context.SaveChanges());

        // Last, so that the mark of the failing cases covers only the navigations
        var navigations = $"Owner: {item.Owner?.Id.ToString() ?? "null"}, items: {owner.Items.Count}.";
        Assert.True(ReferenceEquals(owner, item.Owner) && owner.Items.SequenceEqual([item]), navigations);
    }

    private static void SetRequiredNull(DbContext context, Owner owner, Item item, string how)
    {
        var entry = context.Entry(item);
        switch (how)
        {
            case "value":
                entry.CurrentValues[nameof(Item.Rank)] = null;
                break;
            case "foreign key":
                entry.CurrentValues[nameof(Item.OwnerId)] = null;
                break;
            case "reference":
                item.Owner = null;
                context.ChangeTracker.DetectChanges();
                break;
            default:
                owner.Items.Remove(item);
                context.ChangeTracker.DetectChanges();
                break;
        }

        Assert.Equal(EntityState.Modified, entry.State);
    }

    public static IEnumerable<object[]> PendingNullData
        => from how in new[] { "value", "foreign key", "reference", "collection" }
           from timing in new[] { CascadeTiming.OnSaveChanges, CascadeTiming.Never }
           select new object[] { how, timing };

    // Modified marks the properties of the entity. It does not give the required value back, so the save does what it would do
    // without it: an orphan is deleted or, with Never, the save throws, as it does for a required value.
    [Theory, MemberData(nameof(PendingNullData))]
    public void Required_null_is_still_pending_after_the_entity_is_set_to_Modified(string how, CascadeTiming timing)
    {
        var model = SeedOwnerWithItem();

        using var context = EntryTestContext.Create(model, _databaseName);
        context.ChangeTracker.CascadeDeleteTiming = timing;
        context.ChangeTracker.DeleteOrphansTiming = timing;
        var owner = context.Set<Owner>().Include(e => e.Items).Single();
        var item = owner.Items.Single();
        var entry = context.Entry(item);

        SetRequiredNull(context, owner, item, how);
        entry.State = EntityState.Modified;

        var deleted = how != "value" && timing == CascadeTiming.OnSaveChanges;
        if (deleted)
        {
            context.SaveChanges();

            Assert.Equal(EntityState.Detached, entry.State);
            Assert.Empty(owner.Items);
            Assert.Equal(0, context.SaveChanges());
        }
        else
        {
            var message = Assert.Throws<InvalidOperationException>(() => context.SaveChanges()).Message;
            Assert.Equal(
                how == "value"
                    ? CoreStrings.PropertyConceptualNull(nameof(Item.Rank), nameof(Item))
                    : CoreStrings.RelationshipConceptualNull(nameof(Owner), nameof(Item)),
                message);
            Assert.Equal(EntityState.Modified, entry.State);
        }

        using var newContext = EntryTestContext.Create(model, _databaseName);
        Assert.Equal(
            deleted ? [] : ["7 3 item"],
            newContext.Set<Item>().AsEnumerable().Select(e => $"{e.OwnerId} {e.Rank} {e.Name}").ToArray());
        Assert.Equal([7], newContext.Set<Owner>().Select(e => e.Id).ToArray());
    }

    public static IEnumerable<object[]> AddedUnchangedData
        => from values in new[] { "string", "bytes", "list", "nullable" }
           from how in new[] { "entity", "entry" }
           from detect in new[] { false, true }
           // Setting the state doesn't detect changes
           where how == "entry" || detect
           select new object[] { values, how, detect };

    // State = Unchanged says that the entity is in the database with the values that it has now.
    [Theory, MemberData(nameof(AddedUnchangedData))]
    public void Added_entity_changed_and_set_to_Unchanged_has_no_changes(string values, string how, bool detect)
        => AddedUnchanged(values, how, detect);

    private void AddedUnchanged(string values, string how, bool detect)
    {
        var model = EntryTestContext.BuildModel(b => b.Entity<Loose>().Property(e => e.Id).ValueGeneratedNever());
        using var context = EntryTestContext.Create(model, _databaseName);

        var entity = NewLoose();
        var entry = context.Add(entity);
        var (propertyName, newValue) = NewValue(values);

        if (how == "entry")
        {
            entry.Property(propertyName).CurrentValue = newValue;
        }
        else
        {
            typeof(Loose).GetProperty(propertyName)!.SetValue(entity, newValue);
        }

        if (detect)
        {
            context.ChangeTracker.DetectChanges();
        }

        entry.State = EntityState.Unchanged;

        var changed = context.ChangeTracker.HasChanges();
        Assert.True(!changed, $"{propertyName} is modified: {entry.Property(propertyName).IsModified}");
        Assert.Equal(EntityState.Unchanged, entry.State);
        Assert.Equal(newValue, entry.Property(propertyName).CurrentValue);
        Assert.Equal(newValue, entry.Property(propertyName).OriginalValue);
        Assert.Equal(0, context.SaveChanges());
    }

    // Setting the state doesn't detect changes, so the next detection finds this one. That is one needless update, and nothing is lost.
    [Theory, InlineData("string"), InlineData("bytes"), InlineData("list"), InlineData("nullable")]
    public void Undetected_change_of_an_added_entity_that_is_set_to_Unchanged_is_saved(string values)
    {
        var model = EntryTestContext.BuildModel(b => b.Entity<Loose>().Property(e => e.Id).ValueGeneratedNever());
        EntryTestContext.Seed(model, _databaseName, NewLoose());
        var (propertyName, newValue) = NewValue(values);

        using (var context = EntryTestContext.Create(model, _databaseName))
        {
            var entity = NewLoose();
            var entry = context.Add(entity);
            typeof(Loose).GetProperty(propertyName)!.SetValue(entity, newValue);

            entry.State = EntityState.Unchanged;

            Assert.True(context.ChangeTracker.HasChanges());
            Assert.Equal([propertyName], entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name));
            Assert.Equal(1, context.SaveChanges());
            Assert.Equal(EntityState.Unchanged, entry.State);
            Assert.Equal(newValue, entry.Property(propertyName).OriginalValue);
            Assert.Equal(0, context.SaveChanges());
        }

        using var newContext = EntryTestContext.Create(model, _databaseName);
        Assert.Equal(newValue, newContext.Entry(newContext.Set<Loose>().Single()).Property(propertyName).CurrentValue);
    }

    private static Loose NewLoose()
        => new()
        {
            Id = 1,
            Text = "added",
            Data = [1, 2],
            Numbers = [1, 2],
            Count = 5
        };

    private static (string PropertyName, object? Value) NewValue(string values)
        => values switch
        {
            "string" => (nameof(Loose.Text), "changed"),
            "bytes" => (nameof(Loose.Data), new byte[] { 3 }),
            "list" => (nameof(Loose.Numbers), new List<int> { 3 }),
            _ => (nameof(Loose.Count), null)
        };

    public static IEnumerable<object[]> SameKeyData
        => from key in new[] { "int", "string", "composite" }
           from then in new[]
           {
               "remove new",
               "remove new, restore old",
               "remove new, update old",
               "remove new, add third",
               "detach new, restore old",
               "save, swap back",
               "save, remove new"
           }
           select new object[] { key, then };

    // Remove, then Add of another instance with the same key, and then more steps with the two instances.
    [Theory, MemberData(nameof(SameKeyData))]
    public void Steps_after_an_entity_was_replaced_by_one_with_the_same_key(string key, string then)
        => SameKey(key, then);

    private void SameKey(string key, string then)
    {
        var model = EntryTestContext.BuildModel(
            b => b.Entity<Keyed>(
                b =>
                {
                    b.Property(e => e.Number).ValueGeneratedNever();
                    switch (key)
                    {
                        case "int":
                            b.HasKey(e => e.Number);
                            break;
                        case "string":
                            b.HasKey(e => e.Code);
                            break;
                        default:
                            b.HasKey(e => new { e.Number, e.Code });
                            break;
                    }
                }));

        // The key "int" 0 and the empty string are ordinary values for keys that the application gives
        Keyed Create(string text)
            => new() { Number = 0, Code = "", Text = text };

        EntryTestContext.Seed(model, _databaseName, Create("old"));

        using var context = EntryTestContext.Create(model, _databaseName);
        var old = context.Set<Keyed>().Single();
        context.Remove(old);
        var added = Create("new");
        context.Add(added);

        Keyed? expected = old;
        var expectedText = "old";
        switch (then)
        {
            case "remove new":
                context.Remove(added);
                expected = null;
                break;
            case "remove new, restore old":
                context.Remove(added);
                context.Entry(old).State = EntityState.Unchanged;
                break;
            case "remove new, update old":
                context.Remove(added);
                old.Text = expectedText = "updated";
                context.Update(old);
                break;
            case "remove new, add third":
                context.Remove(added);
                expected = Create("third");
                expectedText = "third";
                context.Add(expected);
                break;
            case "detach new, restore old":
                context.Entry(added).State = EntityState.Detached;
                context.Entry(old).State = EntityState.Unchanged;
                break;
            case "save, swap back":
                context.SaveChanges();
                context.Remove(added);
                context.Add(old);
                break;
            default:
                context.SaveChanges();
                context.Remove(added);
                expected = null;
                break;
        }

        context.SaveChanges();

        using (var newContext = EntryTestContext.Create(model, _databaseName))
        {
            Assert.Equal(expected == null ? [] : new[] { expectedText }, newContext.Set<Keyed>().Select(e => e.Text).ToArray());
        }

        Assert.Equal(expected == null ? [] : new object[] { expected }, context.ChangeTracker.Entries().Select(e => e.Entity));
        Assert.All(context.ChangeTracker.Entries(), e => Assert.Equal(EntityState.Unchanged, e.State));
        Assert.All(context.ChangeTracker.Entries<Keyed>(), e => Assert.Equal(expectedText, e.Property(p => p.Text).OriginalValue));
        object[] keyValues = key switch
        {
            "int" => [0],
            "string" => [""],
            _ => [0, ""]
        };
        Assert.Same(expected, context.Set<Keyed>().Find(keyValues));
        Assert.Equal(0, context.SaveChanges());
    }

    private class Owner
    {
        public int Id { get; set; }
        public List<Item> Items { get; set; } = [];
    }

    private class Item
    {
        public int Id { get; set; }
        public int Rank { get; set; }
        public int OwnerId { get; set; }
        public string? Name { get; set; }
        public Owner? Owner { get; set; }
    }

    private class Loose
    {
        public int Id { get; set; }
        public string? Text { get; set; }
        public byte[]? Data { get; set; }
        public List<int>? Numbers { get; set; }
        public int? Count { get; set; }
    }

    private class Keyed
    {
        public int Number { get; set; }
        public string Code { get; set; } = "";
        public string? Text { get; set; }
    }
}
