// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Several changes to relationships, one after the other: changes that end where they started, changes that are taken back, and
///     removals in different orders. The rows at the end must be the same however often the changes were detected or saved.
/// </summary>
public abstract class RelationshipOrderUpdatesTestBase(NonSharedFixture fixture) : RelationshipUpdatesTestBase(fixture)
{
    protected override string NonSharedStoreName
        => "RelationshipOrderUpdates";

    private static readonly Guid TeamA = new("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid TeamB = new("bbbbbbbb-0000-0000-0000-000000000002");

    private const string PlayerMissingFromTeam = "Team(aaaaaaaa-0000-0000-0000-000000000001).Players has 2 entities "
        + "[Player(1), Player(2)], but the keys give 3 [Player(1), Player(2), Player(4)].";

    private const string TagMissingFromPlayer = "Player(1).Tags has 1 entities [Tag(y)], but the keys give 2 [Tag(x), Tag(y)].";

    // Player 4 has no locker and no tags, so that it can be an orphan without taking anything with it.
    private static readonly string[] SeededPlayers = ["1|A", "2|A", "3|B", "4|A"];
    private static readonly string[] SeededLockers = ["10|1", "20|2"];
    private static readonly string[] SeededLinks = ["1|x", "1|y", "3|y"];

    // `required` configures Player.Team and Locker.Player, which these don't change, so they run once
    private static readonly string[] TagOnlyScenarios =
    [
        "tag unlinked and linked again",
        "tag unlinked at the tag, linked at the player",
        "tags cleared, one linked again",
        "tag list replaced twice",
        "tag linked, unlinked and linked"
    ];

    private static readonly string[] Scenarios =
    [
        "moved and moved back by reference",
        "moved and moved back by foreign key",
        "moved and moved back by two collections",
        "taken from team, added back",
        "taken from team, added to the other",
        "team emptied and filled again",
        "reference nulled, other team set",
        "locker taken and given back",
        "locker lent and returned",
        "tag unlinked and linked again",
        "tag unlinked at the tag, linked at the player",
        "tags cleared, one linked again",
        "tag list replaced twice",
        "tag linked, unlinked and linked",
        "tag unlinked, then player moved"
    ];

    public static IEnumerable<object[]> StepData
        => from required in new[] { false, true }
           from scenario in Scenarios
           from mode in new[] { "end", "detect", "save", "query", "cascade" }
           where !required || !TagOnlyScenarios.Contains(scenario)
           select new object[] { required, scenario, mode };

    [Theory, MemberData(nameof(StepData))]
    public virtual async Task Changes_one_after_the_other(bool required, string scenario, string mode)
    {
        var factory = await InitializeLeague(required);

        await Marked(StepFailure(required, scenario, mode), () => ChangeOneAfterTheOther(factory, required, scenario, mode));
    }

    // The expected text of the failure for the arguments that show a known bug
    protected virtual (string Issue, string Error)? StepFailure(bool required, string scenario, string mode)
    {
        const string links = "prolepsis-dotnet/efcore#264";
        var detected = mode is "detect" or "query" or "cascade";

        return scenario switch
        {
            "tag list replaced twice" when detected => (links, Stored(SeededPlayers, SeededLockers, ["1|x", "3|y"])),
            "tag unlinked and linked again" or "tag unlinked at the tag, linked at the player" when detected
                => (links, Stored(SeededPlayers, SeededLockers, ["1|y", "3|y"])),
            "tags cleared, one linked again" when detected => (links, Stored(SeededPlayers, SeededLockers, ["3|y"])),
            "locker taken and given back" when required && mode != "end"
                => (mode == "save" ? "prolepsis-dotnet/efcore#396" : "prolepsis-dotnet/efcore#396, prolepsis-dotnet/efcore#125",
                    Stored(SeededPlayers, ["20|2"], SeededLinks)),
            _ => null
        };
    }

    private async Task ChangeOneAfterTheOther(ContextFactory<DbContext> factory, bool required, string scenario, string mode)
    {
        using var context = factory.CreateDbContext();
        if (mode == "cascade")
        {
            context.ChangeTracker.DeleteOrphansTiming = CascadeTiming.OnSaveChanges;
        }

        var league = await LoadLeague(context);
        var (a, b, p1, p2, p4, x, y) = league;
        var locker = p1.Locker!;

        var players = SeededPlayers.ToList();
        var lockers = SeededLockers.ToList();
        var links = SeededLinks.ToList();
        var steps = new List<Action>();

        switch (scenario)
        {
            case "moved and moved back by reference":
                steps.Add(() => p1.Team = b);
                steps.Add(() => p1.Team = a);
                break;
            case "moved and moved back by foreign key":
                steps.Add(() => context.Entry(p1).Property(e => e.TeamId).CurrentValue = b.Id);
                steps.Add(() => context.Entry(p1).Property(e => e.TeamId).CurrentValue = a.Id);
                break;
            case "moved and moved back by two collections":
                steps.Add(
                    () =>
                    {
                        a.Players.Remove(p1);
                        b.Players.Add(p1);
                    });
                steps.Add(
                    () =>
                    {
                        b.Players.Remove(p1);
                        a.Players.Add(p1);
                    });
                if (required && mode is "detect" or "query" or "save")
                {
                    LosesDependents("1");
                }

                break;
            case "taken from team, added back":
                steps.Add(() => a.Players.Remove(p4));
                steps.Add(() => a.Players.Add(p4));
                break;
            case "taken from team, added to the other":
                steps.Add(() => a.Players.Remove(p4));
                steps.Add(() => b.Players.Add(p4));
                players[3] = "4|B";
                break;
            case "team emptied and filled again":
                var third = league.Third;
                steps.Add(() => b.Players.Clear());
                steps.Add(() => b.Players.Add(third));
                if (required && mode is "detect" or "query" or "cascade")
                {
                    LosesDependents("3");
                }

                break;
            case "reference nulled, other team set":
                steps.Add(() => p4.Team = null);
                steps.Add(
                    () =>
                    {
                        p4.Team = b;
                        b.Players.Add(p4);
                    });
                players[3] = "4|B";
                break;
            case "locker taken and given back":
                if (required)
                {
                    // A required locker that is taken away is an orphan, and comes back before the save
                    steps.Add(() => p1.Locker = null);
                    steps.Add(() => p1.Locker = locker);
                }
                else
                {
                    steps.Add(() => locker.Player = null);
                    steps.Add(() => locker.Player = p1);
                }

                break;
            case "locker lent and returned":
                steps.Add(() => league.Third.Locker = locker);
                steps.Add(
                    () =>
                    {
                        league.Third.Locker = null;
                        p1.Locker = locker;
                    });
                break;
            case "tag unlinked and linked again":
                steps.Add(() => p1.Tags.Remove(x));
                steps.Add(() => p1.Tags.Add(x));
                break;
            case "tag unlinked at the tag, linked at the player":
                steps.Add(() => x.Players.Remove(p1));
                steps.Add(
                    () =>
                    {
                        // Both ends are only missing the link if the removal was detected
                        if (!p1.Tags.Contains(x))
                        {
                            p1.Tags.Add(x);
                        }

                        if (!x.Players.Contains(p1))
                        {
                            x.Players.Add(p1);
                        }
                    });
                break;
            case "tags cleared, one linked again":
                steps.Add(() => p1.Tags.Clear());
                steps.Add(() => p1.Tags.Add(y));
                links.Remove("1|x");
                break;
            case "tag list replaced twice":
                steps.Add(() => p1.Tags = [x]);
                steps.Add(() => p1.Tags = [x, y]);
                break;
            case "tag linked, unlinked and linked":
                steps.Add(() => p2.Tags.Add(x));
                steps.Add(() => p2.Tags.Remove(x));
                steps.Add(() => p2.Tags.Add(x));
                links.Add("2|x");
                break;
            default:
                steps.Add(() => p1.Tags.Remove(y));
                steps.Add(() => p1.Team = b);
                links.Remove("1|y");
                players[0] = "1|B";
                break;
        }

        foreach (var step in steps)
        {
            step();
            switch (mode)
            {
                case "detect":
                    context.ChangeTracker.DetectChanges();
                    break;
                case "save":
                    await context.SaveChangesAsync();
                    break;
                case "query":
                    context.ChangeTracker.DetectChanges();
                    await LoadLeague(context);
                    break;
                case "cascade":
                    context.ChangeTracker.DetectChanges();
                    context.ChangeTracker.CascadeChanges();
                    break;
            }
        }

        await context.SaveChangesAsync();

        // Rows first: a wrong row says more than a wrong navigation
        await AssertLeagueRows(factory, players, lockers, links.Order(StringComparer.Ordinal));
        await VerifySavedAsync(context);

        // Orphans are deleted as soon as they are detected, and their dependents with them. The player comes back with its new team,
        // and they don't. DeleteOrphansTiming is there for such moves.
        void LosesDependents(string player)
        {
            lockers.RemoveAll(e => e.EndsWith("|" + player, StringComparison.Ordinal));
            links.RemoveAll(e => e.StartsWith(player + "|", StringComparison.Ordinal));
        }
    }

    public static IEnumerable<object[]> MoveData
        => from required in new[] { false, true }
           from how in new[]
           {
               "removed, added", "removed, detected, added", "added, detected, removed", "reference", "foreign key"
           }
           from player in new[] { 1, 3 }
           // The required player that is an orphan first is in the next test
           where !required || (how != "removed, detected, added" && (how != "removed, added" || player == 3))
           select new object[] { required, how, player };

    // A player with a locker or tags of its own goes to the other team. Player 1 leaves the team that is tracked first, player 3
    // the other one.
    [Theory, MemberData(nameof(MoveData))]
    public virtual async Task Move_of_a_player_keeps_what_belongs_to_the_player(bool required, string how, int player)
    {
        var factory = await InitializeLeague(required);

        await MovePlayer(factory, how, player, SeededLockers, SeededLinks);
    }

    // Orphans are deleted as soon as they are detected, and their dependents with them. Here the player leaves the old team before it is
    // found in the new one, and comes back alone. DeleteOrphansTiming is there for such moves.
    [Theory, InlineData("removed, added", 1), InlineData("removed, detected, added", 1), InlineData("removed, detected, added", 3)]
    public virtual async Task Move_of_a_player_that_is_a_required_orphan_first_deletes_what_belongs_to_the_player(string how, int player)
    {
        var factory = await InitializeLeague(required: true);

        await (player == 1
            ? MovePlayer(factory, how, player, ["20|2"], ["3|y"])
            : MovePlayer(factory, how, player, SeededLockers, ["1|x", "1|y"]));
    }

    private async Task MovePlayer(ContextFactory<DbContext> factory, string how, int player, string[] lockers, string[] links)
    {
        using var context = factory.CreateDbContext();
        var league = await LoadLeague(context);
        var moved = player == 1 ? league.One : league.Third;
        var (from, to) = player == 1 ? (league.A, league.B) : (league.B, league.A);

        switch (how)
        {
            case "removed, added":
                from.Players.Remove(moved);
                to.Players.Add(moved);
                break;
            case "removed, detected, added":
                from.Players.Remove(moved);
                context.ChangeTracker.DetectChanges();
                to.Players.Add(moved);
                break;
            case "added, detected, removed":
                to.Players.Add(moved);
                context.ChangeTracker.DetectChanges();
                from.Players.Remove(moved);
                break;
            case "reference":
                moved.Team = to;
                break;
            default:
                moved.TeamId = to.Id;
                break;
        }

        await context.SaveChangesAsync();

        var players = SeededPlayers.ToList();
        players[player == 1 ? 0 : 2] = player == 1 ? "1|B" : "3|A";
        await AssertLeagueRows(factory, players, lockers, links);
        await VerifySavedAsync(context);
    }

    public static IEnumerable<object[]> ReloadData
        => from required in new[] { false, true }
           from change in new[]
           {
               "moved by foreign key", "moved by reference", "moved by collection", "taken from team", "reference nulled", "removed"
           }
           from async in new[] { false, true }
           select new object[] { required, change, async };

    [Theory, MemberData(nameof(ReloadData))]
    public virtual async Task Reload_of_a_player_after_a_pending_change(bool required, string change, bool async)
    {
        var factory = await InitializeLeague(required);

        await Marked(ReloadFailure(required, change, async), () => ReloadPlayer(factory, change, async));
    }

    protected virtual (string Issue, string Error)? ReloadFailure(bool required, string change, bool async)
        => required && change is "taken from team" or "reference nulled"
            ? ("prolepsis-dotnet/efcore#623", PlayerMissingFromTeam)
            : null;

    private async Task ReloadPlayer(ContextFactory<DbContext> factory, string change, bool async)
    {
        using var context = factory.CreateDbContext();
        var (a, b, _, _, p4, _, _) = await LoadLeague(context);

        switch (change)
        {
            case "moved by foreign key":
                p4.TeamId = b.Id;
                break;
            case "moved by reference":
                p4.Team = b;
                break;
            case "moved by collection":
                a.Players.Remove(p4);
                b.Players.Add(p4);
                break;
            case "taken from team":
                a.Players.Remove(p4);
                break;
            case "reference nulled":
                p4.Team = null;
                break;
            default:
                context.Remove(p4);
                break;
        }

        context.ChangeTracker.DetectChanges();
        if (async)
        {
            await context.Entry(p4).ReloadAsync();
        }
        else
        {
            context.Entry(p4).Reload();
        }

        context.ChangeTracker.DetectChanges();
        await context.SaveChangesAsync();

        await AssertLeagueRows(factory, SeededPlayers, SeededLockers, SeededLinks);
        await VerifySavedAsync(context);
    }

    public static IEnumerable<object[]> DiscardData
        => from required in new[] { false, true }
           from change in new[]
           {
               "moved by foreign key", "moved by reference", "taken from team", "player removed", "moved, then removed",
               "player added", "team removed", "tag linked", "tag unlinked", "new tag linked"
           }
           select new object[] { required, change };

    // "Discard all changes": added entities are detached, the others are set to Unchanged. Then work goes on.
    [Theory, MemberData(nameof(DiscardData))]
    public virtual async Task Discard_all_changes_and_go_on(bool required, string change)
    {
        var factory = await InitializeLeague(required);

        await Marked(DiscardFailure(required, change), () => Discard(factory, change));
    }

    protected virtual (string Issue, string Error)? DiscardFailure(bool required, string change)
        => change switch
        {
            "moved, then removed" => ("prolepsis-dotnet/efcore#622", "Not discarded: Player Modified."),
            "tag unlinked" => ("prolepsis-dotnet/efcore#485", TagMissingFromPlayer),
            "taken from team" when required => ("prolepsis-dotnet/efcore#623", PlayerMissingFromTeam),
            _ => null
        };

    private async Task Discard(ContextFactory<DbContext> factory, string change)
    {
        using var context = factory.CreateDbContext();
        await DiscardAll(context, change);

        var left = string.Join(
            ", ",
            context.ChangeTracker.Entries().Where(e => e.State != EntityState.Unchanged)
                .Select(e => $"{e.Metadata.ShortName()} {e.State}").Order(StringComparer.Ordinal));
        Assert.True(left.Length == 0, $"Not discarded: {left}.");

        await context.SaveChangesAsync();
        await AssertLeagueRows(factory, SeededPlayers, SeededLockers, SeededLinks);
        await VerifySavedAsync(context);
    }

    // The same discard, and then more work in the same context. Only what is done afterwards may reach the database.
    [Theory, MemberData(nameof(DiscardData))]
    public virtual async Task Context_is_used_again_after_discarding_all_changes(bool required, string change)
    {
        var factory = await InitializeLeague(required);

        await Marked(GoOnFailure(required, change), () => DiscardAndGoOn(factory, change));
    }

    // What the discard left behind is still there after the work that follows it
    protected virtual (string Issue, string Error)? GoOnFailure(bool required, string change)
        => change switch
        {
            "moved, then removed"
                => ("prolepsis-dotnet/efcore#622", Stored(["1|A", "2|B", "3|B", "4|B"], SeededLockers, SeededLinks)),
            "tag unlinked" => ("prolepsis-dotnet/efcore#485", TagMissingFromPlayer),
            "taken from team" when required
                => ("prolepsis-dotnet/efcore#623",
                    "Team(aaaaaaaa-0000-0000-0000-000000000001).Players has 1 entities [Player(1)], "
                    + "but the keys give 2 [Player(1), Player(4)]."),
            _ => null
        };

    private async Task DiscardAndGoOn(ContextFactory<DbContext> factory, string change)
    {
        using var context = factory.CreateDbContext();
        await DiscardAll(context, change);

        var two = (await LoadLeague(context)).Two;
        two.TeamId = TeamB;
        await context.SaveChangesAsync();

        await AssertLeagueRows(factory, ["1|A", "2|B", "3|B", "4|A"], SeededLockers, SeededLinks);

        // Before the navigations, which are wrong for some changes
        Assert.All(context.ChangeTracker.Entries(), e => Assert.Equal(EntityState.Unchanged, e.State));
        Assert.Equal(0, await context.SaveChangesAsync());
        await VerifySavedAsync(context);
    }

    private static async Task DiscardAll(DbContext context, string change)
    {
        var (a, b, p1, p2, p4, x, y) = await LoadLeague(context);

        switch (change)
        {
            case "moved by foreign key":
                p4.TeamId = b.Id;
                break;
            case "moved by reference":
                p4.Team = b;
                break;
            case "taken from team":
                a.Players.Remove(p4);
                break;
            case "player removed":
                context.Remove(p4);
                break;
            case "moved, then removed":
                p4.Team = b;
                context.ChangeTracker.DetectChanges();
                context.Remove(p4);
                break;
            case "player added":
                a.Players.Add(new Player { Id = 5 });
                break;
            case "team removed":
                context.Remove(b);
                break;
            case "tag linked":
                p2.Tags.Add(x);
                break;
            case "tag unlinked":
                p1.Tags.Remove(x);
                break;
            default:
                p4.Tags.Add(new Tag { Code = "new" });
                break;
        }

        context.ChangeTracker.DetectChanges();
        foreach (var entry in context.ChangeTracker.Entries().ToList())
        {
            if (entry.State == EntityState.Added)
            {
                entry.State = EntityState.Detached;
            }
            else if (entry.State != EntityState.Detached)
            {
                entry.State = EntityState.Unchanged;
            }
        }

        context.ChangeTracker.DetectChanges();
    }

    public static IEnumerable<object[]> FailedSaveData
        => from required in new[] { false, true }
           from change in new[] { "taken from team", "player removed", "locker taken", "tag unlinked", "team removed" }
           from timing in new[] { CascadeTiming.Immediate, CascadeTiming.OnSaveChanges }
           select new object[] { required, change, timing };

    // The save fails for another reason. Then the change is taken back, and the next save has nothing to do.
    [Theory, MemberData(nameof(FailedSaveData))]
    public virtual async Task Change_is_taken_back_after_the_save_failed(bool required, string change, CascadeTiming timing)
    {
        var factory = await InitializeLeague(required);

        await Marked(TakenBackFailure(required, change, timing), () => TakeBackAfterFailedSave(factory, required, change, timing));
    }

    protected virtual (string Issue, string Error)? TakenBackFailure(bool required, string change, CascadeTiming timing)
        => change switch
        {
            "tag unlinked" => ("prolepsis-dotnet/efcore#264", Stored(SeededPlayers, SeededLockers, ["1|y", "3|y"])),
            "locker taken" when required
                => ("prolepsis-dotnet/efcore#396, prolepsis-dotnet/efcore#125", Stored(SeededPlayers, ["20|2"], SeededLinks)),
            _ => null
        };

    private async Task TakeBackAfterFailedSave(
        ContextFactory<DbContext> factory,
        bool required,
        string change,
        CascadeTiming timing)
    {
        using var context = factory.CreateDbContext();
        context.ChangeTracker.CascadeDeleteTiming = timing;
        context.ChangeTracker.DeleteOrphansTiming = timing;
        var (a, b, p1, p2, p4, x, y) = await LoadLeague(context);
        var locker = p1.Locker!;

        switch (change)
        {
            case "taken from team":
                a.Players.Remove(p4);
                break;
            case "player removed":
                context.Remove(p4);
                break;
            case "locker taken":
                if (required)
                {
                    p1.Locker = null;
                }
                else
                {
                    locker.Player = null;
                }

                break;
            case "tag unlinked":
                p1.Tags.Remove(x);
                break;
            default:
                context.Remove(b);
                break;
        }

        // The name of team A is taken
        var duplicate = new Team { Id = new Guid("cccccccc-0000-0000-0000-000000000003"), Name = "A" };
        context.Add(duplicate);
        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        context.Entry(duplicate).State = EntityState.Detached;

        switch (change)
        {
            case "taken from team":
                a.Players.Add(p4);
                break;
            case "player removed":
                context.Entry(p4).State = EntityState.Unchanged;
                break;
            case "locker taken":
                p1.Locker = locker;
                break;
            case "tag unlinked":
                p1.Tags.Add(x);
                break;
            default:
                // Whatever was done to the dependents of the team is taken back with it
                context.Entry(b).State = EntityState.Unchanged;
                foreach (var entry in context.ChangeTracker.Entries().Where(e => e.State != EntityState.Unchanged).ToList())
                {
                    entry.State = EntityState.Unchanged;
                }

                break;
        }

        await context.SaveChangesAsync();

        await AssertLeagueRows(factory, SeededPlayers, SeededLockers, SeededLinks);
        await VerifySavedAsync(context);
    }

    public static IEnumerable<object[]> RemovalOrderData
        => from required in new[] { false, true }
           from order in new[] { "tpl", "tlp", "ptl", "plt", "ltp", "lpt" }
           from timing in new[] { CascadeTiming.Immediate, CascadeTiming.OnSaveChanges }
           select new object[] { required, order, timing };

    // Team, player and locker are removed in every order.
    [Theory, MemberData(nameof(RemovalOrderData))]
    public virtual async Task Removal_in_any_order_gives_the_same_rows(bool required, string order, CascadeTiming timing)
    {
        var factory = await InitializeLeague(required);

        await RemoveInOrder(factory, required, order, timing);
    }

    private async Task RemoveInOrder(
        ContextFactory<DbContext> factory,
        bool required,
        string order,
        CascadeTiming timing)
    {
        using var context = factory.CreateDbContext();
        context.ChangeTracker.CascadeDeleteTiming = timing;
        context.ChangeTracker.DeleteOrphansTiming = timing;
        var (a, _, p1, _, _, _, _) = await LoadLeague(context);
        var locker = p1.Locker!;

        foreach (var what in order)
        {
            context.Remove(what == 't' ? a : what == 'p' ? p1 : (object)locker);
        }

        await context.SaveChangesAsync();

        await AssertLeagueRows(
            factory,
            required ? ["3|B"] : ["2|null", "3|B", "4|null"],
            required ? [] : ["20|2"],
            ["3|y"]);
        await VerifySavedAsync(context);
    }

    public static IEnumerable<object[]> TimingChangeData
        => from required in new[] { false, true }
           from removal in new[] { "team removed", "player removed", "taken from team", "locker taken" }
           from then in new[] { "Immediate", "OnSaveChanges", "CascadeChanges" }
           select new object[] { required, removal, then };

    // Nothing is cascaded while the timing is Never. Then the timing is changed, or the cascade is asked for.
    [Theory, MemberData(nameof(TimingChangeData))]
    public virtual async Task Cascade_that_was_held_back_happens_when_the_timing_changes(bool required, string removal, string then)
    {
        var factory = await InitializeLeague(required);

        await ChangeTimingLater(factory, required, removal, then);
    }

    private async Task ChangeTimingLater(ContextFactory<DbContext> factory, bool required, string removal, string then)
    {
        using var context = factory.CreateDbContext();
        context.ChangeTracker.CascadeDeleteTiming = CascadeTiming.Never;
        context.ChangeTracker.DeleteOrphansTiming = CascadeTiming.Never;
        var (a, _, p1, _, p4, _, _) = await LoadLeague(context);

        var players = SeededPlayers.ToList();
        var lockers = SeededLockers.ToList();
        var links = SeededLinks.ToList();
        switch (removal)
        {
            case "team removed":
                context.Remove(a);
                players = required ? ["3|B"] : ["1|null", "2|null", "3|B", "4|null"];
                lockers = required ? [] : ["10|1", "20|2"];
                links = required ? ["3|y"] : ["1|x", "1|y", "3|y"];
                break;
            case "player removed":
                context.Remove(p1);
                players.RemoveAt(0);
                lockers = required ? ["20|2"] : ["10|null", "20|2"];
                links = ["3|y"];
                break;
            case "taken from team":
                a.Players.Remove(p4);
                players = required ? ["1|A", "2|A", "3|B"] : ["1|A", "2|A", "3|B", "4|null"];
                break;
            default:
                p1.Locker = null;
                lockers = required ? ["20|2"] : ["10|null", "20|2"];
                break;
        }

        context.ChangeTracker.DetectChanges();

        // Held back: only what was removed by the call is deleted, and after a removal nothing else has changed either
        var removed = removal switch
        {
            "team removed" => "Team Deleted",
            "player removed" => "Player Deleted",
            _ => ""
        };
        var changed = context.ChangeTracker.Entries()
            .Where(e => e.State == EntityState.Deleted || (removed != "" && e.State != EntityState.Unchanged))
            .Select(e => $"{e.Metadata.ShortName()} {e.State}");
        Assert.Equal(removed, string.Join(", ", changed));

        if (then == "CascadeChanges")
        {
            context.ChangeTracker.CascadeChanges();
        }
        else
        {
            var timing = then == "Immediate" ? CascadeTiming.Immediate : CascadeTiming.OnSaveChanges;
            context.ChangeTracker.CascadeDeleteTiming = timing;
            context.ChangeTracker.DeleteOrphansTiming = timing;
        }

        await context.SaveChangesAsync();

        await AssertLeagueRows(factory, players, lockers, links);
        await VerifySavedAsync(context);
    }

    public static IEnumerable<object[]> ReplacedAndQueriedData
        => from kind in new[] { "player", "locker", "player, then locker" }
           from query in new[] { "all", "one", "Find" }
           select new object[] { kind, query };

    // Remove, and Add of another instance with the same key. A query runs before the save.
    [Theory, MemberData(nameof(ReplacedAndQueriedData))]
    public virtual async Task Entity_replaced_by_one_with_the_same_key_is_saved_after_a_query(string kind, string query)
    {
        var factory = await InitializeLeague(required: false);

        await Marked(ReplacedFailure(kind, query), () => ReplaceAndQuery(factory, kind, query));
    }

    // A query that reads the key again takes the replacement away. Find does not query.
    protected virtual (string Issue, string Error)? ReplacedFailure(string kind, string query)
        => query == "Find" ? null : ("prolepsis-dotnet/efcore#258", Stored(SeededPlayers, SeededLockers, SeededLinks));

    private async Task ReplaceAndQuery(ContextFactory<DbContext> factory, string kind, string query)
    {
        using var context = factory.CreateDbContext();
        var (_, _, p1, _, p4, _, _) = await LoadLeague(context);
        var players = SeededPlayers.ToList();
        var lockers = SeededLockers.ToList();

        if (kind != "locker")
        {
            context.Remove(p4);
            context.Add(new Player { Id = 4, TeamId = TeamB });
            players[3] = "4|B";
        }

        if (kind != "player")
        {
            context.Remove(p1.Locker!);
            context.Add(new Locker { Id = 10, PlayerId = 4 });
            lockers[0] = "10|4";
        }

        switch (query)
        {
            case "all":
                await LoadLeague(context);
                break;
            case "one":
                await context.Set<Player>().SingleOrDefaultAsync(e => e.Id == 4);
                await context.Set<Locker>().SingleOrDefaultAsync(e => e.Id == 10);
                break;
            default:
                await context.FindAsync<Player>(4);
                await context.FindAsync<Locker>(10);
                break;
        }

        await context.SaveChangesAsync();

        await AssertLeagueRows(factory, players, lockers, SeededLinks);
        await VerifySavedAsync(context);
    }

    private async Task<ContextFactory<DbContext>> InitializeLeague(bool required)
        => await InitializeAsync(
            modelBuilder =>
            {
                modelBuilder.Entity<Team>(b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.HasIndex(e => e.Name).IsUnique();
                });
                modelBuilder.Entity<Player>(b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.HasOne(e => e.Team).WithMany(e => e.Players).HasForeignKey(e => e.TeamId).IsRequired(required);
                    b.HasMany(e => e.Tags).WithMany(e => e.Players).UsingEntity(
                        "PlayerTag",
                        r => r.HasOne(typeof(Tag)).WithMany().HasForeignKey("TagCode"),
                        l => l.HasOne(typeof(Player)).WithMany().HasForeignKey("PlayerId"));
                });
                modelBuilder.Entity<Locker>(b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.HasOne(e => e.Player).WithOne(e => e.Locker).HasForeignKey<Locker>(e => e.PlayerId).IsRequired(required);
                });
                modelBuilder.Entity<Tag>().HasKey(e => e.Code);
            },
            seed: async context =>
            {
                var x = new Tag { Code = "x" };
                var y = new Tag { Code = "y" };
                context.AddRange(
                    new Team
                    {
                        Id = TeamA,
                        Name = "A",
                        Players =
                        [
                            new Player { Id = 1, Tags = [x, y], Locker = new Locker { Id = 10 } },
                            new Player { Id = 2, Locker = new Locker { Id = 20 } },
                            new Player { Id = 4 }
                        ]
                    },
                    new Team { Id = TeamB, Name = "B", Players = [new Player { Id = 3, Tags = [y] }] });
                await context.SaveChangesAsync();
            });

    private static async Task<League> LoadLeague(DbContext context)
    {
        var teams = await context.Set<Team>().Include(e => e.Players).ThenInclude(e => e.Locker).ToListAsync();
        var players = await context.Set<Player>().Include(e => e.Tags).ToListAsync();
        var tags = await context.Set<Tag>().ToListAsync();

        // A query leaves out what is to be deleted, so these are only used when the league is loaded for the first time
        return new League(
            teams.SingleOrDefault(e => e.Id == TeamA)!,
            teams.SingleOrDefault(e => e.Id == TeamB)!,
            players.SingleOrDefault(e => e.Id == 1)!,
            players.SingleOrDefault(e => e.Id == 2)!,
            players.SingleOrDefault(e => e.Id == 4)!,
            tags.SingleOrDefault(e => e.Code == "x")!,
            tags.SingleOrDefault(e => e.Code == "y")!)
        {
            Third = players.SingleOrDefault(e => e.Id == 3)!
        };
    }

    private static async Task AssertLeagueRows(
        ContextFactory<DbContext> factory,
        IEnumerable<string> players,
        IEnumerable<string> lockers,
        IEnumerable<string> links)
    {
        using var context = factory.CreateDbContext();
        var storedPlayers = (await context.Set<Player>().AsNoTracking().OrderBy(e => e.Id).ToListAsync())
            .Select(e => $"{e.Id}|{(e.TeamId == TeamA ? "A" : e.TeamId == TeamB ? "B" : "null")}");
        var storedLockers = (await context.Set<Locker>().AsNoTracking().OrderBy(e => e.Id).ToListAsync())
            .Select(e => $"{e.Id}|{Format(e.PlayerId)}");
        var storedLinks = await ReadRowsAsync(context, "PlayerTag", "PlayerId", "TagCode");

        var expected = Stored(players, lockers, links);
        var stored = Stored(storedPlayers, storedLockers, storedLinks);
        Assert.True(expected == stored, stored);
    }

    private static string Stored(IEnumerable<string> players, IEnumerable<string> lockers, IEnumerable<string> links)
        => $"Stored players [{string.Join(" ", players)}] lockers [{string.Join(" ", lockers)}] links [{string.Join(" ", links)}]";

    private static Task Marked((string Issue, string Error)? failure, Func<Task> test)
        => failure == null ? test() : KnownFailure.Run(failure.Value.Issue, failure.Value.Error, test);

    private sealed record League(Team A, Team B, Player One, Player Two, Player Four, Tag X, Tag Y)
    {
        public Player Third { get; init; } = null!;
    }

    public class Team
    {
        public Guid Id { get; set; }
        public string? Name { get; set; }
        public List<Player> Players { get; set; } = [];
    }

    public class Player
    {
        public int Id { get; set; }
        public Guid? TeamId { get; set; }
        public Team? Team { get; set; }
        public Locker? Locker { get; set; }
        public List<Tag> Tags { get; set; } = [];
    }

    public class Locker
    {
        public int Id { get; set; }
        public int? PlayerId { get; set; }
        public Player? Player { get; set; }
    }

    public class Tag
    {
        public string Code { get; set; } = null!;
        public List<Player> Players { get; set; } = [];
    }
}
