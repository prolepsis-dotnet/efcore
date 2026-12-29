// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.ObjectModel;
using System.Globalization;

namespace Microsoft.EntityFrameworkCore.ChangeTracking;

/// <summary>
///     Checks change detection, original values, undo, copies and keys for every built-in type, with boundary values.
/// </summary>
public class EntryValueTypesTest
{
    private static readonly Dictionary<Type, object[]> Values = new()
    {
        { typeof(bool), [false, true] },
        { typeof(byte), [(byte)0, (byte)1, byte.MaxValue] },
        { typeof(sbyte), [(sbyte)0, sbyte.MinValue, sbyte.MaxValue, (sbyte)-1] },
        { typeof(short), [(short)0, short.MinValue, short.MaxValue] },
        { typeof(ushort), [(ushort)0, (ushort)short.MaxValue, ushort.MaxValue] },
        { typeof(int), [0, int.MinValue, int.MaxValue] },
        { typeof(uint), [0u, (uint)int.MaxValue + 1, uint.MaxValue] },
        { typeof(long), [0L, long.MinValue, long.MaxValue] },
        { typeof(ulong), [0ul, (ulong)long.MaxValue + 1, ulong.MaxValue] },
        { typeof(char), ['\0', 'a', 'A', 'é', '\'', char.MaxValue] },
        { typeof(float), [0f, float.Epsilon, float.MinValue, float.MaxValue, float.PositiveInfinity, float.NegativeInfinity, float.NaN] },
        {
            typeof(double),
            [0d, double.Epsilon, double.MinValue, double.MaxValue, double.PositiveInfinity, double.NegativeInfinity, double.NaN]
        },
        { typeof(decimal), [0m, decimal.MinValue, decimal.MaxValue, 0.0000000000000000000000000001m] },
        { typeof(string), ["", " ", "a", "A", "é", "e\u0301", "It's \"quoted\"", "日本語", new string('x', 5000)] },
        { typeof(Guid), [Guid.Empty, new Guid("11111111-2222-3333-4444-555555555555"), Guid.AllBitsSet] },
        {
            typeof(DateTime),
            [
                default(DateTime), DateTime.MaxValue, new DateTime(2020, 2, 29, 12, 0, 0, DateTimeKind.Utc),
                new DateTime(2020, 2, 29, 12, 0, 0, DateTimeKind.Utc).AddTicks(1)
            ]
        },
        {
            typeof(DateTimeOffset),
            [
                default(DateTimeOffset), DateTimeOffset.MaxValue, new DateTimeOffset(2020, 2, 29, 12, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2020, 2, 29, 13, 0, 0, TimeSpan.FromHours(1)),
                new DateTimeOffset(2020, 2, 29, 1, 30, 0, TimeSpan.FromHours(-10.5))
            ]
        },
        { typeof(DateOnly), [DateOnly.MinValue, DateOnly.MaxValue, new DateOnly(2020, 2, 29)] },
        { typeof(TimeOnly), [TimeOnly.MinValue, TimeOnly.MaxValue, new TimeOnly(1)] },
        { typeof(TimeSpan), [TimeSpan.Zero, TimeSpan.MinValue, TimeSpan.MaxValue, TimeSpan.FromTicks(-1), TimeSpan.FromDays(2)] },
        { typeof(ByteEnum), [default(ByteEnum), ByteEnum.Max, (ByteEnum)77] },
        { typeof(LongEnum), [default(LongEnum), LongEnum.Min, LongEnum.Max] },
        { typeof(ULongEnum), [default(ULongEnum), ULongEnum.Max] },
        { typeof(PlainStruct), [default(PlainStruct), new PlainStruct { X = 1 }, new PlainStruct { X = 1, Text = "" }] },
        { typeof(RecordStruct), [default(RecordStruct), new RecordStruct(1, null), new RecordStruct(1, "")] },
        { typeof(RecordClass), [new RecordClass(0, null), new RecordClass(1, null), new RecordClass(1, "")] },
        { typeof(Uri), [new Uri("http://a/"), new Uri("http://a/?B")] }
    };

    public static IEnumerable<object[]> AllTypes
        => Values.Keys.Select(t => new object[] { t.Name });

    public static IEnumerable<object[]> StructTypes
        => Values.Keys.Where(t => t.IsValueType).Select(t => new object[] { t.Name });

    public static IEnumerable<object[]> KeyTypes
        => Values.Keys.Where(t => t != typeof(PlainStruct) && t != typeof(Uri)).Select(t => new object[] { t.Name });

    [Theory, MemberData(nameof(AllTypes))]
    public void Every_change_is_detected_keeps_the_original_value_and_can_be_undone(string type)
        => Invoke(nameof(ChangeAndUndo), type, nullable: false);

    [Theory, MemberData(nameof(StructTypes))]
    public void Every_change_of_a_nullable_value_is_detected_keeps_the_original_value_and_can_be_undone(string type)
        => Invoke(nameof(ChangeAndUndo), type, nullable: true);

    private static void ChangeAndUndo<T>(object?[] values, bool shadow)
    {
        var model = BuildHolder<T>(shadow);
        for (var i = 0; i < values.Length; i++)
        {
            for (var j = 0; j < values.Length; j++)
            {
                using var context = EntryTestContext.Create(model, nameof(EntryValueTypesTest));
                var entry = context.Entry(shadow ? new ShadowHolder { Id = 1 } : (object)new Holder<T> { Id = 1 });
                Set(entry, values[i]);
                entry.State = EntityState.Unchanged;

                Set(entry, values[j]);
                context.ChangeTracker.DetectChanges();
                var property = entry.Property("Value");
                var message = $"{typeof(T).ShortDisplayName()}: {values[i] ?? "null"} -> {values[j] ?? "null"}";

                Assert.True(i != j == property.IsModified, message);
                Assert.Equal(i == j ? EntityState.Unchanged : EntityState.Modified, entry.State);
                Assert.Equal(i != j, context.ChangeTracker.HasChanges());
                AssertValue(values[i], property.OriginalValue);
                AssertValue(values[j], property.CurrentValue);
                AssertValue(values[i], entry.OriginalValues["Value"]);
                AssertValue(values[j], entry.CurrentValues["Value"]);
                AssertValue(values[i], entry.OriginalValues.GetValue<T>("Value"));

                var clone = entry.OriginalValues.Clone();
                AssertValue(values[i], clone["Value"]);

                property.IsModified = false;
                Assert.Equal(EntityState.Unchanged, entry.State);
                AssertValue(values[i], property.CurrentValue);

                // By original value: the current value doesn't change
                property.OriginalValue = values[j];
                Assert.True(i != j == property.IsModified, message);
                AssertValue(values[i], property.CurrentValue);

                entry.State = EntityState.Unchanged;
                AssertValue(values[j], property.CurrentValue);

                entry.CurrentValues.SetValues(clone);
                AssertValue(values[i], property.CurrentValue);
                AssertValue(values[j], property.OriginalValue);

                context.ChangeTracker.AcceptAllChanges();
                Assert.Equal(EntityState.Unchanged, entry.State);
                AssertValue(values[i], property.OriginalValue);
            }
        }

        void Set(EntityEntry entry, object? value)
        {
            if (shadow)
            {
                entry.Property("Value").CurrentValue = value;
            }
            else
            {
                ((Holder<T>)entry.Entity).Value = (T)value!;
            }
        }
    }

    [Theory, MemberData(nameof(KeyTypes))]
    public void Every_type_can_be_a_key_that_is_found_and_conflicts(string type)
        => Invoke(nameof(UseAsKey), type, nullable: false);

    private static void UseAsKey<T>(object?[] values, bool shadow)
        where T : notnull
    {
        if (shadow)
        {
            return;
        }

        var model = EntryTestContext.BuildModel(
            b =>
            {
                var entity = b.Entity<KeyHolder<T>>();
                Convert<T>(entity.Property(e => e.Id).ValueGeneratedNever());
                Convert<T>(entity.Property(e => e.AlternateId).ValueGeneratedNever());
                entity.HasAlternateKey(e => e.AlternateId);
            });

        using var context = EntryTestContext.Create(model, nameof(EntryValueTypesTest) + "Key");
        var reversed = values.Reverse().ToArray();
        for (var i = 0; i < values.Length; i++)
        {
            context.Attach(new KeyHolder<T> { Id = (T)values[i]!, AlternateId = (T)reversed[i]!, Number = i });
        }

        Assert.Equal(values.Length, context.ChangeTracker.Entries().Count());

        for (var i = 0; i < values.Length; i++)
        {
            var found = context.Find<KeyHolder<T>>(values[i])!;
            Assert.Equal(i, found.Number);
            Assert.Same(found, context.Set<KeyHolder<T>>().Local.FindEntry((T)values[i]!)!.Entity);
            Assert.Same(found, context.Set<KeyHolder<T>>().Local.FindEntry(nameof(KeyHolder<>.AlternateId), (T)reversed[i]!)!.Entity);
        }

        // One key conflicts at a time. A context of its own each time, so that nothing is left from a refused entity.
        for (var i = 0; i < values.Length; i++)
        {
            var other = (i + 1) % values.Length;
            AssertConflict(i, values[i], reversed[other], "{'Id'}");
            AssertConflict(i, values[other], reversed[i], "{'AlternateId'}");
        }

        void AssertConflict(int tracked, object? id, object? alternateId, string key)
        {
            using var conflictContext = EntryTestContext.Create(model, nameof(EntryValueTypesTest) + "Key");
            conflictContext.Attach(new KeyHolder<T> { Id = (T)values[tracked]!, AlternateId = (T)reversed[tracked]! });
            var refused = conflictContext.Entry(new KeyHolder<T> { Id = (T)id!, AlternateId = (T)alternateId! });

            Assert.StartsWith(
                CoreStrings.IdentityConflict(refused.Metadata.DisplayName(), key),
                Assert.Throws<InvalidOperationException>(() => refused.State = EntityState.Unchanged).Message);
        }
    }

    [Theory, MemberData(nameof(AllTypes))]
    public void Collections_of_every_type_find_changes_in_place(string type)
        => Invoke(nameof(ChangeElements), type, nullable: false);

    [Theory, MemberData(nameof(StructTypes))]
    public void Collections_of_every_nullable_type_find_changes_in_place(string type)
        => Invoke(nameof(ChangeElements), type, nullable: true);

    private static void ChangeElements<T>(object?[] values, bool shadow)
    {
        if (shadow)
        {
            return;
        }

        var model = EntryTestContext.BuildModel(
            b =>
            {
                var entity = b.Entity<Lists<T>>();
                entity.Property(e => e.Id).ValueGeneratedNever();
                ConvertElement<T>(entity.PrimitiveCollection(e => e.List));
                ConvertElement<T>(entity.PrimitiveCollection(e => e.Array));
                ConvertElement<T>(entity.PrimitiveCollection(e => e.ReadOnly));
                ConvertElement<T>(entity.PrimitiveCollection(e => e.Interface));
            });

        var all = values.Cast<T>().ToList();

        Check(l => l.List!.RemoveAt(l.List.Count - 1), nameof(Lists<>.List));
        Check(l => l.List!.Add(all[0]), nameof(Lists<>.List));
        Check(l => l.List!.Clear(), nameof(Lists<>.List));
        Check(l => l.List = null, nameof(Lists<>.List));
        Check(l => l.List!.Reverse(), nameof(Lists<>.List));
        Check(l => (l.List![0], l.List[1]) = (l.List[1], l.List[0]), nameof(Lists<>.List));
        Check(l => System.Array.Reverse(l.Array!), nameof(Lists<>.Array));
        Check(l => l.Array![0] = all[1], nameof(Lists<>.Array));
        Check(l => l.Array = [], nameof(Lists<>.Array));
        Check(l => l.Array = null, nameof(Lists<>.Array));
        Check(l => l.Interface![^1] = all[0], nameof(Lists<>.Interface));
        Check(l => l.Interface = [], nameof(Lists<>.Interface));
        Check(l => l.ReadOnly = new ReadOnlyCollection<T>([.. all.Skip(1)]), nameof(Lists<>.ReadOnly));
        Check(l => l.ReadOnly = new ReadOnlyCollection<T>([]), nameof(Lists<>.ReadOnly));
        Check(l => l.ReadOnly = null, nameof(Lists<>.ReadOnly));

        // Other instances with the same content
        Check(
            l =>
            {
                l.List = [.. all];
                l.Array = [.. all];
                l.Interface = all.ToArray();
                l.ReadOnly = new ReadOnlyCollection<T>([.. all]);
            });

        void Check(Action<Lists<T>> change, params string[] expected)
        {
            using var context = EntryTestContext.Create(model, nameof(EntryValueTypesTest) + "Lists");
            var entity = Create();
            var entry = context.Attach(entity);

            change(entity);
            context.ChangeTracker.DetectChanges();

            Assert.Equal(expected, entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name));
            AssertSame(Create(), (Lists<T>)entry.OriginalValues.ToObject());

            entry.State = EntityState.Unchanged;
            AssertSame(Create(), entity);

            var changed = Create();
            change(changed);
            change(entity);
            context.ChangeTracker.DetectChanges();
            context.ChangeTracker.AcceptAllChanges();
            AssertSame(changed, entity);
            AssertSame(changed, (Lists<T>)entry.OriginalValues.ToObject());
        }

        Lists<T> Create()
            => new()
            {
                Id = 1,
                List = [.. all],
                Array = [.. all],
                Interface = [.. all],
                ReadOnly = new ReadOnlyCollection<T>([.. all])
            };

        static void AssertSame(Lists<T> expected, Lists<T> actual)
        {
            var comparer = new ExactComparer<T>();
            Assert.Equal(expected.List, actual.List, comparer);
            Assert.Equal(expected.Array, actual.Array, comparer);
            Assert.Equal(expected.Interface, actual.Interface, comparer);
            Assert.Equal(expected.ReadOnly, actual.ReadOnly, comparer);
        }
    }

    [Fact]
    public void Negative_zero_is_equal_to_zero()
    {
        // The documentation of the default comparers says that they use Equals, for which both zeros are equal
        AssertNotDetected(0d, -0d);
        AssertNotDetected(0f, -0f);
        AssertNotDetected<double?>(0d, -0d);
    }

    [Fact]
    public void Change_of_the_scale_of_a_decimal_is_not_a_change()
    {
        AssertNotDetected(1.0m, 1.00m);
        AssertNotDetected<decimal?>(0m, 0.000m);
    }

    private static void AssertNotDetected<T>(T value, T newValue)
    {
        using var context = EntryTestContext.Create(BuildHolder<T>(shadow: false), nameof(EntryValueTypesTest));
        var holder = new Holder<T> { Id = 1, Value = value };
        context.Attach(holder);
        holder.Value = newValue;

        Assert.False(context.ChangeTracker.HasChanges());
    }

    [Theory,
     InlineData(DateTimeKind.Utc, DateTimeKind.Local, false),
     InlineData(DateTimeKind.Utc, DateTimeKind.Unspecified, false),
     InlineData(DateTimeKind.Unspecified, DateTimeKind.Utc, false),
     InlineData(DateTimeKind.Utc, DateTimeKind.Local, true),
     InlineData(DateTimeKind.Utc, DateTimeKind.Unspecified, true),
     InlineData(DateTimeKind.Unspecified, DateTimeKind.Utc, true)]
    public void Change_of_the_kind_of_a_DateTime_is_saved_only_with_a_comparer_that_compares_the_kind(
        DateTimeKind kind,
        DateTimeKind newKind,
        bool compareKind)
    {
        // Documentation of value comparers: a type that Equals can't compare needs its own comparer. Equals ignores the kind.
        var databaseName = EntryTestContext.NewDatabaseName();
        var model = EntryTestContext.BuildModel(
            b =>
            {
                b.Entity<Holder<DateTime>>().Property(e => e.Id).ValueGeneratedNever();
                var property = b.Entity<Holder<DateTime>>().Property(e => e.Value);
                property.HasConversion(
                    v => v.Ticks + "|" + (int)v.Kind,
                    v => new DateTime(long.Parse(v.Split('|')[0]), (DateTimeKind)int.Parse(v.Split('|')[1])));
                if (compareKind)
                {
                    property.Metadata.SetValueComparer(
                        new ValueComparer<DateTime>(
                            (l, r) => l.Ticks == r.Ticks && l.Kind == r.Kind,
                            v => HashCode.Combine(v.Ticks, v.Kind)));
                }
            });
        var ticks = new DateTime(2020, 2, 29).Ticks;
        EntryTestContext.Seed(model, databaseName, new Holder<DateTime> { Id = 1, Value = new DateTime(ticks, kind) });

        using (var context = EntryTestContext.Create(model, databaseName))
        {
            var holder = context.Set<Holder<DateTime>>().Single();
            Assert.Equal(kind, holder.Value.Kind);
            holder.Value = new DateTime(ticks, newKind);
            Assert.Equal(compareKind ? 1 : 0, context.SaveChanges());
            Assert.Equal(EntityState.Unchanged, context.Entry(holder).State);
            Assert.Equal(compareKind ? newKind : kind, context.Entry(holder).Property(e => e.Value).OriginalValue.Kind);
            Assert.Equal(0, context.SaveChanges());
        }

        using (var context = EntryTestContext.Create(model, databaseName))
        {
            var stored = context.Set<Holder<DateTime>>().Single().Value;
            Assert.Equal((ticks, compareKind ? newKind : kind), (stored.Ticks, stored.Kind));
        }
    }

    [Fact]
    public void Class_with_converter_and_without_comparer_is_modified_only_when_the_instance_is_replaced()
    {
        // Documentation: immutable instances are assumed when no comparer is given
        var databaseName = EntryTestContext.NewDatabaseName();
        var model = EntryTestContext.BuildModel(
            b =>
            {
                b.Entity<Holder<MutableClass>>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Holder<MutableClass>>().Property(e => e.Value).HasConversion(v => v.Text, v => new MutableClass { Text = v });
            });
        EntryTestContext.Seed(model, databaseName, new Holder<MutableClass> { Id = 1, Value = new MutableClass { Text = "a" } });

        using (var context = EntryTestContext.Create(model, databaseName))
        {
            var holder = context.Set<Holder<MutableClass>>().Single();
            var entry = context.Entry(holder);

            holder.Value.Text = "b";
            Assert.False(context.ChangeTracker.HasChanges());

            holder.Value = new MutableClass { Text = "c" };
            Assert.True(context.ChangeTracker.HasChanges());
            Assert.Equal("b", entry.Property(e => e.Value).OriginalValue.Text);

            Assert.Equal(1, context.SaveChanges());
            Assert.Same(holder.Value, entry.Property(e => e.Value).OriginalValue);
            Assert.Equal(0, context.SaveChanges());
        }

        using (var context = EntryTestContext.Create(model, databaseName))
        {
            Assert.Equal("c", context.Set<Holder<MutableClass>>().Single().Value.Text);
        }
    }

    // Two values of DateTimeOffset are equal when they are the same instant, whatever the offsets
    private static object? Exact(object? value)
        => value is DateTimeOffset offset ? (offset.DateTime, offset.Offset) : value;

    private static void AssertValue(object? expected, object? actual)
        => Assert.Equal(Exact(expected), Exact(actual));

    private class ExactComparer<T> : IEqualityComparer<T>
    {
        public bool Equals(T? x, T? y)
            => object.Equals(Exact(x), Exact(y));

        public int GetHashCode(T obj)
            => obj?.GetHashCode() ?? 0;
    }

    private static void Invoke(string method, string typeName, bool nullable)
    {
        var type = Values.Keys.Single(t => t.Name == typeName);
        object?[] values = Values[type];
        if (nullable)
        {
            type = typeof(Nullable<>).MakeGenericType(type);
        }

        if (nullable || (!type.IsValueType && method != nameof(UseAsKey)))
        {
            values = [null, .. values];
        }

        foreach (var shadow in new[] { false, true })
        {
            typeof(EntryValueTypesTest).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(type)
                .Invoke(null, BindingFlags.DoNotWrapExceptions, null, [values, shadow], CultureInfo.InvariantCulture);
        }
    }

    private static IModel BuildHolder<T>(bool shadow)
        => EntryTestContext.BuildModel(
            b =>
            {
                if (shadow)
                {
                    b.Entity<ShadowHolder>().Property(e => e.Id).ValueGeneratedNever();
                    Convert(b.Entity<ShadowHolder>().Property<T>("Value"));
                }
                else
                {
                    b.Entity<Holder<T>>().Property(e => e.Id).ValueGeneratedNever();
                    Convert(b.Entity<Holder<T>>().Property(e => e.Value));
                }
            });

    private static void Convert<T>(PropertyBuilder<T> property)
    {
        var type = typeof(T).UnwrapNullableType();
        if (type == typeof(PlainStruct))
        {
            property.HasConversion(new PlainStructConverter());
        }
        else if (type == typeof(RecordStruct))
        {
            property.HasConversion(new RecordStructConverter());
        }
        else if (type == typeof(RecordClass))
        {
            property.HasConversion(new RecordClassConverter());
        }
    }

    private static void ConvertElement<T>(PrimitiveCollectionBuilder collection)
    {
        var type = typeof(T).UnwrapNullableType();
        if (type == typeof(PlainStruct))
        {
            collection.ElementType().HasConversion(typeof(PlainStructConverter));
        }
        else if (type == typeof(RecordStruct))
        {
            collection.ElementType().HasConversion(typeof(RecordStructConverter));
        }
        else if (type == typeof(RecordClass))
        {
            collection.ElementType().HasConversion(typeof(RecordClassConverter));
        }
    }

    private class PlainStructConverter() : ValueConverter<PlainStruct, string>(
        v => v.X + "|" + v.Text, v => new PlainStruct { X = int.Parse(v.Split('|', StringSplitOptions.None)[0]) });

    private class RecordStructConverter() : ValueConverter<RecordStruct, string>(
        v => v.X + "|" + v.Text, v => new RecordStruct(int.Parse(v.Split('|', StringSplitOptions.None)[0]), null));

    private class RecordClassConverter() : ValueConverter<RecordClass, string>(
        v => v.X + "|" + v.Text, v => new RecordClass(int.Parse(v.Split('|', StringSplitOptions.None)[0]), null));

    private enum ByteEnum : byte
    {
        Max = byte.MaxValue
    }

    private enum LongEnum : long
    {
        Min = long.MinValue,
        Max = long.MaxValue
    }

    private enum ULongEnum : ulong
    {
        Max = ulong.MaxValue
    }

    private struct PlainStruct
    {
        public int X { get; set; }
        public string? Text { get; set; }
    }

    private readonly record struct RecordStruct(int X, string? Text);

    private record RecordClass(int X, string? Text);

    private class MutableClass
    {
        public string? Text { get; set; }
    }

    private class Holder<T>
    {
        public int Id { get; set; }
        public T Value { get; set; } = default!;
    }

    private class ShadowHolder
    {
        public int Id { get; set; }
    }

    private class KeyHolder<T>
    {
        public T Id { get; set; } = default!;
        public T AlternateId { get; set; } = default!;
        public int Number { get; set; }
    }

    private class Lists<T>
    {
        public int Id { get; set; }
        public List<T>? List { get; set; }
        public T[]? Array { get; set; }
        public IList<T>? Interface { get; set; }
        public ReadOnlyCollection<T>? ReadOnly { get; set; }
    }
}
