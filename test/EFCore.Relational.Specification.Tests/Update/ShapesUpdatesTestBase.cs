// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections;
using System.Globalization;

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Helpers for tests that save entities with parts: owned and complex types, collections, and several tables.
///     After every save, the tests check that a new context reads the expected values, that the tracked states, current and original
///     values are the same as in that new context, and that a second save has nothing to do.
/// </summary>
public abstract class ShapesUpdatesTestBase(NonSharedFixture fixture) : NonSharedModelTestBase(fixture), IClassFixture<NonSharedFixture>
{
    protected override string NonSharedStoreName
        => GetType().Name;

    // HasChanges is null when nothing says whether the edit is a change.
    protected sealed record Step<T>(Action<DbContext, List<T>> Edit, Func<T[]> Expected, bool? HasChanges = true);

    protected Task<ContextFactory<DbContext>> InitializeShapes(Action<ModelBuilder> onModelCreating)
        => InitializeNonSharedTest<DbContext>(
            onModelCreating,
            onConfiguring: b => b.ConfigureWarnings(w => w.Ignore(
                RelationalEventId.OwnedEntityMappedToJsonCollectionWarning,
                RelationalEventId.OptionalDependentWithAllNullPropertiesWarning,
                RelationalEventId.OptionalDependentWithoutIdentifyingPropertyWarning,
                RelationalEventId.ForeignKeyTpcPrincipalWarning,
                CoreEventId.DuplicateDependentEntityTypeInstanceWarning,
                CoreEventId.CollectionWithoutComparer)));

    /// <summary>
    ///     Saves the entities, edits them in the given steps with a save after each, and checks the database and the context every time.
    ///     The edited entities come from a query, or they are the same instances that were inserted before.
    /// </summary>
    protected async Task<ContextFactory<DbContext>> SaveAndCheck<T>(
        Action<ModelBuilder> onModelCreating,
        bool fromQuery,
        Func<T[]> seed,
        Func<IQueryable<T>, IQueryable<T>>? include,
        params Step<T>[] steps)
        where T : class
    {
        var factory = await InitializeShapes(onModelCreating);

        await using var context = factory.CreateDbContext();
        List<T> entities;
        if (fromQuery)
        {
            await using (var seedContext = factory.CreateDbContext())
            {
                seedContext.AddRange(seed());
                await seedContext.SaveChangesAsync();
            }

            entities = await Load(context, include);
        }
        else
        {
            entities = [.. seed()];
            context.AddRange(entities);
            context.SaveChanges();
        }

        await Check(factory, context, seed, include);

        for (var i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            step.Edit(context, entities);
            if (step.HasChanges is { } hasChanges)
            {
                Assert.True(
                    hasChanges == context.ChangeTracker.HasChanges(),
                    hasChanges ? $"The changes of step {i} were not detected." : $"Step {i} has no changes, but some were detected.");
            }

            _ = fromQuery ? await context.SaveChangesAsync() : context.SaveChanges();

            await Check(factory, context, step.Expected, include);
        }

        return factory;
    }

    protected Task<ContextFactory<DbContext>> SaveAndCheck<T>(
        Action<ModelBuilder> onModelCreating,
        bool fromQuery,
        Func<T[]> seed,
        params Step<T>[] steps)
        where T : class
        => SaveAndCheck(onModelCreating, fromQuery, seed, null, steps);

    /// <summary>
    ///     Checks the values in the database, the tracked entities, their original values, and that nothing is left to save.
    /// </summary>
    protected async Task Check<T>(
        ContextFactory<DbContext> factory,
        DbContext context,
        Func<T[]> expected,
        Func<IQueryable<T>, IQueryable<T>>? include = null)
        where T : class
    {
        var expectedText = DumpAll(expected());

        await using var freshContext = factory.CreateDbContext();
        Assert.Equal(expectedText, DumpAll(await Load(freshContext, include)));

        Assert.All(context.ChangeTracker.Entries(), e => Assert.Equal(EntityState.Unchanged, e.State));
        Assert.Equal(expectedText, DumpAll(context.ChangeTracker.Entries<T>().Select(e => e.Entity)));
        Assert.Equal(DescribeEntries(freshContext), DescribeEntries(context));

        Assert.Equal(0, await context.SaveChangesAsync());
        Assert.False(context.ChangeTracker.HasChanges());
    }

    protected async Task CheckDatabase<T>(
        ContextFactory<DbContext> factory,
        Func<T[]> expected,
        Func<IQueryable<T>, IQueryable<T>>? include = null)
        where T : class
    {
        await using var context = factory.CreateDbContext();
        Assert.Equal(DumpAll(expected()), DumpAll(await Load(context, include)));
    }

    protected static async Task Insert(ContextFactory<DbContext> factory, params object[] entities)
    {
        await using var context = factory.CreateDbContext();
        context.AddRange(entities);
        await context.SaveChangesAsync();
    }

    protected static async Task<List<T>> Load<T>(DbContext context, Func<IQueryable<T>, IQueryable<T>>? include = null)
        where T : class
        => Sort(await (include == null ? context.Set<T>() : include(context.Set<T>())).ToListAsync());

    /// <summary>
    ///     Reads a column with plain SQL, one value for each row, ordered by the Id column.
    /// </summary>
    protected static async Task<List<string?>> ReadColumn(ContextFactory<DbContext> factory, string table, string column)
    {
        await using var context = factory.CreateDbContext();
        return await context.Database
            .SqlQueryRaw<string?>($"SELECT CAST(\"{column}\" AS nvarchar(4000)) AS \"Value\" FROM \"{table}\" ORDER BY \"Id\"")
            .ToListAsync();
    }

    protected static async Task<int> CountRows(ContextFactory<DbContext> factory, string table)
    {
        await using var context = factory.CreateDbContext();
        return await context.Database.SqlQueryRaw<int>($"SELECT COUNT(*) AS \"Value\" FROM \"{table}\"").SingleAsync();
    }

    private static List<T> Sort<T>(IEnumerable<T> entities)
        where T : class
        => entities.OrderBy(e => (int)e.GetType().GetProperty("Id")!.GetValue(e)!).ToList();

    protected static string DumpAll<T>(IEnumerable<T> entities)
        where T : class
        => string.Join(Environment.NewLine, Sort(entities).Select(e => Dump(e)));

    /// <summary>
    ///     Describes all tracked entries with their keys, states, current and original values, also of complex and shadow properties.
    /// </summary>
    protected static string DescribeEntries(DbContext context)
        => string.Join(
            Environment.NewLine,
            context.ChangeTracker.Entries().Select(DescribeEntry).OrderBy(e => e, StringComparer.Ordinal));

    private static string DescribeEntry(EntityEntry entry)
    {
        var builder = new StringBuilder(entry.Metadata.DisplayName());
        builder.Append(' ').Append(entry.State);
        DescribeProperties(entry.Properties, entry.ComplexProperties, entry.ComplexCollections, builder);

        return builder.ToString();
    }

    private static void DescribeProperties(
        IEnumerable<PropertyEntry> properties,
        IEnumerable<ComplexPropertyEntry> complexProperties,
        IEnumerable<ComplexCollectionEntry> complexCollections,
        StringBuilder builder)
    {
        foreach (var property in properties)
        {
            builder.Append(' ').Append(property.Metadata.Name).Append('=').Append(Dump(property.CurrentValue));
            if (property.IsModified)
            {
                builder.Append(" modified");
            }

            var original = Dump(property.OriginalValue);
            if (original != Dump(property.CurrentValue))
            {
                builder.Append(" originally ").Append(original);
            }
        }

        foreach (var complexProperty in complexProperties)
        {
            builder.Append(' ').Append(complexProperty.Metadata.Name).Append("={");
            if (complexProperty.CurrentValue == null)
            {
                builder.Append("null");
            }
            else
            {
                DescribeProperties(
                    complexProperty.Properties, complexProperty.ComplexProperties, complexProperty.ComplexCollections, builder);
            }

            builder.Append('}');
        }

        foreach (var collection in complexCollections)
        {
            builder.Append(' ').Append(collection.Metadata.Name).Append('=');
            if (collection.CurrentValue == null)
            {
                builder.Append("null");
                continue;
            }

            builder.Append('[');
            var index = 0;
            foreach (var element in collection.CurrentValue)
            {
                if (element == null)
                {
                    builder.Append("null;");
                }
                else
                {
                    var elementEntry = collection[index];
                    builder.Append(elementEntry.State);
                    // ComplexElementEntry.ComplexProperties also returns collections, which throws. There is a test for that.
                    DescribeProperties(
                        elementEntry.Properties,
                        elementEntry.Metadata.ComplexType.GetComplexProperties()
                            .Where(p => !p.IsCollection).Select(p => elementEntry.ComplexProperty(p)),
                        elementEntry.ComplexCollections,
                        builder);
                    builder.Append(';');
                }

                index++;
            }

            builder.Append(']');
        }
    }

    /// <summary>
    ///     Writes a value or an object with all its public properties, so that two objects can be compared as text.
    /// </summary>
    protected static string Dump(object? value)
    {
        var builder = new StringBuilder();
        Dump(value, builder, []);
        return builder.ToString();
    }

    private static void Dump(object? value, StringBuilder builder, List<object> parents)
    {
        switch (value)
        {
            case null:
                builder.Append("null");
                return;
            case string text:
                builder.Append('\'').Append(text).Append('\'');
                return;
            case char character:
                builder.Append("char ").Append((int)character);
                return;
            case byte[] bytes:
                builder.Append("0x").Append(Convert.ToHexString(bytes));
                return;
            case float or double:
                builder.Append(((IFormattable)value).ToString("R", CultureInfo.InvariantCulture));
                return;
            case decimal number:
                builder.Append(number.ToString("0.#############################", CultureInfo.InvariantCulture));
                return;
            case DateTime or DateTimeOffset or DateOnly or TimeOnly:
                builder.Append(((IFormattable)value).ToString("O", CultureInfo.InvariantCulture));
                return;
            case Enum:
                builder.Append(value.GetType().Name).Append('.').Append(value);
                return;
        }

        var type = value.GetType();
        if (type.IsPrimitive || value is Guid or TimeSpan)
        {
            builder.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
            return;
        }

        if (value is IEnumerable enumerable and not IDictionary<string, object>)
        {
            builder.Append('[');
            foreach (var element in enumerable)
            {
                Dump(element, builder, parents);
                builder.Append(", ");
            }

            builder.Append(']');
            return;
        }

        if (parents.Any(p => ReferenceEquals(p, value)))
        {
            builder.Append("(parent)");
            return;
        }

        if (!type.IsValueType)
        {
            parents.Add(value);
        }

        builder.Append(type.Name).Append(" {");
        foreach (var property in type.GetProperties().Where(p => p.GetIndexParameters().Length == 0).OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            builder.Append(' ').Append(property.Name).Append(": ");
            Dump(property.GetValue(value), builder, parents);
        }

        builder.Append(" }");

        if (!type.IsValueType)
        {
            parents.RemoveAt(parents.Count - 1);
        }
    }

    public enum ByteEnum : byte
    {
        Zero,
        One,
        Max = byte.MaxValue
    }

    public enum SByteEnum : sbyte
    {
        Min = sbyte.MinValue,
        Zero = 0,
        One
    }

    public enum LongEnum : long
    {
        Min = long.MinValue,
        Zero = 0,
        Max = long.MaxValue
    }

    public enum ULongEnum : ulong
    {
        Zero,
        One,
        Max = ulong.MaxValue
    }

    public enum TextEnum
    {
        None,
        First,
        Second
    }

    /// <summary>
    ///     All types of values, each also in its nullable form.
    /// </summary>
    public class AllValues
    {
        public int Marker { get; set; }

        public bool Bool { get; set; }
        public byte Byte { get; set; }
        public sbyte SByte { get; set; }
        public short Short { get; set; }
        public ushort UShort { get; set; }
        public int Int { get; set; }
        public uint UInt { get; set; }
        public long Long { get; set; }
        public ulong ULong { get; set; }
        public char Char { get; set; } = 'a';
        public float Float { get; set; }
        public double Double { get; set; }
        public decimal Decimal { get; set; }
        public string String { get; set; } = "";
        public Guid Guid { get; set; }
        public DateTime DateTime { get; set; }
        public DateTimeOffset DateTimeOffset { get; set; }
        public DateOnly DateOnly { get; set; }
        public TimeOnly TimeOnly { get; set; }
        public TimeSpan TimeSpan { get; set; }
        public byte[] Bytes { get; set; } = [];
        public ByteEnum ByteEnum { get; set; }
        public SByteEnum SByteEnum { get; set; }
        public LongEnum LongEnum { get; set; }
        public ULongEnum ULongEnum { get; set; }
        public TextEnum TextEnum { get; set; }
        public int IntAsText { get; set; }
        public bool BoolAsText { get; set; }
        public string TextAsBool { get; set; } = "no";
        public DateTime DateTimeAsLong { get; set; }

        public bool? NullableBool { get; set; }
        public byte? NullableByte { get; set; }
        public sbyte? NullableSByte { get; set; }
        public short? NullableShort { get; set; }
        public ushort? NullableUShort { get; set; }
        public int? NullableInt { get; set; }
        public uint? NullableUInt { get; set; }
        public long? NullableLong { get; set; }
        public ulong? NullableULong { get; set; }
        public char? NullableChar { get; set; }
        public float? NullableFloat { get; set; }
        public double? NullableDouble { get; set; }
        public decimal? NullableDecimal { get; set; }
        public string? NullableString { get; set; }
        public Guid? NullableGuid { get; set; }
        public DateTime? NullableDateTime { get; set; }
        public DateTimeOffset? NullableDateTimeOffset { get; set; }
        public DateOnly? NullableDateOnly { get; set; }
        public TimeOnly? NullableTimeOnly { get; set; }
        public TimeSpan? NullableTimeSpan { get; set; }
        public byte[]? NullableBytes { get; set; }
        public ByteEnum? NullableByteEnum { get; set; }
        public SByteEnum? NullableSByteEnum { get; set; }
        public LongEnum? NullableLongEnum { get; set; }
        public ULongEnum? NullableULongEnum { get; set; }
        public TextEnum? NullableTextEnum { get; set; }
        public int? NullableIntAsText { get; set; }
        public bool? NullableBoolAsText { get; set; }
        public string? NullableTextAsBool { get; set; }
        public DateTime? NullableDateTimeAsLong { get; set; }

        public static string[] Names { get; }
            = typeof(AllValues).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(p => p.Name).Where(n => n != nameof(Marker)).ToArray();

        // Boundary values that the types of the databases can also hold.
        private static readonly Dictionary<string, object[]> _values = new()
        {
            [nameof(Bool)] = [true, false],
            [nameof(Byte)] = [byte.MaxValue, (byte)1, byte.MinValue],
            [nameof(SByte)] = [sbyte.MinValue, sbyte.MaxValue, (sbyte)-1, (sbyte)0],
            [nameof(Short)] = [short.MinValue, short.MaxValue, (short)0],
            [nameof(UShort)] = [ushort.MaxValue, (ushort)1, (ushort)0],
            [nameof(Int)] = [int.MinValue, int.MaxValue, 0],
            [nameof(UInt)] = [uint.MaxValue, 1u, 0u],
            [nameof(Long)] = [long.MinValue, long.MaxValue, 0L],
            [nameof(ULong)] = [ulong.MaxValue, long.MaxValue + 1UL, (ulong)long.MaxValue, 1UL, 0UL],
            [nameof(Char)] = ['z', '\u00e9', '"', '\\', '\'', '+', '<', '&', '\u6d4b', '\n', ' '],
            [nameof(Float)] = [float.MaxValue, float.MinValue, float.Epsilon, 0.1f, 1f / 3, 0f],
            [nameof(Double)] = [double.MaxValue, double.MinValue, double.Epsilon, 0.1, 0.1 + 0.2, 1d / 3, 0d],
            [nameof(Decimal)] = [12345678901234567890.12345678m, -0.00000001m, 1m, 0m],
            [nameof(String)] =
                ["x", " ", "null", "true", "123", "[1]", "{}", "\"quoted\"", "back\\slash", "it's", "a+b<c>&", "\u00e9\u6d4b\U0001F600", "a\r\n\tb", ""],
            [nameof(Guid)] = [Guid.Parse("c0a80101-1111-2222-3333-abcdefabcdef"), Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff"), Guid.Empty],
            [nameof(DateTime)] =
                [DateTime.MaxValue, new DateTime(2024, 2, 29, 23, 59, 59).AddTicks(1234567), new DateTime(1753, 1, 1), DateTime.MinValue],
            [nameof(DateTimeOffset)] =
            [
                new DateTimeOffset(2024, 2, 29, 23, 59, 59, TimeSpan.FromHours(14)).AddTicks(1234567),
                new DateTimeOffset(2024, 2, 29, 0, 0, 0, TimeSpan.FromMinutes(-210)),
                new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero),
                DateTimeOffset.MinValue
            ],
            [nameof(DateOnly)] = [DateOnly.MaxValue, new DateOnly(2024, 2, 29), DateOnly.MinValue],
            [nameof(TimeOnly)] = [TimeOnly.MaxValue, new TimeOnly(12, 0, 0).Add(TimeSpan.FromTicks(1)), TimeOnly.MinValue],
            [nameof(TimeSpan)] = [new TimeSpan(0, 23, 59, 59).Add(TimeSpan.FromTicks(9999999)), TimeSpan.FromTicks(1), TimeSpan.Zero],
            [nameof(Bytes)] = [new byte[] { 0, 251, 255, 62, 63 }, new byte[] { 0 }, Array.Empty<byte>()],
            [nameof(ByteEnum)] = [ByteEnum.Max, ByteEnum.One, (ByteEnum)77, ByteEnum.Zero],
            [nameof(SByteEnum)] = [SByteEnum.Min, SByteEnum.One, SByteEnum.Zero],
            [nameof(LongEnum)] = [LongEnum.Min, LongEnum.Max, LongEnum.Zero],
            [nameof(ULongEnum)] = [ULongEnum.Max, ULongEnum.One, ULongEnum.Zero],
            [nameof(TextEnum)] = [TextEnum.Second, TextEnum.First, TextEnum.None],
            [nameof(IntAsText)] = [int.MinValue, 7, 0],
            [nameof(BoolAsText)] = [true, false],
            [nameof(TextAsBool)] = ["yes", "no"],
            [nameof(DateTimeAsLong)] = [new DateTime(2024, 2, 29, 1, 2, 3), DateTime.MinValue]
        };

        public static object?[] GetValues(string name)
            => name.StartsWith("Nullable", StringComparison.Ordinal)
                ? [_values[name["Nullable".Length..]][0], null, .. _values[name["Nullable".Length..]].Skip(1), null]
                : (object?[])_values[name];

        public static AllValues Create()
            => new();

        public AllValues With(string name, object? value)
        {
            typeof(AllValues).GetProperty(name)!.SetValue(this, value);
            return this;
        }

        public object? Get(string name)
            => typeof(AllValues).GetProperty(name)!.GetValue(this);
    }

    public static IEnumerable<object[]> AllValueNames
        => AllValues.Names.Select(n => new object[] { n });

    /// <summary>
    ///     Configures the properties of <see cref="AllValues" /> with the method that gets the builder for a property.
    /// </summary>
    protected static void ConfigureAllValues(Func<string, PropertyBuilder> property)
        => ConfigureAllValues(
            (n, p, s) => property(n).HasPrecision(p, s),
            (n, c) => property(n).HasConversion(c));

    protected static void ConfigureAllValues(
        Action<string, int, int> setPrecision,
        Action<string, ValueConverter> setConverter)
    {
        foreach (var prefix in new[] { "", "Nullable" })
        {
            setPrecision(prefix + nameof(AllValues.Decimal), 28, 8);
            setConverter(prefix + nameof(AllValues.TextEnum), new EnumToStringConverter<TextEnum>());
            setConverter(prefix + nameof(AllValues.IntAsText), new NumberToStringConverter<int>());
            setConverter(prefix + nameof(AllValues.BoolAsText), new BoolToStringConverter("Non", "Oui"));
            setConverter(prefix + nameof(AllValues.TextAsBool), new ValueConverter<string, bool>(v => v == "yes", v => v ? "yes" : "no"));
            setConverter(
                prefix + nameof(AllValues.DateTimeAsLong), new ValueConverter<DateTime, long>(v => v.Ticks, v => new DateTime(v)));
        }
    }
}
