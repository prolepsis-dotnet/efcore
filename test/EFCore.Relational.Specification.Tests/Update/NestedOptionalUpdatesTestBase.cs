// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.ComponentModel.DataAnnotations.Schema;

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Three levels of optional complex values, <c>Outer? { Middle? { Inner? } }</c>, that become null and stop being null, at every
///     level. The tests take every pair (or triple) of shapes, in each kind of mapping, and on each way to set the value.
/// </summary>
public abstract class NestedOptionalUpdatesTestBase(NonSharedFixture fixture) : ShapesUpdatesTestBase(fixture)
{
    // "none": null. "o", "om" and "omi": the levels that there are. The rest have all levels, except "o default", which
    // differs from null only because it is there.
    protected static readonly string[] Shapes = ["none", "o", "o default", "om", "omi", "omi default", "omi other"];

    protected static readonly string[] Mappings = ["columns", "json", "owned", "derived", "element", "nested part", "struct", "struct json"];

    private static readonly (string From, string To)[] AllPairs =
        (from first in Shapes from second in Shapes where first != second select (first, second)).ToArray();

    /// <summary>
    ///     The pairs of shapes. A provider with slow round trips can take fewer of them. A case with a known failure mark has all pairs.
    /// </summary>
    protected virtual IEnumerable<(string From, string To)> Pairs
        => AllPairs;

    public static readonly IEnumerable<object[]> HowData =
        (from mapping in Mappings
         from how in new[]
         {
             "new instances", "in place", "entries", "entries without detection", "entry without detection", "instance", "dictionary",
             "other entry", "clone", "update", "attach"
         }
         where !mapping.StartsWith("struct", StringComparison.Ordinal)
             || how is not "in place" and not "entries" and not "entries without detection" and not "attach"
         // These differ from the columns of the entity only in how the values are found
         where mapping is not "derived" and not "nested part" || how is "in place" or "instance" or "clone" or "update"
         select new object[] { mapping, how }).ToList();

    // From each shape to each other one, and back again in the same context
    [Theory, MemberData(nameof(HowData))]
    public virtual async Task Change_from_every_shape_to_every_other_one_and_back(string mapping, string how)
        => await ForEachPair(
            mapping, how, async (factory, from, to) =>
            {
                await using var context = factory.CreateDbContext();
                IHolder holder;
                if (how == "update")
                {
                    holder = CreateHolder(mapping, to);
                    context.Update(holder);
                }
                else if (how == "attach")
                {
                    holder = CreateHolder(mapping, from);
                    context.Attach(holder);
                    SetInPlace(holder, to);
                }
                else
                {
                    holder = await LoadHolder(context, mapping);
                    Set(context, mapping, holder, to, how);
                }

                var isDetecting = !how.EndsWith("without detection", StringComparison.Ordinal);
                context.ChangeTracker.AutoDetectChangesEnabled = isDetecting;
                await context.SaveChangesAsync();
                context.ChangeTracker.AutoDetectChangesEnabled = true;
                await CheckHolder(factory, context, mapping, to);

                Set(context, mapping, holder, from, how is "update" ? "new instances" : how is "attach" ? "in place" : how);
                context.ChangeTracker.AutoDetectChangesEnabled = isDetecting;
                context.SaveChanges();
                context.ChangeTracker.AutoDetectChangesEnabled = true;
                await CheckHolder(factory, context, mapping, from);
            });

    public static readonly IEnumerable<object[]> TwiceData =
    [
        ["columns", "loaded"], ["json", "loaded"], ["element", "loaded"], ["struct", "loaded"], ["columns", "added"], ["json", "attached"]
    ];

    /// <summary>
    ///     The last shapes of the triples. A provider with slow round trips can take fewer of them.
    /// </summary>
    protected virtual IEnumerable<string> LastShapes
        => Shapes;

    // The first change is detected, and the value is changed again before the save. "Again" can be back to where it was.
    [Theory, MemberData(nameof(TwiceData))]
    public virtual async Task Change_that_was_detected_is_changed_again_before_the_save(string mapping, string first)
        => await ForEachPair(
            mapping, first, async (factory, from, between) =>
            {
                foreach (var to in LastShapes)
                {
                    if (first == "added")
                    {
                        await DeleteAll(factory, mapping);
                    }

                    await using var context = factory.CreateDbContext();
                    IHolder holder;
                    if (first == "loaded")
                    {
                        holder = await LoadHolder(context, mapping);
                    }
                    else
                    {
                        holder = CreateHolder(mapping, from);
                        _ = first == "added" ? context.Add(holder) : context.Attach(holder);
                    }

                    SetInPlace(holder, between);
                    context.ChangeTracker.DetectChanges();
                    SetInPlace(holder, to);
                    context.ChangeTracker.DetectChanges();
                    await context.SaveChangesAsync();
                    try
                    {
                        await CheckHolder(factory, context, mapping, to);
                    }
                    catch (Exception e)
                    {
                        throw new InvalidOperationException($"then {to}: {FirstLines(e)}", e);
                    }

                    await Reset(factory, mapping, from);
                }
            });

    public static readonly IEnumerable<object[]> UndoData =
        (from mapping in Mappings
         from undo in new[] { "Unchanged", "IsModified", "SetValues", "SetValues clone", "Reload", "set original value" }
         // An element of a collection and a part of a part have no entry of their own to set
         where undo is not "IsModified" and not "set original value" || mapping is "columns" or "json" or "derived" or "owned" or "struct"
         select new object[] { mapping, undo }).ToList();

    // The change is detected and taken back. Then there's nothing to save, and a later change is saved.
    [Theory, MemberData(nameof(UndoData))]
    public virtual async Task Change_is_taken_back_and_another_one_is_saved(string mapping, string undo)
        => await ForEachPair(
            mapping, undo, async (factory, from, to) =>
            {
                await using var context = factory.CreateDbContext();
                var holder = await LoadHolder(context, mapping);
                SetInPlace(holder, to);
                context.ChangeTracker.DetectChanges();
                Assert.True(context.ChangeTracker.HasChanges(), "not detected");

                var entry = EntryWithValue(context, mapping, holder);
                switch (undo)
                {
                    case "Unchanged":
                        entry.State = EntityState.Unchanged;
                        break;
                    case "IsModified":
                        entry.ComplexProperty("Value").IsModified = false;
                        break;
                    case "SetValues":
                        entry.CurrentValues.SetValues(entry.OriginalValues);
                        break;
                    case "SetValues clone":
                        entry.CurrentValues.SetValues(entry.OriginalValues.Clone());
                        break;
                    case "set original value":
                        SetInPlace(holder, from);
                        entry.State = EntityState.Unchanged;
                        break;
                    default:
                        await entry.ReloadAsync();
                        break;
                }

                Assert.True(
                    Dump(CreateValue(mapping, from)) == Dump(holder.Value), $"After taking it back: {Dump(holder.Value)}");
                if (!undo.StartsWith("SetValues", StringComparison.Ordinal))
                {
                    // SetValues sets the values, and the property stays marked as modified
                    Assert.False(context.ChangeTracker.HasChanges(), "still changes");
                }

                await context.SaveChangesAsync();
                await CheckHolder(factory, context, mapping, from);

                SetInPlace(holder, to);
                var written = await context.SaveChangesAsync();
                Assert.True(written == 1, $"The later change wrote {written} rows.");
                await CheckHolder(factory, context, mapping, to);
            });

    public static readonly IEnumerable<object[]> StateData =
        (from mapping in Mappings.Except(["derived", "nested part"])
         from path in new[]
         {
             "Deleted, Modified", "Deleted, Unchanged, Modified", "Detached, Modified", "Modified, Modified", "Added, Modified",
             "accept later", "accept before"
         }
         select new object[] { mapping, path }).ToList();

    // The state of the entity is changed around the change of the value. At the end the whole entity is saved with the new value.
    [Theory, MemberData(nameof(StateData))]
    public virtual async Task Changed_value_is_saved_after_other_changes_of_the_state(string mapping, string path)
        => await ForEachPair(
            mapping, path, async (factory, from, to) =>
            {
                await using var context = factory.CreateDbContext();
                var holder = await LoadHolder(context, mapping);

                switch (path)
                {
                    case "accept later":
                        SetInPlace(holder, to);
                        await context.SaveChangesAsync(acceptAllChangesOnSuccess: false);
                        context.ChangeTracker.AcceptAllChanges();
                        break;
                    case "accept before":
                        // The first change counts as saved, so only the second one is saved
                        holder.Name = "accepted";
                        context.ChangeTracker.DetectChanges();
                        context.ChangeTracker.AcceptAllChanges();
                        holder.Name = "name";
                        SetInPlace(holder, to);
                        await context.SaveChangesAsync();
                        break;
                    default:
                        SetInPlace(holder, to);
                        context.ChangeTracker.DetectChanges();
                        var entries = context.ChangeTracker.Entries().ToList();
                        foreach (var state in path.Split(", ").Select(Enum.Parse<EntityState>))
                        {
                            foreach (var entry in entries)
                            {
                                entry.State = state;
                                if (state == EntityState.Unchanged)
                                {
                                    // Whatever Unchanged did with the values, the new ones are set again
                                    SetInPlace(holder, to);
                                }
                            }
                        }

                        try
                        {
                            await context.SaveChangesAsync();
                        }
                        catch (Exception e) when (mapping == "element"
                                                  && path == "Added, Modified"
                                                  && e.StackTrace!.Contains("DetectComplexCollectionChanges"))
                        {
                            Assert.Fail("An added entity can't be set to Modified.");
                        }

                        break;
                }

                await CheckHolder(factory, context, mapping, to);
                SetInPlace(holder, from);
                await context.SaveChangesAsync();
                await CheckHolder(factory, context, mapping, from);
            });

    public static readonly IEnumerable<object[]> LooseHowData = [["new instances"], ["entries"], ["instance"], ["dictionary"], ["clone"]];

    // Values where every property is optional, so that only the document says whether the value is there.
    [Theory, MemberData(nameof(LooseHowData))]
    public virtual async Task Change_values_that_have_only_optional_properties(string how)
    {
        var shapes = new[] { "null", "empty", "text", "inner empty", "inner text" };
        var factory = await InitializeShapes(
            mb => mb.Entity<LooseHolder>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.ComplexProperty(
                        e => e.Value, c =>
                        {
                            c.ToJson();
                            c.ComplexProperty(l => l.Inner);
                        });
                }));

        var failures = new List<string>();
        foreach (var from in shapes)
        {
            foreach (var to in shapes.Where(s => s != from))
            {
                await using (var resetContext = factory.CreateDbContext())
                {
                    await resetContext.Set<LooseHolder>().ExecuteDeleteAsync();
                    resetContext.Add(Create(from));
                    await resetContext.SaveChangesAsync();
                }

                try
                {
                    await using var context = factory.CreateDbContext();
                    var holder = await context.Set<LooseHolder>().SingleAsync();
                    foreach (var shape in new[] { to, from })
                    {
                        Change(context, holder, shape);
                        await context.SaveChangesAsync();
                        await Check(factory, context, () => new[] { Create(shape) });
                    }
                }
                catch (Exception e)
                {
                    failures.Add($"{from} -> {to}: {FirstLines(e)}");
                }
            }
        }

        // The same as for "json" and "clone" in the other tests
        if (how == "clone")
        {
            KnownFailure.Run(
                "dotnet/efcore#39991", $"16 failed:{Environment.NewLine}null -> empty: Assert.Equal() Failure: Strings differ",
                () => AssertNoFailures(failures));
        }
        else
        {
            AssertNoFailures(failures);
        }

        static LooseHolder Create(string shape)
            => new() { Id = 1, Value = CreateLoose(shape) };

        static Loose? CreateLoose(string shape)
            => shape switch
            {
                "null" => null,
                "empty" => new Loose(),
                "text" => new Loose { Text = "t" },
                "inner empty" => new Loose { Inner = new LooseInner() },
                _ => new Loose { Inner = new LooseInner { Text = "i" } }
            };

        void Change(DbContext context, LooseHolder holder, string shape)
        {
            var entry = context.Entry(holder);
            var value = CreateLoose(shape);
            switch (how)
            {
                case "new instances":
                    holder.Value = value;
                    break;
                case "entries":
                    var outer = entry.ComplexProperty(e => e.Value);
                    if (value == null || outer.CurrentValue == null)
                    {
                        outer.CurrentValue = value!;
                    }
                    else
                    {
                        outer.Property(e => e!.Text).CurrentValue = value.Text;
                        outer.ComplexProperty(e => e!.Inner).CurrentValue = value.Inner!;
                    }

                    break;
                case "instance":
                    entry.CurrentValues.SetValues(Create(shape));
                    break;
                case "dictionary":
                    entry.CurrentValues.SetValues(
                        new Dictionary<string, object?>
                        {
                            ["Value"] = value == null
                                ? null
                                : new Dictionary<string, object?>
                                {
                                    ["Text"] = value.Text,
                                    ["Inner"] = value.Inner == null
                                        ? null
                                        : new Dictionary<string, object?> { ["Text"] = value.Inner.Text }
                                }
                        });
                    break;
                default:
                    using (var otherContext = factory.CreateDbContext())
                    {
                        entry.CurrentValues.SetValues(otherContext.Attach(Create(shape)).CurrentValues.Clone());
                    }

                    break;
            }
        }
    }

    private const string NullReference = "NullReferenceException Object reference not set to an instance of an object.";

    // Setting a value inside a nullable struct throws
    private const string StructIssue = "prolepsis-dotnet/efcore#418";

    private static string NotInStruct(string type, string property)
        => $"ArgumentException Field '{typeof(NestedOptionalUpdatesTestBase).FullName}+{type}.<{property}>k__BackingField' is not defined for "
            + $"type 'System.Nullable`1[{typeof(NestedOptionalUpdatesTestBase).FullName}+{type}]'";

    // The failing pairs, as the number of them and the first one
    private static (string Issue, int Count, string First) FindKnownFailures(string mapping, string variant)
        => (mapping, variant) switch
        {
            // Values are read without the complex values that are in JSON when they are turned into an object, which is how a value that
            // is null gets an instance
            ("json", "other entry" or "clone") => ("dotnet/efcore#39991", 34, "none -> o: " + NullReference),
            ("json", "Unchanged" or "SetValues" or "SetValues clone")
                => ("dotnet/efcore#39991", 17, "o -> none: " + NullReference),
            ("json", "Reload") => ("dotnet/efcore#39991", 17, "o -> none: " + NullReference),
            ("element", "clone") => ("prolepsis-dotnet/efcore#666", 42, "none -> o: The entity has the value null"),
            ("element", "SetValues" or "SetValues clone")
                => ("prolepsis-dotnet/efcore#666", 36, "o -> none: After taking it back: null"),
            ("element", "Reload") => ("dotnet/efcore#38938, dotnet/efcore#39991", 42, "none -> o: " + NullReference),

            ("element", "update" or "Detached, Modified" or "Deleted, Unchanged, Modified")
                => ("prolepsis-dotnet/efcore#190", 42, "none -> o: HasChanges is true after SaveChanges."),
            ("element", "Unchanged") => ("prolepsis-dotnet/efcore#190", 42, "none -> o: The later change wrote 0 rows."),
#if DEBUG
            // Only an assert fails, and a release build saves the right values
            ("element", "Added, Modified")
                => ("prolepsis-dotnet/efcore#450", 42, "none -> o: An added entity can't be set to Modified."),
#endif

            ("struct", "other entry" or "clone") => (StructIssue, 36, "none -> o: " + NotInStruct("StructOuter", "Middle")),
            ("struct" or "struct json", "instance") => (StructIssue, 36, "none -> om: " + NotInStruct("StructOuter", "Middle")),
            ("struct json", "other entry" or "clone") => (StructIssue, 42, "none -> o: " + NotInStruct("StructOuter", "Number")),
            ("struct", "Unchanged" or "SetValues" or "SetValues clone" or "Reload")
                => (StructIssue, 33, "o -> none: " + NotInStruct("StructOuter", "Middle")),
            ("struct json", "Unchanged" or "SetValues" or "SetValues clone" or "Reload")
                => (StructIssue, 36, "o -> none: " + NotInStruct("StructOuter", "Number")),
            ("struct", "IsModified") => (StructIssue, 42, "none -> o: " + NotInStruct("StructOuter", "Number")),
            ("struct" or "struct json", "dictionary") => (
                "prolepsis-dotnet/efcore#419", 42,
                $"none -> o: ArgumentException Expression of type '{typeof(StructOuter).FullName}' cannot be used for return type"),

            // Only a change to or from null is found when the value is set
            (_, "entry without detection") => ("dotnet/efcore#36175", 30, "o -> o default: "),

            (_, "IsModified")
                => ("prolepsis-dotnet/efcore#178", 34, "none -> o: After taking it back: Outer { Middle: null Number: 0 Text: null }"),
            _ => ("", 0, "")
        };

    protected Task ForEachPair(string mapping, string variant, Func<ContextFactory<DbContext>, string, string, Task> test)
    {
        var (issue, count, first) = FindKnownFailures(mapping, variant);

        return issue == ""
            ? RunPairs(mapping, Pairs, test)
            : KnownFailure.Run(issue, $"{count} failed:{Environment.NewLine}{first}", () => RunPairs(mapping, AllPairs, test));
    }

    private async Task RunPairs(
        string mapping,
        IEnumerable<(string From, string To)> pairs,
        Func<ContextFactory<DbContext>, string, string, Task> test)
    {
        var factory = await InitializeShapes(mb => Configure(mb, mapping));
        var failures = new List<string>();
        foreach (var (from, to) in pairs)
        {
            await Reset(factory, mapping, from);

            try
            {
                await test(factory, from, to);
            }
            catch (Exception e)
            {
                failures.Add($"{from} -> {to}: {FirstLines(e)}");
            }
        }

        AssertNoFailures(failures);
    }

    private static void AssertNoFailures(List<string> failures)
        => Assert.True(
            failures.Count == 0, $"{failures.Count} failed:" + Environment.NewLine + string.Join(Environment.NewLine, failures));

    private static string FirstLines(Exception exception)
    {
        var text = exception is Xunit.Sdk.XunitException or InvalidOperationException
            ? exception.Message
            : $"{exception.GetType().Name} {(exception.InnerException ?? exception).Message}";
        text = text.ReplaceLineEndings(" ");

        return text.Length > 700 ? text[..700] : text;
    }

    private static async Task DeleteAll(ContextFactory<DbContext> factory, string mapping)
    {
        await using var context = factory.CreateDbContext();
        await (mapping switch
        {
            "owned" => context.Set<OwnedHolder>().ExecuteDeleteAsync(),
            "derived" => context.Set<BaseHolder>().ExecuteDeleteAsync(),
            "element" => context.Set<ElementHolder>().ExecuteDeleteAsync(),
            "nested part" => context.Set<PartHolder>().ExecuteDeleteAsync(),
            "struct" or "struct json" => context.Set<StructHolder>().ExecuteDeleteAsync(),
            _ => context.Set<Holder>().ExecuteDeleteAsync()
        });
    }

    private static async Task Reset(ContextFactory<DbContext> factory, string mapping, string shape)
    {
        await DeleteAll(factory, mapping);
        await Insert(factory, CreateHolder(mapping, shape));
    }

    private static async Task<IHolder> LoadHolder(DbContext context, string mapping)
        => mapping switch
        {
            "owned" => await context.Set<OwnedHolder>().SingleAsync(),
            "derived" => (DerivedHolder)await context.Set<BaseHolder>().SingleAsync(),
            "element" => await context.Set<ElementHolder>().SingleAsync(),
            "nested part" => await context.Set<PartHolder>().SingleAsync(),
            "struct" or "struct json" => await context.Set<StructHolder>().SingleAsync(),
            _ => await context.Set<Holder>().SingleAsync()
        };

    private async Task CheckHolder(ContextFactory<DbContext> factory, DbContext context, string mapping, string shape)
    {
        var tracked = Dump(context.ChangeTracker.Entries().Select(e => e.Entity).OfType<IHolder>().Single().Value);
        Assert.True(Dump(CreateValue(mapping, shape)) == tracked, $"The entity has the value {tracked}");

        // Plain SQL shows values that were left behind in the columns of a value that is null
        var (table, prefix) = mapping switch
        {
            "columns" => (nameof(Holder), "Value"),
            "owned" => (nameof(OwnedPart), "Value"),
            "derived" => (nameof(BaseHolder), "Value"),
            "nested part" => (nameof(PartHolder), "Part_Value"),
            "struct" => (nameof(StructHolder), "Value"),
            _ => (null, "")
        };

        if (table != null)
        {
            var value = CreateClass(shape);
            var expectedText = string.Join(
                ",", new[]
                {
                    value?.Number.ToString(), value?.Text, value?.Middle?.Number.ToString(), value?.Middle?.Text,
                    value?.Middle?.Inner?.Number.ToString(), value?.Middle?.Inner?.Text
                }.Select(v => v ?? "null"));

            await using var columnsContext = factory.CreateDbContext();
            var row = await columnsContext.Database.SqlQueryRaw<ColumnValues>(
                $"""
SELECT "{prefix}_Number" AS "Number", "{prefix}_Text" AS "Text",
    "{prefix}_Middle_Number" AS "MiddleNumber", "{prefix}_Middle_Text" AS "MiddleText",
    "{prefix}_Middle_Inner_Number" AS "InnerNumber", "{prefix}_Middle_Inner_Text" AS "InnerText"
FROM "{table}"
""").SingleAsync();
            var actualText = string.Join(
                ",", new[]
                {
                    row.Number?.ToString(), row.Text, row.MiddleNumber?.ToString(), row.MiddleText, row.InnerNumber?.ToString(), row.InnerText
                }.Select(v => v ?? "null"));
            Assert.True(expectedText == actualText, $"Expected columns {expectedText} but found {actualText}.");
        }
        else if (mapping is "json" or "struct json" && shape == "none")
        {
            Assert.Null(Assert.Single(await ReadColumn(factory, mapping == "json" ? nameof(Holder) : nameof(StructHolder), "Value")));
        }

        if (mapping == "element")
        {
            await CheckDatabase(factory, () => new[] { (ElementHolder)CreateHolder(mapping, shape) });
            Assert.Equal(0, await context.SaveChangesAsync());
            Assert.False(context.ChangeTracker.HasChanges(), "HasChanges is true after SaveChanges.");
        }

        await (mapping switch
        {
            "owned" => Check(factory, context, () => new[] { (OwnedHolder)CreateHolder(mapping, shape) }),
            "derived" => Check(factory, context, () => new[] { (BaseHolder)CreateHolder(mapping, shape) }),
            "element" => Check(factory, context, () => new[] { (ElementHolder)CreateHolder(mapping, shape) }),
            "nested part" => Check(factory, context, () => new[] { (PartHolder)CreateHolder(mapping, shape) }),
            "struct" or "struct json" => Check(factory, context, () => new[] { (StructHolder)CreateHolder(mapping, shape) }),
            _ => Check(factory, context, () => new[] { (Holder)CreateHolder(mapping, shape) })
        });
    }

    private static void Set(DbContext context, string mapping, IHolder holder, string shape, string how)
    {
        switch (how)
        {
            case "new instances":
                holder.Value = CreateValue(mapping, shape);
                break;
            case "in place":
                SetInPlace(holder, shape);
                break;
            case "entries" or "entries without detection" or "entry without detection":
                context.ChangeTracker.AutoDetectChangesEnabled = how == "entries";
                var valueEntry = mapping switch
                {
                    "element" => context.Entry(holder).ComplexCollection("Elements")[1].ComplexProperty("Value"),
                    "nested part" => context.Entry(holder).ComplexProperty("Part").ComplexProperty("Value"),
                    _ => EntryWithValue(context, mapping, holder).ComplexProperty("Value")
                };
                if (how == "entry without detection")
                {
                    valueEntry.CurrentValue = CreateValue(mapping, shape);
                }
                else
                {
                    SetWithEntries(valueEntry, CreateClass(shape));
                }

                break;
            case "instance":
                EntryWithValue(context, mapping, holder).CurrentValues.SetValues(ObjectWithValue(mapping, CreateHolder(mapping, shape)));
                break;
            case "dictionary":
                EntryWithValue(context, mapping, holder).CurrentValues.SetValues(ToDictionary(mapping, shape));
                break;
            default:
                using (var otherContext = new DbContext(context.GetService<IDbContextOptions>() as DbContextOptions ?? throw new UnreachableException()))
                {
                    var other = CreateHolder(mapping, shape);
                    otherContext.Attach(other);
                    var otherValues = EntryWithValue(otherContext, mapping, other).CurrentValues;
                    EntryWithValue(context, mapping, holder).CurrentValues.SetValues(how == "clone" ? otherValues.Clone() : otherValues);
                }

                break;
        }
    }

    private static object ObjectWithValue(string mapping, IHolder holder)
        => mapping == "owned" ? ((OwnedHolder)holder).Owned[0] : holder;

    private static EntityEntry EntryWithValue(DbContext context, string mapping, IHolder holder)
        => context.Entry(ObjectWithValue(mapping, holder));

    // Sets each value on its own entry, and an instance only where a level comes or goes
    private static void SetWithEntries(ComplexPropertyEntry entry, object? value)
    {
        if (value == null
            || entry.CurrentValue == null)
        {
            entry.CurrentValue = value;
            return;
        }

        foreach (var property in entry.Properties)
        {
            property.CurrentValue = property.Metadata.PropertyInfo!.GetValue(value);
        }

        foreach (var complexProperty in entry.ComplexProperties)
        {
            SetWithEntries(complexProperty, complexProperty.Metadata.PropertyInfo!.GetValue(value));
        }
    }

    // Keeps the instances of the levels that stay
    private static void SetInPlace(IHolder holder, string shape)
    {
        if (holder is StructHolder)
        {
            holder.Value = CreateValue("struct", shape);
            return;
        }

        var value = CreateClass(shape);
        if (value == null
            || holder.Value is not Outer outer)
        {
            holder.Value = value;
            return;
        }

        (outer.Number, outer.Text) = (value.Number, value.Text);
        if (value.Middle == null
            || outer.Middle == null)
        {
            outer.Middle = value.Middle;
            return;
        }

        (outer.Middle.Number, outer.Middle.Text) = (value.Middle.Number, value.Middle.Text);
        if (value.Middle.Inner == null
            || outer.Middle.Inner == null)
        {
            outer.Middle.Inner = value.Middle.Inner;
            return;
        }

        (outer.Middle.Inner.Number, outer.Middle.Inner.Text) = (value.Middle.Inner.Number, value.Middle.Inner.Text);
    }

    private static Dictionary<string, object?> ToDictionary(string mapping, string shape)
    {
        var value = CreateClass(shape);
        var dictionary = value == null
            ? null
            : new Dictionary<string, object?>
            {
                ["Number"] = value.Number,
                ["Text"] = value.Text,
                ["Middle"] = value.Middle == null
                    ? null
                    : new Dictionary<string, object?>
                    {
                        ["Number"] = value.Middle.Number,
                        ["Text"] = value.Middle.Text,
                        ["Inner"] = value.Middle.Inner == null
                            ? null
                            : new Dictionary<string, object?>
                            {
                                ["Number"] = value.Middle.Inner.Number, ["Text"] = value.Middle.Inner.Text
                            }
                    }
            };

        return mapping switch
        {
            "element" => new Dictionary<string, object?>
            {
                ["Elements"] = new List<Dictionary<string, object?>>
                {
                    new() { ["Label"] = "first", ["Value"] = null }, new() { ["Label"] = "second", ["Value"] = dictionary }
                }
            },
            "nested part" => new Dictionary<string, object?>
            {
                ["Part"] = new Dictionary<string, object?> { ["Label"] = "part", ["Value"] = dictionary }
            },
            _ => new Dictionary<string, object?> { ["Value"] = dictionary }
        };
    }

    protected static object? CreateValue(string mapping, string shape)
    {
        var value = CreateClass(shape);
        if (!mapping.StartsWith("struct", StringComparison.Ordinal)
            || value == null)
        {
            return value;
        }

        return new StructOuter
        {
            Number = value.Number,
            Text = value.Text,
            Middle = value.Middle == null
                ? null
                : new StructMiddle
                {
                    Number = value.Middle.Number,
                    Text = value.Middle.Text,
                    Inner = value.Middle.Inner == null
                        ? null
                        : new StructInner { Number = value.Middle.Inner.Number, Text = value.Middle.Inner.Text }
                }
        };
    }

    private static Outer? CreateClass(string shape)
        => shape switch
        {
            "none" => null,
            "o" => new Outer { Number = 1, Text = "o" },
            "o default" => new Outer(),
            "om" => new Outer { Number = 1, Text = "o", Middle = new Middle { Number = 2, Text = "m" } },
            "omi" => new Outer
            {
                Number = 1,
                Text = "o",
                Middle = new Middle { Number = 2, Text = "m", Inner = new Inner { Number = 3, Text = "i" } }
            },
            "omi default" => new Outer { Middle = new Middle { Inner = new Inner() } },
            "omi other" => new Outer
            {
                Number = 4,
                Text = "p",
                Middle = new Middle { Number = 5, Text = "n", Inner = new Inner { Number = 6, Text = "j" } }
            },
            _ => throw new UnreachableException()
        };

    private static IHolder CreateHolder(string mapping, string shape)
    {
        IHolder holder = mapping switch
        {
            "owned" => new OwnedHolder { Owned = [new OwnedPart { Id = 1 }] },
            "derived" => new DerivedHolder(),
            "element" => new ElementHolder { Elements = [new Part { Label = "first" }, new Part { Label = "second" }] },
            "nested part" => new PartHolder(),
            "struct" or "struct json" => new StructHolder(),
            _ => new Holder()
        };
        holder.Value = CreateValue(mapping, shape);
        return holder;
    }

    private static void Configure(ModelBuilder modelBuilder, string mapping)
    {
        switch (mapping)
        {
            case "columns" or "json":
                modelBuilder.Entity<Holder>(
                    b =>
                    {
                        b.ToTable(nameof(Holder)).Property(e => e.Id).ValueGeneratedNever();
                        b.ComplexProperty(
                            e => e.Value, c =>
                            {
                                if (mapping == "json")
                                {
                                    c.ToJson();
                                }

                                ConfigureOuter(c);
                            });
                    });
                break;
            case "owned":
                modelBuilder.Entity<OwnedHolder>(
                    b =>
                    {
                        b.ToTable(nameof(OwnedHolder)).Property(e => e.Id).ValueGeneratedNever();
                        // The attribute on the types makes their properties complex
                        b.OwnsMany(
                            e => e.Owned, o =>
                            {
                                o.ToTable(nameof(OwnedPart)).HasKey(e => e.Id);
                                o.Property(e => e.Id).ValueGeneratedNever();
                            });
                    });
                break;
            case "derived":
                modelBuilder.Entity<BaseHolder>().ToTable(nameof(BaseHolder)).Property(e => e.Id).ValueGeneratedNever();
                modelBuilder.Entity<DerivedHolder>(b => b.ComplexProperty(e => e.Value, ConfigureOuter));
                break;
            case "element":
                modelBuilder.Entity<ElementHolder>(
                    b =>
                    {
                        b.ToTable(nameof(ElementHolder)).Property(e => e.Id).ValueGeneratedNever();
                        b.ComplexCollection(
                            e => e.Elements, c =>
                            {
                                c.ToJson();
                                c.ComplexProperty(e => e.Value, ConfigureOuter);
                            });
                    });
                break;
            case "nested part":
                modelBuilder.Entity<PartHolder>(
                    b =>
                    {
                        b.ToTable(nameof(PartHolder)).Property(e => e.Id).ValueGeneratedNever();
                        b.ComplexProperty(e => e.Part, c => c.ComplexProperty(p => p.Value, ConfigureOuter));
                    });
                break;
            default:
                modelBuilder.Entity<StructHolder>(
                    b =>
                    {
                        b.ToTable(nameof(StructHolder)).Property(e => e.Id).ValueGeneratedNever();
                        b.ComplexProperty(
                            e => e.Value, c =>
                            {
                                if (mapping == "struct json")
                                {
                                    c.ToJson();
                                }

                                c.ComplexProperty(o => o.Middle, m => m.ComplexProperty(e => e.Inner));
                            });
                    });
                break;
        }

        static void ConfigureOuter(ComplexPropertyBuilder<Outer> builder)
            => builder.ComplexProperty(o => o.Middle, m => m.ComplexProperty(e => e.Inner));
    }

    private sealed class ColumnValues
    {
        public int? Number { get; set; }
        public string? Text { get; set; }
        public int? MiddleNumber { get; set; }
        public string? MiddleText { get; set; }
        public int? InnerNumber { get; set; }
        public string? InnerText { get; set; }
    }

    protected interface IHolder
    {
        string? Name { get; set; }
        object? Value { get; set; }
    }

    public class Holder : IHolder
    {
        public int Id { get; set; } = 1;
        public string? Name { get; set; } = "name";
        public Outer? Value { get; set; }

        object? IHolder.Value
        {
            get => Value;
            set => Value = (Outer?)value;
        }
    }

    public class OwnedHolder : IHolder
    {
        public int Id { get; set; } = 1;
        public string? Name { get; set; } = "name";
        public List<OwnedPart> Owned { get; set; } = [];

        object? IHolder.Value
        {
            get => Owned[0].Value;
            set => Owned[0].Value = (Outer?)value;
        }
    }

    public class PartHolder : IHolder
    {
        public int Id { get; set; } = 1;
        public string? Name { get; set; } = "name";
        public Part Part { get; set; } = new();

        object? IHolder.Value
        {
            get => Part.Value;
            set => Part.Value = (Outer?)value;
        }
    }

    public class BaseHolder
    {
        public int Id { get; set; } = 1;
        public string? Name { get; set; } = "name";
    }

    public class DerivedHolder : BaseHolder, IHolder
    {
        public Outer? Value { get; set; }

        object? IHolder.Value
        {
            get => Value;
            set => Value = (Outer?)value;
        }
    }

    public class ElementHolder : IHolder
    {
        public int Id { get; set; } = 1;
        public string? Name { get; set; } = "name";
        public List<Part> Elements { get; set; } = [];

        object? IHolder.Value
        {
            get => Elements[1].Value;
            set => Elements[1].Value = (Outer?)value;
        }
    }

    public class StructHolder : IHolder
    {
        public int Id { get; set; } = 1;
        public string? Name { get; set; } = "name";
        public StructOuter? Value { get; set; }

        object? IHolder.Value
        {
            get => Value;
            set => Value = (StructOuter?)value;
        }
    }

    public class OwnedPart
    {
        public int Id { get; set; }
        public string Label { get; set; } = "part";
        public Outer? Value { get; set; }
    }

    public class Part
    {
        public string Label { get; set; } = "part";
        public Outer? Value { get; set; }
    }

    [ComplexType]
    public class Outer
    {
        public int Number { get; set; }
        public string? Text { get; set; }
        public Middle? Middle { get; set; }
    }

    [ComplexType]
    public class Middle
    {
        public int Number { get; set; }
        public string? Text { get; set; }
        public Inner? Inner { get; set; }
    }

    [ComplexType]
    public class Inner
    {
        public int Number { get; set; }
        public string? Text { get; set; }
    }

    public struct StructOuter
    {
        public int Number { get; set; }
        public string? Text { get; set; }
        public StructMiddle? Middle { get; set; }
    }

    public struct StructMiddle
    {
        public int Number { get; set; }
        public string? Text { get; set; }
        public StructInner? Inner { get; set; }
    }

    public struct StructInner
    {
        public int Number { get; set; }
        public string? Text { get; set; }
    }

    public class LooseHolder
    {
        public int Id { get; set; }
        public Loose? Value { get; set; }
    }

    public class Loose
    {
        public string? Text { get; set; }
        public LooseInner? Inner { get; set; }
    }

    public class LooseInner
    {
        public string? Text { get; set; }
    }
}
