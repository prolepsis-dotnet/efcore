// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json;

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Saves changes to owned types that are mapped to JSON.
/// </summary>
public abstract class OwnedJsonShapesUpdatesTestBase(NonSharedFixture fixture) : ShapesUpdatesTestBase(fixture)
{
    public static readonly IEnumerable<object[]> FromQueryData = [[false], [true]];

    protected static void ConfigureDocument(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Document>(b =>
        {
            b.Property(e => e.Id).ValueGeneratedNever();
            b.OwnsOne(e => e.Root, ConfigureNode);
            b.OwnsMany(e => e.Items, ConfigureNode);
        });

    private static void ConfigureNode(OwnedNavigationBuilder<Document, Node> builder)
    {
        builder.ToJson();
        builder.OwnsOne(e => e.Leaf);
        builder.OwnsMany(e => e.Leaves);
        builder.OwnsOne(
            e => e.Branch, b =>
            {
                b.OwnsOne(e => e.Leaf);
                b.OwnsMany(e => e.Leaves);
            });
    }

    protected static Document CreateDocument()
        => new()
        {
            Id = 1,
            Name = "D",
            Root = CreateNode("root", 0),
            Items = [CreateNode("a", 1), CreateNode("b", 2), CreateNode("c", 3)]
        };

    protected static Node CreateNode(string name, int number)
        => new()
        {
            Name = name,
            Number = number,
            Leaf = new Leaf { Text = name + "-leaf" },
            Leaves = [new Leaf { Text = name + "-0" }, new Leaf { Text = name + "-1" }, new Leaf { Text = name + "-2" }],
            Branch = new Branch { Label = name + "-branch", Leaf = new Leaf { Text = name + "-bl" }, Leaves = [new Leaf { Text = name + "-b0" }] }
        };

    private static Func<Document[]> Expect(Action<Document> change)
        => () =>
        {
            var document = CreateDocument();
            change(document);
            return [document];
        };

    [Theory, MemberData(nameof(AllValueNames))]
    public virtual async Task Change_only_one_value(string name)
    {
        var factory = await InitializeShapes(ConfigureDocumentWithValues);
        await Insert(
            factory,
            new DocumentWithValues { Id = 1, Values = AllValues.Create(), List = [AllValues.Create(), AllValues.Create(), AllValues.Create()] });

        var failures = new List<string>();
        foreach (var value in AllValues.GetValues(name))
        {
            await TryChange(d => d.Values!, "reference");
            await TryChange(d => d.List[1], "element");

            async Task TryChange(Func<DocumentWithValues, AllValues> getTarget, string where)
            {
                string before;
                try
                {
                    // The target can be null already, for example after a reset, and then setting null would be no change.
                    if (value == null)
                    {
                        await using var context = factory.CreateDbContext();
                        var document = await context.Set<DocumentWithValues>().SingleAsync();
                        getTarget(document).With(name, AllValues.GetValues(name).Last(v => v != null));
                        await context.SaveChangesAsync();
                    }

                    await using (var context = factory.CreateDbContext())
                    {
                        var document = await context.Set<DocumentWithValues>().SingleAsync();
                        getTarget(document).With(name, value);
                        before = Dump(document);
                        await context.SaveChangesAsync();
                        Assert.Equal(0, await context.SaveChangesAsync());
                    }

                    await using (var context = factory.CreateDbContext())
                    {
                        var after = Dump(await context.Set<DocumentWithValues>().SingleAsync());
                        if (before != after)
                        {
                            failures.Add($"{where} {Dump(value)}: different value");
                        }
                    }
                }
                catch (Exception e)
                {
                    failures.Add($"{where} {Dump(value)}: {(e.InnerException ?? e).GetType().Name}");
                    await Reset();
                }
            }
        }

        Assert.True(failures.Count == 0, "Failed: " + string.Join("; ", failures) + ".");

        // A document that can't be read anymore must not hide the results of the other values.
        async Task Reset()
        {
            await using var context = factory.CreateDbContext();
            await context.Set<DocumentWithValues>().ExecuteDeleteAsync();
            context.Add(
                new DocumentWithValues
                {
                    Id = 1, Values = AllValues.Create(), List = [AllValues.Create(), AllValues.Create(), AllValues.Create()]
                });
            await context.SaveChangesAsync();
        }
    }

    [Theory, MemberData(nameof(AllValueNames))]
    public virtual async Task Change_value_together_with_another_value(string name)
    {
        var values = AllValues.GetValues(name);
        await SaveAndCheck(
            ConfigureDocumentWithValues,
            fromQuery: true,
            () => [new DocumentWithValues { Id = 1, Values = AllValues.Create(), List = [AllValues.Create()] }],
            values.Select((value, i) => new Step<DocumentWithValues>(
                (_, l) =>
                {
                    l[0].Values!.With(name, value).With(nameof(AllValues.Marker), i + 1);
                    l[0].List[0].With(name, value).With(nameof(AllValues.Marker), i + 1);
                },
                () =>
                [
                    new DocumentWithValues
                    {
                        Id = 1,
                        Values = new AllValues { Marker = i + 1 }.With(name, value),
                        List = [new AllValues { Marker = i + 1 }.With(name, value)]
                    }
                ])).ToArray());
    }

    private static void ConfigureDocumentWithValues(ModelBuilder modelBuilder)
        => modelBuilder.Entity<DocumentWithValues>(b =>
        {
            b.Property(e => e.Id).ValueGeneratedNever();
            b.OwnsOne(
                e => e.Values, b =>
                {
                    b.ToJson();
                    ConfigureAllValues(n => b.Property(n));
                });
            b.OwnsMany(
                e => e.List, b =>
                {
                    b.ToJson();
                    ConfigureAllValues(n => b.Property(n));
                });
        });

    [Theory, InlineData(3999), InlineData(4000), InlineData(4001), InlineData(9000)]
    public virtual async Task Change_only_a_long_string(int length)
    {
        var text = new string('x', length - 1) + "y";
        await SaveAndCheck(
            ConfigureDocument,
            fromQuery: true,
            () => [CreateDocument()],
            new Step<Document>((_, l) => l[0].Root!.Name = text, Expect(d => d.Root!.Name = text)),
            new Step<Document>(
                (_, l) => l[0].Items[1].Leaves[2].Text = text,
                Expect(d => (d.Root!.Name, d.Items[1].Leaves[2].Text) = (text, text))));
    }

    [Theory, InlineData(1999), InlineData(2001), InlineData(4001)]
    public virtual async Task Change_only_a_long_string_with_characters_that_json_escapes(int length)
    {
        var text = string.Concat(Enumerable.Repeat("\"\u00e9", length));
        await SaveAndCheck(
            ConfigureDocument,
            fromQuery: false,
            () => [CreateDocument()],
            new Step<Document>((_, l) => l[0].Root!.Leaf!.Text = text, Expect(d => d.Root!.Leaf!.Text = text)));
    }

    // The order of an owned collection without a key isn't tracked
    [Theory, MemberData(nameof(FromQueryData))]
    public virtual async Task Reorder_elements_of_collection_is_not_a_change(bool fromQuery)
    {
        var factory = await InitializeShapes(ConfigureDocument);
        await Insert(factory, CreateDocument());
        await using var context = factory.CreateDbContext();
        var document = fromQuery
            ? await context.Set<Document>().SingleAsync()
            : context.Attach(CreateDocument()).Entity;

        MoveFirstToLast(document.Items);

        Assert.False(context.ChangeTracker.HasChanges());
        Assert.Equal(0, await context.SaveChangesAsync());
        Assert.Equal(["b", "c", "a"], document.Items.Select(e => e.Name));
        await CheckDatabase(factory, () => new[] { CreateDocument() });
    }

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Reorder_elements_of_collection_and_change_one_value(bool fromQuery)
        => CheckElementsAfterReorder(fromQuery, items => items[0].Name = "changed");

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Reorder_elements_of_collection_and_change_two_values_of_one_element(bool fromQuery)
        => KnownFailure.Run(
            "dotnet/efcore#39140", "Elements a, c, c instead of a, b, c.", () => CheckElementsAfterReorder(
                fromQuery, items =>
                {
                    items[0].Name = "changed";
                    items[0].Number = 77;
                }));

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Reorder_elements_of_collection_and_change_value_of_nested_element(bool fromQuery)
        => CheckElementsAfterReorder(fromQuery, items => items[0].Leaves[1].Text = "changed");

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Reorder_elements_of_collection_and_remove_nested_element(bool fromQuery)
        => CheckElementsAfterReorder(fromQuery, items => items[0].Leaves.RemoveAt(0));

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Reorder_elements_of_collection_and_change_two_elements(bool fromQuery)
        => KnownFailure.Run(
            "dotnet/efcore#37980, dotnet/efcore#37208",
            "The instance of entity type 'Document.Items#Node' cannot be tracked because another instance with "
            + "the key value '{DocumentId: 1, __synthesizedOrdinal: 1}' is already", () => CheckElementsAfterReorder(
                fromQuery, items =>
                {
                    items[0].Name = "changed";
                    items[2].Number = 77;
                }));

    // Checks that no element is lost or mixed with another one, without looking at the order.
    private async Task CheckElementsAfterReorder(bool fromQuery, Action<List<Node>> change)
    {
        var factory = await InitializeShapes(ConfigureDocument);
        await using var context = factory.CreateDbContext();
        Document document;
        if (fromQuery)
        {
            await Insert(factory, CreateDocument());
            document = await context.Set<Document>().SingleAsync();
        }
        else
        {
            document = CreateDocument();
            context.Add(document);
            await context.SaveChangesAsync();
        }

        MoveFirstToLast(document.Items);
        change(document.Items);
        await context.SaveChangesAsync();

        var expected = CreateDocument().Items;
        MoveFirstToLast(expected);
        change(expected);

        await using var freshContext = factory.CreateDbContext();
        var actual = (await freshContext.Set<Document>().SingleAsync()).Items;

        // Which elements are there, by the label that no change touches.
        static string Elements(List<Node> items)
            => string.Join(", ", items.Select(i => i.Branch!.Label![..1]).OrderBy(l => l, StringComparer.Ordinal));

        Assert.True(Elements(expected) == Elements(actual), $"Elements {Elements(actual)} instead of {Elements(expected)}.");
        Assert.Equal(
            expected.Select(e => Dump(e)).OrderBy(e => e, StringComparer.Ordinal),
            actual.Select(e => Dump(e)).OrderBy(e => e, StringComparer.Ordinal));

        Assert.All(context.ChangeTracker.Entries(), e => Assert.Equal(EntityState.Unchanged, e.State));
        Assert.Equal(0, await context.SaveChangesAsync());
    }

    private static void MoveFirstToLast<T>(List<T> items)
    {
        var first = items[0];
        items.RemoveAt(0);
        items.Add(first);
    }

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Remove_elements_and_change_the_others_in_later_saves(bool fromQuery)
        => KnownFailure.Run(
            "dotnet/efcore#37208",
            "Document.Items#Node.Branch#Branch {NodeDocumentId: 1, Node__synthesizedOrdinal: 1} Modified FK", () => SaveAndCheck(
                ConfigureDocument,
                fromQuery,
                () => [CreateDocument()],
                new Step<Document>((_, l) => l[0].Items.RemoveAt(0), Expect(d => d.Items.RemoveAt(0))),
                new Step<Document>(
                    (_, l) => l[0].Items[1].Name = "c2",
                    Expect(d =>
                    {
                        d.Items.RemoveAt(0);
                        d.Items[1].Name = "c2";
                    })),
                new Step<Document>(
                    (_, l) => (l[0].Items[0].Name, l[0].Items[0].Number) = ("b3", 33),
                    Expect(d =>
                    {
                        d.Items.RemoveAt(0);
                        d.Items[1].Name = "c2";
                        (d.Items[0].Name, d.Items[0].Number) = ("b3", 33);
                    })),
                new Step<Document>((_, l) => l[0].Items.RemoveAt(0), Expect(d => d.Items = [CreateNode("c2", 3).WithParts("c")])),
                new Step<Document>(
                    (_, l) => l[0].Items[0].Leaves[2].Text = "last",
                    Expect(d =>
                    {
                        d.Items = [CreateNode("c2", 3).WithParts("c")];
                        d.Items[0].Leaves[2].Text = "last";
                    })),
                new Step<Document>((_, l) => l[0].Items.Clear(), Expect(d => d.Items = []))));

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Insert_elements_at_front_and_in_the_middle_then_change_them(bool fromQuery)
        => KnownFailure.Run(
            "dotnet/efcore#37980, dotnet/efcore#37208",
            "The instance of entity type 'Document.Items#Node' cannot be tracked because another instance with "
            + "the key value '{DocumentId: 1, __synthesizedOrdinal: 1}' is already", () => SaveAndCheck(
                ConfigureDocument,
                fromQuery,
                () => [CreateDocument()],
                new Step<Document>(
                    (_, l) => l[0].Items.Insert(0, CreateNode("new0", 10)),
                    Expect(d => d.Items.Insert(0, CreateNode("new0", 10)))),
                new Step<Document>(
                    (_, l) => l[0].Items.Insert(2, CreateNode("new2", 12)),
                    Expect(d =>
                    {
                        d.Items.Insert(0, CreateNode("new0", 10));
                        d.Items.Insert(2, CreateNode("new2", 12));
                    })),
                new Step<Document>(
                    (_, l) => l[0].Items[2].Number = 13,
                    Expect(d =>
                    {
                        d.Items.Insert(0, CreateNode("new0", 10));
                        d.Items.Insert(2, CreateNode("new2", 12));
                        d.Items[2].Number = 13;
                    }))));

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Remove_add_and_change_elements_in_one_save(bool fromQuery)
        => KnownFailure.Run(
            "dotnet/efcore#37208", "{BranchNodeDocumentId: 1, BranchNode__synthesizedOrdinal: 2} Modified FK", () => SaveAndCheck(
                ConfigureDocument,
                fromQuery,
                () => [CreateDocument()],
                new Step<Document>(
                    (_, l) => Edit(l[0]), Expect(Edit)),
                new Step<Document>(
                    (_, l) => l[0].Items[1].Leaves[0].Text = "again",
                    Expect(d =>
                    {
                        Edit(d);
                        d.Items[1].Leaves[0].Text = "again";
                    }))));

    // The smallest case of a removal: the elements after the removed one get new ordinals, and then nothing is changed at all.
    [Theory, InlineData("first", false), InlineData("first", true), InlineData("middle", false), InlineData("middle", true),
     InlineData("last", false), InlineData("last", true), InlineData("all", false), InlineData("all", true)]
    public virtual async Task Remove_element_and_save_twice(string removed, bool fromQuery)
    {
        void Remove(Document document)
        {
            if (removed == "all")
            {
                document.Items.Clear();
            }
            else
            {
                document.Items.RemoveAt(removed == "first" ? 0 : removed == "middle" ? 1 : 2);
            }
        }

        var factory = await InitializeShapes(ConfigureDocument);
        await using var context = factory.CreateDbContext();
        Document document;
        if (fromQuery)
        {
            await Insert(factory, CreateDocument());
            document = await context.Set<Document>().SingleAsync();
        }
        else
        {
            document = CreateDocument();
            context.Add(document);
            await context.SaveChangesAsync();
        }

        Remove(document);
        await context.SaveChangesAsync();
        await CheckDatabase(factory, Expect(Remove));

        Func<Task> test = async () =>
        {
            Assert.Equal(0, await context.SaveChangesAsync());
            await Check(factory, context, Expect(Remove));
        };

        // Elements that got a new ordinal keep their old one as the original value.
        await (removed is "first" or "middle"
            ? KnownFailure.Run(
                "dotnet/efcore#37208",
                "Node__synthesizedOrdinal' is defined as read-only after it has been saved, but its value has been modified",
                test)
            : test());
    }

    // The same steps as in the tests with one context, which stop after the first removal, but with a new context for each save.
    [Theory, InlineData("removals"), InlineData("mixed")]
    public virtual async Task Remove_and_change_elements_in_new_contexts(string sequence)
    {
        Action<Document>[] steps = sequence == "removals"
            ?
            [
                d => d.Items.RemoveAt(0),
                d => d.Items[1].Name = "c2",
                d => (d.Items[0].Name, d.Items[0].Number) = ("b3", 33),
                d => d.Items.RemoveAt(0),
                d => d.Items[0].Leaves[2].Text = "last",
                d => d.Items.Clear()
            ]
            : [Edit, d => d.Items[1].Leaves[0].Text = "again"];

        var factory = await InitializeShapes(ConfigureDocument);
        await Insert(factory, CreateDocument());

        for (var i = 0; i < steps.Length; i++)
        {
            await using (var context = factory.CreateDbContext())
            {
                steps[i](await context.Set<Document>().SingleAsync());
                await context.SaveChangesAsync();
            }

            await CheckDatabase(factory, Expect(d => Array.ForEach(steps[..(i + 1)], s => s(d))));
        }
    }

    // Only the elements after the inserted one get new ordinals.
    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Insert_element_in_the_middle_then_change_it(bool fromQuery)
        => KnownFailure.Run(
            "dotnet/efcore#37980, dotnet/efcore#37208",
            "The instance of entity type 'Document.Items#Node' cannot be tracked because another instance with "
            + "the key value '{DocumentId: 1, __synthesizedOrdinal: 3}' is already", () => SaveAndCheck(
                ConfigureDocument,
                fromQuery,
                () => [CreateDocument()],
                new Step<Document>(
                    (_, l) => l[0].Items.Insert(2, CreateNode("new2", 12)),
                    Expect(d => d.Items.Insert(2, CreateNode("new2", 12)))),
                new Step<Document>(
                    (_, l) => l[0].Items[2].Number = 13,
                    Expect(d =>
                    {
                        d.Items.Insert(2, CreateNode("new2", 12));
                        d.Items[2].Number = 13;
                    }))));

    private static void Edit(Document document)
    {
        document.Items.RemoveAt(1);
        document.Items.Add(CreateNode("d", 4));
        document.Items[1].Number = -3;
        document.Items[0].Leaves.RemoveAt(0);
        document.Items[0].Leaves[0].Text = "changed";
    }

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Remove_first_nested_element_then_change_the_next_one(bool fromQuery)
        => SaveAndCheck(
            ConfigureDocument,
            fromQuery,
            () => [CreateDocument()],
            new Step<Document>((_, l) => l[0].Items[1].Leaves.RemoveAt(0), Expect(d => d.Items[1].Leaves.RemoveAt(0))),
            new Step<Document>(
                (_, l) => l[0].Items[1].Leaves[1].Text = "changed",
                Expect(d =>
                {
                    d.Items[1].Leaves.RemoveAt(0);
                    d.Items[1].Leaves[1].Text = "changed";
                })),
            new Step<Document>(
                (_, l) => l[0].Items.RemoveAt(0),
                Expect(d =>
                {
                    d.Items[1].Leaves.RemoveAt(0);
                    d.Items[1].Leaves[1].Text = "changed";
                    d.Items.RemoveAt(0);
                })),
            new Step<Document>(
                (_, l) => l[0].Items[0].Leaves[0].Text = "first",
                Expect(d =>
                {
                    d.Items[1].Leaves.RemoveAt(0);
                    d.Items[1].Leaves[1].Text = "changed";
                    d.Items.RemoveAt(0);
                    d.Items[0].Leaves[0].Text = "first";
                })));

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Remove_element_in_failed_save_then_change_another_element(bool fromQuery)
        => KnownFailure.Run(
            "dotnet/efcore#37208",
            "Node__synthesizedOrdinal' is defined as read-only after it has been saved, but its value has been modified", async () =>
            {
                var factory = await InitializeShapes(mb =>
                {
                    ConfigureDocument(mb);
                    mb.Entity<Document>().HasIndex(e => e.Name).IsUnique();
                    mb.Entity<Document>().Property(e => e.Name).HasMaxLength(100);
                });
                await Insert(factory, new Document { Id = 2, Name = "taken" });

                await using var context = factory.CreateDbContext();
                Document document;
                if (fromQuery)
                {
                    await Insert(factory, CreateDocument());
                    document = await context.Set<Document>().SingleAsync(e => e.Id == 1);
                }
                else
                {
                    document = CreateDocument();
                    context.Add(document);
                    await context.SaveChangesAsync();
                }

                document.Items.RemoveAt(0);
                document.Name = "taken";
                await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

                document.Name = "free";
                document.Items[1].Number = 99;
                await context.SaveChangesAsync();
                await context.Set<Document>().LoadAsync();

                await Check<Document>(
                    factory, context, () =>
                    {
                        var expected = CreateDocument();
                        expected.Items.RemoveAt(0);
                        expected.Items[1].Number = 99;
                        expected.Name = "free";
                        return [expected, new Document { Id = 2, Name = "taken" }];
                    });
            });

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Save_without_accepting_changes_then_accept(bool fromQuery)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#447",
            "The property 'Document.Items#Node.Branch#Branch.Leaf#Leaf.BranchNode__synthesizedOrdinal' is part "
            + "of a key and so cannot be modified", async () =>
            {
                var factory = await InitializeShapes(ConfigureDocument);
                await using var context = factory.CreateDbContext();
                await Insert(factory, CreateDocument());
                var document = await context.Set<Document>().SingleAsync();

                document.Items.RemoveAt(0);
                document.Items[0].Name = "b2";
                document.Root!.Branch = null;
                _ = fromQuery ? await context.SaveChangesAsync(acceptAllChangesOnSuccess: false) : context.SaveChanges(false);
                Assert.True(context.ChangeTracker.HasChanges());
                context.ChangeTracker.AcceptAllChanges();

                await Check(factory, context, Expect(d =>
                {
                    d.Items.RemoveAt(0);
                    d.Items[0].Name = "b2";
                    d.Root!.Branch = null;
                }));

                document.Items[1].Number = 5;
                await context.SaveChangesAsync();

                await Check(factory, context, Expect(d =>
                {
                    d.Items.RemoveAt(0);
                    d.Items[0].Name = "b2";
                    d.Items[1].Number = 5;
                    d.Root!.Branch = null;
                }));
            });

    [Theory, InlineData(false, false), InlineData(false, true), InlineData(true, false), InlineData(true, true)]
    public virtual async Task Change_value_that_is_missing_in_the_stored_document(bool inCollection, bool twoValues)
    {
        var factory = await InitializeShapes(ConfigureDocument);
        await Insert(factory, new Document { Id = 1, Name = "D", Root = new Node { Name = "r" }, Items = [new Node { Name = "a" }] });

        // Written by an older version of the application, before the other properties were added.
        await using (var context = factory.CreateDbContext())
        {
            await context.Database.ExecuteSqlRawAsync(
                """UPDATE "Document" SET "Root" = '{{"Name":"r"}}', "Items" = '[{{"Name":"a"}}]'""");
        }

        await using (var context = factory.CreateDbContext())
        {
            var document = await context.Set<Document>().SingleAsync();
            var node = inCollection ? document.Items[0] : document.Root!;
            node.Number = 7;
            if (twoValues)
            {
                node.Name = "changed";
            }

            await context.SaveChangesAsync();
        }

        await using (var context = factory.CreateDbContext())
        {
            var document = await context.Set<Document>().SingleAsync();
            var node = inCollection ? document.Items[0] : document.Root!;
            Assert.Equal(7, node.Number);
            Assert.Equal(twoValues ? "changed" : inCollection ? "a" : "r", node.Name);
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task Add_part_that_is_missing_in_the_stored_document(bool collection)
    {
        var factory = await InitializeShapes(ConfigureDocument);
        await Insert(factory, new Document { Id = 1, Name = "D", Root = new Node { Name = "r" } });
        await using (var context = factory.CreateDbContext())
        {
            await context.Database.ExecuteSqlRawAsync("""UPDATE "Document" SET "Root" = '{{"Name":"r","Number":3}}'""");
        }

        await using (var context = factory.CreateDbContext())
        {
            var document = await context.Set<Document>().SingleAsync();
            if (collection)
            {
                (document.Root!.Leaves ??= []).Add(new Leaf { Text = "new" });
            }
            else
            {
                document.Root!.Leaf = new Leaf { Text = "new" };
            }

            await context.SaveChangesAsync();
        }

        await using (var context = factory.CreateDbContext())
        {
            var root = (await context.Set<Document>().SingleAsync()).Root!;
            Assert.Equal("r", root.Name);
            Assert.Equal(3, root.Number);
            Assert.Equal("new", (collection ? Assert.Single(root.Leaves) : root.Leaf!).Text);
        }
    }

    [Theory, InlineData("with space"), InlineData("with.dot"), InlineData("it's"), InlineData("a\"b"), InlineData("a[0]"),
     InlineData("0start"), InlineData("\u00e9\u6d4b"), InlineData("with-dash"), InlineData("$"), InlineData("back\\slash")]
    public virtual async Task Json_property_name_with_special_characters(string name)
    {
        var configure = ConfigureNames(name, name + "2");
        await CheckStoredNames(configure, name, name + "2");
        await SaveAndCheck(
            configure,
            fromQuery: true,
            () => [CreateNamed("r", "1")],
            new Step<Document>((_, l) => l[0].Root!.Name = "changed", () => [CreateNamed("changed", "1")]),
            new Step<Document>((_, l) => l[0].Root!.Leaves[1].Text = "2", () => [CreateNamed("changed", "2")]));
    }

    // Only the nested collection has the special name, and only an element of it changes.
    [Theory, InlineData("with space"), InlineData("with.dot"), InlineData("it's"), InlineData("a\"b"), InlineData("a[0]"),
     InlineData("0start"), InlineData("\u00e9\u6d4b"), InlineData("with-dash"), InlineData("$"), InlineData("back\\slash")]
    public virtual async Task Json_name_of_nested_collection_with_special_characters(string name)
    {
        var configure = ConfigureNames("Name", name);
        await CheckStoredNames(configure, "Name", name);
        await SaveAndCheck(
            configure,
            fromQuery: true,
            () => [CreateNamed("r", "1")],
            new Step<Document>((_, l) => l[0].Root!.Leaves[1].Text = "2", () => [CreateNamed("r", "2")]));
    }

    private static Action<ModelBuilder> ConfigureNames(string property, string collection)
        => mb => mb.Entity<Document>(b =>
        {
            b.Property(e => e.Id).ValueGeneratedNever();
            b.Ignore(e => e.Items);
            b.OwnsOne(
                e => e.Root, b =>
                {
                    b.ToJson();
                    b.Ignore(e => e.Branch);
                    b.Property(e => e.Name).HasJsonPropertyName(property);
                    b.OwnsOne(e => e.Leaf);
                    b.OwnsMany(e => e.Leaves).HasJsonPropertyName(collection);
                });
        });

    private static Document CreateNamed(string name, string text)
        => new() { Id = 1, Root = new Node { Name = name, Leaves = [new Leaf { Text = "0" }, new Leaf { Text = text }] } };

    // Reading could make the same mistake as writing, so the names are also read from the stored document.
    private async Task CheckStoredNames(Action<ModelBuilder> configure, string property, string collection)
    {
        var factory = await InitializeShapes(configure);
        await Insert(factory, CreateNamed("r", "1"));

        using var document = JsonDocument.Parse(Assert.Single(await ReadColumn(factory, "Document", "Root"))!);
        Assert.All(
            new[] { property, collection },
            n => Assert.True(document.RootElement.TryGetProperty(n, out _), $"No property '{n}' in {document.RootElement}."));
    }

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Replace_reference_that_has_only_one_value(bool fromQuery)
        => SaveAndCheck(
            ConfigureDocument,
            fromQuery,
            () => [CreateDocument()],
            new Step<Document>((_, l) => l[0].Root!.Leaf = new Leaf { Text = "new" }, Expect(d => d.Root!.Leaf!.Text = "new")),
            new Step<Document>(
                (_, l) => l[0].Items[1].Branch = new Branch { Label = "new" },
                Expect(d =>
                {
                    d.Root!.Leaf!.Text = "new";
                    d.Items[1].Branch = new Branch { Label = "new" };
                })),
            new Step<Document>(
                (_, l) => l[0].Items[1].Branch = new Branch { Leaves = [new Leaf()] },
                Expect(d =>
                {
                    d.Root!.Leaf!.Text = "new";
                    d.Items[1].Branch = new Branch { Leaves = [new Leaf()] };
                })));

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Replace_parts_with_equal_instances(bool fromQuery)
        => SaveAndCheck(
            ConfigureDocument,
            fromQuery,
            () => [CreateDocument()],
            // Nothing says whether an equal instance is a change, so only the data is checked.
            new Step<Document>((_, l) => l[0].Root = CreateNode("root", 0), () => [CreateDocument()], HasChanges: null),
            new Step<Document>((_, l) => l[0].Items[1] = CreateNode("b", 2), () => [CreateDocument()], HasChanges: null),
            new Step<Document>((_, l) => l[0].Items = CreateDocument().Items, () => [CreateDocument()], HasChanges: null),
            new Step<Document>(
                (_, l) => l[0].Items[2].Leaves[0] = new Leaf { Text = "c-0" }, () => [CreateDocument()], HasChanges: null));

    [Theory, InlineData(false), InlineData(true)]
    public virtual Task Change_owner_while_another_context_adds_first_element(bool useNull)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#500", "The element of the other context was lost, there are 0 elements.", async () =>
            {
                var factory = await InitializeShapes(ConfigureDocument);
                await Insert(factory, new Document { Id = 1, Name = "D", Items = useNull ? null! : [] });

                await using var context = factory.CreateDbContext();
                var document = await context.Set<Document>().SingleAsync();

                await using (var otherContext = factory.CreateDbContext())
                {
                    var otherDocument = await otherContext.Set<Document>().SingleAsync();
                    (otherDocument.Items ??= []).Add(new Node { Name = "from other" });
                    await otherContext.SaveChangesAsync();
                }

                // The collection isn't changed here, so it must not be written.
                document.Name = "changed";
                await context.SaveChangesAsync();

                await using var freshContext = factory.CreateDbContext();
                var result = await freshContext.Set<Document>().SingleAsync();
                Assert.Equal("changed", result.Name);
                Assert.True(result.Items.Count == 1, $"The element of the other context was lost, there are {result.Items.Count} elements.");
                Assert.Equal("from other", result.Items[0].Name);
            });

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual async Task Change_one_json_column_while_another_context_changes_the_other_one(bool changeRoot)
    {
        var factory = await InitializeShapes(ConfigureDocument);
        await Insert(factory, CreateDocument());

        await using var context = factory.CreateDbContext();
        var document = await context.Set<Document>().SingleAsync();
        await using (var otherContext = factory.CreateDbContext())
        {
            var otherDocument = await otherContext.Set<Document>().SingleAsync();
            (changeRoot ? otherDocument.Items[2] : otherDocument.Root!).Name = "other";
            await otherContext.SaveChangesAsync();
        }

        var node = changeRoot ? document.Root! : document.Items[2];
        (node.Name, node.Number) = ("mine", 5);
        await context.SaveChangesAsync();

        await CheckDatabase(factory, Expect(d =>
        {
            var mine = changeRoot ? d.Root! : d.Items[2];
            (mine.Name, mine.Number) = ("mine", 5);
            (changeRoot ? d.Items[2] : d.Root!).Name = "other";
        }));
    }

    public static IEnumerable<object[]> DepthData
        => Enumerable.Range(0, DepthEdits.Length).Select(i => new object[] { i });

    // Each case changes several places of the same document, for which one common part must be written.
    private static readonly Action<Document>[] DepthEdits =
    [
        d => (d.Items[0].Leaves[2].Text, d.Items[1].Name) = ("x", "y"),
        d => (d.Items[1].Leaves[2].Text, d.Items[1].Leaves[0].Text) = ("x", "y"),
        d => (d.Items[1].Leaves[2].Text, d.Items[1].Leaf!.Text) = ("x", "y"),
        d => (d.Items[1].Leaves[2].Text, d.Items[1].Number) = ("x", 9),
        d => (d.Items[1].Branch!.Leaves[0].Text, d.Items[1].Leaves[1].Text) = ("x", "y"),
        d => (d.Items[1].Branch!.Leaf!.Text, d.Items[1].Branch!.Label) = ("x", "y"),
        d => (d.Items[2].Branch!.Leaf!.Text, d.Items[1].Branch!.Leaf!.Text) = ("x", "y"),
        d => (d.Items[0].Branch!.Label, d.Items[0].Name, d.Items[0].Number, d.Items[0].Leaves[1].Text) = ("x", "y", 7, "z"),
        d => (d.Root!.Leaves[1].Text, d.Root.Branch!.Leaves[0].Text) = ("x", "y"),
        d => (d.Root!.Name, d.Root.Branch!.Leaf!.Text, d.Root.Leaf!.Text) = ("x", "y", "z"),
        d =>
        {
            d.Items[1].Leaves.RemoveAt(1);
            d.Items[1].Leaves[1].Text = "x";
            d.Items[2].Branch!.Leaf = null;
        },
        d =>
        {
            d.Items[2].Leaves.Add(new Leaf { Text = "added" });
            d.Items[2].Branch!.Leaves[0].Text = "x";
        },
        d =>
        {
            d.Items[1].Branch = null;
            d.Items[1].Name = "x";
            d.Items[0].Branch!.Leaves.Clear();
        },
        d =>
        {
            d.Root!.Leaves.Clear();
            d.Root.Leaf = null;
            d.Root.Branch!.Label = "x";
        }
    ];

    [Theory, MemberData(nameof(DepthData))]
    public virtual Task Change_values_at_different_depths(int edit)
        => SaveAndCheck(
            ConfigureDocument,
            fromQuery: edit % 2 == 0,
            () => [CreateDocument()],
            new Step<Document>((_, l) => DepthEdits[edit](l[0]), Expect(DepthEdits[edit])),
            new Step<Document>(
                (_, l) => l[0].Items[2].Number = 1234,
                Expect(d =>
                {
                    DepthEdits[edit](d);
                    d.Items[2].Number = 1234;
                })));

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Set_missing_parts_and_set_them_back_to_null(bool fromQuery)
        => SaveAndCheck(
            ConfigureDocument,
            fromQuery,
            () => [new Document { Id = 1 }],
            new Step<Document>((_, l) => l[0].Root = new Node(), () => [new Document { Id = 1, Root = new Node() }]),
            new Step<Document>(
                (_, l) => l[0].Root!.Branch = new Branch(), () => [new Document { Id = 1, Root = new Node { Branch = new Branch() } }]),
            new Step<Document>(
                (_, l) => l[0].Root!.Branch!.Leaf = new Leaf { Text = "" },
                () => [new Document { Id = 1, Root = new Node { Branch = new Branch { Leaf = new Leaf { Text = "" } } } }]),
            new Step<Document>(
                (_, l) => l[0].Items.Add(new Node { Leaves = [new Leaf()] }),
                () =>
                [
                    new Document
                    {
                        Id = 1,
                        Root = new Node { Branch = new Branch { Leaf = new Leaf { Text = "" } } },
                        Items = [new Node { Leaves = [new Leaf()] }]
                    }
                ]),
            new Step<Document>(
                (_, l) => l[0].Root!.Branch = null,
                () => [new Document { Id = 1, Root = new Node(), Items = [new Node { Leaves = [new Leaf()] }] }]),
            new Step<Document>(
                (_, l) => l[0].Root = null,
                () => [new Document { Id = 1, Items = [new Node { Leaves = [new Leaf()] }] }]),
            new Step<Document>((_, l) => l[0].Items[0].Leaves.Clear(), () => [new Document { Id = 1, Items = [new Node()] }]));

    // A nested collection that is null is read back as null.
    [Fact]
    public virtual Task Change_nested_collection_from_empty_to_null()
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#501", "The changes of step 0 were not detected.", () => SaveAndCheck(
                ConfigureDocument,
                fromQuery: true,
                () => [new Document { Id = 1, Items = [], Root = new Node { Leaves = [] } }],
                new Step<Document>(
                    (_, l) => l[0].Root!.Leaves = null!,
                    () => [new Document { Id = 1, Items = [], Root = new Node { Leaves = null! } }])));

    // Both '[]' and NULL are read back as an empty collection, so nothing is saved
    [Fact]
    public virtual async Task Change_collection_from_empty_to_null_keeps_the_empty_array()
    {
        var factory = await InitializeShapes(ConfigureDocument);
        await Insert(factory, new Document { Id = 1, Items = [] }, new Document { Id = 2, Items = null! });

        await using (var context = factory.CreateDbContext())
        {
            var document = await context.Set<Document>().SingleAsync(e => e.Id == 1);
            document.Items = null!;
            Assert.Equal(0, await context.SaveChangesAsync());
        }

        Assert.Equal(["[]", null], await ReadColumn(factory, "Document", "Items"));
        await CheckDatabase(factory, () => new[] { new Document { Id = 1, Items = [] }, new Document { Id = 2, Items = [] } });
    }

    // A removed reference that is put back before the save is just an edit.
    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Remove_part_detect_changes_and_put_it_back(bool fromQuery)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#502",
            "The property 'Document.Root#Node.Branch#Branch.Leaves#Leaf.__synthesizedOrdinal' is part of a key "
            + "and so cannot be modified", () => SaveAndCheck(
                ConfigureDocument,
                fromQuery,
                () => [CreateDocument()],
                new Step<Document>(
                    (c, l) =>
                    {
                        var branch = l[0].Root!.Branch;
                        l[0].Root!.Branch = null;
                        c.ChangeTracker.DetectChanges();
                        l[0].Root!.Branch = branch;
                        branch!.Label = "back";
                    },
                    Expect(d => d.Root!.Branch!.Label = "back"))));

    // The same with an element of a collection.
    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Remove_element_detect_changes_and_put_it_back(bool fromQuery)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#502",
            "The property 'Document.Items#Node.Branch#Branch.Leaves#Leaf.__synthesizedOrdinal' is part of a key "
            + "and so cannot be modified", () => SaveAndCheck(
                ConfigureDocument,
                fromQuery,
                () => [CreateDocument()],
                new Step<Document>(
                    (c, l) =>
                    {
                        var item = l[0].Items[1];
                        l[0].Items.Remove(item);
                        c.ChangeTracker.DetectChanges();
                        l[0].Items.Insert(1, item);
                        item.Number = 22;
                    },
                    Expect(d => d.Items[1].Number = 22))));

    // The branch of the first new node is still tracked when the second one comes
    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Replace_part_twice_with_detect_changes_between(bool fromQuery)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#132",
            "The instance of entity type 'Document.Root#Node.Branch#Branch' cannot be tracked because another instance with "
            + "the key value '{NodeDocumentId: 1}' is already", () => SaveAndCheck(
                ConfigureDocument,
                fromQuery,
                () => [CreateDocument()],
                new Step<Document>(
                    (c, l) =>
                    {
                        l[0].Root = CreateNode("x", 10);
                        c.ChangeTracker.DetectChanges();
                        l[0].Root = null;
                        c.ChangeTracker.DetectChanges();
                        l[0].Root = CreateNode("y", 11);
                    },
                    Expect(d => d.Root = CreateNode("y", 11)))));

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Change_values_and_change_them_back(bool fromQuery)
        => SaveAndCheck(
            ConfigureDocument,
            fromQuery,
            () => [CreateDocument()],
            new Step<Document>(
                (_, l) =>
                {
                    l[0].Root!.Number = 5;
                    l[0].Root!.Number = 0;
                    l[0].Items[1].Leaves[1].Text = new string("b-1".ToCharArray());
                },
                () => [CreateDocument()],
                HasChanges: false));

    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task Update_detached_document_with_empty_collection(bool clearTracker)
    {
        var factory = await InitializeShapes(ConfigureDocument);
        await Insert(factory, CreateDocument());

        await using var context = factory.CreateDbContext();
        if (clearTracker)
        {
            await context.Set<Document>().LoadAsync();
            context.ChangeTracker.Clear();
        }

        context.Update(Create());
        await context.SaveChangesAsync();

        await Check(factory, context, () => new[] { Create() });

        static Document Create()
            => new() { Id = 1, Name = "detached", Root = new Node { Name = "new root" }, Items = [] };
    }

    // The keys of the elements are shadow properties, which are unknown for instances that weren't tracked.
    [Theory, InlineData(false, 1), InlineData(false, 3), InlineData(true, 1), InlineData(true, 5)]
    public virtual async Task Attach_or_update_detached_document_with_elements_throws_when_saving(bool update, int count)
    {
        var factory = await InitializeShapes(ConfigureDocument);
        await Insert(factory, CreateDocument());

        await using (var context = factory.CreateDbContext())
        {
            var document = new Document { Id = 1, Name = "x", Items = [.. Enumerable.Range(0, count).Select(i => CreateNode("n" + i, i))] };
            if (update)
            {
                context.Update(document);
            }
            else
            {
                context.Attach(document);
                document.Items[0].Name = "changed";
            }

            Assert.Equal(
                CoreStrings.UnknownShadowKeyValue("Document.Items#Node", "__synthesizedOrdinal"),
                (await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync())).Message);
        }

        await CheckDatabase(factory, () => new[] { CreateDocument() });
    }

    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task Document_in_a_split_entity(bool change)
    {
        var factory = await SaveAndCheck(
            mb =>
            {
                ConfigureDocument(mb);
                mb.Entity<Document>().ToTable("Documents").SplitToTable("Names", b => b.Property(e => e.Name));
            },
            fromQuery: change,
            () => [CreateDocument()],
            new Step<Document>((_, l) => l[0].Name = "changed", Expect(d => d.Name = "changed")),
            new Step<Document>(
                (_, l) => l[0].Items[1].Leaf = null,
                Expect(d =>
                {
                    d.Name = "changed";
                    d.Items[1].Leaf = null;
                })),
            new Step<Document>((c, l) => c.Remove(l[0]), () => []));

        // A query doesn't show a row that is left in only one of the tables.
        Assert.Equal(0, await CountRows(factory, "Documents"));
        Assert.Equal(0, await CountRows(factory, "Names"));
    }

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Two_documents_changed_in_one_save(bool fromQuery)
        => KnownFailure.Run(
            "dotnet/efcore#37208",
            "Document.Items#Node.Branch#Branch {NodeDocumentId: 2, Node__synthesizedOrdinal: 1} Modified FK", () => SaveAndCheck(
                ConfigureDocument,
                fromQuery,
                () => [CreateDocument(), Second()],
                new Step<Document>(
                    (_, l) =>
                    {
                        l[0].Items[0].Number = 10;
                        l[1].Items[2].Number = 20;
                        l[1].Items.RemoveAt(0);
                        l[0].Root!.Leaf = null;
                    },
                    () =>
                    {
                        var (first, second) = (CreateDocument(), Second());
                        first.Items[0].Number = 10;
                        first.Root!.Leaf = null;
                        second.Items[2].Number = 20;
                        second.Items.RemoveAt(0);
                        return [first, second];
                    })));

    private static Document Second()
    {
        var document = CreateDocument();
        document.Id = 2;
        return document;
    }

    public class Document
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? Title { get; set; }
        public Node? Root { get; set; }
        public List<Node> Items { get; set; } = [];
    }

    public class Node
    {
        public string? Name { get; set; }
        public int Number { get; set; }
        public Leaf? Leaf { get; set; }
        public List<Leaf> Leaves { get; set; } = [];
        public Branch? Branch { get; set; }

        public Node WithParts(string name)
        {
            var other = CreateNode(name, 0);
            (Leaf, Leaves, Branch) = (other.Leaf, other.Leaves, other.Branch);
            return this;
        }
    }

    public class Branch
    {
        public string? Label { get; set; }
        public Leaf? Leaf { get; set; }
        public List<Leaf> Leaves { get; set; } = [];
    }

    public class Leaf
    {
        public string? Text { get; set; }
    }

    public class DocumentWithValues
    {
        public int Id { get; set; }
        public AllValues? Values { get; set; }
        public List<AllValues> List { get; set; } = [];
    }
}
