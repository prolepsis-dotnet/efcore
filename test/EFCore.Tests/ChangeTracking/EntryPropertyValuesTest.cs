// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.ChangeTracking;

public class EntryPropertyValuesTest
{
    private readonly string _databaseName = EntryTestContext.NewDatabaseName();

    [Fact]
    public void Cloned_original_values_are_not_changed_by_a_change_in_place()
    {
        using var context = EntryTestContext.Create(ValuesModel, _databaseName);
        var entity = NewEntity();
        var entry = context.Attach(entity);
        var clone = entry.OriginalValues.Clone();

        entity.Numbers!.Add(3);
        entity.Codes![0] = 9;
        context.ChangeTracker.DetectChanges();
        context.ChangeTracker.AcceptAllChanges();

        AssertEntity(NewEntity(), (Entity)clone.ToObject());
    }

    [Theory, InlineData(false), InlineData(true)]
    public void SetValues_from_an_instance_of_a_derived_class_copies_all_mapped_values(bool original)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#624", "Actual:   \"Field\"", () =>
            {
                using var context = EntryTestContext.Create(ValuesModel, _databaseName);
                var entity = NewEntity();
                var entry = context.Attach(entity);
                var source = new DerivedEntity { Extra = "Not mapped" };
                ChangeAll(source);

                (original ? entry.OriginalValues : entry.CurrentValues).SetValues(source);

                var expected = NewEntity();
                ChangeAll(expected);
                AssertEntity(expected, (Entity)(original ? entry.OriginalValues : entry.CurrentValues).ToObject());
                Assert.Equal(EntityState.Modified, entry.State);
            });

    [Fact]
    public void SetValues_from_an_instance_of_the_same_class_copies_all_mapped_values()
    {
        using var context = EntryTestContext.Create(ValuesModel, _databaseName);
        var entity = NewEntity();
        context.Entry(entity).Property("Shadow").CurrentValue = 5;
        var entry = context.Attach(entity);
        var source = NewEntity();
        ChangeAll(source);

        entry.CurrentValues.SetValues(source);

        AssertEntity(source, entity);
        Assert.Equal(5, entry.Properties.Count(p => p.IsModified));

        // An instance has no value for a shadow property
        Assert.Equal(5, entry.Property("Shadow").CurrentValue);
    }

    [Fact]
    public void SetValues_from_another_class_copies_matching_names_and_shadow_properties()
    {
        // Documentation: any property with a name that matches a property of the entity type is copied
        using var context = EntryTestContext.Create(ValuesModel, _databaseName);
        var entity = NewEntity();
        var entry = context.Attach(entity);

        entry.CurrentValues.SetValues(new { Name = "New", Shadow = (int?)5, Unknown = 1 });

        Assert.Equal("New", entity.Name);
        Assert.Equal(5, entry.Property("Shadow").CurrentValue);
        Assert.Equal([1, 2], entity.Numbers);
        Assert.Equal(["Name", "Shadow"], entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void SetValues_from_a_partial_dictionary_keeps_the_other_values_of_an_entity_that_is_a_dictionary(bool useInterface)
        => EntryTestContext.KnownFailureIf(
            !useInterface,
            "prolepsis-dotnet/efcore#625",
            "'Bag (Dictionary<string, object>).Id' is part of a key and so cannot be modified", () =>
            {
                var model = EntryTestContext.BuildModel(
                    b => b.SharedTypeEntity<Dictionary<string, object>>(
                        "Bag", b =>
                        {
                            b.IndexerProperty<int>("Id").ValueGeneratedNever();
                            b.IndexerProperty<string>("Name");
                            b.IndexerProperty<int?>("Number");
                        }));
                using var context = EntryTestContext.Create(model, _databaseName);
                var bag = new Dictionary<string, object>
                {
                    ["Id"] = 1,
                    ["Name"] = "One",
                    ["Number"] = 1
                };
                var entry = context.Set<Dictionary<string, object>>("Bag").Attach(bag);

                var partial = new Dictionary<string, object> { ["Name"] = "Two" };
                if (useInterface)
                {
                    entry.CurrentValues.SetValues<object>(partial);
                }
                else
                {
                    entry.CurrentValues.SetValues((object)partial);
                }

                Assert.Equal("Two", bag["Name"]);
                Assert.Equal(1, bag["Id"]);
                Assert.Equal(1, entry.Property("Number").CurrentValue);
                Assert.Equal(["Name"], entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name));
            });

    [Fact]
    public void Values_of_a_derived_entity_can_be_copied_to_a_base_entity()
    {
        // Documentation: the other object must be based on the same type or a type derived from it
        var model = EntryTestContext.BuildModel(
            b =>
            {
                b.Entity<Animal>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Cat>();
            });
        using var context = EntryTestContext.Create(model, _databaseName);
        var animal = context.Attach(new Animal { Id = 1, Name = "Animal" });
        var cat = context.Entry(new Cat { Id = 1, Name = "Cat", Lives = 9 });

        animal.CurrentValues.SetValues(cat.CurrentValues.Clone());
        Assert.Equal("Cat", animal.Entity.Name);
        Assert.Equal("Animal", animal.OriginalValues["Name"]);

        animal.State = EntityState.Unchanged;
        animal.CurrentValues.SetValues(cat.CurrentValues);
        Assert.Equal("Cat", animal.Entity.Name);
        Assert.Equal(EntityState.Modified, animal.State);
    }

    public static IEnumerable<object[]> ConceptualNullData
        => from property in new[] { "Int", "Flag", "Letter", "Day", "Status", "Money" }
           from way in new[] { "same value", "new value", "IsModified", "Unchanged", "Detached", "not repaired" }
           from timing in new[] { CascadeTiming.Immediate, CascadeTiming.OnSaveChanges, CascadeTiming.Never }
           select new object[] { property, way, timing };

    [Theory, MemberData(nameof(ConceptualNullData))]
    public void Null_set_for_a_required_value_can_be_repaired(string property, string way, CascadeTiming timing)
    {
        var model = EntryTestContext.BuildModel(
            b => b.Entity<Required>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.Property(e => e.Money).HasConversion(v => v.Cents, v => new Money { Cents = v });
                }));
        EntryTestContext.Seed(model, _databaseName, new Required());

        using (var context = EntryTestContext.Create(model, _databaseName))
        {
            var entity = context.Set<Required>().Single();
            var entry = context.Entry(entity);
            var propertyEntry = entry.Property(property);
            var original = propertyEntry.CurrentValue;
            var newValue = typeof(Required).GetProperty(property)!.GetValue(Required.Changed());

            context.ChangeTracker.DeleteOrphansTiming = timing;
            if (timing == CascadeTiming.Immediate)
            {
                Assert.Equal(
                    CoreStrings.PropertyConceptualNull(property, nameof(Required)),
                    Assert.Throws<InvalidOperationException>(() => entry.CurrentValues[property] = null).Message);
            }
            else
            {
                entry.CurrentValues[property] = null;
            }

            Assert.Null(entry.GetInfrastructure().GetCurrentValue(propertyEntry.Metadata));
            Assert.Equal(EntityState.Modified, entry.State);

            switch (way)
            {
                case "same value":
                    propertyEntry.CurrentValue = original;
                    context.SaveChanges();
                    break;
                case "new value":
                    propertyEntry.CurrentValue = newValue;
                    Assert.Equal(1, context.SaveChanges());
                    break;
                case "IsModified":
                    propertyEntry.IsModified = false;
                    Assert.Equal(0, context.SaveChanges());
                    break;
                case "Unchanged":
                    entry.State = EntityState.Unchanged;
                    Assert.Equal(0, context.SaveChanges());
                    break;
                case "Detached":
                    entry.State = EntityState.Detached;
                    Assert.Equal(0, context.SaveChanges());
                    entry = context.Attach(entity);
                    break;
                default:
                    Assert.Equal(
                        CoreStrings.PropertyConceptualNull(property, nameof(Required)),
                        Assert.Throws<InvalidOperationException>(() => context.SaveChanges()).Message);
                    propertyEntry.CurrentValue = newValue;
                    Assert.Equal(1, context.SaveChanges());
                    break;
            }

            var expected = way is "new value" or "not repaired" ? newValue : original;
            Assert.Equal(EntityState.Unchanged, entry.State);
            Assert.Equal(expected, entry.CurrentValues[property]);
            Assert.Equal(expected, entry.OriginalValues[property]);
            Assert.Equal(0, context.SaveChanges());

            using var newContext = EntryTestContext.Create(model, _databaseName);
            Assert.Equal(expected, newContext.Entry(newContext.Set<Required>().Single()).CurrentValues[property]);
        }
    }

    public static IEnumerable<object[]> OptionalComplexData
        => from property in new[] { "Class", "Nested" }
           from change in new[] { "to null", "from null", "replace", "member" }
           from undo in new[] { "IsModified", "Unchanged", "SetValues", "SetClonedValues" }
           where property != "Nested" || change != "member"
           select new object[] { property, change, undo };

    public static IEnumerable<object[]> OptionalStructData
        => from change in new[] { "to null", "from null", "replace", "member" }
           from undo in new[] { "IsModified", "Unchanged", "SetValues", "SetClonedValues" }
           select new object[] { change, undo };

    [Theory, MemberData(nameof(OptionalComplexData))]
    public void Change_of_an_optional_complex_property_can_be_undone(string property, string change, string undo)
        => EntryTestContext.KnownFailureIf(
            undo == "IsModified" && (change is "to null" or "from null"),
            "prolepsis-dotnet/efcore#178",
            change == "from null"
                ? "Actual:   Tuple (null, 0)"
                : "IsModified = false throws NullReferenceException",
            () => ChangeAndUndoComplex(property, change, undo));

    [Theory, MemberData(nameof(OptionalStructData))]
    public void Change_of_a_nullable_struct_complex_property_can_be_undone(string change, string undo)
        => EntryTestContext.KnownFailureIf(
            (undo == "IsModified" && (change is "to null" or "from null"))
            || change is "member" or "replace",
            change is "member" or "replace" ? "prolepsis-dotnet/efcore#418" : "prolepsis-dotnet/efcore#178",
            change == "from null"
                ? "Actual:   Tuple (null, 0)"
                : "is not defined for type 'System.Nullable`1[",
            () => ChangeAndUndoComplex("Struct", change, undo));

    private void ChangeAndUndoComplex(string property, string change, string undo)
    {
        var model = EntryTestContext.BuildModel(
            b => b.Entity<WithOptional>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.ComplexProperty(e => e.Class);
                    b.ComplexProperty(e => e.Struct);
                    b.ComplexProperty(e => e.Outer, b => b.ComplexProperty(e => e.Nested));
                }));
        using var context = EntryTestContext.Create(model, _databaseName);
        var entity = context.Attach(Create()).Entity;
        var entry = context.Entry(entity);
        Change(entity);
        context.ChangeTracker.DetectChanges();
        Assert.Equal(EntityState.Modified, entry.State);

        switch (undo)
        {
            case "IsModified":
                var complexEntry = property == "Nested"
                    ? entry.ComplexProperty(e => e.Outer).ComplexProperty(e => e.Nested)
                    : (MemberEntry)entry.ComplexProperty(property);
                Assert.True(complexEntry.IsModified);
                var exception = Record.Exception(() => complexEntry.IsModified = false);
                Assert.True(exception == null, $"IsModified = false throws {exception?.GetType().Name}: {exception?.Message}");
                Assert.False(complexEntry.IsModified);
                break;
            case "Unchanged":
                entry.State = EntityState.Unchanged;
                break;
            case "SetValues":
                entry.CurrentValues.SetValues(entry.OriginalValues);
                break;
            default:
                entry.CurrentValues.SetValues(entry.OriginalValues.Clone());
                break;
        }

        AssertSame(Create(), entity);
        AssertSame(Create(), (WithOptional)entry.OriginalValues.ToObject());

        // SetValues keeps the flags, but nothing else can be left
        if (undo is "IsModified" or "Unchanged")
        {
            Assert.False(context.ChangeTracker.HasChanges());
        }

        WithOptional Create()
        {
            var isNull = change == "from null";
            return new WithOptional
            {
                Id = 1,
                Class = isNull && property == "Class" ? null : new Part { Text = "a", Number = 1 },
                Struct = isNull && property == "Struct" ? null : new PartStruct { Text = "b", Number = 2 },
                Outer = new Outer { Name = "o", Nested = isNull && property == "Nested" ? null : new Part { Text = "c", Number = 3 } }
            };
        }

        void Change(WithOptional entity)
        {
            switch (property)
            {
                case "Class" when change == "member":
                    entity.Class!.Number = 0;
                    break;
                case "Struct" when change == "member":
                    entity.Struct = entity.Struct!.Value with { Number = 0 };
                    break;
                case "Class":
                    entity.Class = change == "to null" ? null : new Part { Number = 0 };
                    break;
                case "Struct":
                    entity.Struct = change == "to null" ? null : new PartStruct { Number = 0 };
                    break;
                default:
                    entity.Outer.Nested = change == "to null" ? null : new Part { Number = 0 };
                    break;
            }
        }

        static void AssertSame(WithOptional expected, WithOptional actual)
        {
            Assert.Equal((expected.Class?.Text, expected.Class?.Number), (actual.Class?.Text, actual.Class?.Number));
            Assert.Equal((expected.Struct?.Text, expected.Struct?.Number), (actual.Struct?.Text, actual.Struct?.Number));
            Assert.Equal(expected.Outer.Name, actual.Outer.Name);
            Assert.Equal(
                (expected.Outer.Nested?.Text, expected.Outer.Nested?.Number), (actual.Outer.Nested?.Text, actual.Outer.Nested?.Number));
        }
    }

    public static IEnumerable<object[]> NotLoadedData
        => from stored in new[] { "null", "empty", "value" }
           from action in new[] { "Reload", "IsModified", "Unchanged", "Accept" }
           select new object[] { stored, action };

    [Theory, MemberData(nameof(NotLoadedData))]
    public async Task Property_that_is_not_auto_loaded_keeps_its_stored_value_and_can_be_changed(string stored, string action)
    {
        var model = EntryTestContext.BuildModel(
            b => b.Entity<Document>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.Property(e => e.Text).Metadata.IsAutoLoaded = false;
                    b.Property(e => e.Data).Metadata.IsAutoLoaded = false;
                }));
        EntryTestContext.Seed(model, _databaseName, Create());

        await EntryTestContext.KnownFailureIf(
            stored == "null" && action == "Reload",
            "prolepsis-dotnet/efcore#476",
            "Text is not loaded after Reload", async () =>
            {
                using (var context = EntryTestContext.Create(model, _databaseName))
                {
                    var document = new Document { Id = 1, Name = "Name" };
                    var entry = context.Attach(document);
                    Assert.False(entry.Property(e => e.Text).IsLoaded);
                    document.Name = "Changed";
                    context.ChangeTracker.DetectChanges();

                    switch (action)
                    {
                        case "Reload":
                            await entry.ReloadAsync();
                            Assert.Equal(Create().Text, document.Text);
                            Assert.Equal(Create().Data, document.Data);
                            Assert.Equal("Name", document.Name);
                            Assert.True(entry.Property(e => e.Text).IsLoaded, "Text is not loaded after Reload");
                            Assert.True(entry.Property(e => e.Data).IsLoaded, "Data is not loaded after Reload");
                            break;
                        case "IsModified":
                            entry.Property(e => e.Name).IsModified = false;
                            Assert.False(entry.Property(e => e.Text).IsLoaded);
                            break;
                        case "Unchanged":
                            entry.State = EntityState.Unchanged;
                            Assert.False(entry.Property(e => e.Text).IsLoaded);
                            break;
                        default:
                            context.ChangeTracker.AcceptAllChanges();
                            Assert.False(entry.Property(e => e.Text).IsLoaded);
                            break;
                    }

                    Assert.Equal(EntityState.Unchanged, entry.State);
                    Assert.Equal(0, context.SaveChanges());

                    document.Text = "New";
                    Assert.Equal(1, context.SaveChanges());
                    Assert.True(entry.Property(e => e.Text).IsLoaded);
                    document.Text = null;
                    Assert.Equal(1, context.SaveChanges());
                    Assert.Equal(0, context.SaveChanges());
                }

                using (var context = EntryTestContext.Create(model, _databaseName))
                {
                    var values = context.Set<Document>().Select(e => new { e.Name, e.Text, e.Data }).Single();
                    Assert.Equal("Name", values.Name);
                    Assert.Null(values.Text);
                    Assert.Equal(Create().Data, values.Data);
                }
            });

        Document Create()
            => new()
            {
                Id = 1,
                Name = "Name",
                Text = stored switch { "null" => null, "empty" => "", _ => "Text" },
                Data = stored switch { "null" => null, "empty" => [], _ => [1] }
            };
    }

    private static readonly IModel ValuesModel = EntryTestContext.BuildModel(
        b => b.Entity<Entity>(
            b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.Property<string?>("_field");
                b.Property<int?>("Shadow");
                b.Property(e => e.Internal);
            }));

    private static Entity NewEntity()
    {
        var entity = new Entity
        {
            Id = 1,
            Name = "Name",
            Numbers = [1, 2],
            Codes = [1, 2],
            Internal = TimeOnly.MaxValue
        };
        entity.SetField("Field");
        return entity;
    }

    private static void ChangeAll(Entity entity)
    {
        entity.Id = 1;
        entity.Name = "";
        entity.Numbers = [];
        entity.Codes = null;
        entity.Internal = TimeOnly.MinValue;
        entity.SetField("Other");
    }

    private static void AssertEntity(Entity expected, Entity actual)
    {
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.Numbers, actual.Numbers);
        Assert.Equal(expected.Codes, actual.Codes);
        Assert.Equal(expected.Internal, actual.Internal);
        Assert.Equal(expected.GetField(), actual.GetField());
    }

    private class Entity
    {
        private string? _field;

        public int Id { get; set; }
        public string? Name { get; set; }
        public List<int>? Numbers { get; set; }
        public int[]? Codes { get; set; }
        internal TimeOnly Internal { get; set; }

        public string? GetField()
            => _field;

        public void SetField(string? value)
            => _field = value;
    }

    private class DerivedEntity : Entity
    {
        public string? Extra { get; set; }
    }

    private class Animal
    {
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    private class Cat : Animal
    {
        public int Lives { get; set; }
    }

    private class Required
    {
        public int Id { get; set; } = 1;
        public int Int { get; set; } = 1;
        public bool Flag { get; set; } = true;
        public char Letter { get; set; } = 'a';
        public DateOnly Day { get; set; } = new(2020, 1, 1);
        public DayOfWeek Status { get; set; } = DayOfWeek.Friday;
        public Money Money { get; set; } = new() { Cents = 5 };

        public static Required Changed()
            => new()
            {
                Int = 0,
                Flag = false,
                Letter = '\0',
                Day = default,
                Status = default,
                Money = default
            };
    }

    private record struct Money
    {
        public int Cents { get; set; }
    }

    private class WithOptional
    {
        public int Id { get; set; }
        public Part? Class { get; set; }
        public PartStruct? Struct { get; set; }
        public Outer Outer { get; set; } = null!;
    }

    private class Outer
    {
        public string? Name { get; set; }
        public Part? Nested { get; set; }
    }

    private class Part
    {
        public string? Text { get; set; }
        public int Number { get; set; }
    }

    private struct PartStruct
    {
        public string? Text { get; set; }
        public int Number { get; set; }
    }

    private class Document
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? Text { get; set; }
        public byte[]? Data { get; set; }
    }
}
