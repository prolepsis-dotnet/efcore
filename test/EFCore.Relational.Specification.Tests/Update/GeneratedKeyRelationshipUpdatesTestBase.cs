// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Changes relationships while keys are temporary or not yet saved, after a failed save, and in several steps.
/// </summary>
public abstract class GeneratedKeyRelationshipUpdatesTestBase(NonSharedFixture fixture) : RelationshipUpdatesTestBase(fixture)
{
    protected override string NonSharedStoreName
        => "GeneratedKeyRelationshipUpdates";

    public enum SecondMove
    {
        Reference,
        Collection,
        ForeignKey,
        BackByForeignKey,
        NullForeignKey,
        NullForeignKeyByEntry,
        NullReference
    }

    private const string StillTemporary = "TeamId is still temporary after it was set to the key of an existing team.";
    private const string NullIgnored = "TeamId is temporary after it was set to null.";
    private const string NotSevered = "The severed required player is Modified.";
    private const string LeftInCollection = "Team(3).Players has 1 entities [Player(1)], but the keys give 0 [].";

    [Theory,
     InlineData(SecondMove.Reference, false, false, null),
     InlineData(SecondMove.Collection, false, false, null),
     InlineData(SecondMove.ForeignKey, false, false, StillTemporary),
     InlineData(SecondMove.BackByForeignKey, false, false, StillTemporary),
     InlineData(SecondMove.Reference, true, false, null),
     InlineData(SecondMove.ForeignKey, true, false, StillTemporary),
     InlineData(SecondMove.Reference, false, true, null),
     InlineData(SecondMove.ForeignKey, false, true, StillTemporary),
     InlineData(SecondMove.BackByForeignKey, true, true, StillTemporary),
     InlineData(SecondMove.NullForeignKey, false, false, NullIgnored),
     InlineData(SecondMove.NullForeignKey, true, false, NullIgnored),
     InlineData(SecondMove.NullForeignKey, false, true, NotSevered),
     InlineData(SecondMove.NullForeignKeyByEntry, false, false, null),
     InlineData(SecondMove.NullForeignKeyByEntry, false, true, LeftInCollection),
     InlineData(SecondMove.NullReference, false, false, null),
     InlineData(SecondMove.NullReference, true, false, null),
     InlineData(SecondMove.NullReference, false, true, null)]
    public virtual Task Move_child_to_new_parent_and_then_elsewhere(
        SecondMove second,
        bool removeNewParent,
        bool required,
        string? failure)
    {
        Func<Task> test = () => Move_child_to_new_parent_and_then_elsewhereTest(second, removeNewParent, required);

        return failure == null ? test() : KnownFailure.Run(
                failure switch
                {
                    StillTemporary => "prolepsis-dotnet/efcore#492",
                    LeftInCollection => "prolepsis-dotnet/efcore#464",
                    _ => "prolepsis-dotnet/efcore#491"
                },
                failure, test);
    }

    private async Task Move_child_to_new_parent_and_then_elsewhereTest(SecondMove second, bool removeNewParent, bool required)
    {
        var factory = await InitializeTeamsAsync(required);
        var severed = second is SecondMove.NullForeignKey or SecondMove.NullForeignKeyByEntry or SecondMove.NullReference;
        var stillTemporary = false;

        using (var context = factory.CreateDbContext())
        {
            var teams = await context.Set<Team>().Include(e => e.Players).OrderBy(e => e.Id).ToListAsync();
            var from = teams[0];
            var to = teams[1];
            var player = from.Players.Single(e => e.Name == "a");
            var added = new Team { Name = "new" };
            context.Add(added);

            player.Team = added;
            context.ChangeTracker.DetectChanges();
            var foreignKey = context.Entry(player).Property(e => e.TeamId);
            Assert.True(foreignKey.IsTemporary);
            Assert.Equal(context.Entry(added).Property(e => e.Id).CurrentValue, foreignKey.CurrentValue);

            var target = severed ? null : second == SecondMove.BackByForeignKey ? from : to;
            switch (second)
            {
                case SecondMove.Reference:
                    player.Team = target;
                    break;
                case SecondMove.Collection:
                    target!.Players.Add(player);
                    break;
                case SecondMove.ForeignKey:
                case SecondMove.BackByForeignKey:
                    player.TeamId = target!.Id;
                    break;
                case SecondMove.NullForeignKey:
                    player.TeamId = null;
                    break;
                case SecondMove.NullForeignKeyByEntry:
                    context.Entry(player).Property(e => e.TeamId).CurrentValue = null;
                    break;
                default:
                    player.Team = null;
                    break;
            }

            context.ChangeTracker.DetectChanges();

            if (severed && required)
            {
                Assert.True(
                    context.Entry(player).State == EntityState.Deleted,
                    $"The severed required player is {context.Entry(player).State}.");
            }
            else
            {
                Assert.True(
                    foreignKey.CurrentValue == target?.Id,
                    $"TeamId is {(foreignKey.IsTemporary ? "temporary" : Format(foreignKey.CurrentValue))} after it was set to {Format(target?.Id)}.");
                Assert.Same(target, player.Team);
                Assert.Empty(added.Players);
                stillTemporary = foreignKey.IsTemporary;
            }

            if (removeNewParent)
            {
                context.Remove(added);
            }

            await SaveAndVerifyAsync(context);
        }

        using (var context = factory.CreateDbContext())
        {
            Assert.Equal(removeNewParent ? 2 : 3, await context.Set<Team>().CountAsync());
            string[] expected = second switch
            {
                SecondMove.BackByForeignKey => ["a|1", "b|1"],
                SecondMove.Reference or SecondMove.Collection or SecondMove.ForeignKey => ["a|2", "b|1"],
                _ => required ? ["b|1"] : ["a|null", "b|1"]
            };
            AssertRows(expected, await ReadRowsAsync(context, "Player", "Name", "TeamId"));
        }

        // Checked last, so that everything above runs also while this doesn't hold
        Assert.False(stillTemporary, StillTemporary);
    }

    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task Save_again_after_failed_insert_of_new_parent_and_children(bool async)
    {
        var factory = await InitializeTeamsAsync(required: true);

        using (var context = factory.CreateDbContext())
        {
            var teams = await context.Set<Team>().Include(e => e.Players).OrderBy(e => e.Id).ToListAsync();
            var moved = teams[0].Players.Single(e => e.Name == "a");
            var first = new Player { Name = "c" };
            var duplicate = new Player { Name = "b" };
            var added = new Team { Name = "new", Players = { first, duplicate } };
            context.Add(added);
            added.Players.Add(moved);

            if (async)
            {
                await Assert.ThrowsAsync<DbUpdateException>(async () => await context.SaveChangesAsync());
            }
            else
            {
                Assert.Throws<DbUpdateException>(() => context.SaveChanges());
            }

            // Nothing was saved, so the new key is still temporary everywhere
            Assert.Equal(EntityState.Added, context.Entry(added).State);
            Assert.Equal(EntityState.Added, context.Entry(first).State);
            Assert.Equal(EntityState.Added, context.Entry(duplicate).State);
            Assert.Equal(EntityState.Modified, context.Entry(moved).State);
            var key = context.Entry(added).Property(e => e.Id);
            Assert.True(key.IsTemporary);
            foreach (var player in new[] { first, duplicate, moved })
            {
                var foreignKey = context.Entry(player).Property(e => e.TeamId);
                Assert.True(foreignKey.IsTemporary, $"TeamId of {player.Name} isn't temporary.");
                Assert.Equal(key.CurrentValue, foreignKey.CurrentValue);
                Assert.Same(added, player.Team);
            }

            Assert.Equal(1, context.Entry(moved).Property(e => e.TeamId).OriginalValue);
            Assert.Equal([first, duplicate, moved], added.Players);

            duplicate.Name = "d";
            await SaveAndVerifyAsync(context, async);

            Assert.True(added.Id > 2);
            Assert.All(new[] { first, duplicate, moved }, e => Assert.Equal(added.Id, e.TeamId));
        }

        using (var context = factory.CreateDbContext())
        {
            var team = await context.Set<Team>().Include(e => e.Players).SingleAsync(e => e.Name == "new");
            Assert.Equal(["a", "c", "d"], team.Players.Select(e => e.Name).Order());
            Assert.Equal(3, await context.Set<Team>().CountAsync());
            Assert.Equal(4, await context.Set<Player>().CountAsync());
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task New_principal_gets_dependents_whose_foreign_key_already_has_its_generated_key(bool oneToOne)
    {
        var factory = await InitializeAsync(
            b =>
            {
                if (oneToOne)
                {
                    b.Entity<Team>().Ignore(e => e.Players);
                    b.Entity<Mascot>().HasOne(e => e.Team).WithOne(e => e.Mascot).HasForeignKey<Mascot>(e => e.TeamId)
                        .IsConstrained(false);
                    b.Ignore<Player>();
                }
                else
                {
                    b.Entity<Team>().Ignore(e => e.Mascot);
                    b.Entity<Player>().HasOne(e => e.Team).WithMany(e => e.Players).HasForeignKey(e => e.TeamId)
                        .IsConstrained(false);
                    b.Ignore<Mascot>();
                }
            },
            async c =>
            {
                c.Add(new Team { Name = "one" });
                await c.SaveChangesAsync();

                // Team 2 doesn't exist yet
                if (oneToOne)
                {
                    c.Add(new Mascot { Name = "m", TeamId = 2 });
                }
                else
                {
                    c.AddRange(new Player { Name = "a", TeamId = 2 }, new Player { Name = "b", TeamId = 2 });
                }

                await c.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            Mascot? mascot = null;
            List<Player> players = [];
            if (oneToOne)
            {
                mascot = await context.Set<Mascot>().SingleAsync();
                Assert.Null(mascot.Team);
            }
            else
            {
                players = await context.Set<Player>().OrderBy(e => e.Name).ToListAsync();
                Assert.All(players, e => Assert.Null(e.Team));
            }

            var team = new Team { Name = "two" };
            context.Add(team);
            await context.SaveChangesAsync();
            Assert.Equal(2, team.Id);

            AssertNavigationsMatchKeys(context);
            if (oneToOne)
            {
                Assert.Same(mascot, team.Mascot);
                Assert.Same(team, mascot!.Team);
            }
            else
            {
                Assert.Equal(players, team.Players.OrderBy(e => e.Name));
                Assert.All(players, e => Assert.Same(team, e.Team));
            }

            await VerifySavedAsync(context);
        }
    }

    /// <summary>
    ///     What saving a swap throws: with a filtered unique index the database rejects it, without one there is no
    ///     order of the commands.
    /// </summary>
    protected abstract Type SwapFailure { get; }

    [Fact]
    public virtual async Task Swap_one_to_one_dependents()
    {
        var factory = await InitializeAsync(
            b => b.Entity<Mascot>().HasOne(e => e.Team).WithOne(e => e.Mascot).HasForeignKey<Mascot>(e => e.TeamId),
            async c =>
            {
                c.Add(new Team { Name = "one", Mascot = new Mascot { Name = "x" } });
                await c.SaveChangesAsync();
                c.Add(new Team { Name = "two", Mascot = new Mascot { Name = "y" } });
                await c.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            var teams = await context.Set<Team>().Include(e => e.Mascot).OrderBy(e => e.Id).ToListAsync();
            var (one, two) = (teams[0], teams[1]);
            var (x, y) = (one.Mascot!, two.Mascot!);

            x.Team = two;
            y.Team = one;
            context.ChangeTracker.DetectChanges();
            Assert.Same(y, one.Mascot);
            Assert.Same(x, two.Mascot);
            Assert.Equal((2, 1), (x.TeamId, y.TeamId));

            // Neither row can be updated first
            var exception = await Assert.ThrowsAnyAsync<Exception>(async () => await context.SaveChangesAsync());
            Assert.Equal(SwapFailure, exception.GetType());

            foreach (var (mascot, team, original) in new[] { (x, two, 1), (y, one, 2) })
            {
                var entry = context.Entry(mascot);
                Assert.Equal(EntityState.Modified, entry.State);
                Assert.Equal(team.Id, entry.Property(e => e.TeamId).CurrentValue);
                Assert.Equal(original, entry.Property(e => e.TeamId).OriginalValue);
                Assert.Same(team, mascot.Team);
            }

            AssertRows(["x|1", "y|2"], await ReadRowsAsync(context, "Mascot", "Name", "TeamId"));

            // In two steps it works, starting from the state that the failed save left
            x.Team = null;
            y.Team = null;
            await SaveAndVerifyAsync(context);
            AssertRows(["x|null", "y|null"], await ReadRowsAsync(context, "Mascot", "Name", "TeamId"));

            x.Team = two;
            y.Team = one;
            await SaveAndVerifyAsync(context);
            AssertRows(["x|2", "y|1"], await ReadRowsAsync(context, "Mascot", "Name", "TeamId"));
        }
    }

    public enum FirstPrincipal
    {
        Attach,
        DetectChangesThenAttach,
        Query
    }

    // The Query case is only a control: a query doesn't fix up from the references recorded for untracked entities
    [Theory,
     InlineData(FirstPrincipal.Attach, false),
     InlineData(FirstPrincipal.DetectChangesThenAttach, false),
     InlineData(FirstPrincipal.Query, false),
     InlineData(FirstPrincipal.Attach, true),
     InlineData(FirstPrincipal.DetectChangesThenAttach, true)]
    public virtual Task Reference_changed_before_first_principal_is_tracked(FirstPrincipal tracking, bool secondIsNew)
        => tracking == FirstPrincipal.Query
            ? Reference_changed_before_first_principal_is_trackedTest(tracking, secondIsNew)
            : KnownFailure.Run(
                "prolepsis-dotnet/efcore#493", "The player is in team 'one' again.",
                () => Reference_changed_before_first_principal_is_trackedTest(tracking, secondIsNew));

    private async Task Reference_changed_before_first_principal_is_trackedTest(FirstPrincipal tracking, bool secondIsNew)
    {
        var factory = await InitializeTeamsAsync(required: false);

        using (var context = factory.CreateDbContext())
        {
            var second = secondIsNew
                ? new Team { Name = "new" }
                : await context.Set<Team>().SingleAsync(e => e.Name == "two");
            var first = new Team { Id = 1, Name = "one" };
            var player = new Player { Name = "c", Team = first };
            context.Entry(player).State = EntityState.Added;

            // The application changes its mind before the first team is ever tracked
            player.Team = second;
            switch (tracking)
            {
                case FirstPrincipal.Attach:
                    context.Attach(first);
                    break;
                case FirstPrincipal.DetectChangesThenAttach:
                    context.ChangeTracker.DetectChanges();
                    context.Attach(first);
                    break;
                default:
                    first = await context.Set<Team>().SingleAsync(e => e.Name == "one");
                    break;
            }

            await context.SaveChangesAsync();

            Assert.True(ReferenceEquals(second, player.Team), $"The player is in team '{player.Team?.Name}' again.");
            Assert.Equal(second.Id, player.TeamId);
            Assert.DoesNotContain(player, first.Players);
            Assert.Contains(player, second.Players);
            AssertRows(
                ["a|1", "b|1", $"c|{second.Id}"],
                await ReadRowsAsync(context, "Player", "Name", "TeamId"));
            await VerifySavedAsync(context);
        }
    }

    public enum Conflict
    {
        ReferenceAndForeignKey,
        CollectionAndForeignKey,
        ReferenceAndCollection
    }

    [Theory,
     InlineData(Conflict.ReferenceAndForeignKey),
     InlineData(Conflict.CollectionAndForeignKey),
     InlineData(Conflict.ReferenceAndCollection)]
    public virtual async Task Changes_that_name_different_parents_end_up_consistent(Conflict conflict)
    {
        var factory = await InitializeTeamsAsync(required: true);

        using (var context = factory.CreateDbContext())
        {
            context.Add(new Team { Name = "three" });
            await context.SaveChangesAsync();
        }

        using (var context = factory.CreateDbContext())
        {
            var teams = await context.Set<Team>().Include(e => e.Players).OrderBy(e => e.Id).ToListAsync();
            var (two, three) = (teams[1], teams[2]);
            var player = teams[0].Players.Single(e => e.Name == "a");

            switch (conflict)
            {
                case Conflict.ReferenceAndForeignKey:
                    player.TeamId = two.Id;
                    player.Team = three;
                    break;
                case Conflict.CollectionAndForeignKey:
                    player.TeamId = two.Id;
                    three.Players.Add(player);
                    break;
                default:
                    player.Team = two;
                    three.Players.Add(player);
                    break;
            }

            await SaveAndVerifyAsync(context);

            // Which one wins isn't documented, but it must be one of them, and everywhere the same
            Assert.Contains(player.Team, new[] { two, three });
            Assert.Equal(player.Team!.Id, player.TeamId);
            AssertRows([$"a|{player.TeamId}", "b|1"], await ReadRowsAsync(context, "Player", "Name", "TeamId"));
        }
    }

    // Team 1 has players "a" and "b"; team 2 has none
    private Task<ContextFactory<DbContext>> InitializeTeamsAsync(bool required)
        => InitializeAsync(
            b =>
            {
                b.Entity<Team>().Ignore(e => e.Mascot);
                b.Entity<Player>().HasIndex(e => e.Name).IsUnique();
                b.Entity<Player>().HasOne(e => e.Team).WithMany(e => e.Players).HasForeignKey(e => e.TeamId).IsRequired(required);
            },
            async c =>
            {
                c.Add(new Team { Name = "one", Players = { new Player { Name = "a" }, new Player { Name = "b" } } });
                await c.SaveChangesAsync();
                c.Add(new Team { Name = "two" });
                await c.SaveChangesAsync();
            });

    protected class Team
    {
        public int Id { get; set; }
        public string Name { get; set; } = null!;
        public List<Player> Players { get; set; } = [];
        public Mascot? Mascot { get; set; }
    }

    protected class Player
    {
        public int Id { get; set; }
        public string Name { get; set; } = null!;
        public int? TeamId { get; set; }
        public Team? Team { get; set; }
    }

    protected class Mascot
    {
        public int Id { get; set; }
        public string Name { get; set; } = null!;
        public int? TeamId { get; set; }
        public Team? Team { get; set; }
    }
}
