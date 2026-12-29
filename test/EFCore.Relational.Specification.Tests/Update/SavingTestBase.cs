// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Data.Common;
using System.Globalization;

// ReSharper disable MethodHasAsyncOverload

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Base for tests that save with a model of their own, and then compare the database, the tracked entities, and a second save.
///     Nothing is retried, unless the test asks for it.
/// </summary>
public abstract class SavingTestBase(NonSharedFixture fixture) : NonSharedModelTestBase(fixture), IClassFixture<NonSharedFixture>
{
    protected override string NonSharedStoreName
        => GetType().Name;

    protected override DbContextOptionsBuilder AddNonSharedOptions(DbContextOptionsBuilder builder)
        => ConfigureRelational(
            base.AddNonSharedOptions(builder)
                .ConfigureWarnings(w => w.Ignore(
                    RelationalEventId.BoolWithDefaultWarning,
                    RelationalEventId.OptionalDependentWithAllNullPropertiesWarning,
                    RelationalEventId.OptionalDependentWithoutIdentifyingPropertyWarning,
                    RelationalEventId.OwnedEntityMappedToJsonCollectionWarning,
                    RelationalEventId.TpcStoreGeneratedIdentityWarning,
                    CoreEventId.CollectionWithoutComparer)),
            o => o.WithExecutionStrategyFactory(d => new NonRetryingExecutionStrategy(d)));

    protected static DbContextOptionsBuilder ConfigureRelational(
        DbContextOptionsBuilder builder,
        Func<RelationalOptionsExtension, RelationalOptionsExtension> configure)
    {
        ((IDbContextOptionsBuilderInfrastructure)builder).AddOrUpdateExtension(
            configure(RelationalOptionsExtension.Extract(builder.Options)));

        return builder;
    }

    protected bool IsSqliteStore
        => NonSharedTestStoreFactory.GetType().Name.StartsWith("Sqlite", StringComparison.Ordinal);

    protected static bool IsSqlite(DbContext context)
        => context.Database.ProviderName!.EndsWith("Sqlite", StringComparison.Ordinal);

    protected static async Task<int> SaveAsync(DbContext context, bool async)
        => async ? await context.SaveChangesAsync() : context.SaveChanges();

    protected static async Task<TException> SaveFailsAsync<TException>(DbContext context, bool async)
        where TException : Exception
        => async
            ? await Assert.ThrowsAnyAsync<TException>(() => context.SaveChangesAsync())
            : Assert.ThrowsAny<TException>(() => context.SaveChanges());

    /// <summary>
    ///     Saves, and reports a failure with the step and the entities that it names, so that a known failure of one step can't be
    ///     taken for another one.
    /// </summary>
    protected static Task<int> SaveStepAsync(DbContext context, bool async, string step)
        => SaveStepAsync(step, () => SaveAsync(context, async));

    protected static async Task<int> SaveStepAsync(string step, Func<Task<int>> save)
    {
        try
        {
            return await save();
        }
        catch (DbUpdateException e)
        {
            var entries = string.Join(", ", e.Entries.Select(x => x.Metadata.DisplayName()).Order(StringComparer.Ordinal));
            Assert.Fail($"{step} threw {e.GetType().Name} for {entries}: {(e.InnerException ?? e).Message}");
            throw;
        }
    }

    /// <summary>
    ///     What a new context reads must be equal to the expected values.
    /// </summary>
    protected static async Task AssertStoreAsync<T>(
        ContextFactory<DbContext> factory,
        Func<DbContext, IQueryable<T>> query,
        params T[] expected)
    {
        using var context = factory.CreateDbContext();
        Assert.Equal(expected, await query(context).ToListAsync());
    }

    /// <summary>
    ///     Every tracked entity must be unchanged, with current and original values equal to the database, and saving again must do nothing.
    /// </summary>
    protected static async Task AssertTrackedAsStoredAsync(DbContext context, int? expectedEntries = null)
    {
        var entries = context.ChangeTracker.Entries().ToList();
        if (expectedEntries != null)
        {
            Assert.Equal(expectedEntries, entries.Count);
        }

        foreach (var entry in entries)
        {
            var name = entry.Metadata.DisplayName();
            Assert.True(entry.State == EntityState.Unchanged, $"State of '{name}': {entry.State}");

            var stored = entry.Metadata.IsMappedToJson() ? null : await entry.GetDatabaseValuesAsync();
            Assert.True(entry.Metadata.IsMappedToJson() || stored != null, $"'{name}' is tracked, but not in the database");

            foreach (var property in entry.Metadata.GetFlattenedProperties())
            {
                var comparer = property.GetValueComparer();
                var current = entry.CurrentValues[property];
                var original = entry.OriginalValues[property];
                Assert.True(
                    comparer.Equals(current, original),
                    $"'{name}.{property.Name}': current value {Format(current)}, original value {Format(original)}");

                if (stored != null)
                {
                    Assert.True(
                        comparer.Equals(current, stored[property]),
                        $"'{name}.{property.Name}': tracked value {Format(current)}, stored value {Format(stored[property])}");
                }
            }
        }

        Assert.False(context.ChangeTracker.HasChanges());
        Assert.Equal(0, context.SaveChanges());
    }

    /// <summary>
    ///     What the change tracker says about every tracked entity, one line for each property.
    /// </summary>
    protected static List<string> DescribeTracker(DbContext context)
        => context.ChangeTracker.Entries()
            .SelectMany(
                e => e.Metadata.GetFlattenedProperties().Select(
                    p =>
                    {
                        // The public entry has no access by property to the members of complex types
#pragma warning disable EF1001 // Internal EF Core API usage.
                        var entry = e.GetInfrastructure();
                        var temporary = entry.HasTemporaryValue(p);
                        var modified = entry.IsModified(p);
#pragma warning restore EF1001 // Internal EF Core API usage.
                        var name = p.DeclaringType is IComplexType complexType ? $"{complexType.ComplexProperty.Name}.{p.Name}" : p.Name;
                        return $"{e.Metadata.DisplayName()}.{name}: {e.State}"
                            + $", current {(temporary ? "temporary" : Format(e.CurrentValues[p]))}"
                            + $", original {(e.State == EntityState.Added ? "-" : Format(e.OriginalValues[p]))}"
                            + (modified ? ", modified" : "");
                    }))
            .Order(StringComparer.Ordinal)
            .ToList();

    protected static string Format(object? value)
        => value switch
        {
            null => "null",
            string text => $"\"{text}\"",
            byte[] bytes => Convert.ToHexString(bytes),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString()!
        };

    protected sealed class TransientTestException() : DbException("Transient test failure");

    /// <summary>
    ///     Fails the commands that the test selects, before they reach the database.
    /// </summary>
    protected sealed class FailingCommandInterceptor : DbCommandInterceptor
    {
        public Func<string, bool>? FailWhen { get; set; }
        public int FailuresLeft { get; set; }
        public Action? BeforeFailure { get; set; }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            FailIfSelected(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            FailIfSelected(command);
            cancellationToken.ThrowIfCancellationRequested();
            return new ValueTask<InterceptionResult<DbDataReader>>(result);
        }

        private void FailIfSelected(DbCommand command)
        {
            if (FailuresLeft > 0
                && FailWhen!(command.CommandText))
            {
                FailuresLeft--;
                if (BeforeFailure != null)
                {
                    BeforeFailure();
                    return;
                }

                throw new TransientTestException();
            }
        }
    }

    protected sealed class RetryTransientTestExceptionStrategy(ExecutionStrategyDependencies dependencies)
        : ExecutionStrategy(dependencies, maxRetryCount: 3, maxRetryDelay: TimeSpan.Zero)
    {
        protected override bool ShouldRetryOn(Exception exception)
            => exception is TransientTestException;
    }
}
