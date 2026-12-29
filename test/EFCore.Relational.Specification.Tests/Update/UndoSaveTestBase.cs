// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// ReSharper disable MethodHasAsyncOverload

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     A save that fails for a removed or an attached entity, and retries that fail more than once.
/// </summary>
public abstract class UndoSaveTestBase(NonSharedFixture fixture) : SavingTestBase(fixture)
{
    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task Keep_a_principal_after_its_removal_failed(bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Club>().ToTable("Clubs");
                b.Entity<Player>().ToTable("Players");

                // This reference doesn't let the club be deleted
                b.Entity<Sponsor>().ToTable("Sponsors").HasOne<Club>().WithMany().HasForeignKey(s => s.ClubId)
                    .OnDelete(DeleteBehavior.Restrict);
            },
            async context =>
            {
                var club = new Club { Name = "c", Players = { new Player { Name = "p" }, new Player { Name = "q" } } };
                context.Add(club);
                await context.SaveChangesAsync();
                context.Add(new Sponsor { ClubId = club.Id });
                await context.SaveChangesAsync();
            });

        using var context = factory.CreateDbContext();
        var club = await context.Set<Club>().Include(c => c.Players).SingleAsync();
        var players = club.Players.ToList();

        context.Remove(club);
        var states = players.Select(p => context.Entry(p).State).ToList();

        await SaveFailsAsync<DbUpdateException>(context, async);

        var after = players.Select(p => context.Entry(p).State).ToList();

        // The user decides to keep the club
        context.Entry(club).State = EntityState.Unchanged;
        foreach (var player in players)
        {
            context.Entry(player).State = EntityState.Unchanged;
        }

        Assert.True(
            states.SequenceEqual(after), $"State of the players after the failed save: {string.Join(", ", after)}");

        Assert.Equal(0, await SaveAsync(context, async));
        await AssertStoreAsync(factory, c => c.Set<Player>().OrderBy(p => p.Name).Select(p => p.Name), "p", "q");
        await AssertStoreAsync(factory, c => c.Set<Club>().Select(p => p.Name), "c");
    }

    public static IEnumerable<object[]> RetryData
        => from failures in new[] { 1, 2, 3 }
           from async in new[] { false, true }
           select new object[] { failures, async };

    [Theory, MemberData(nameof(RetryData))]
    public virtual async Task Retry_a_transaction_that_keeps_its_changes_until_it_commits(int failures, bool async)
    {
        var interceptor = new FailingCommandInterceptor { FailWhen = s => s.Contains("Players") };
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Club>().ToTable("Clubs");
                b.Entity<Player>().ToTable("Players");
            },
            interceptor: interceptor);

        using var context = factory.CreateDbContext();
        var club = new Club { Name = "c", Players = { new Player { Name = "p" }, new Player { Name = "q" } } };
        context.Add(club);
        interceptor.FailuresLeft = failures;
        var strategy = context.Database.CreateExecutionStrategy();

        if (async)
        {
            await strategy.ExecuteInTransactionAsync(
                context,
                (c, t) => c.SaveChangesAsync(acceptAllChangesOnSuccess: false, t),
                (_, _) => Task.FromResult(false));
        }
        else
        {
            strategy.ExecuteInTransaction(context, c => c.SaveChanges(acceptAllChangesOnSuccess: false), _ => false);
        }

        context.ChangeTracker.AcceptAllChanges();

        Assert.Equal(0, interceptor.FailuresLeft);
        await AssertStoreAsync(factory, c => c.Set<Club>().Select(p => p.Name + " " + p.Players.Count), "c 2");
        await AssertTrackedAsStoredAsync(context);
    }

    private Task<ContextFactory<DbContext>> CreateFactoryAsync(
        Action<ModelBuilder> onModelCreating,
        Func<DbContext, Task>? seed = null,
        FailingCommandInterceptor? interceptor = null)
        => InitializeNonSharedTest<DbContext>(
            onModelCreating,
            onConfiguring: interceptor == null
                ? null
                : b => ConfigureRelational(
                    b.AddInterceptors(interceptor),
                    o => o.WithExecutionStrategyFactory(d => new RetryTransientTestExceptionStrategy(d))),
            seed: seed);

    protected class Club
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public List<Player> Players { get; } = [];
    }

    protected class Player
    {
        public int Id { get; set; }
        public int ClubId { get; set; }
        public string? Name { get; set; }
    }

    protected class Sponsor
    {
        public int Id { get; set; }
        public int ClubId { get; set; }
    }
}
