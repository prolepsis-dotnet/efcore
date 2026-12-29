// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json;

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Saves changes to complex types and complex collections that are mapped to JSON.
/// </summary>
public abstract class ComplexJsonShapesUpdatesTestBase(NonSharedFixture fixture) : ShapesUpdatesTestBase(fixture)
{
    public static readonly IEnumerable<object[]> FromQueryData = [[false], [true]];

    protected static void ConfigureBox(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Box>(b =>
        {
            b.Property(e => e.Id).ValueGeneratedNever();
            b.ComplexProperty(
                e => e.Optional, c =>
                {
                    c.ToJson();
                    c.ComplexProperty(p => p.Tag);
                    c.ComplexCollection(p => p.Tags);
                });
            b.ComplexCollection(
                e => e.Parts, c =>
                {
                    c.ToJson();
                    c.ComplexProperty(p => p.Tag);
                    c.ComplexCollection(p => p.Tags);
                });
        });

    protected static Part CreatePart(string text, int number, int tags = 0)
        => new()
        {
            Text = text,
            Number = number,
            Tags = Enumerable.Range(0, tags).Select(i => new Tag { Name = $"{text}{i}", Value = i }).ToList()
        };

    protected static Box CreateBox()
        => new()
        {
            Id = 1,
            Name = "box",
            Parts = [CreatePart("a", 1, 3), CreatePart("b", 2, 1), CreatePart("c", 3, 2)]
        };

    private static Func<Box[]> Expect(Action<Box> change)
        => () =>
        {
            var box = CreateBox();
            change(box);
            return [box];
        };

    // 'a' and 'b' are two instances, so the letters that repeat are the same instance several times. '-' is a null element.
    [Theory, InlineData("aa", false), InlineData("aba", false), InlineData("aa-", false), InlineData("-aa", false),
     InlineData("aab", true), InlineData("aba", true)]
    public virtual async Task Same_instance_several_times_in_a_collection(string shape, bool attach)
    {
        var factory = await InitializeShapes(ConfigureBox);
        var a = CreatePart("a", 1, 1);
        var b = CreatePart("b", 2);
        var items = new List<Part?>(shape.Select(c => c == 'a' ? a : c == 'b' ? b : null));

        Func<Box[]> Expected(string now, int number)
            => () =>
            [
                new Box
                {
                    Id = 1,
                    Parts = now.Select(c => c == 'a' ? CreatePart("a", number, 1) : c == 'b' ? CreatePart("b", 2) : null!)
                        .ToList()
                }
            ];

        await using var context = factory.CreateDbContext();
        var box = new Box { Id = 1, Parts = items! };
        if (attach)
        {
            await Insert(factory, Expected(shape, 1)()[0]);
            context.Attach(box);
        }
        else
        {
            context.Add(box);
            await context.SaveChangesAsync();
        }

        // The first 'a' or 'b' that has no match of its own is at this position.
        var unmatched = shape is "aba" or "-aa" ? 2 : 1;
        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#634",
#if DEBUG
            $"Expected the entry at {unmatched} to have been removed or matched with a null entry.",
#else
            "An untouched entity has changes.",
#endif
            async () =>
            {
                context.ChangeTracker.DetectChanges();
                Assert.False(context.ChangeTracker.HasChanges(), "An untouched entity has changes.");
                await Check(factory, context, Expected(shape, 1));

                a.Number = 10;
                Assert.True(context.ChangeTracker.HasChanges());
                await context.SaveChangesAsync();
                await Check(factory, context, Expected(shape, 10));

                var last = shape.LastIndexOf('a');
                items.RemoveAt(last);
                await context.SaveChangesAsync();
                await Check(factory, context, Expected(shape.Remove(last, 1), 10));
            });
    }

    // The steps are separated by spaces: rN removes element N, a appends a new element, iN inserts a new element at N, mNM moves element N
    // to M, nN sets element N to null, vN replaces element N with a new instance, cN changes element N, x clears, N sets the collection to
    // null, E sets it to a new empty list, L sets it to a new list with the same elements, b appends the instance that was removed last,
    // tN adds a tag to element N.
    private static IEnumerable<int> Apply(Box box, string steps)
    {
        var removed = new List<Part?>();
        var created = 0;
        var done = 0;
        Part NewPart()
            => CreatePart("new" + ++created, 100 + created, 1);

        foreach (var step in steps.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = box.Parts!;
            var first = step.Length > 1 ? step[1] - '0' : 0;
            switch (step[0])
            {
                case 'r':
                    removed.Add(parts[first]);
                    parts.RemoveAt(first);
                    break;
                case 'a':
                    parts.Add(NewPart());
                    break;
                case 'i':
                    parts.Insert(first, NewPart());
                    break;
                case 'm':
                    var moved = parts[first];
                    parts.RemoveAt(first);
                    parts.Insert(step[2] - '0', moved);
                    break;
                case 'n':
                    removed.Add(parts[first]);
                    parts[first] = null!;
                    break;
                case 'v':
                    removed.Add(parts[first]);
                    parts[first] = NewPart();
                    break;
                case 'c':
                    parts[first].Number += 1000;
                    break;
                case 'x':
                    parts.Clear();
                    break;
                case 'N':
                    box.Parts = null;
                    break;
                case 'E':
                    box.Parts = [];
                    break;
                case 'L':
                    box.Parts = [.. parts];
                    break;
                case 'b':
                    parts.Add(removed[^1]!);
                    removed.RemoveAt(removed.Count - 1);
                    break;
                case 't':
                    parts[first].Tags!.Add(new Tag { Name = "added" + ++created, Value = created });
                    break;
            }

            yield return ++done;
        }
    }

    private static void ApplyAll(Box box, string steps)
    {
        foreach (var _ in Apply(box, steps))
        {
        }
    }

    // Compares the stored JSON with the expected elements without a query, because a query can't read null elements.
    private static async Task CheckColumn(ContextFactory<DbContext> factory, DbContext context, Box expected)
    {
        var json = Assert.Single(await ReadColumn(factory, "Box", "Parts"));
        var stored = json == null ? null : JsonSerializer.Deserialize<List<Part>>(json);
        Assert.True(Dump(expected.Parts) == Dump(stored), $"Stored elements {Numbers(stored)} instead of {Numbers(expected.Parts)}.");
        Assert.Equal(Dump(expected), Dump(Assert.Single(context.ChangeTracker.Entries<Box>()).Entity));

        var entries = DescribeEntries(context);
        Assert.DoesNotContain("Modified", entries);
        Assert.DoesNotContain("modified", entries);
        Assert.DoesNotContain("originally", entries);
        Assert.DoesNotContain("Added", entries);
        Assert.DoesNotContain("Deleted", entries);
        Assert.DoesNotContain("Detached", entries);

        Assert.Equal(0, await context.SaveChangesAsync());
    }

    private static string Numbers(List<Part>? parts)
        => parts == null ? "null" : "[" + string.Join(", ", parts.Select(p => p == null ? "null" : $"{p.Number}/{p.Tags?.Count}")) + "]";

    private static async Task<Box> SeedBox(ContextFactory<DbContext> factory, DbContext context, bool fromQuery)
    {
        if (fromQuery)
        {
            await Insert(factory, CreateBox());
            return await context.Set<Box>().SingleAsync();
        }

        var box = CreateBox();
        context.Add(box);
        await context.SaveChangesAsync();
        return box;
    }

    private static readonly string[] _sequences =
    [
        "r0 a", "r1 i0", "m02 c0", "m20 r0 a", "n0 m01", "n1 r0", "n0 n1 n2", "n1 v1", "n2 r2 a", "r0 b", "r0 r0 b b", "v0 r2 b",
        "x a", "N E a", "E a a m10", "L m02", "i0 i0 r2 r2", "n0 i0 c2", "t0 m02 t2", "r0 i2 m21 n0 a b", "v0 i0", "n2 i0",
        "v1 a r0", "a r0", "i0 r1", "c0 i0 c1", "n0 n1 r2 i1", "n0 n1 n2 a", "n0 n1 n2 x", "n0 x", "n0 r0", "r0 a a", "a r0 a",
        "a v0 i0"
    ];

    // Without the sequences for which only an assert of a debug build fails, and the right elements are saved.
    public static readonly IEnumerable<object[]> SequencesWithDetectChanges = _sequences.Except(["r1 i0"]).Select(s => new object[] { s });

    public static readonly IEnumerable<object[]> SequencesWithSaves =
        _sequences.Except(["n1 r0", "n2 r2 a", "n0 n1 n2 x", "n0 x", "n0 r0"]).Select(s => new object[] { s });

    private static Task RunSequence(Dictionary<string, (string Issue, string Error)> failures, string steps, Func<Task> test)
        => failures.TryGetValue(steps, out var failure)
            ? KnownFailure.Run(
                failure.Issue, failure.Error, async () =>
                {
                    try
                    {
                        await test();
                    }
                    catch (ArgumentOutOfRangeException e) when (e.StackTrace!.Contains("DetectComplexCollectionChanges"))
                    {
                        Assert.Fail(OutOfRange);
                    }
                })
            : test();

    private static string Matched(int ordinal)
        => $"Expected the entry at {ordinal} to have been removed or matched with a null entry.";

    private static string Encountered(int previous, int now)
        => $"Expected the entry that was previously at {previous} to have been encountered at an ordinal before {now}.";

    private static string NullNotAdded(int ordinal)
        => $"Expected null entry at {ordinal} to be added or detached, current state Unchanged.";

    private const string OldValuesIssue = "prolepsis-dotnet/efcore#134, prolepsis-dotnet/efcore#191";
    private const string OrdinalIssue = "prolepsis-dotnet/efcore#138";
    private const string RangeIssue = "prolepsis-dotnet/efcore#139";

    private const string OutOfRange = "DetectChanges of the collection used a position that is out of range.";

#if !DEBUG
    private const string OriginalNotAccessible = "at the original ordinal '0'";
#endif

    // Sequences that fail when DetectChanges runs between the edits. Some of them fail in another way in a release build, where the
    // asserts of a debug build don't run.
    private static readonly Dictionary<string, (string Issue, string Error)> _failuresWithDetectChanges = new()
    {
        ["i0 r1"] = (RangeIssue, OutOfRange),
        ["i0 i0 r2 r2"] = (RangeIssue, OutOfRange),
        ["n0 i0 c2"] = (OldValuesIssue, "Stored elements [1/3, null, 1002/1, 3/2] instead of [101/1, null, 1002/1, 3/2]."),
        ["n0 n1 n2 a"] = (OldValuesIssue, "Stored elements [null, null, null, 1/3] instead of [null, null, null, 101/1]."),
        ["v0 i0"] = (OldValuesIssue, "Stored elements [1/3, 101/1, 2/1, 3/2] instead of [102/1, 101/1, 2/1, 3/2]."),
        // The removed element "a" comes back instead of a new one.
        ["r0 a a"] = (OldValuesIssue, "Stored elements [2/1, 3/2, 1/3, 102/1] instead of [2/1, 3/2, 101/1, 102/1]."),
        ["a r0 a"] = (OldValuesIssue, "Stored elements [2/1, 3/2, 1/3, 102/1] instead of [2/1, 3/2, 101/1, 102/1]."),
        ["a v0 i0"] = (OldValuesIssue, "Stored elements [1/3, 102/1, 2/1, 3/2, 101/1] instead of [103/1, 102/1, 2/1, 3/2, 101/1]."),
#if DEBUG
        ["r0 i2 m21 n0 a b"] = (OrdinalIssue, Encountered(1, 2)),
        ["v1 a r0"] = (OldValuesIssue + ", " + OrdinalIssue, Matched(3)),
        ["n2 i0"] = (OldValuesIssue + ", " + OrdinalIssue, NullNotAdded(3))
#else
        ["r0 i2 m21 n0 a b"] = (OrdinalIssue, OriginalNotAccessible),
        ["v1 a r0"] = (OldValuesIssue + ", " + OrdinalIssue, "Stored elements [2/1, 3/2, 102/1] instead of [101/1, 3/2, 102/1]."),
        ["n2 i0"] = (OldValuesIssue + ", " + OrdinalIssue, OriginalNotAccessible)
#endif
    };

    // Sequences that fail when there is a save after each edit.
    private static readonly Dictionary<string, (string Issue, string Error)> _failuresWithSaves = new()
    {
        ["n0 n1 r2 i1"] = (RangeIssue, OutOfRange),
#if DEBUG
        ["n2 i0"] = (OrdinalIssue, NullNotAdded(3)),
        ["n0 i0 c2"] = (OrdinalIssue, NullNotAdded(1)),
        ["r0 i2 m21 n0 a b"] = (OrdinalIssue, NullNotAdded(0))
#else
        ["n2 i0"] = (OrdinalIssue, OriginalNotAccessible),
        ["n0 i0 c2"] = (OrdinalIssue, OriginalNotAccessible),
        ["r0 i2 m21 n0 a b"] = (OrdinalIssue, OriginalNotAccessible)
#endif
    };

    [Theory, MemberData(nameof(SequencesWithDetectChanges))]
    public virtual async Task Edit_collection_and_detect_changes_after_each_edit(string steps)
    {
        foreach (var fromQuery in new[] { false, true })
        {
            var factory = await InitializeShapes(ConfigureBox);
            await using var context = factory.CreateDbContext();
            await context.Set<Box>().ExecuteDeleteAsync();
            var box = await SeedBox(factory, context, fromQuery);

            await RunSequence(
                _failuresWithDetectChanges, steps, async () =>
                {
                    foreach (var _ in Apply(box, steps))
                    {
                        context.ChangeTracker.DetectChanges();
                    }

                    await context.SaveChangesAsync();

                    var expected = CreateBox();
                    ApplyAll(expected, steps);
                    await CheckColumn(factory, context, expected);
                });
        }
    }

    [Theory, MemberData(nameof(SequencesWithSaves))]
    public virtual async Task Edit_collection_and_save_after_each_edit(string steps)
    {
        var factory = await InitializeShapes(ConfigureBox);
        await using var context = factory.CreateDbContext();
        var box = await SeedBox(factory, context, fromQuery: true);

        await RunSequence(
            _failuresWithSaves, steps, async () =>
            {
                var saved = 0;
                foreach (var done in Apply(box, steps))
                {
                    await context.SaveChangesAsync();

                    var expected = CreateBox();
                    ApplyAll(expected, string.Join(' ', steps.Split(' ').Take(done)));
                    await CheckColumn(factory, context, expected);
                    saved++;
                }

                Assert.Equal(steps.Split(' ').Length, saved);
            });
    }

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual async Task Save_null_elements_with_nested_collections(bool fromQuery)
    {
        var factory = await InitializeShapes(ConfigureBox);
        await using var context = factory.CreateDbContext();
        var box = await SeedBox(factory, context, fromQuery);

        async Task Step(Action<List<Part>> edit, Func<List<Part>?> expected)
        {
            edit(box.Parts!);
            await context.SaveChangesAsync();
            await CheckColumn(factory, context, new Box { Id = 1, Name = "box", Parts = expected() });
        }

        // The element "a" without its first tag.
        static Part A()
        {
            var part = CreatePart("a", 1, 3);
            part.Tags!.RemoveAt(0);
            return part;
        }

        await Step(
            p =>
            {
                var a = p[0];
                a.Tags!.RemoveAt(0);
                p.Clear();
                p.Add(null!);
                p.Add(a);
            },
            () => [null!, A()]);
        await Step(
            p =>
            {
                var y = CreatePart("y", 2);
                y.Tags = [null!, new Tag(), null!];
                p[0] = y;
            },
            () => [new Part { Text = "y", Number = 2, Tags = [null!, new Tag(), null!] }, A()]);
        await Step(
            p => p[0].Tags![1] = null!, () => [new Part { Text = "y", Number = 2, Tags = [null!, null!, null!] }, A()]);
        await Step(
            p => p[0].Tags![0] = new Tag { Value = 9 },
            () => [new Part { Text = "y", Number = 2, Tags = [new Tag { Value = 9 }, null!, null!] }, A()]);
        await Step(
            p => p[0].Tags![2] = new Tag { Name = "last" },
            () => [new Part { Text = "y", Number = 2, Tags = [new Tag { Value = 9 }, null!, new Tag { Name = "last" }] }, A()]);
    }

    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task Query_collection_that_has_a_null_element(bool nested)
    {
        var factory = await InitializeShapes(ConfigureBox);
        var box = CreateBox();
        if (nested)
        {
            box.Parts![0].Tags![1] = null!;
        }
        else
        {
            box.Parts![1] = null!;
        }

        await Insert(factory, box);

        await KnownFailure.Run("dotnet/efcore#39781", "Invalid token type: 'Null'.", () => CheckDatabase(factory, () => new[] { box }));
    }

    // Elements "a" and "c" have three and two tags, so a mix-up of the parents shows in the number of tags.
    [Theory, InlineData(false, false), InlineData(false, true), InlineData(true, false), InlineData(true, true)]
    public virtual Task Move_elements_with_nested_collections_and_change_the_nested_one(bool fromQuery, bool detectBetween)
    {
        static void Move(Box box)
        {
            var first = box.Parts![0];
            box.Parts.RemoveAt(0);
            box.Parts.Add(first);
        }

        static void Change(Box box, int part)
        {
            var tags = box.Parts![part].Tags!;
            tags[^1].Value = 77;
            tags.Insert(0, new Tag { Name = "front", Value = 5 });
        }

        return SaveAndCheck(
            ConfigureBox,
            fromQuery,
            () => [CreateBox()],
            new Step<Box>(
                (c, l) =>
                {
                    Move(l[0]);
                    if (detectBetween)
                    {
                        c.ChangeTracker.DetectChanges();
                    }

                    Change(l[0], 2);
                },
                Expect(
                    e =>
                    {
                        Move(e);
                        Change(e, 2);
                    })),
            new Step<Box>(
                (c, l) =>
                {
                    Move(l[0]);
                    if (detectBetween)
                    {
                        c.ChangeTracker.DetectChanges();
                    }

                    Change(l[0], 1);
                    l[0].Parts![0].Tags!.Clear();
                },
                Expect(
                    e =>
                    {
                        Move(e);
                        Change(e, 2);
                        Move(e);
                        Change(e, 1);
                        e.Parts![0].Tags!.Clear();
                    })));
    }

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Set_optional_nested_part_of_an_element(bool fromQuery)
    {
        static Tag Tag(int value)
            => new() { Name = "nested", Value = value };

        return SaveAndCheck(
            ConfigureBox,
            fromQuery,
            () => [CreateBox()],
            new Step<Box>((_, l) => l[0].Parts![1].Tag = Tag(0), Expect(e => e.Parts![1].Tag = Tag(0))),
            new Step<Box>(
                (_, l) => l[0].Parts![1].Tag!.Name = null,
                Expect(e => e.Parts![1].Tag = new Tag { Value = 0 })),
            new Step<Box>((_, l) => l[0].Parts![1].Tag = null, Expect(_ => { })),
            new Step<Box>(
                (_, l) =>
                {
                    l[0].Parts![2].Tag = Tag(3);
                    l[0].Parts!.RemoveAt(0);
                },
                Expect(
                    e =>
                    {
                        e.Parts![2].Tag = Tag(3);
                        e.Parts.RemoveAt(0);
                    })));
    }

    public static readonly IEnumerable<object[]> MetaValues
        = new[] { "null", "noTags", "empty", "one", "inner", "innerOne" }.Select(v => new object[] { v });

    private static Meta? CreateMeta(string value)
        => value switch
        {
            "null" => null,
            "noTags" => new Meta(),
            "empty" => new Meta { Tags = [] },
            "one" => new Meta { Tags = [new Tag { Name = "t", Value = 1 }] },
            "inner" => new Meta { Inner = new Inner() },
            _ => new Meta { Inner = new Inner { Tags = [new Tag { Name = "i", Value = 2 }] } }
        };

    private static void ConfigureShell(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Shell>(b =>
        {
            b.Property(e => e.Id).ValueGeneratedNever();
            b.ComplexProperty(
                e => e.Meta, c =>
                {
                    c.ToJson();
                    c.ComplexCollection(m => m.Tags);
                    c.ComplexProperty(m => m.Inner, i => i.ComplexCollection(n => n.Tags));
                });
            b.ComplexCollection(
                e => e.Items, c =>
                {
                    c.ToJson();
                    c.ComplexProperty(
                        m => m.Meta, m =>
                        {
                            m.ComplexCollection(n => n.Tags);
                            m.ComplexProperty(n => n.Inner, i => i.ComplexCollection(n => n.Tags));
                        });
                });
        });

    // The complex type has no scalar property of its own, only nested parts.
    [Theory, MemberData(nameof(MetaValues))]
    public virtual async Task Change_complex_type_that_has_only_nested_parts(string from)
    {
        var factory = await InitializeShapes(ConfigureShell);
        var failures = new List<string>();
        foreach (var inElement in new[] { false, true })
        {
            foreach (var to in MetaValues.Select(v => (string)v[0]))
            {
                await using (var context = factory.CreateDbContext())
                {
                    await context.Set<Shell>().ExecuteDeleteAsync();
                    context.Add(CreateShell(from));
                    await context.SaveChangesAsync();
                }

                await using (var context = factory.CreateDbContext())
                {
                    var shell = await context.Set<Shell>().SingleAsync();
                    if (inElement)
                    {
                        shell.Items![0].Meta = CreateMeta(to);
                    }
                    else
                    {
                        shell.Meta = CreateMeta(to);
                    }

                    await context.SaveChangesAsync();
                    Assert.Equal(0, await context.SaveChangesAsync());
                }

                await using (var context = factory.CreateDbContext())
                {
                    var expected = CreateShell(from);
                    if (inElement)
                    {
                        expected.Items![0].Meta = CreateMeta(to);
                    }
                    else
                    {
                        expected.Meta = CreateMeta(to);
                    }

                    if (Dump(expected) != Dump(await context.Set<Shell>().SingleAsync()))
                    {
                        failures.Add($"{(inElement ? "element" : "property")} to {to}");
                    }
                }
            }
        }

        Shell CreateShell(string value)
            => new()
            {
                Id = 1,
                Meta = CreateMeta(value),
                Items = [new Item { Name = "i", Meta = CreateMeta(value) }]
            };

        // Nothing is marked as modified when a property goes between null and a value without tags.
        var expectedFailures = from switch
        {
            "null" => "property to noTags; property to inner",
            "noTags" => "property to null; property to inner",
            "inner" => "property to null; property to noTags",
            _ => null
        };

        var message = "Not saved: " + string.Join("; ", failures) + ".";
        if (expectedFailures == null)
        {
            Assert.True(failures.Count == 0, message);
        }
        else
        {
            KnownFailure.Run(
                "prolepsis-dotnet/efcore#504", $"Not saved: {expectedFailures}.", () => Assert.True(failures.Count == 0, message));
        }
    }

    [Theory, InlineData("c0"), InlineData("t0"), InlineData("r0"), InlineData("a"), InlineData("m02"), InlineData("n1"),
     InlineData("v1"), InlineData("i0"), InlineData("x"), InlineData("N"), InlineData("m20 c0"), InlineData("r1 a c2")]
    public virtual async Task Reject_changes_to_collection(string steps)
    {
        var factory = await InitializeShapes(ConfigureBox);
        await using var context = factory.CreateDbContext();
        var box = await SeedBox(factory, context, fromQuery: true);

        ApplyAll(box, steps);

        // Rejecting a null element or an element that was inserted at the front fails.
        var failure = steps switch
        {
            "n1" => "'Box.Parts[1]' that contains a 'null' value.",
#if DEBUG
            "i0" => "ComplexEntry at OriginalOrdinal 0 does not match the provided entry for property Parts.",
#else
            "i0" => "The rejected change is still there: [101/1, 2/1, 3/2].",
#endif
            // The later change isn't saved.
            _ => "Stored elements [1/3, 2/1, 3/2] instead of [1/3, 2/1, 10/2]."
        };

        await KnownFailure.Run(
            steps switch
            {
                "n1" => "prolepsis-dotnet/efcore#529",
                "i0" => "prolepsis-dotnet/efcore#194",
                _ => "prolepsis-dotnet/efcore#190"
            },
            failure, async () =>
            {
                context.Entry(box).State = EntityState.Unchanged;

                Assert.True(Dump(CreateBox()) == Dump(box), $"The rejected change is still there: {Numbers(box.Parts)}.");
                await CheckColumn(factory, context, CreateBox());
                Assert.False(context.ChangeTracker.HasChanges());

                box.Parts![2].Number += 7;
                await context.SaveChangesAsync();

                var expected = CreateBox();
                expected.Parts![2].Number += 7;
                await CheckColumn(factory, context, expected);
            });
    }

    // Rejecting the changes of one entity must not stop later changes of other entities from being saved.
    [Theory, InlineData("Unchanged"), InlineData("Reload")]
    public virtual async Task Change_another_entity_after_rejecting_collection_change(string how)
    {
        var factory = await InitializeShapes(ConfigureBox);
        var second = CreateBox();
        second.Id = 2;
        await Insert(factory, CreateBox(), second);

        await using var context = factory.CreateDbContext();
        var boxes = await Load<Box>(context);
        boxes[0].Parts!.RemoveAt(0);
        context.ChangeTracker.DetectChanges();

        if (how == "Unchanged")
        {
            context.Entry(boxes[0]).State = EntityState.Unchanged;
        }
        else
        {
            await context.Entry(boxes[0]).ReloadAsync();
        }

        boxes[1].Name = "changed";

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#190", "HasChanges is False, 0 saved, the name is 'box'.", async () =>
            {
                var hasChanges = context.ChangeTracker.HasChanges();
                var saved = await context.SaveChangesAsync();

                await using var freshContext = factory.CreateDbContext();
                var name = (await freshContext.Set<Box>().SingleAsync(e => e.Id == 2)).Name;
                Assert.True(
                    hasChanges && saved == 1 && name == "changed",
                    $"HasChanges is {hasChanges}, {saved} saved, the name is '{name}'.");
            });
    }

    private static void ChangeInDatabase(Box box, string databaseChange)
    {
        switch (databaseChange)
        {
            case "longer":
                box.Parts!.Add(CreatePart("d", 4, 2));
                box.Parts.Insert(0, CreatePart("e", 5));
                break;
            case "shorter":
                box.Parts!.RemoveRange(0, 2);
                break;
            case "null":
                box.Parts = null;
                break;
            case "empty":
                box.Parts = [];
                break;
            case "nested":
                box.Parts![0].Tags!.Clear();
                box.Parts[1].Tags!.Add(new Tag { Name = "db", Value = 9 });
                box.Parts[2].Tag = new Tag { Name = "db" };
                break;
            case "optional":
                box.Optional = CreatePart("o", 8, 2);
                break;
        }
    }

    private static string Describe(Box box)
        => $"parts {Numbers(box.Parts)}, optional {(box.Optional == null ? "null" : $"{box.Optional.Number}/{box.Optional.Tags?.Count}")}";

    private async Task<(DbContext, Box, Box)> ChangeBoxInAnotherContext(string databaseChange)
    {
        var factory = await InitializeShapes(ConfigureBox);
        await Insert(factory, CreateBox());
        var context = factory.CreateDbContext();
        var box = await context.Set<Box>().SingleAsync();

        await using (var other = factory.CreateDbContext())
        {
            ChangeInDatabase(await other.Set<Box>().SingleAsync(), databaseChange);
            await other.SaveChangesAsync();
        }

        var expected = CreateBox();
        ChangeInDatabase(expected, databaseChange);

        return (context, box, expected);
    }

    // "null" passes although the collection is never read: the values that are read have no collection in any case, so right and
    // wrong look the same. This is also so for the same case of Reload_entity_with_complex_collection.
    [Theory, InlineData("longer"), InlineData("shorter"), InlineData("null"), InlineData("empty"), InlineData("nested"),
     InlineData("optional")]
    public virtual async Task Get_database_values_of_entity_with_complex_collection(string databaseChange)
    {
        var (context, box, expected) = await ChangeBoxInAnotherContext(databaseChange);
        await using var _ = context;

        var values = await context.Entry(box).GetDatabaseValuesAsync();
        var read = (Box)values!.ToObject();

        await RunForDatabaseValues(
            databaseChange, () =>
            {
                Assert.True(Dump(expected) == Dump(read), $"Read {Describe(read)} instead of {Describe(expected)}.");
                return Task.CompletedTask;
            });
    }

    [Theory, InlineData("longer"), InlineData("shorter"), InlineData("null"), InlineData("empty"), InlineData("nested"),
     InlineData("optional")]
    public virtual async Task Reload_entity_with_complex_collection(string databaseChange)
    {
        var (context, box, expected) = await ChangeBoxInAnotherContext(databaseChange);
        await using var _ = context;

        await RunForDatabaseValues(
            databaseChange, async () =>
            {
                try
                {
                    await context.Entry(box).ReloadAsync();
                }
                catch (NullReferenceException)
                {
                    Assert.Fail("Reload threw NullReferenceException.");
                }

                Assert.True(Dump(expected) == Dump(box), $"Read {Describe(box)} instead of {Describe(expected)}.");
                Assert.Equal(EntityState.Unchanged, context.Entry(box).State);
                Assert.Equal(0, await context.SaveChangesAsync());
            }, reload: true);
    }

    // Complex collections are missing in the values that are read from the database.
    private static Task RunForDatabaseValues(string databaseChange, Func<Task> test, bool reload = false)
        => databaseChange switch
        {
            "longer" => KnownFailure.Run(
                "dotnet/efcore#38938", "Read parts null, optional null instead of parts [5/0, 1/3, 2/1, 3/2, 4/2]", test),
            "shorter" => KnownFailure.Run(
                "dotnet/efcore#38938", "Read parts null, optional null instead of parts [3/2], optional null.", test),
            "empty" => KnownFailure.Run(
                "dotnet/efcore#38938", "Read parts null, optional null instead of parts [], optional null.", test),
            "nested" => KnownFailure.Run(
                "dotnet/efcore#38938", "Read parts null, optional null instead of parts [1/0, 2/2, 3/2]", test),
            "optional" => KnownFailure.Run(
                reload ? "dotnet/efcore#38938, dotnet/efcore#39991" : "dotnet/efcore#38938, prolepsis-dotnet/efcore#244",
                reload
                    ? "Reload threw NullReferenceException."
                    : "Read parts null, optional null instead of parts [1/3, 2/1, 3/2], optional 8/2.",
                test),
            _ => test()
        };

    [Theory, InlineData("values"), InlineData("nulls"), InlineData("empty")]
    public virtual async Task Replace_entity_with_new_entity_that_has_the_same_key(string content)
    {
        Box CreateReplacement()
            => content switch
            {
                "values" => new Box { Id = 1, Optional = CreatePart("o", 1, 2), Parts = [CreatePart("n", 9)] },
                "nulls" => new Box { Id = 1 },
                _ => new Box { Id = 1, Optional = new Part { Tags = [] }, Parts = [] }
            };

        var factory = await InitializeShapes(ConfigureBox);
        await using var context = factory.CreateDbContext();
        var box = await SeedBox(factory, context, fromQuery: true);

        context.Remove(box);
        var replacement = CreateReplacement();
        context.Add(replacement);
        await context.SaveChangesAsync();

        await Check(factory, context, () => new[] { CreateReplacement() });
    }

    [Theory, InlineData("one"), InlineData("empty"), InlineData("null"), InlineData("nested"), InlineData("optional")]
    public virtual async Task Update_detached_entity_with_complex_parts(string content)
    {
        Box CreateDetached()
            => content switch
            {
                "one" => new Box { Id = 1, Name = "box", Parts = [CreatePart("z", 26)] },
                "empty" => new Box { Id = 1, Name = "box", Parts = [] },
                "null" => new Box { Id = 1 },
                "nested" => new Box { Id = 1, Name = "box", Parts = [CreatePart("z", 26, 4), new Part()] },
                _ => new Box { Id = 1, Name = "box", Optional = CreatePart("o", 3, 1), Parts = CreateBox().Parts }
            };

        var factory = await InitializeShapes(ConfigureBox);
        await Insert(factory, CreateBox());

        await using var context = factory.CreateDbContext();
        var box = CreateDetached();
        context.Update(box);
        await context.SaveChangesAsync();
        await CheckDatabase(factory, () => new[] { CreateDetached() });
        Assert.Equal(EntityState.Unchanged, context.Entry(box).State);

        KnownFailure.Run(
            "prolepsis-dotnet/efcore#190", "HasChanges is true after SaveChanges.",
            () => Assert.False(context.ChangeTracker.HasChanges(), "HasChanges is true after SaveChanges."));

        box.Parts ??= [];
        box.Parts.Add(CreatePart("y", 25));
        await context.SaveChangesAsync();

        var changed = CreateDetached();
        changed.Parts ??= [];
        changed.Parts.Add(CreatePart("y", 25));
        await CheckDatabase(factory, () => new[] { changed });
        Assert.Equal(EntityState.Unchanged, context.Entry(box).State);
        Assert.Equal(0, await context.SaveChangesAsync());
    }

    // A property that can't be set before the entity is saved, in the elements of a collection.
    [Theory, InlineData(0, 0), InlineData(0, 5), InlineData(5, 0), InlineData(5, 5)]
    public virtual async Task Property_of_element_that_cannot_be_saved_on_add(int first, int second)
    {
        var factory = await InitializeShapes(
            mb =>
            {
                ConfigureBox(mb);
                mb.Entity<Box>().ComplexCollection(e => e.Parts)
                    .Property(p => p.Number).Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Throw);
            });

        await using var context = factory.CreateDbContext();
        context.Add(new Box { Id = 1, Parts = [CreatePart("a", first), CreatePart("b", second)] });

        // The sentinel check reads the property of an element without the position of the element.
        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#505", "The sentinel check of an element failed.", async () =>
            {
                Exception? exception = null;
                try
                {
                    await context.SaveChangesAsync();
                }
                catch (InvalidOperationException e)
                {
                    exception = e;
                }
                catch (ArgumentOutOfRangeException e) when (e.StackTrace!.Contains("HasSentinelValue"))
                {
                    Assert.Fail("The sentinel check of an element failed.");
                }

                if (first == 0 && second == 0)
                {
                    Assert.Null(exception);
                    await CheckDatabase(factory, () => new[] { new Box { Id = 1, Parts = [CreatePart("a", 0), CreatePart("b", 0)] } });
                }
                else
                {
                    Assert.Equal(CoreStrings.PropertyReadOnlyBeforeSave(nameof(Part.Number), "Box.Parts#Part"), exception?.Message);
                }
            });
    }

    [Theory, InlineData(EntityState.Unchanged), InlineData(EntityState.Modified)]
    public virtual async Task Change_state_of_deleted_entity_with_collection_and_save_changes(EntityState state)
    {
        var factory = await InitializeShapes(ConfigureBox);
        await using var context = factory.CreateDbContext();
        var box = await SeedBox(factory, context, fromQuery: true);

        context.Remove(box);
        context.Entry(box).State = state;
        await context.SaveChangesAsync();
        await CheckColumn(factory, context, CreateBox());

        box.Parts![1].Number = 22;
        box.Parts.RemoveAt(0);
        await context.SaveChangesAsync();

        var expected = CreateBox();
        expected.Parts![1].Number = 22;
        expected.Parts.RemoveAt(0);

        await CheckColumn(factory, context, expected);
    }

    // Complex types in JSON on an entity that shares the table of its principal.
    [Fact]
    public virtual Task Change_complex_JSON_on_a_dependent_in_the_same_table()
    {
        static Wrapper CreateWrapper(Action<Wrapper>? change = null)
        {
            var wrapper = new Wrapper
            {
                Id = 1,
                Name = "w",
                Inside = new Inside { Id = 1, Number = 1, Part = CreatePart("p", 1, 1), Parts = [CreatePart("a", 1)] }
            };
            change?.Invoke(wrapper);
            return wrapper;
        }

        var changes = new Action<Wrapper>[]
        {
            w => w.Inside!.Parts!.Add(CreatePart("b", 2, 2)),
            w => w.Inside!.Part!.Number = 10,
            w => (w.Name, w.Inside!.Parts![0].Text) = ("v", null),
            w => w.Inside!.Part = null,
            w => w.Inside!.Parts = [],
            w => w.Inside = null,
            w => w.Inside = new Inside { Id = 1, Number = 0, Parts = null }
        };

        return SaveAndCheck(
            mb =>
            {
                mb.Entity<Wrapper>(
                    b =>
                    {
                        b.ToTable("Wrappers");
                        b.Property(e => e.Id).ValueGeneratedNever();
                        b.HasOne(e => e.Inside).WithOne().HasForeignKey<Inside>(e => e.Id);
                    });
                mb.Entity<Inside>(
                    b =>
                    {
                        b.ToTable("Wrappers");
                        b.ComplexProperty(e => e.Part, c => c.ToJson());
                        b.ComplexCollection(e => e.Parts, c => c.ToJson());
                    });
            },
            fromQuery: true,
            () => [CreateWrapper()],
            q => q.Include(e => e.Inside),
            changes.Select(
                (change, i) => new Step<Wrapper>(
                    (_, l) => change(l[0]),
                    () => [CreateWrapper(w => Array.ForEach(changes[..(i + 1)], c => c(w)))])).ToArray());
    }

    // Names of JSON properties that need quoting or escaping, on a complex property, its nested one and a collection.
    [Theory, InlineData("with space"), InlineData("with.dot"), InlineData("a[0]"), InlineData("it's"), InlineData("\"q\""),
     InlineData("back\\slash"), InlineData("\u00e9\u6d4b"), InlineData("0"), InlineData("$")]
    public virtual async Task JSON_names_of_complex_members_with_special_characters(string name)
    {
        void Configure(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Box>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.ComplexProperty(
                        e => e.Optional, c =>
                        {
                            c.ToJson();
                            c.Property(p => p.Text).HasJsonPropertyName(name);
                            c.ComplexProperty(p => p.Tag, t => t.HasJsonPropertyName(name + "1"));
                            c.ComplexCollection(p => p.Tags, t => t.HasJsonPropertyName(name + "2"));
                        });
                    b.ComplexCollection(
                        e => e.Parts, c =>
                        {
                            c.ToJson();
                            c.Property(p => p.Text).HasJsonPropertyName(name);
                            c.ComplexProperty(p => p.Tag, t => t.HasJsonPropertyName(name + "1"));
                            c.ComplexCollection(p => p.Tags, t => t.HasJsonPropertyName(name + "2"));
                        });
                });

        // Reading could make the same mistake as writing, so the names are also read from the stored documents.
        var factory = await InitializeShapes(Configure);
        var box = CreateBox();
        box.Optional = CreatePart("o", 1, 2);
        await Insert(factory, box);

        using (var optional = JsonDocument.Parse(Assert.Single(await ReadColumn(factory, "Box", "Optional"))!))
        {
            CheckNames(optional.RootElement);
        }

        using (var parts = JsonDocument.Parse(Assert.Single(await ReadColumn(factory, "Box", "Parts"))!))
        {
            CheckNames(parts.RootElement[0]);
        }

        void CheckNames(JsonElement element)
            => Assert.All(
                new[] { name, name + "1", name + "2" },
                n => Assert.True(element.TryGetProperty(n, out _), $"No property '{n}' in {element}."));

        await SaveAndCheck(
            Configure,
            fromQuery: true,
            () => [CreateBox()],
            new Step<Box>((_, l) => l[0].Optional = CreatePart("o", 1, 2), Expect(e => e.Optional = CreatePart("o", 1, 2))),
            new Step<Box>(
                (_, l) => (l[0].Optional!.Text, l[0].Parts![1].Text) = (name, name),
                Expect(e =>
                {
                    e.Optional = CreatePart("o", 1, 2);
                    (e.Optional.Text, e.Parts![1].Text) = (name, name);
                })),
            new Step<Box>(
                (_, l) => (l[0].Optional!.Tag, l[0].Parts![0].Tags![0].Value) = (new Tag { Name = name }, 9),
                Expect(e =>
                {
                    e.Optional = CreatePart("o", 1, 2);
                    (e.Optional.Text, e.Parts![1].Text) = (name, name);
                    (e.Optional.Tag, e.Parts[0].Tags![0].Value) = (new Tag { Name = name }, 9);
                })));
    }

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual async Task Replace_complex_JSON_parts_with_equal_instances(bool fromQuery)
    {
        Box CreateFull()
        {
            var box = CreateBox();
            box.Optional = CreatePart("o", 1, 2);
            box.Parts!.Add(null!);
            return box;
        }

        var factory = await InitializeShapes(ConfigureBox);
        await using var context = factory.CreateDbContext();
        Box tracked;
        if (fromQuery)
        {
            // A query can't read a null element.
            tracked = CreateFull();
            tracked.Parts!.RemoveAt(3);
            await Insert(factory, tracked);
            tracked = await context.Set<Box>().SingleAsync();
        }
        else
        {
            tracked = CreateFull();
            context.Add(tracked);
            await context.SaveChangesAsync();
        }

        var replacement = CreateFull();
        if (fromQuery)
        {
            replacement.Parts!.RemoveAt(3);
        }

        tracked.Optional = replacement.Optional;
        tracked.Parts = replacement.Parts;
        context.ChangeTracker.DetectChanges();
        await context.SaveChangesAsync();

        // Built apart from the tracked instances.
        Box CreateExpected()
        {
            var box = CreateFull();
            if (fromQuery)
            {
                box.Parts!.RemoveAt(3);
            }

            return box;
        }

        await CheckStored(CreateExpected());
        Assert.Equal(Dump(CreateExpected()), Dump(tracked));
        Assert.Equal(0, await context.SaveChangesAsync());

        // A later change to the new instances is saved.
        replacement.Parts![1].Number = 22;
        replacement.Optional!.Tags![0].Value = 33;
        await context.SaveChangesAsync();

        var changed = CreateExpected();
        changed.Parts![1].Number = 22;
        changed.Optional!.Tags![0].Value = 33;
        await CheckStored(changed);

        async Task CheckStored(Box expected)
        {
            var parts = Assert.Single(await ReadColumn(factory, "Box", "Parts"));
            Assert.Equal(Dump(expected.Parts), Dump(JsonSerializer.Deserialize<List<Part>>(parts!)));
            var optional = Assert.Single(await ReadColumn(factory, "Box", "Optional"));
            Assert.Equal(Dump(expected.Optional), Dump(JsonSerializer.Deserialize<Part>(optional!)));
        }
    }

    // Only the name of the entity changes, so the JSON that another context has written stays.
    [Theory, InlineData("empty"), InlineData("null"), InlineData("values")]
    public virtual async Task Change_another_property_while_another_context_changes_the_complex_JSON(string before)
    {
        Box CreateBefore()
            => before switch
            {
                "empty" => new Box { Id = 1, Optional = new Part { Tags = [] }, Parts = [] },
                "null" => new Box { Id = 1 },
                _ => CreateBox()
            };

        var factory = await InitializeShapes(ConfigureBox);
        await Insert(factory, CreateBefore());

        await using var context = factory.CreateDbContext();
        var box = await context.Set<Box>().SingleAsync();

        await using (var other = factory.CreateDbContext())
        {
            var theirs = await other.Set<Box>().SingleAsync();
            theirs.Parts = [CreatePart("theirs", 1)];
            theirs.Optional = CreatePart("theirs", 2);
            await other.SaveChangesAsync();
        }

        box.Name = "mine";
        await context.SaveChangesAsync();

        var expected = CreateBefore();
        expected.Name = "mine";
        expected.Parts = [CreatePart("theirs", 1)];
        expected.Optional = CreatePart("theirs", 2);
        await CheckDatabase(factory, () => new[] { expected });
    }

    [Fact]
    public virtual async Task Complex_properties_of_a_collection_element_do_not_contain_collections()
    {
        var factory = await InitializeShapes(ConfigureBox);
        await using var context = factory.CreateDbContext();
        var box = CreateBox();
        context.Add(box);
        await context.SaveChangesAsync();

        var element = context.Entry(box).ComplexCollection(e => e.Parts)[0];

        KnownFailure.Run(
            "prolepsis-dotnet/efcore#503", "The property 'Box.Parts#Part.Tags' is being accessed using the 'ComplexProperty' method", () =>
            {
                Assert.Equal(["Tag"], element.ComplexProperties.Select(p => p.Metadata.Name));
                Assert.Equal(["Tags"], element.ComplexCollections.Select(p => p.Metadata.Name));
            });
    }

    public class Shell
    {
        public int Id { get; set; }
        public Meta? Meta { get; set; }
        public List<Item>? Items { get; set; }
    }

    public class Item
    {
        public string? Name { get; set; }
        public Meta? Meta { get; set; }
    }

    public class Meta
    {
        public List<Tag>? Tags { get; set; }
        public Inner? Inner { get; set; }
    }

    public class Inner
    {
        public List<Tag>? Tags { get; set; }
    }

    public class Wrapper
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public Inside? Inside { get; set; }
    }

    public class Inside
    {
        public int Id { get; set; }
        public int Number { get; set; }
        public Part? Part { get; set; }
        public List<Part>? Parts { get; set; }
    }

    public class Box
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public Part? Optional { get; set; }
        public List<Part>? Parts { get; set; }
    }

    public class Part
    {
        public string? Text { get; set; }
        public int Number { get; set; }
        public Tag? Tag { get; set; }
        public List<Tag>? Tags { get; set; }
    }

    public class Tag
    {
        public string? Name { get; set; }
        public int Value { get; set; }
    }
}
