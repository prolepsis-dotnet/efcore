// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.ChangeTracking;

/// <summary>
///     Creates contexts for the entry tests: every test has its own in-memory database, and many tests have their own model.
/// </summary>
internal static class EntryTestContext
{
    public static IModel BuildModel(Action<ModelBuilder> build)
    {
        var modelBuilder = InMemoryTestHelpers.Instance.CreateConventionBuilder();
        build(modelBuilder);

        return modelBuilder.FinalizeModel();
    }

    public static string NewDatabaseName()
        => "EntryTests" + Guid.NewGuid();

    public static DbContext Create(IModel model, string databaseName, params IInterceptor[] interceptors)
        => new(
            new DbContextOptionsBuilder()
                .UseInternalServiceProvider(InMemoryFixture.DefaultServiceProvider)
                .UseInMemoryDatabase(databaseName)
                .EnableSensitiveDataLogging(false)
                .AddInterceptors(interceptors)
                .UseModel(model)
                .Options);

    /// <summary>
    ///     For theories: marks only the arguments that fail because of a known bug.
    /// </summary>
    public static void KnownFailureIf(bool isKnownFailure, string issue, string expectedError, Action test)
    {
        if (isKnownFailure)
        {
            KnownFailure.Run(issue, expectedError, test);
        }
        else
        {
            test();
        }
    }

    /// <summary>
    ///     For theories: marks only the arguments that fail because of a known bug.
    /// </summary>
    public static Task KnownFailureIf(bool isKnownFailure, string issue, string expectedError, Func<Task> test)
        => isKnownFailure ? KnownFailure.Run(issue, expectedError, test) : test();

    public static void Seed(IModel model, string databaseName, params object[] entities)
    {
        using var context = Create(model, databaseName);
        context.AddRange(entities);
        context.SaveChanges();
    }
}
