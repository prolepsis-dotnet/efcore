// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// ReSharper disable MethodHasAsyncOverload

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Database defaults and sentinels for values of many types.
/// </summary>
public abstract class DefaultValueSaveTestBase(NonSharedFixture fixture) : SavingTestBase(fixture)
{
    public static IEnumerable<object[]> TypeData
        => from type in new[]
           {
               typeof(bool), typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(uint), typeof(long), typeof(ulong),
               typeof(char), typeof(float), typeof(double), typeof(decimal), typeof(string), typeof(Guid), typeof(DateTime),
               typeof(DateTimeOffset), typeof(DateOnly), typeof(TimeOnly), typeof(TimeSpan), typeof(byte[]), typeof(Tone),
               typeof(Rank)
           }
           from ownSentinel in new[] { false, true }
           select new object[] { type, ownSentinel };

    // Each type has a default in the database, another value, and a value for the sentinel that is used if one is configured
    [Theory, MemberData(nameof(TypeData))]
    public virtual Task Database_default_and_sentinel_of_a_type(Type type, bool ownSentinel)
        => type switch
        {
            // With the default true, the sentinel of a bool is true already, so the own one is false
            _ when type == typeof(bool) => ownSentinel
                ? DefaultAsync<bool>(true, true, false, ownSentinel)
                : DefaultAsync<bool>(true, false, true, ownSentinel),
            _ when type == typeof(byte) => DefaultAsync<byte>(7, byte.MaxValue, 1, ownSentinel),
            _ when type == typeof(sbyte) => DefaultAsync<sbyte>(-7, sbyte.MinValue, -1, ownSentinel),
            _ when type == typeof(short) => DefaultAsync<short>(7, short.MinValue, -1, ownSentinel),
            _ when type == typeof(ushort) => DefaultAsync<ushort>(7, ushort.MaxValue, 1, ownSentinel),
            _ when type == typeof(uint) => DefaultAsync(7u, uint.MaxValue, 1u, ownSentinel),
            _ when type == typeof(long) => DefaultAsync(7L, long.MinValue, -1L, ownSentinel),
            _ when type == typeof(ulong) => DefaultAsync(7UL, (ulong)long.MaxValue, 1UL, ownSentinel),
            _ when type == typeof(char) => DefaultAsync('d', '\'', '?', ownSentinel),
            _ when type == typeof(float) => DefaultAsync(1.5f, -2.5f, -1f, ownSentinel),
            _ when type == typeof(double) => DefaultAsync(1.5, double.MinValue, -1.0, ownSentinel),
            _ when type == typeof(decimal) => DefaultAsync(1.25m, -9999999999999999.99m, -1m, ownSentinel),
            _ when type == typeof(string) => DefaultAsync<string>("d'é", "", "?", ownSentinel),
            _ when type == typeof(Guid) => DefaultAsync(
                new Guid("11111111-2222-3333-4444-555555555555"), new Guid("ffffffff-ffff-ffff-ffff-ffffffffffff"),
                new Guid("99999999-9999-9999-9999-999999999999"), ownSentinel),
            _ when type == typeof(DateTime) => DefaultAsync(
                new DateTime(2000, 2, 29, 1, 2, 3), DateTime.MaxValue, new DateTime(1900, 1, 1), ownSentinel),
            _ when type == typeof(DateTimeOffset) => DefaultAsync(
                new DateTimeOffset(2000, 2, 29, 1, 2, 3, TimeSpan.FromHours(5.75)), DateTimeOffset.MaxValue,
                new DateTimeOffset(1900, 1, 1, 0, 0, 0, TimeSpan.Zero), ownSentinel),
            _ when type == typeof(DateOnly) => DefaultAsync(
                new DateOnly(2000, 2, 29), DateOnly.MaxValue, new DateOnly(1900, 1, 1), ownSentinel),
            _ when type == typeof(TimeOnly) => DefaultAsync(
                new TimeOnly(1, 2, 3), TimeOnly.MaxValue, new TimeOnly(23, 0), ownSentinel),
            _ when type == typeof(TimeSpan) => DefaultAsync(
                TimeSpan.FromMinutes(90), TimeSpan.FromTicks(1), TimeSpan.FromHours(23), ownSentinel),
            _ when type == typeof(byte[]) => DefaultAsync<byte[]>([1, 2], [], [9], ownSentinel),
            _ when type == typeof(Tone) => DefaultAsync(Tone.Low, Tone.High, Tone.Mid, ownSentinel),
            _ => DefaultAsync(Rank.Low, Rank.High, Rank.Mid, ownSentinel)
        };

    private async Task DefaultAsync<T>(T databaseDefault, T other, T sentinel, bool ownSentinel)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Setting<T>>(
                e =>
                {
                    e.ToTable("Settings");
                    var property = e.Property(s => s.Value).HasDefaultValue(databaseDefault);
                    if (typeof(T) == typeof(Rank))
                    {
                        property.HasConversion<string>();
                    }

                    if (typeof(T) == typeof(decimal))
                    {
                        property.HasPrecision(18, 2);
                    }

                    if (ownSentinel)
                    {
                        property.HasSentinel(sentinel);
                    }
                }));

        using var context = factory.CreateDbContext();

        // The value that means "not set": the configured one, or the one of the CLR type. For bool with the default true, it's true
        // if no other one is configured.
        var unset = ownSentinel
            ? sentinel
            : typeof(T) == typeof(bool)
                ? databaseDefault
                : default;
        var clrDefault = default(T);
        var isClrDefaultStored = ownSentinel
            ? !EqualityComparer<T>.Default.Equals(sentinel, clrDefault)
            : typeof(T) == typeof(bool);

        var rows = new List<Setting<T>> { new() { Name = "unset", Value = unset! }, new() { Name = "other", Value = other } };
        if (clrDefault is not null)
        {
            rows.Add(new Setting<T> { Name = "clr", Value = clrDefault });
        }

        var comparer = context.Model.FindEntityType(typeof(Setting<T>))!.FindProperty("Value")!.GetValueComparer();
        var expected = rows.Select(
                r => r.Name switch
                {
                    "unset" => databaseDefault,
                    "other" => other,
                    _ => isClrDefaultStored ? clrDefault! : databaseDefault
                })
            .ToList();

        context.AddRange(rows);
        context.SaveChanges();

        using (var check = factory.CreateDbContext())
        {
            var stored = await check.Set<Setting<T>>().ToListAsync();
            foreach (var (row, value) in rows.Zip(expected))
            {
                var storedValue = stored.Single(s => s.Name == row.Name).Value;
                Assert.True(comparer.Equals(value, storedValue), $"{row.Name}: stored {Format(storedValue)}, expected {Format(value)}");
                Assert.True(comparer.Equals(value, row.Value), $"{row.Name}: tracked {Format(row.Value)}, expected {Format(value)}");
            }
        }

        await AssertTrackedAsStoredAsync(context);
    }

    [Theory]
    [InlineData("NONE")]
    [InlineData("none")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("x")]
    public virtual async Task Sentinel_is_compared_with_the_comparer_of_the_property(string? value)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Setting<string?>>(
                e =>
                {
                    e.ToTable("Settings");
                    var property = e.Property(s => s.Value).HasDefaultValue("db").HasSentinel("none");
                    property.Metadata.SetValueComparer(
                        new ValueComparer<string?>(
                            (a, c) => string.Equals(a, c, StringComparison.OrdinalIgnoreCase),
                            a => a == null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(a)));
                }));

        using var context = factory.CreateDbContext();
        var row = new Setting<string?> { Name = "a", Value = value };
        context.Add(row);
        context.SaveChanges();

        var expected = value is "none" or "NONE" ? "db" : value;
        await AssertStoreAsync(factory, c => c.Set<Setting<string?>>().Select(s => s.Value), expected);
        Assert.Equal(expected, row.Value);
        await AssertTrackedAsStoredAsync(context);
    }

    public enum Tone : ushort
    {
        None,
        Low,
        Mid,
        High = ushort.MaxValue
    }

    public enum Rank
    {
        None,
        Low,
        Mid,
        High
    }

    private Task<ContextFactory<DbContext>> CreateFactoryAsync(Action<ModelBuilder> onModelCreating)
        => InitializeNonSharedTest<DbContext>(onModelCreating);

    protected class Setting<T>
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public T Value { get; set; } = default!;
    }
}
