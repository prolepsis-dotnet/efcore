// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Changes complex collections and their elements through <see cref="ComplexCollectionEntry" />, <see cref="ComplexElementEntry" />
///     and <see cref="PropertyValues" />, instead of through the entity.
/// </summary>
public abstract class ComplexEntryUpdatesTestBase(NonSharedFixture fixture) : ShapesUpdatesTestBase(fixture)
{
    public static readonly IEnumerable<object[]> SetData =
        (from way in new[]
            {
                "property of an element", "nested property of an element", "nested value of an element", "nested value to null",
                "element of a nested collection", "nested collection", "collection", "collection to null", "collection to empty",
                "current values by name", "current values by metadata", "clone by name", "clone by metadata", "clone by name to null"
            }
         from detect in new[] { false, true }
         select new object[] { way, detect }).ToList();

    // Setting a value through an entry needs no detection of changes, so it works without. Then the value goes back the same way.
    [Theory, MemberData(nameof(SetData))]
    public virtual Task Set_through_the_entries_and_back(string way, bool detect)
        => way switch
        {
            // The optional nested values are lost when the values are turned into objects
            "clone by metadata" => KnownFailure.Run(
                "prolepsis-dotnet/efcore#666", "The entity has 55/null/; 1/null/11 instead of 55/null/; 1/10/11.",
                () => SetThroughEntries(way, detect)),
            "clone by name" or "clone by name to null" => KnownFailure.Run(
                "prolepsis-dotnet/efcore#669", "Setting the collection by name threw InvalidOperationException",
                () => SetThroughEntries(way, detect)),
            _ => SetThroughEntries(way, detect)
        };

    private async Task SetThroughEntries(string way, bool detect)
    {
        var factory = await InitializeShapes(Configure);
        await Insert(factory, CreateBox());

        await using var context = factory.CreateDbContext();
        context.ChangeTracker.AutoDetectChangesEnabled = detect;
        var box = await context.Set<Box>().SingleAsync();
        var entry = context.Entry(box);
        var items = entry.Metadata.FindComplexProperty(nameof(Box.Items))!;

        var expected = CreateBox();
        switch (way)
        {
            case "property of an element":
                expected.Items![1].Number = 50;
                break;
            case "nested property of an element":
                expected.Items![1].Detail!.Code = 51;
                break;
            case "nested value of an element":
                expected.Items![2].Detail = new Detail { Code = 52 };
                break;
            case "nested value to null":
                expected.Items![1].Detail = null;
                break;
            case "element of a nested collection":
                expected.Items![1].Subs[1].Value = 53;
                break;
            case "nested collection":
                expected.Items![1].Subs = [new Sub { Value = 54 }];
                break;
            case "collection to null" or "clone by name to null":
                expected.Items = null;
                break;
            case "collection to empty":
                expected.Items = [];
                break;
            default:
                expected.Items = [new Item { Number = 55 }, CreateBox().Items![0]];
                break;
        }

        Set(expected);
        Assert.Equal(EntityState.Modified, entry.State);
        Assert.True(entry.ComplexCollection(e => e.Items!).IsModified);
        Assert.True(Dump(expected) == Dump(box), $"The entity has {Describe(box)} instead of {Describe(expected)}.");
        Assert.Equal(1, await context.SaveChangesAsync());
        await CheckAll(expected);

        Set(CreateBox());
        Assert.Equal(1, await context.SaveChangesAsync());
        await CheckAll(CreateBox());

        async Task CheckAll(Box expectedBox)
        {
            context.ChangeTracker.AutoDetectChangesEnabled = true;
            await Check(factory, context, () => new[] { expectedBox });
            context.ChangeTracker.AutoDetectChangesEnabled = detect;
        }

        void Set(Box values)
        {
            var collection = entry.ComplexCollection(e => e.Items!);
            var list = values.Items;
            PropertyValues clone;
            switch (way)
            {
                case "property of an element":
                    collection[1].Property(e => e.Number).CurrentValue = list![1].Number;
                    break;
                case "nested property of an element":
                    collection[1].ComplexProperty("Detail").Property("Code").CurrentValue = list![1].Detail!.Code;
                    break;
                case "nested value of an element":
                    collection[2].ComplexProperty("Detail").CurrentValue = list![2].Detail;
                    break;
                case "nested value to null":
                    collection[1].ComplexProperty("Detail").CurrentValue = list![1].Detail;
                    break;
                case "element of a nested collection":
                    collection[1].ComplexCollection("Subs")[1].Property("Value").CurrentValue = list![1].Subs[1].Value;
                    break;
                case "nested collection":
                    collection[1].ComplexCollection("Subs").CurrentValue = list![1].Subs;
                    break;
                case "current values by name":
                    entry.CurrentValues[nameof(Box.Items)] = list;
                    break;
                case "current values by metadata":
                    entry.CurrentValues[items] = list;
                    break;
                case "clone by name" or "clone by name to null":
                    clone = entry.CurrentValues.Clone();
                    var exception = Record.Exception(() => clone[nameof(Box.Items)] = list);
                    Assert.True(exception == null, $"Setting the collection by name threw {exception?.GetType().Name}: {exception?.Message}");
                    entry.CurrentValues.SetValues(clone);
                    break;
                case "clone by metadata":
                    clone = entry.CurrentValues.Clone();
                    clone[items] = list;
                    entry.CurrentValues.SetValues(clone);
                    break;
                default:
                    collection.CurrentValue = list;
                    break;
            }
        }
    }

    public static readonly IEnumerable<object[]> TakeBackData =
        (from way in new[]
            {
                "element IsModified", "element State", "property IsModified", "collection IsModified", "original values", "set original values"
            }
         from change in new[] { "number", "nested", "number and nested" }
         where way != "property IsModified" || change == "number"
         select new object[] { way, change }).ToList();

    // The change of an element is detected and taken back on its entry. Then nothing is left, and a later change is saved.
    [Theory, MemberData(nameof(TakeBackData))]
    public virtual Task Take_back_the_change_of_an_element_and_change_another_one(string way, string change)
        // The optional nested values of all elements are lost, also of the ones that didn't change
        => way == "original values"
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#666", "After taking it back: 1/null/11; 2/null/21,22; 3/null/.", () => TakeBack(way, change))
            : TakeBack(way, change);

    private async Task TakeBack(string way, string change)
    {
        var factory = await InitializeShapes(Configure);
        await Insert(factory, CreateBox());

        await using var context = factory.CreateDbContext();
        var box = await context.Set<Box>().SingleAsync();
        var entry = context.Entry(box);
        var item = box.Items![1];
        if (change != "nested")
        {
            item.Number = 60;
        }

        if (change != "number")
        {
            item.Detail!.Code = 61;
        }

        context.ChangeTracker.DetectChanges();
        var element = entry.ComplexCollection(e => e.Items!)[1];
        Assert.True(element.IsModified);
        Assert.Equal(EntityState.Modified, element.State);
        var original = entry.ComplexCollection(e => e.Items!).GetOriginalEntry(1);
        Assert.Equal(2, original.Property("Number").OriginalValue);
        Assert.Equal(20, original.ComplexProperty("Detail").Property("Code").OriginalValue);

        switch (way)
        {
            case "element IsModified":
                element.IsModified = false;
                break;
            case "element State":
                element.State = EntityState.Unchanged;
                break;
            case "property IsModified":
                element.Property("Number").IsModified = false;
                break;
            case "collection IsModified":
                entry.ComplexCollection(e => e.Items!).IsModified = false;
                break;
            case "original values":
                entry.CurrentValues.SetValues(entry.OriginalValues);
                break;
            default:
                element.Property("Number").CurrentValue = original.Property("Number").OriginalValue;
                element.ComplexProperty("Detail").Property("Code").CurrentValue =
                    original.ComplexProperty("Detail").Property("Code").OriginalValue;
                break;
        }

        Assert.True(Dump(CreateBox()) == Dump(box), $"After taking it back: {Describe(box)}.");
        if (!way.EndsWith("original values", StringComparison.Ordinal))
        {
            Assert.False(element.IsModified, "The element is still modified.");
            Assert.False(context.ChangeTracker.HasChanges(), "There are still changes.");
            Assert.Equal(0, await context.SaveChangesAsync());
        }

        await context.SaveChangesAsync();
        await Check(factory, context, () => new[] { CreateBox() });

        box.Items![0].Number = 62;
        box.Items[1].Subs[0].Value = 63;
        await context.SaveChangesAsync();
        var expected = CreateBox();
        expected.Items![0].Number = 62;
        expected.Items[1].Subs[0].Value = 63;
        await using (var newContext = factory.CreateDbContext())
        {
            var stored = await newContext.Set<Box>().SingleAsync();
            Assert.True(Dump(expected) == Dump(stored), $"Stored after the later change: {Describe(stored)}.");
        }

        await Check(factory, context, () => new[] { expected });
    }

    [Theory, InlineData("collection"), InlineData("element"), InlineData("element State"), InlineData("property"),
     InlineData("nested property"), InlineData("nested value"), InlineData("nested collection"), InlineData("nested element")]
    public virtual async Task Mark_as_modified_without_a_change_writes_the_values_again(string what)
    {
        var factory = await InitializeShapes(Configure);
        await Insert(factory, CreateBox());

        await using var context = factory.CreateDbContext();
        var box = await context.Set<Box>().SingleAsync();

        // Another user changes everything about the element
        await using (var otherContext = factory.CreateDbContext())
        {
            var other = await otherContext.Set<Box>().SingleAsync();
            other.Items![1].Number = 70;
            other.Items[1].Detail!.Code = 71;
            other.Items[1].Subs[0].Value = 72;
            await otherContext.SaveChangesAsync();
        }

        var entry = context.Entry(box);
        var collection = entry.ComplexCollection(e => e.Items!);
        switch (what)
        {
            case "collection":
                collection.IsModified = true;
                break;
            case "element":
                collection[1].IsModified = true;
                break;
            case "element State":
                collection[1].State = EntityState.Modified;
                break;
            case "property":
                collection[1].Property("Number").IsModified = true;
                break;
            case "nested property":
                collection[1].ComplexProperty("Detail").Property("Code").IsModified = true;
                break;
            case "nested value":
                collection[1].ComplexProperty("Detail").IsModified = true;
                break;
            case "nested collection":
                collection[1].ComplexCollection("Subs").IsModified = true;
                break;
            default:
                collection[1].ComplexCollection("Subs")[0].Property("Value").IsModified = true;
                break;
        }

        Assert.True(collection.IsModified);
        Assert.Equal(EntityState.Modified, entry.State);
        Assert.Equal(1, await context.SaveChangesAsync());

        // The collection is one document, so it's written as a whole
        await Check(factory, context, () => new[] { CreateBox() });
    }

    private static readonly (string Name, Func<List<Item>, bool> Act)[] Edits =
    [
        ("change", l => l.Count > 0 && l[0] != null! && Do(() => l[0].Number += 100)),
        ("change last", l => l.Count > 0 && l[^1] != null! && Do(() => l[^1].Number += 1000)),
        ("change nested", l => l.Count > 0 && l[0]?.Subs.Count > 0 && Do(() => l[0].Subs[0].Value += 100)),
        ("nested null", l => l.Count > 0 && l[0]?.Detail != null && Do(() => l[0].Detail = null)),
        ("nested new", l => l.Count > 0 && l[0] is { Detail: null } && Do(() => l[0].Detail = new Detail { Code = 9 })),
        ("remove first", l => l.Count > 0 && Do(() => l.RemoveAt(0))),
        ("remove last", l => l.Count > 0 && Do(() => l.RemoveAt(l.Count - 1))),
        ("insert first", l => Do(() => l.Insert(0, new Item { Number = 500 + l.Count }))),
        ("add", l => Do(() => l.Add(new Item { Number = 600 + l.Count, Subs = [new Sub { Value = 1 }] }))),
        ("swap", l => l.Count > 1 && Do(() => (l[0], l[^1]) = (l[^1], l[0]))),
        ("replace", l => l.Count > 0 && Do(() => l[0] = new Item { Number = 700 + l.Count })),
        ("clear", l => l.Count > 0 && Do(l.Clear))
    ];

    private static bool Do(Action action)
    {
        action();
        return true;
    }

    // The first element has a nested value, so it can't get a new one first
    public static readonly IEnumerable<object[]> FirstEdits
        = Edits.Where(e => e.Name != "nested new").Select(e => new object[] { e.Name }).ToList();

    // The entries of a collection get mixed up when it's changed again after a detection. ComplexJsonShapesUpdatesTestBase has these
    // bugs in more detail.
    private const string OrderIssues
        = "prolepsis-dotnet/efcore#134, prolepsis-dotnet/efcore#138, prolepsis-dotnet/efcore#139, prolepsis-dotnet/efcore#191";

    private const string NullReference = "NullReferenceException Object reference not set to an instance of an object.";
    private const string OutOfRange = "ArgumentOutOfRangeException Index was out of range.";

    // The number of failing sequences and the first one. A release build has no asserts, and fewer sequences fail there.
    private static readonly Dictionary<string, (int Count, string First)> _failuresAfterEdits = new()
    {
#if DEBUG
        ["change"] = (7, "change, remove first, insert first: " + Encountered(0, 1)),
        ["replace"] = (40, "replace, change, insert first: " + NullReference),
        ["swap"] = (6, "swap, remove first, insert first: " + Encountered(0, 1)),
        ["remove first"] = (23, "remove first, change, insert first: " + Encountered(0, 1)),
        ["nested null"] = (7, "nested null, remove first, insert first: " + Encountered(0, 1)),
        ["add"] = (22, "add, change, swap: " + Encountered(0, 3)),
        ["remove last"] = (38, "remove last, change, insert first: " + Encountered(0, 1)),
        ["change nested"] = (7, "change nested, remove first, insert first: " + Encountered(0, 1)),
        ["change last"] = (7, "change last, remove first, insert first: " + Encountered(0, 1)),
        ["insert first"] = (18, "insert first, change, remove last: " + OutOfRange)
#else
        ["change"] = (4, "change, remove last, insert first: " + NullReference),
        ["replace"] = (35, "replace, change, insert first: " + NullReference),
        ["swap"] = (2, "swap, insert first, remove last: " + OutOfRange),
        ["remove first"] = (7, "remove first, change, insert first: " + NullReference),
        ["nested null"] = (4, "nested null, remove last, insert first: " + NullReference),
        ["add"] = (5, "add, remove first, insert first: " + NullReference),
        ["remove last"] = (5, "remove last, change, insert first: " + NullReference),
        ["change nested"] = (4, "change nested, remove last, insert first: " + NullReference),
        ["change last"] = (3, "change last, insert first, remove last: " + OutOfRange),
        ["insert first"] = (18, "insert first, change, remove last: " + OutOfRange)
#endif
    };

#if DEBUG
    private static string Encountered(int previous, int now)
        => $"UnreachableException Check.DebugAssert failed: Expected the entry that was previously at {previous} to have been "
            + $"encountered at an ordinal before {now}.";
#endif

    // After each edit, the entries of the elements must show the same as the list, and the original ones what was loaded.
    [Theory, MemberData(nameof(FirstEdits))]
    public virtual Task Entries_of_elements_agree_with_the_list_after_every_sequence_of_edits(string first)
        => _failuresAfterEdits.TryGetValue(first, out var failure)
            ? KnownFailure.Run(
                OrderIssues, $"{failure.Count} failed:{Environment.NewLine}{failure.First}", () => EditAndCheckEntries(first))
            : EditAndCheckEntries(first);

    private async Task EditAndCheckEntries(string first)
    {
        var factory = await InitializeShapes(Configure);

        var firstEdit = Edits.Single(e => e.Name == first);
        var failures = new List<string>();
        foreach (var second in Edits)
        {
            foreach (var third in Edits)
            {
                await using var context = factory.CreateDbContext();
                await context.Set<Box>().ExecuteDeleteAsync();
                await Insert(factory, CreateBox());
                var box = await context.Set<Box>().SingleAsync();
                var done = new List<string>();
                try
                {
                    foreach (var (name, act) in new[] { firstEdit, second, third })
                    {
                        if (!act(box.Items!))
                        {
                            break;
                        }

                        done.Add(name);
                        context.ChangeTracker.DetectChanges();
                        CheckEntries(context, box);
                    }

                    if (done.Count < 3)
                    {
                        continue;
                    }

                    var expected = Dump(box);
                    await context.SaveChangesAsync();
                    Assert.False(context.ChangeTracker.HasChanges(), "changes after the save");
                    context.ChangeTracker.Clear();
                    var stored = Dump(await context.Set<Box>().SingleAsync());
                    Assert.True(expected == stored, $"stored {stored}");
                }
                catch (Exception e)
                {
                    failures.Add($"{string.Join(", ", done)}: {e.GetType().Name} {e.Message.ReplaceLineEndings(" ")}");
                }
            }
        }

        Assert.True(
            failures.Count == 0,
            $"{failures.Count} failed:" + Environment.NewLine + string.Join(Environment.NewLine, failures.Distinct().Take(60)));

        static void CheckEntries(DbContext context, Box box)
        {
            var collection = context.Entry(box).ComplexCollection(e => e.Items!);
            for (var i = 0; i < box.Items!.Count; i++)
            {
                var element = collection[i];
                Assert.True(ReferenceEquals(box.Items[i], element.CurrentValue), $"element {i} is another one");
                Assert.True(
                    Equals(box.Items[i].Number, element.Property("Number").CurrentValue),
                    $"element {i} has {element.Property("Number").CurrentValue} instead of {box.Items[i].Number}");
                var subs = element.ComplexCollection("Subs");
                for (var j = 0; j < box.Items[i].Subs.Count; j++)
                {
                    Assert.True(
                        Equals(box.Items[i].Subs[j].Value, subs[j].Property("Value").CurrentValue), $"element {i}, nested element {j}");
                }

                Assert.True(
                    element.State != EntityState.Added || box.Items.Count > 3 || collection.IsModified, $"element {i} is {element.State}");
            }

            var original = CreateBox();
            for (var i = 0; i < original.Items!.Count; i++)
            {
                var number = collection.GetOriginalEntry(i).Property("Number").OriginalValue;
                Assert.True(Equals(original.Items[i].Number, number), $"original element {i} has {number}");
            }

            // The optional nested values are missing in the object, see Take_back_the_change_of_an_element_and_change_another_one
            var originalValues = (Box)context.Entry(box).OriginalValues.ToObject();
            Assert.True(
                original.Items.Select(i => $"{i.Number}/{string.Join(",", i.Subs.Select(s => s.Value))}")
                    .SequenceEqual(originalValues.Items!.Select(i => $"{i.Number}/{string.Join(",", i.Subs.Select(s => s.Value))}")),
                $"original values {Describe(originalValues)}");
        }
    }

    private static string Describe(Box box)
        => box.Items == null
            ? "null"
            : string.Join(
                "; ",
                box.Items.Select(i => $"{i.Number}/{i.Detail?.Code.ToString() ?? "null"}/{string.Join(",", i.Subs.Select(s => s.Value))}"));

    private static Box CreateBox()
        => new()
        {
            Id = 1,
            Name = "box",
            Items =
            [
                new Item { Number = 1, Detail = new Detail { Code = 10 }, Subs = [new Sub { Value = 11 }] },
                new Item { Number = 2, Detail = new Detail { Code = 20 }, Subs = [new Sub { Value = 21 }, new Sub { Value = 22 }] },
                new Item { Number = 3 }
            ]
        };

    private static void Configure(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Box>(
            b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.ComplexCollection(
                    e => e.Items, c =>
                    {
                        c.ToJson();
                        c.ComplexProperty(i => i.Detail);
                        c.ComplexCollection(i => i.Subs);
                    });
            });

    public class Box
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public List<Item>? Items { get; set; }
    }

    public class Item
    {
        public int Number { get; set; }
        public Detail? Detail { get; set; }
        public List<Sub> Subs { get; set; } = [];
    }

    public class Detail
    {
        public int Code { get; set; }
    }

    public class Sub
    {
        public int Value { get; set; }
    }
}
