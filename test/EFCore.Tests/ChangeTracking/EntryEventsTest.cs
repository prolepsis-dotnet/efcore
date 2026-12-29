// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.ChangeTracking;

public class EntryEventsTest
{
    private readonly string _databaseName = EntryTestContext.NewDatabaseName();

    public static IEnumerable<object[]> AuditData
        => from trackerEvent in new[] { "StateChanging", "StateChanged" }
           from property in new[] { nameof(Audited.AuditedAt), nameof(Audited.StampedAt) }
           from throughEntry in new[] { false, true }
           from async in new[] { false, true }
           select new object[] { trackerEvent, property, throughEntry, async };

    [Theory, MemberData(nameof(AuditData))]
    public Task Value_set_by_a_state_handler_is_saved(string trackerEvent, string property, bool throughEntry, bool async)
        => EntryTestContext.KnownFailureIf(
            property == nameof(Audited.AuditedAt) && !throughEntry,
            "prolepsis-dotnet/efcore#631",
            "Expected: 2030-01-01T00:00:00.0000000" + Environment.NewLine + "Actual:   null",
            () => SetValueInStateHandler(trackerEvent, property, throughEntry, async));

    private async Task SetValueInStateHandler(string trackerEvent, string property, bool throughEntry, bool async)
    {
        // One property is before the changed property in the model, the other is after it
        EntryTestContext.Seed(Model, _databaseName, NewAudited());

        var time = new DateTime(2030, 1, 1);

        using (var context = EntryTestContext.Create(Model, _databaseName))
        {
            if (trackerEvent == "StateChanging")
            {
                context.ChangeTracker.StateChanging += (_, e) => Stamp(e.Entry, e.NewState);
            }
            else
            {
                context.ChangeTracker.StateChanged += (_, e) => Stamp(e.Entry, e.NewState);
            }

            var audited = context.Set<Audited>().Single();
            audited.Name = "Changed";

            Assert.Equal(1, async ? await context.SaveChangesAsync() : context.SaveChanges());
            Assert.Equal(time, context.Entry(audited).Property(property).CurrentValue);
            Assert.Equal(time, context.Entry(audited).Property(property).OriginalValue);
            Assert.Equal(EntityState.Unchanged, context.Entry(audited).State);
            Assert.Equal(0, async ? await context.SaveChangesAsync() : context.SaveChanges());
        }

        using (var context = EntryTestContext.Create(Model, _databaseName))
        {
            var stored = context.Set<Audited>().Single();
            Assert.Equal("Changed", stored.Name);
            Assert.Equal(time, context.Entry(stored).Property(property).CurrentValue);
        }

        void Stamp(EntityEntry entry, EntityState newState)
        {
            if (newState != EntityState.Modified)
            {
                return;
            }

            if (throughEntry)
            {
                entry.Property(property).CurrentValue = time;
            }
            else if (property == nameof(Audited.AuditedAt))
            {
                ((Audited)entry.Entity).AuditedAt = time;
            }
            else
            {
                ((Audited)entry.Entity).StampedAt = time;
            }
        }
    }

    [Theory,
     InlineData("Tracking", false),
     InlineData("Tracking", true),
     InlineData("Tracked", false),
     InlineData("Tracked", true)]
    public void Value_set_by_a_tracking_handler_is_inserted(string trackerEvent, bool throughEntry)
    {
        var time = new DateTime(2030, 1, 1);
        using (var context = EntryTestContext.Create(Model, _databaseName))
        {
            if (trackerEvent == "Tracking")
            {
                context.ChangeTracker.Tracking += (_, e) => Stamp(e.Entry);
            }
            else
            {
                context.ChangeTracker.Tracked += (_, e) => Stamp(e.Entry);
            }

            var audited = NewAudited();
            context.Add(audited);
            Assert.Equal(1, context.SaveChanges());
            Assert.Equal(time, audited.AuditedAt);
            Assert.Equal(time, context.Entry(audited).Property(e => e.AuditedAt).OriginalValue);
            Assert.Equal(0, context.SaveChanges());
        }

        using (var context = EntryTestContext.Create(Model, _databaseName))
        {
            Assert.Equal(time, context.Set<Audited>().Single().AuditedAt);
        }

        void Stamp(EntityEntry entry)
        {
            if (throughEntry)
            {
                entry.Property(nameof(Audited.AuditedAt)).CurrentValue = time;
            }
            else
            {
                ((Audited)entry.Entity).AuditedAt = time;
            }
        }
    }

    [Theory,
     InlineData("DetectingAllChanges", false),
     InlineData("DetectingAllChanges", true),
     InlineData("DetectingEntityChanges", false),
     InlineData("DetectingEntityChanges", true),
     InlineData("DetectedEntityChanges", false),
     InlineData("DetectedEntityChanges", true),
     InlineData("DetectedAllChanges", false),
     InlineData("DetectedAllChanges", true)]
    public void Value_set_by_a_detection_handler_is_saved(string trackerEvent, bool throughEntry)
    {
        EntryTestContext.Seed(Model, _databaseName, NewAudited());
        var time = new DateTime(2030, 1, 1);

        using (var context = EntryTestContext.Create(Model, _databaseName))
        {
            var audited = context.Set<Audited>().Single();
            var entry = context.Entry(audited);
            switch (trackerEvent)
            {
                case "DetectingAllChanges":
                    context.ChangeTracker.DetectingAllChanges += (_, _) => Stamp();
                    break;
                case "DetectingEntityChanges":
                    context.ChangeTracker.DetectingEntityChanges += (_, _) => Stamp();
                    break;
                case "DetectedEntityChanges":
                    context.ChangeTracker.DetectedEntityChanges += (_, _) => Stamp();
                    break;
                default:
                    context.ChangeTracker.DetectedAllChanges += (_, _) => Stamp();
                    break;
            }

            // A change of the entity itself that is made after the detection is only found by the next one
            if (!throughEntry
                && trackerEvent.StartsWith("Detected", StringComparison.Ordinal))
            {
                Assert.Equal(0, context.SaveChanges());
            }

            Assert.Equal(1, context.SaveChanges());
            Assert.True(context.ChangeTracker.AutoDetectChangesEnabled);
            Assert.Equal(EntityState.Unchanged, entry.State);
            Assert.Equal(0, context.SaveChanges());

            void Stamp()
            {
                if (throughEntry)
                {
                    entry.Property(e => e.AuditedAt).CurrentValue = time;
                }
                else
                {
                    audited.AuditedAt = time;
                }
            }
        }

        using (var context = EntryTestContext.Create(Model, _databaseName))
        {
            Assert.Equal(time, context.Set<Audited>().Single().AuditedAt);
        }
    }

    public static IEnumerable<object[]> SavingData
        => from interceptor in new[] { false, true }
           from async in new[] { false, true }
           from autoDetect in new[] { false, true }
           from acceptAll in new[] { false, true }
           select new object[] { interceptor, async, autoDetect, acceptAll };

    [Theory, MemberData(nameof(SavingData))]
    public async Task Changes_made_when_saving_starts_are_saved(bool interceptor, bool async, bool autoDetect, bool acceptAll)
    {
        var second = NewAudited();
        second.Id = 2;
        var third = NewAudited();
        third.Id = 3;
        EntryTestContext.Seed(Model, _databaseName, NewAudited(), second, third);

        using (var context = interceptor
                   ? EntryTestContext.Create(Model, _databaseName, new SavingInterceptor(Change))
                   : EntryTestContext.Create(Model, _databaseName))
        {
            if (!interceptor)
            {
                context.SavingChanges += (sender, _) => Change((DbContext)sender!);
            }

            context.ChangeTracker.AutoDetectChangesEnabled = autoDetect;
            var all = context.Set<Audited>().OrderBy(e => e.Id).ToList();

            // Without automatic detection only the change through the entry is saved, not the one of the entity
            Assert.Equal(
                autoDetect ? 4 : 3, async ? await context.SaveChangesAsync(acceptAll) : context.SaveChanges(acceptAll));

            if (!acceptAll)
            {
                context.ChangeTracker.AcceptAllChanges();
            }

            Assert.Equal(3, context.ChangeTracker.Entries().Count(e => e.State == EntityState.Unchanged));
            Assert.Equal(EntityState.Detached, context.Entry(all[2]).State);
        }

        using (var context = EntryTestContext.Create(Model, _databaseName))
        {
            Assert.Equal(
                autoDetect ? ["1 Entity", "2 Entry", "4 Added"] : ["1 Name", "2 Entry", "4 Added"],
                context.Set<Audited>().Select(e => e.Id + " " + e.Name).ToList().Order());
        }

        static void Change(DbContext context)
        {
            if (context.Find<Audited>(4) != null)
            {
                return;
            }

            context.Find<Audited>(1)!.Name = "Entity";
            context.Entry(context.Find<Audited>(2)!).Property(e => e.Name).CurrentValue = "Entry";
            context.Remove(context.Find<Audited>(3)!);
            context.Add(new Audited { Id = 4, Name = "Added" });
        }
    }

    private class SavingInterceptor(Action<DbContext> change) : SaveChangesInterceptor
    {
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            change(eventData.Context!);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            change(eventData.Context!);
            return new ValueTask<InterceptionResult<int>>(result);
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Failure_while_detecting_changes_is_reported_like_a_failure_while_saving(bool async)
    {
        EntryTestContext.Seed(Model, _databaseName, NewAudited());

        await KnownFailure.Run(
            "dotnet/efcore#39757", "SaveChangesFailed was raised with nothing.", async () =>
            {
                var interceptor = new FailureInterceptor();
                using var context = EntryTestContext.Create(Model, _databaseName, interceptor);
                Exception? fromEvent = null;
                context.SaveChangesFailed += (_, e) => fromEvent = e.Exception;

                context.Set<Audited>().Single().Id = 2;
                var exception = await Record.ExceptionAsync(
                    async () => _ = async ? await context.SaveChangesAsync() : context.SaveChanges());

                Assert.Contains("'Audited.Id' is part of a key", exception!.Message);
                Assert.Equal("Saving", interceptor.Log[0]);

                // Documentation of the event: fired if a call to SaveChanges fails with an exception
                Assert.True(
                    ReferenceEquals(exception, fromEvent), $"SaveChangesFailed was raised with {fromEvent?.GetType().Name ?? "nothing"}.");
                Assert.Equal(["Saving", "Failed"], interceptor.Log);
            });
    }

    // A canceled save isn't a failed one: the interceptor has a method of its own for it, and SaveChangesFailed isn't raised
    [Fact]
    public async Task Canceled_save_is_reported_to_the_interceptor_only()
    {
        var interceptor = new FailureInterceptor();
        using var context = EntryTestContext.Create(Model, _databaseName, interceptor);
        var failures = 0;
        context.SaveChangesFailed += (_, _) => failures++;
        var entry = context.Add(NewAudited());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => context.SaveChangesAsync(new CancellationToken(canceled: true)));

        Assert.Equal(["Saving", "Canceled"], interceptor.Log);
        Assert.Equal(0, failures);
        Assert.Equal(EntityState.Added, entry.State);
        Assert.Equal(1, await context.SaveChangesAsync());
    }

    private class FailureInterceptor : SaveChangesInterceptor
    {
        public List<string> Log { get; } = [];

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Log.Add("Saving");
            return result;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Log.Add("Saving");
            return new ValueTask<InterceptionResult<int>>(result);
        }

        public override void SaveChangesFailed(DbContextErrorEventData eventData)
            => Log.Add("Failed");

        public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            Log.Add("Failed");
            return Task.CompletedTask;
        }

        public override void SaveChangesCanceled(DbContextEventData eventData)
            => Log.Add("Canceled");

        public override Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default)
        {
            Log.Add("Canceled");
            return Task.CompletedTask;
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Save_works_after_the_change_that_stopped_detection_is_repaired(bool useDetectChanges)
    {
        var second = NewAudited();
        second.Id = 2;
        var third = NewAudited();
        third.Id = 3;
        EntryTestContext.Seed(Model, _databaseName, NewAudited(), second, third);

        using (var context = EntryTestContext.Create(Model, _databaseName))
        {
            var all = context.Set<Audited>().OrderBy(e => e.Id).ToList();
            foreach (var audited in all)
            {
                audited.Name = "Changed" + audited.Id;
            }

            all[1].Id = 20;
            Assert.Throws<InvalidOperationException>(
                () =>
                {
                    if (useDetectChanges)
                    {
                        context.ChangeTracker.DetectChanges();
                    }
                    else
                    {
                        context.SaveChanges();
                    }
                });

            all[1].Id = 2;
            Assert.Equal(3, context.SaveChanges());
            Assert.All(all, a => Assert.Equal(EntityState.Unchanged, context.Entry(a).State));
            Assert.Equal(0, context.SaveChanges());
            Assert.Same(all[1], context.Find<Audited>(2));
        }

        using (var context = EntryTestContext.Create(Model, _databaseName))
        {
            Assert.Equal(["Changed1", "Changed2", "Changed3"], context.Set<Audited>().Select(e => e.Name).ToList().Order());
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Without_automatic_detection_only_detected_changes_are_saved(bool useEntry)
    {
        EntryTestContext.Seed(Model, _databaseName, NewAudited());
        using (var context = EntryTestContext.Create(Model, _databaseName))
        {
            context.ChangeTracker.AutoDetectChangesEnabled = false;
            var audited = context.Set<Audited>().Single();
            audited.Name = "Changed";

            Assert.False(context.ChangeTracker.HasChanges());
            Assert.Equal(EntityState.Unchanged, context.Entry(audited).State);
            Assert.Equal(EntityState.Unchanged, context.ChangeTracker.Entries().Single().State);
            Assert.Equal(0, context.SaveChanges());
            AssertName("Name");

            if (useEntry)
            {
                context.Entry(audited).DetectChanges();
            }
            else
            {
                context.ChangeTracker.DetectChanges();
            }

            audited.StampedAt = new DateTime(2030, 1, 1);
            Assert.True(context.ChangeTracker.HasChanges());
            Assert.Equal(1, context.SaveChanges());
            AssertName("Changed");
        }

        void AssertName(string expected)
        {
            using var context = EntryTestContext.Create(Model, _databaseName);
            var stored = context.Set<Audited>().Single();
            Assert.Equal(expected, stored.Name);
            Assert.Null(stored.StampedAt);
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Change_between_saving_and_accepting_counts_as_accepted(bool detect)
    {
        // Documentation of AcceptAllChanges: the tracked entities are assumed to be the current state of the database
        EntryTestContext.Seed(Model, _databaseName, NewAudited());
        using var context = EntryTestContext.Create(Model, _databaseName);
        var audited = context.Set<Audited>().Single();
        audited.Name = "Saved";
        Assert.Equal(1, context.SaveChanges(acceptAllChangesOnSuccess: false));
        Assert.Equal("Name", context.Entry(audited).Property(e => e.Name).OriginalValue);

        audited.Name = "Between";
        if (detect)
        {
            context.ChangeTracker.DetectChanges();
        }

        context.ChangeTracker.AcceptAllChanges();

        Assert.False(context.ChangeTracker.HasChanges());
        Assert.Equal("Between", context.Entry(audited).Property(e => e.Name).OriginalValue);
        Assert.Equal(0, context.SaveChanges());

        audited.Name = "After";
        Assert.Equal(1, context.SaveChanges());
        using var newContext = EntryTestContext.Create(Model, _databaseName);
        Assert.Equal("After", newContext.Set<Audited>().Single().Name);
    }

    private static readonly IModel Model = EntryTestContext.BuildModel(b => b.Entity<Audited>().Property(e => e.Id).ValueGeneratedNever());

    private static Audited NewAudited()
        => new() { Id = 1, Name = "Name" };

    private class Audited
    {
        public int Id { get; set; }
        public DateTime? AuditedAt { get; set; }
        public string? Name { get; set; }
        public DateTime? StampedAt { get; set; }
    }
}
