// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections;
using System.Globalization;

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Helpers for tests that change relationships and then compare the tracked entities, a new context and the rows.
/// </summary>
public abstract class RelationshipUpdatesTestBase(NonSharedFixture fixture)
    : NonSharedModelTestBase(fixture), IClassFixture<NonSharedFixture>
{

    protected Task<ContextFactory<DbContext>> InitializeAsync(
        Action<ModelBuilder> onModelCreating,
        Func<DbContext, Task>? seed = null,
        Action<DbContextOptionsBuilder>? onConfiguring = null)
        => InitializeNonSharedTest(onModelCreating, onConfiguring, seed: seed);

    protected static async Task SaveAndVerifyAsync(DbContext context, bool async = true)
    {
        _ = async ? await context.SaveChangesAsync() : context.SaveChanges();

        await VerifySavedAsync(context);
    }

    /// <summary>
    ///     After saving: navigations fit the keys, current and original values fit the row, and nothing is left to save.
    /// </summary>
    protected static async Task VerifySavedAsync(DbContext context)
    {
        // Looking at the entries must not repair what is being checked
        var autoDetectChanges = context.ChangeTracker.AutoDetectChangesEnabled;
        context.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            await VerifyEntriesAsync(context);
        }
        finally
        {
            context.ChangeTracker.AutoDetectChangesEnabled = autoDetectChanges;
        }

        Assert.Equal(0, await context.SaveChangesAsync());
    }

    private static async Task VerifyEntriesAsync(DbContext context)
    {
        AssertNavigationsMatchKeys(context);

        foreach (var entry in context.ChangeTracker.Entries().ToList())
        {
            var name = Describe(entry);
            Assert.True(entry.State == EntityState.Unchanged, $"{name} is {entry.State} after saving.");

            var stored = await entry.GetDatabaseValuesAsync();
            Assert.True(stored != null, $"{name} is tracked, but has no row.");

            foreach (var property in entry.Metadata.GetProperties())
            {
                var comparer = property.GetValueComparer();
                var propertyEntry = entry.Property(property);

                Assert.True(
                    comparer.Equals(stored![property], propertyEntry.CurrentValue),
                    $"{name}.{property.Name}: row has {Format(stored[property])}, current value is {Format(propertyEntry.CurrentValue)}.");

                Assert.True(
                    comparer.Equals(stored[property], propertyEntry.OriginalValue),
                    $"{name}.{property.Name}: row has {Format(stored[property])}, original value is {Format(propertyEntry.OriginalValue)}.");
            }
        }
    }

    /// <summary>
    ///     Compares every navigation between tracked entities with what the current key values say.
    /// </summary>
    protected static void AssertNavigationsMatchKeys(DbContext context)
    {
        var entries = context.ChangeTracker.Entries().Where(e => e.State != EntityState.Deleted).ToList();

        foreach (var entry in entries)
        {
            foreach (var navigation in entry.Metadata.GetNavigations())
            {
                var foreignKey = navigation.ForeignKey;
                var expected = navigation.IsOnDependent
                    ? entries.Where(e => IsPair(e, entry, foreignKey)).Select(e => e.Entity).ToList()
                    : entries.Where(e => IsPair(entry, e, foreignKey)).Select(e => e.Entity).ToList();

                AssertNavigation(entry, navigation, expected);
            }

            foreach (var navigation in entry.Metadata.GetSkipNavigations())
            {
                var expected = entries
                    .Where(j => j.Metadata == navigation.JoinEntityType && IsPair(entry, j, navigation.ForeignKey))
                    .SelectMany(j => entries.Where(o => IsPair(o, j, navigation.Inverse.ForeignKey)))
                    .Select(e => e.Entity)
                    .Distinct<object>(ReferenceEqualityComparer.Instance)
                    .ToList();

                AssertNavigation(entry, navigation, expected);
            }
        }

        static bool IsPair(EntityEntry principal, EntityEntry dependent, IForeignKey foreignKey)
        {
            if (!foreignKey.PrincipalEntityType.IsAssignableFrom(principal.Metadata)
                || !foreignKey.DeclaringEntityType.IsAssignableFrom(dependent.Metadata))
            {
                return false;
            }

            for (var i = 0; i < foreignKey.Properties.Count; i++)
            {
                var principalProperty = foreignKey.PrincipalKey.Properties[i];
                var dependentValue = dependent.Property(foreignKey.Properties[i]).CurrentValue;
                if (dependentValue == null
                    || !principalProperty.GetKeyValueComparer().Equals(principal.Property(principalProperty).CurrentValue, dependentValue))
                {
                    return false;
                }
            }

            return true;
        }

        static void AssertNavigation(EntityEntry entry, INavigationBase navigation, List<object> expected)
        {
            var value = entry.Navigation(navigation).CurrentValue;
            var actual = value == null
                ? []
                : navigation.IsCollection
                    ? ((IEnumerable)value).Cast<object>().ToList()
                    : [value];

            Assert.True(
                actual.Count == expected.Count
                && actual.Distinct(ReferenceEqualityComparer.Instance).Count() == actual.Count
                && actual.All(a => expected.Any(e => ReferenceEquals(a, e))),
                $"{Describe(entry)}.{navigation.Name} has {actual.Count} entities [{Keys(actual)}], "
                + $"but the keys give {expected.Count} [{Keys(expected)}].");

            string Keys(List<object> entities)
                => string.Join(
                    ", ", entities.Select(e => Describe(
                        entry.Context.ChangeTracker.Entries().FirstOrDefault(o => ReferenceEquals(o.Entity, e))
                        ?? entry.Context.Entry(e))).Order(StringComparer.Ordinal));
        }
    }

    /// <summary>
    ///     Reads columns with plain SQL, ordered by these columns; each row as "1|2|null".
    /// </summary>
    protected static async Task<List<string>> ReadRowsAsync(DbContext context, string table, params string[] columns)
    {
        var helper = context.GetService<ISqlGenerationHelper>();
        var names = string.Join(", ", columns.Select(helper.DelimitIdentifier));
        var rows = new List<string>();

        await context.Database.OpenConnectionAsync();
        try
        {
            using var command = context.Database.GetDbConnection().CreateCommand();
            command.CommandText = $"SELECT {names} FROM {helper.DelimitIdentifier(table)} ORDER BY {names}";
            using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                rows.Add(string.Join("|", Enumerable.Range(0, columns.Length).Select(i => Format(reader.GetValue(i)))));
            }
        }
        finally
        {
            await context.Database.CloseConnectionAsync();
        }

        return rows;
    }

    protected static string Format(object? value)
        => value switch
        {
            null or DBNull => "null",
            byte[] bytes => Convert.ToHexString(bytes),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture)!
        };

    protected static string Describe(EntityEntry entry)
        => $"{entry.Metadata.ShortName()}({string.Join(", ", entry.Metadata.FindPrimaryKey()!.Properties.Select(p => Format(entry.Property(p).CurrentValue)))})";

    protected static void AssertRows(string[] expected, List<string> actual)
        => Assert.True(
            expected.SequenceEqual(actual),
            $"Expected rows [{string.Join(" ", expected)}], actual rows [{string.Join(" ", actual)}].");
}
