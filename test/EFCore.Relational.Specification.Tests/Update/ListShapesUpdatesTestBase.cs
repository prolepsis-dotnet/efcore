// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections;
using System.Globalization;

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Saves changes to lists and arrays that are mapped to a single column or are inside a JSON document or complex type.
/// </summary>
public abstract class ListShapesUpdatesTestBase(NonSharedFixture fixture) : ShapesUpdatesTestBase(fixture)
{
    protected static void ConfigureBag(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Bag>(b =>
        {
            b.Property(e => e.Id).ValueGeneratedNever();
            b.OwnsOne(e => e.Owned, o => o.ToJson());
            b.ComplexProperty(e => e.Info);
            b.ComplexProperty(e => e.Json, c => c.ToJson());
        });

    protected static Bag CreateBag()
        => new()
        {
            Id = 1,
            Name = "bag",
            List = [1, 2],
            Array = [3, 4],
            Bytes = [5, 6],
            Owned = new Holder { List = [7, 8] },
            Info = new Holder { List = [9, 10] },
            Json = new Holder { List = [11, 12] }
        };

    private static IList ValuesOf(Bag bag, string target)
        => target switch
        {
            "List" => bag.List,
            "Array" => bag.Array,
            "Owned" => bag.Owned!.List,
            "Info" => bag.Info.List,
            _ => bag.Json.List
        };

    // Changes the first element of the same list instance.
    private static void ChangeInPlace(Bag bag, string target, int value)
    {
        var values = ValuesOf(bag, target);
        values[0] = value;
    }

    private static PropertyEntry ListEntry(DbContext context, Bag bag, string target)
        => target switch
        {
            "List" => context.Entry(bag).Property(e => e.List),
            "Array" => context.Entry(bag).Property(e => e.Array),
            "Owned" => context.Entry(bag).Reference(e => e.Owned).TargetEntry!.Property(e => e.List),
            "Info" => context.Entry(bag).ComplexProperty(e => e.Info).Property(e => e.List),
            _ => context.Entry(bag).ComplexProperty(e => e.Json).Property(e => e.List)
        };

    // Bytes isn't a target. A byte array that isn't a key is compared by reference, so a change in place is never detected.
    public static readonly IEnumerable<object[]> RejectData =
        (from how in new[] { "IsModified", "State", "SetValues" }
         from target in new[] { "List", "Array", "Owned", "Info", "Json" }
         select new object[] { how, target }).ToList();

    [Theory, MemberData(nameof(RejectData))]
    public virtual async Task Change_list_in_place_after_rejecting_a_change(string how, string target)
    {
        var factory = await InitializeShapes(ConfigureBag);
        await Insert(factory, CreateBag());

        await using var context = factory.CreateDbContext();
        var bag = await context.Set<Bag>().SingleAsync();

        ChangeInPlace(bag, target, 100);
        context.ChangeTracker.DetectChanges();

        switch (how)
        {
            case "IsModified":
                ListEntry(context, bag, target).IsModified = false;
                break;
            case "State":
                if (target == "Owned")
                {
                    context.Entry(bag).Reference(e => e.Owned).TargetEntry!.State = EntityState.Unchanged;
                }
                else
                {
                    context.Entry(bag).State = EntityState.Unchanged;
                }

                break;
            default:
                if (target == "Owned")
                {
                    var owned = context.Entry(bag).Reference(e => e.Owned).TargetEntry!;
                    owned.CurrentValues.SetValues(owned.OriginalValues);
                }
                else
                {
                    context.Entry(bag).CurrentValues.SetValues(context.Entry(bag).OriginalValues);
                }

                break;
        }

        // The rejected change is gone from the entity. Nothing says whether SetValues also resets IsModified.
        Assert.Equal(Dump(CreateBag()), Dump(bag));
        if (how != "SetValues")
        {
            Assert.False(context.ChangeTracker.HasChanges());
        }

        var expected = CreateBag();
        ChangeInPlace(expected, target, 101);

        // The current value can be the same instance as the original value. Then a later change in place also changes the
        // original value, and it's only saved when the property is still marked as modified.
        await RunAfterReject(
            how, async () =>
            {
                ChangeInPlace(bag, target, 101);
                var originalFollows = Dump(ValuesOf(CreateBag(), target)) != Dump(ListEntry(context, bag, target).OriginalValue);
                await context.SaveChangesAsync();
                var saved = Dump(expected) == Dump(await ReadBag(factory));
                Assert.True(!originalFollows && saved, $"Original value follows the list: {originalFollows}, change saved: {saved}.");
            });
    }

    private static Task RunAfterReject(string how, Func<Task> test)
        => how switch
        {
            "State" => KnownFailure.Run(
                "prolepsis-dotnet/efcore#468", "Original value follows the list: True, change saved: False.", test),
            "SetValues" => KnownFailure.Run(
                "prolepsis-dotnet/efcore#468", "Original value follows the list: True, change saved: True.", test),
            _ => test()
        };

    private static async Task<Bag> ReadBag(ContextFactory<DbContext> factory)
    {
        await using var context = factory.CreateDbContext();
        return await context.Set<Bag>().SingleAsync();
    }

    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task Null_required_list_in_complex_type_or_collection_element(bool json)
    {
        var factory = await InitializeShapes(
            mb => mb.Entity<Shelf>(b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.ComplexProperty(
                    e => e.Holder, c =>
                    {
                        if (json)
                        {
                            c.ToJson();
                        }
                    });
                b.ComplexCollection(e => e.Holders, c => c.ToJson());
            }));

        await using var context = factory.CreateDbContext();
        var shelf = new Shelf { Id = 1, Holder = new Holder { List = [1] }, Holders = [new Holder { List = [2] }] };
        context.Add(shelf);
        await context.SaveChangesAsync();

        // A list of a part that isn't there is not required.
        shelf.Holder = null;
        await context.SaveChangesAsync();
        await CheckDatabase<Shelf>(factory, () => [new Shelf { Id = 1, Holders = [new Holder { List = [2] }] }]);

        shelf.Holder = new Holder { List = null! };
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync());
        Assert.Equal(CoreStrings.NullRequiredPrimitiveCollection("Shelf", "List"), exception.Message);

        shelf.Holder.List = [];
        await context.SaveChangesAsync();
        await CheckDatabase<Shelf>(factory, () => [new Shelf { Id = 1, Holder = new Holder(), Holders = [new Holder { List = [2] }] }]);

        shelf.Holders[0].List = null!;
        await KnownFailure.Run(
            "dotnet/efcore#39780", "The property 'Holders' belongs to the type 'Shelf'", async () =>
            {
                var elementException = await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync());
                Assert.Equal(CoreStrings.NullRequiredPrimitiveCollection("Shelf.Holders#Holder", "List"), elementException.Message);
            });
    }

    public static readonly IEnumerable<object[]> NullableListValues
        = new[] { "null", "[]", "[null]", "[0]", "[1,1]", "[1,null]" }.Select(v => new object[] { v });

    private static List<int?>? CreateList(string value)
        => value switch
        {
            "null" => null,
            "[]" => [],
            "[null]" => [null],
            "[0]" => [0],
            "[1,1]" => [1, 1],
            _ => [1, null]
        };

    // In a column, in a complex type in JSON and in an owned type in JSON.
    // The default is an empty collection, so each of null, empty and a null element is a different value.
    [Theory, MemberData(nameof(NullableListValues))]
    public virtual async Task Change_list_between_null_empty_duplicates_and_null_elements(string from)
    {
        var factory = await InitializeShapes(
            mb => mb.Entity<Nest>(b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.ComplexProperty(e => e.Json, c => c.ToJson());
                b.OwnsOne(e => e.Owned, o => o.ToJson());
            }));

        foreach (var to in NullableListValues.Select(v => (string)v[0]))
        {
            Nest CreateNest(string value)
                => new()
                {
                    Id = 1,
                    Column = CreateList(value),
                    Json = new NestHolder { List = CreateList(value) },
                    Owned = new NestHolder { List = CreateList(value) }
                };

            await using var context = factory.CreateDbContext();
            await context.Set<Nest>().ExecuteDeleteAsync();
            await Insert(factory, CreateNest(from));
            var nest = await context.Set<Nest>().SingleAsync();

            // New instances, so an equal value is not a change.
            nest.Column = CreateList(to);
            nest.Json.List = CreateList(to);
            nest.Owned!.List = CreateList(to);
            Assert.Equal(from != to, context.ChangeTracker.HasChanges());
            await context.SaveChangesAsync();
            await Check(factory, context, () => new[] { CreateNest(to) });
        }
    }

    // Each element type, with boundary values, in a column and in a JSON document.
    public static readonly IEnumerable<object[]> ElementTypes =
    [
        [nameof(Elements.Bools)], [nameof(Elements.Bytes)], [nameof(Elements.SBytes)], [nameof(Elements.Shorts)],
        [nameof(Elements.UShorts)], [nameof(Elements.Ints)], [nameof(Elements.UInts)], [nameof(Elements.Longs)],
        [nameof(Elements.ULongs)], [nameof(Elements.Chars)], [nameof(Elements.Floats)], [nameof(Elements.Doubles)],
        [nameof(Elements.Decimals)], [nameof(Elements.Strings)], [nameof(Elements.Guids)], [nameof(Elements.DateTimes)],
        [nameof(Elements.DateTimeOffsets)], [nameof(Elements.DateOnlys)], [nameof(Elements.TimeOnlys)], [nameof(Elements.TimeSpans)],
        [nameof(Elements.ByteArrays)], [nameof(Elements.ByteEnums)], [nameof(Elements.LongEnums)], [nameof(Elements.ULongEnums)]
    ];

    private static void ConfigureElements(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Box>(b =>
        {
            b.Property(e => e.Id).ValueGeneratedNever();
            b.ComplexProperty(e => e.Column);
            b.ComplexProperty(e => e.Json, c => c.ToJson());
        });

    private static object[] BoundaryValues(string name)
        => name switch
        {
            nameof(Elements.Bools) => [true, false],
            nameof(Elements.Bytes) => [byte.MaxValue, byte.MinValue, (byte)1],
            nameof(Elements.SBytes) => [sbyte.MinValue, sbyte.MaxValue, (sbyte)0],
            nameof(Elements.Shorts) => [short.MinValue, short.MaxValue, (short)0],
            nameof(Elements.UShorts) => [ushort.MaxValue, ushort.MinValue, (ushort)1],
            nameof(Elements.Ints) => [int.MinValue, int.MaxValue, 0],
            nameof(Elements.UInts) => [uint.MaxValue, uint.MinValue, 1u],
            nameof(Elements.Longs) => [long.MinValue, long.MaxValue, 0L],
            nameof(Elements.ULongs) => [ulong.MaxValue, long.MaxValue + 1UL, 0UL],
            nameof(Elements.Chars) => ['"', '\\', '\u00e9'],
            nameof(Elements.Floats) => [float.MaxValue, float.MinValue, float.Epsilon],
            nameof(Elements.Doubles) => [double.MaxValue, double.MinValue, double.Epsilon],
            nameof(Elements.Decimals) => [1234567890.12345678m, -0.00000001m, 0m],
            nameof(Elements.Strings) => ["\"q\"", "", "\u00e9\u6d4b\U0001F600"],
            nameof(Elements.Guids) => [Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff"), Guid.Empty, Guid.Parse("c0a80101-1111-2222-3333-abcdefabcdef")],
            nameof(Elements.DateTimes) => [DateTime.MaxValue, DateTime.MinValue, new DateTime(2024, 2, 29).AddTicks(1)],
            nameof(Elements.DateTimeOffsets) =>
                [DateTimeOffset.MaxValue, DateTimeOffset.MinValue, new DateTimeOffset(2024, 2, 29, 1, 0, 0, TimeSpan.FromHours(-14))],
            nameof(Elements.DateOnlys) => [DateOnly.MaxValue, DateOnly.MinValue, new DateOnly(2024, 2, 29)],
            nameof(Elements.TimeOnlys) => [TimeOnly.MaxValue, TimeOnly.MinValue, new TimeOnly(1)],
            nameof(Elements.TimeSpans) => [new TimeSpan(0, 23, 59, 59, 999), TimeSpan.Zero, TimeSpan.FromTicks(1)],
            nameof(Elements.ByteArrays) => [new byte[] { 0, 255 }, Array.Empty<byte>(), new byte[] { 62, 63 }],
            nameof(Elements.ByteEnums) => [ByteEnum.Max, ByteEnum.Zero, (ByteEnum)77],
            nameof(Elements.LongEnums) => [LongEnum.Min, LongEnum.Max, LongEnum.Zero],
            _ => [ULongEnum.Max, ULongEnum.Zero, ULongEnum.One]
        };

    private static IList ListOf(Elements elements, string name)
        => (IList)typeof(Elements).GetProperty(name)!.GetValue(elements)!;

    // Changes, adds, reorders and removes elements of the same list instance.
    [Theory, MemberData(nameof(ElementTypes))]
    public virtual async Task Change_elements_of_list_in_place(string name)
    {
        var values = BoundaryValues(name);
        Box CreateBox(params object[] elements)
        {
            var box = new Box { Id = 1 };
            foreach (var element in elements)
            {
                ListOf(box.Column, name).Add(element);
                ListOf(box.Json, name).Add(element);
            }

            return box;
        }

        Step<Box> Change(Action<IList> edit, params object[] expected)
            => Edit(edit, reorderWithoutDifference: false, expected);

        Step<Box> Edit(Action<IList> edit, bool reorderWithoutDifference, params object[] expected)
            => new(
                (_, l) =>
                {
                    edit(ListOf(l[0].Column, name));
                    edit(ListOf(l[0].Json, name));
                },
                () => [CreateBox(expected)],
                HasChanges: !reorderWithoutDifference);

        var last = values[^1];
        var steps = new List<Step<Box>>
        {
            Change(l => l.Add(values[0]), values[0]),
            Change(l => l.Add(values[1]), values[0], values[1]),
            Change(l => l[0] = last, last, values[1]),
            // With bool values, both elements are the same here.
            Edit(
                l =>
                {
                    l.Insert(0, l[1]);
                    l.RemoveAt(2);
                }, reorderWithoutDifference: values[1].Equals(last), values[1], last),
            Change(l => l.RemoveAt(0), last),
            Change(l => l.Clear())
        };

        await SaveAndCheck(ConfigureElements, fromQuery: true, () => [CreateBox()], steps.ToArray());
    }

    // A list whose elements are converted to strings, as the concurrency token.
    [Theory, InlineData("add"), InlineData("reorder"), InlineData("change"), InlineData("empty"), InlineData("null"),
     InlineData("same values")]
    public virtual async Task List_of_converted_elements_as_concurrency_token(string otherChange)
    {
        var factory = await InitializeShapes(
            mb => mb.Entity<Guarded>(b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.PrimitiveCollection(e => e.Token).ElementType(t => t.HasConversion<string>());
                b.Property(e => e.Token).IsConcurrencyToken();
            }));
        Guarded CreateGuarded()
            => new() { Id = 1, Name = "a", Token = [TextEnum.First, TextEnum.Second] };

        await Insert(factory, CreateGuarded());

        await using var context = factory.CreateDbContext();
        var guarded = await context.Set<Guarded>().SingleAsync();

        await using (var other = factory.CreateDbContext())
        {
            var theirs = await other.Set<Guarded>().SingleAsync();
            switch (otherChange)
            {
                case "add":
                    theirs.Token!.Add(TextEnum.None);
                    break;
                case "reorder":
                    theirs.Token!.Reverse();
                    break;
                case "change":
                    theirs.Token![1] = TextEnum.First;
                    break;
                case "empty":
                    theirs.Token!.Clear();
                    break;
                case "null":
                    theirs.Token = null;
                    break;
                default:
                    // A new list with the same values isn't a change of the token, so another property makes the context save.
                    theirs.Token = [TextEnum.First, TextEnum.Second];
                    theirs.Name = "theirs";
                    break;
            }

            await other.SaveChangesAsync();
        }

        guarded.Name = "mine";

        if (otherChange == "same values")
        {
            await context.SaveChangesAsync();
            var expected = CreateGuarded();
            expected.Name = "mine";
            await Check(factory, context, () => new[] { expected });
        }
        else
        {
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => context.SaveChangesAsync());

            // Their values are taken as the original values, and then the save succeeds.
            var entry = context.Entry(guarded);
            entry.OriginalValues.SetValues((await entry.GetDatabaseValuesAsync())!);
            await context.SaveChangesAsync();

            var expected = CreateGuarded();
            expected.Name = "mine";
            await CheckDatabase(factory, () => new[] { expected });
        }
    }

    public class Guarded
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public List<TextEnum>? Token { get; set; }
    }

    public class Bag
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public List<int> List { get; set; } = [];
        public int[] Array { get; set; } = [];
        public byte[] Bytes { get; set; } = [];
        public Holder? Owned { get; set; }
        public Holder Info { get; set; } = null!;
        public Holder Json { get; set; } = null!;
    }

    public class Holder
    {
        public List<int> List { get; set; } = [];
    }

    public class Shelf
    {
        public int Id { get; set; }
        public Holder? Holder { get; set; }
        public List<Holder> Holders { get; set; } = [];
    }

    public class Nest
    {
        public int Id { get; set; }
        public List<int?>? Column { get; set; }
        public NestHolder Json { get; set; } = null!;
        public NestHolder? Owned { get; set; }
    }

    public class NestHolder
    {
        public List<int?>? List { get; set; }
    }

    public class Box
    {
        public int Id { get; set; }
        public Elements Column { get; set; } = new();
        public Elements Json { get; set; } = new();
    }

    public class Elements
    {
        public List<bool> Bools { get; set; } = [];
        public List<byte> Bytes { get; set; } = [];
        public List<sbyte> SBytes { get; set; } = [];
        public List<short> Shorts { get; set; } = [];
        public List<ushort> UShorts { get; set; } = [];
        public List<int> Ints { get; set; } = [];
        public List<uint> UInts { get; set; } = [];
        public List<long> Longs { get; set; } = [];
        public List<ulong> ULongs { get; set; } = [];
        public List<char> Chars { get; set; } = [];
        public List<float> Floats { get; set; } = [];
        public List<double> Doubles { get; set; } = [];
        public List<decimal> Decimals { get; set; } = [];
        public List<string> Strings { get; set; } = [];
        public List<Guid> Guids { get; set; } = [];
        public List<DateTime> DateTimes { get; set; } = [];
        public List<DateTimeOffset> DateTimeOffsets { get; set; } = [];
        public List<DateOnly> DateOnlys { get; set; } = [];
        public List<TimeOnly> TimeOnlys { get; set; } = [];
        public List<TimeSpan> TimeSpans { get; set; } = [];
        public List<byte[]> ByteArrays { get; set; } = [];
        public List<ByteEnum> ByteEnums { get; set; } = [];
        public List<LongEnum> LongEnums { get; set; } = [];
        public List<ULongEnum> ULongEnums { get; set; } = [];
    }
}
