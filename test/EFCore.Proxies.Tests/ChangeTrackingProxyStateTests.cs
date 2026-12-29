// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore;

/// <summary>
///     Checks states, original values and saved values of entities that are change-tracking proxies.
/// </summary>
public class ChangeTrackingProxyStateTests
{
    private readonly string _databaseName = "ProxyStates" + Guid.NewGuid();

    public static IEnumerable<object[]> StrategyData
        => new[]
        {
            ChangeTrackingStrategy.ChangingAndChangedNotifications,
            ChangeTrackingStrategy.ChangingAndChangedNotificationsWithOriginalValues
        }.Select(s => new object[] { s });

    [Theory, MemberData(nameof(StrategyData))]
    public void Every_kind_of_value_is_saved(ChangeTrackingStrategy strategy)
    {
        Seed(strategy);

        using (var context = new StateContext(_databaseName, strategy))
        {
            var thing = context.Set<ProxyThing>().Single();
            Assert.NotEqual(typeof(ProxyThing), thing.GetType());
            var entry = context.Entry(thing);
            Assert.Equal(EntityState.Unchanged, entry.State);

            foreach (var change in new Action<ProxyThing>[]
                     {
                         t => t.Name = null,
                         t => t.Token = 20,
                         t => t.Flag = false,
                         t => t.Letter = '\0',
                         t => t.Big = 0,
                         t => t.Small = sbyte.MinValue,
                         t => t.Money = decimal.MinValue,
                         t => t.Day = null,
                         t => t.Time = TimeOnly.MaxValue,
                         t => t.Span = TimeSpan.Zero,
                         t => t.Moment = DateTimeOffset.MaxValue,
                         t => t.Code = Guid.Empty,
                         t => t.Status = null,
                         t => t.Numbers = [],
                         t => t.Data = null
                     })
            {
                change(thing);
                Assert.Equal(EntityState.Modified, entry.State);
                Assert.Single(entry.Properties, p => p.IsModified);
                Assert.Equal(1, context.SaveChanges());
                Assert.Equal(EntityState.Unchanged, entry.State);
                change(thing);
                Assert.Equal(EntityState.Unchanged, entry.State);
                Assert.Equal(0, context.SaveChanges());
            }

            Assert.Equal(20, entry.Property(e => e.Token).OriginalValue);
        }

        using (var context = new StateContext(_databaseName, strategy))
        {
            var stored = context.Set<ProxyThing>().Single();
            Assert.Equal((null, 20, false, '\0', 0ul), (stored.Name, stored.Token, stored.Flag, stored.Letter, stored.Big));
            Assert.Equal((sbyte.MinValue, decimal.MinValue, null), (stored.Small, stored.Money, stored.Day));
            Assert.Equal((TimeOnly.MaxValue, TimeSpan.Zero, DateTimeOffset.MaxValue), (stored.Time, stored.Span, stored.Moment));
            Assert.Equal((Guid.Empty, null), (stored.Code, stored.Status));
            Assert.Empty(stored.Numbers!);
            Assert.Null(stored.Data);
        }
    }

    [Theory, MemberData(nameof(StrategyData))]
    public void Modified_proxy_can_be_set_to_Unchanged(ChangeTrackingStrategy strategy)
    {
        Seed(strategy);

        RunKnownFailureIf(
            strategy == ChangeTrackingStrategy.ChangingAndChangedNotifications,
            "prolepsis-dotnet/efcore#466",
            CoreStrings.OriginalValueNotTracked(nameof(ProxyThing.Big), nameof(ProxyThing)), () =>
            {
                using var context = new StateContext(_databaseName, strategy);
                var thing = context.Set<ProxyThing>().Single();
                var entry = context.Entry(thing);
                thing.Name = "Changed";
                context.Update(thing);

                entry.State = EntityState.Unchanged;

                Assert.Equal(EntityState.Unchanged, entry.State);
                Assert.Equal("Name", thing.Name);
                Assert.Equal(0, context.SaveChanges());
            });
    }

    [Theory, MemberData(nameof(StrategyData))]
    public void Proxy_can_be_reloaded(ChangeTrackingStrategy strategy)
    {
        Seed(strategy);

        RunKnownFailureIf(
            strategy == ChangeTrackingStrategy.ChangingAndChangedNotifications,
            "prolepsis-dotnet/efcore#466",
            CoreStrings.OriginalValueNotTracked(nameof(ProxyThing.Big), nameof(ProxyThing)), () =>
            {
                using var context = new StateContext(_databaseName, strategy);
                var thing = context.Set<ProxyThing>().Single();
                var entry = context.Entry(thing);
                using (var otherContext = new StateContext(_databaseName, strategy))
                {
                    var other = otherContext.Set<ProxyThing>().Single();
                    other.Token = 2;
                    other.Numbers = [5];
                    Assert.Equal(1, otherContext.SaveChanges());
                }

                thing.Name = "Lost";
                entry.Reload();

                Assert.Equal(("Name", 2), (thing.Name, thing.Token));
                Assert.Equal([5], thing.Numbers);
                Assert.Equal(EntityState.Unchanged, entry.State);

                thing.Name = "After";
                Assert.Equal(1, context.SaveChanges());
                Assert.Equal(EntityState.Unchanged, entry.State);
                Assert.Equal(2, entry.Property(e => e.Token).OriginalValue);
                Assert.Equal(0, context.SaveChanges());

                var expected = SeededValues();
                expected.Name = "After";
                expected.Token = 2;
                expected.Numbers = [5];
                AssertStored(strategy, expected);
            });
    }

    [Theory, InlineData("replace"), InlineData("to null"), InlineData("from null")]
    public void Replaced_complex_property_of_a_proxy_is_found(string change)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#445", "The context has no changes after the complex value was set", () =>
            {
                using var context = new StateContext(_databaseName, ChangeTrackingStrategy.ChangingAndChangedNotifications);
                var entity = context.CreateProxy<ProxyWithComplex>();
                entity.Id = 1;
                entity.Part = change == "from null" ? null : new ProxyPart { Text = "a" };
                var entry = context.Attach(entity);

                entity.Part = change == "to null" ? null : new ProxyPart { Text = "b" };

                Assert.True(context.ChangeTracker.HasChanges(), "The context has no changes after the complex value was set");
                Assert.Equal(EntityState.Modified, entry.State);
                Assert.True(entry.ComplexProperty(e => e.Part).IsModified);
            });

    [Theory, InlineData(false), InlineData(true)]
    public void List_changed_in_place_and_set_again_is_saved_when_equality_is_not_checked(bool checkEquality)
    {
        // Documentation of the option: no notification for a value that is equal to the current value
        var strategy = ChangeTrackingStrategy.ChangingAndChangedNotifications;
        Seed(strategy);
        using (var context = new StateContext(_databaseName, strategy, checkEquality))
        {
            var thing = context.Set<ProxyThing>().Single();
            thing.Numbers!.Add(3);
            Assert.Equal(EntityState.Unchanged, context.Entry(thing).State);
            var numbers = thing.Numbers;
            thing.Numbers = numbers;
            Assert.Equal(checkEquality ? 0 : 1, context.SaveChanges());

            thing.Numbers = [.. numbers, 4];
            Assert.Equal(1, context.SaveChanges());
            Assert.Equal(0, context.SaveChanges());
        }

        using (var context = new StateContext(_databaseName, strategy))
        {
            Assert.Equal([1, 2, 3, 4], context.Set<ProxyThing>().Single().Numbers);
        }
    }

    [Theory, MemberData(nameof(StrategyData))]
    public void Values_can_be_copied_from_a_proxy(ChangeTrackingStrategy strategy)
    {
        Seed(strategy);
        using var context = new StateContext(_databaseName, strategy);
        var target = context.Set<ProxyThing>().Single();
        var entry = context.Entry(target);
        var source = context.CreateProxy<ProxyThing>();
        source.Id = 1;
        source.Letter = 'a';
        source.Token = 1;

        entry.CurrentValues.SetValues(source);

        Assert.Equal((null, 1, false, 'a', 0ul), (target.Name, target.Token, target.Flag, target.Letter, target.Big));
        Assert.Null(target.Numbers);
        Assert.False(entry.Property(e => e.Letter).IsModified);
        Assert.False(entry.Property(e => e.Token).IsModified);
        Assert.True(entry.Property(e => e.Name).IsModified);
        Assert.True(entry.Property(e => e.Numbers).IsModified);
        Assert.Equal(1, context.SaveChanges());
        Assert.Equal(EntityState.Unchanged, entry.State);
        // The token's original value is recorded with every strategy
        Assert.Equal(1, entry.Property(e => e.Token).OriginalValue);
        Assert.Equal(0, context.SaveChanges());

        AssertStored(strategy, new ProxyThing { Id = 1, Letter = 'a', Token = 1 });
    }

    [Theory, MemberData(nameof(StrategyData))]
    public void Detached_proxy_is_tracked_again_by_another_context(ChangeTrackingStrategy strategy)
    {
        Seed(strategy);
        ProxyThing thing;
        using (var context = new StateContext(_databaseName, strategy))
        {
            thing = context.Set<ProxyThing>().Single();
            thing.Name = "Lost";
        }

        thing.Name = "While detached";
        using (var context = new StateContext(_databaseName, strategy))
        {
            var entry = context.Attach(thing);
            Assert.Equal(EntityState.Unchanged, entry.State);
            thing.Letter = 'z';
            Assert.Equal([nameof(ProxyThing.Letter)], entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name));
            Assert.Equal(1, context.SaveChanges());
            Assert.Equal(0, context.SaveChanges());
        }

        using (var context = new StateContext(_databaseName, strategy))
        {
            var stored = context.Set<ProxyThing>().Single();
            Assert.Equal(("Name", 'z'), (stored.Name, stored.Letter));
        }
    }

    [Theory, MemberData(nameof(StrategyData))]
    public void Binary_foreign_key_of_a_proxy_is_compared_by_content(ChangeTrackingStrategy strategy)
    {
        using (var context = new StateContext(_databaseName, strategy))
        {
            foreach (var id in new byte[][] { [1, 2], [] })
            {
                var principal = context.CreateProxy<ProxyPrincipal>();
                principal.Id = id;
                context.Add(principal);
            }

            var dependent = context.CreateProxy<ProxyDependent>();
            dependent.Id = 1;
            dependent.PrincipalId = [1, 2];
            context.Add(dependent);
            context.SaveChanges();
        }

        using (var context = new StateContext(_databaseName, strategy))
        {
            var principals = context.Set<ProxyPrincipal>().ToList();
            var dependent = context.Set<ProxyDependent>().Single();
            Assert.Equal(2, dependent.Principal!.Id.Length);

            dependent.PrincipalId = [1, 2];
            Assert.Equal(EntityState.Unchanged, context.Entry(dependent).State);
            Assert.Equal(2, dependent.Principal!.Id.Length);
            Assert.Equal(0, context.SaveChanges());

            dependent.PrincipalId = [];
            Assert.Empty(dependent.Principal!.Id);
            Assert.Same(principals.Single(e => e.Id.Length == 0), dependent.Principal);
            Assert.Equal(1, context.SaveChanges());
            Assert.Equal(0, context.SaveChanges());
        }

        using (var context = new StateContext(_databaseName, strategy))
        {
            Assert.Empty(context.Set<ProxyDependent>().Single().PrincipalId!);
        }
    }

    private static void RunKnownFailureIf(bool isKnownFailure, string issue, string expectedError, Action test)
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

    private static ProxyThing SeededValues()
        => new()
        {
            Id = 1,
            Name = "Name",
            Token = 1,
            Flag = true,
            Letter = 'a',
            Big = ulong.MaxValue,
            Small = 1,
            Money = 1.5m,
            Day = DateOnly.MaxValue,
            Time = new TimeOnly(1, 2),
            Span = TimeSpan.FromDays(3),
            Moment = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.FromHours(2)),
            Code = Guid.AllBitsSet,
            Status = DayOfWeek.Friday,
            Numbers = [1, 2],
            Data = [1, 2]
        };

    private void AssertStored(ChangeTrackingStrategy strategy, ProxyThing expected)
    {
        using var context = new StateContext(_databaseName, strategy);
        var actual = context.Set<ProxyThing>().AsNoTracking().Single();

        Assert.Equal(
            (expected.Id, expected.Name, expected.Token, expected.Flag, expected.Letter, expected.Big, expected.Small),
            (actual.Id, actual.Name, actual.Token, actual.Flag, actual.Letter, actual.Big, actual.Small));
        Assert.Equal(
            (expected.Money, expected.Day, expected.Time, expected.Span, expected.Code, expected.Status),
            (actual.Money, actual.Day, actual.Time, actual.Span, actual.Code, actual.Status));
        Assert.Equal((expected.Moment.DateTime, expected.Moment.Offset), (actual.Moment.DateTime, actual.Moment.Offset));
        Assert.Equal(expected.Numbers, actual.Numbers);
        Assert.Equal(expected.Data, actual.Data);
    }

    private void Seed(ChangeTrackingStrategy strategy)
    {
        using var context = new StateContext(_databaseName, strategy);
        var thing = context.CreateProxy<ProxyThing>();
        thing.Id = 1;
        thing.Name = "Name";
        thing.Token = 1;
        thing.Flag = true;
        thing.Letter = 'a';
        thing.Big = ulong.MaxValue;
        thing.Small = 1;
        thing.Money = 1.5m;
        thing.Day = DateOnly.MaxValue;
        thing.Time = new TimeOnly(1, 2);
        thing.Span = TimeSpan.FromDays(3);
        thing.Moment = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.FromHours(2));
        thing.Code = Guid.AllBitsSet;
        thing.Status = DayOfWeek.Friday;
        thing.Numbers = [1, 2];
        thing.Data = [1, 2];
        context.Add(thing);
        context.SaveChanges();
    }

    private class StateContext(string databaseName, ChangeTrackingStrategy strategy, bool checkEquality = true) : DbContext
    {
        private static readonly IServiceProvider[] ServiceProviders =
        [
            BuildServiceProvider(), BuildServiceProvider(), BuildServiceProvider(), BuildServiceProvider()
        ];

        private static readonly InMemoryDatabaseRoot Root = new();

        private static IServiceProvider BuildServiceProvider()
            => new ServiceCollection()
                .AddEntityFrameworkInMemoryDatabase()
                .AddEntityFrameworkProxies()
                .BuildServiceProvider(validateScopes: true);

        // The model depends on the strategy, so each strategy has its own service provider
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder
                .UseChangeTrackingProxies(checkEquality: checkEquality)
                .UseInternalServiceProvider(
                    ServiceProviders[
                        (strategy == ChangeTrackingStrategy.ChangingAndChangedNotifications ? 0 : 1) + (checkEquality ? 0 : 2)])
                .UseInMemoryDatabase(databaseName, Root);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasChangeTrackingStrategy(strategy);
            modelBuilder.Entity<ProxyThing>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.Property(e => e.Token).IsConcurrencyToken();
                });
            modelBuilder.Entity<ProxyPrincipal>().Property(e => e.Id).ValueGeneratedNever();
            modelBuilder.Entity<ProxyDependent>().Property(e => e.Id).ValueGeneratedNever();
            modelBuilder.Entity<ProxyWithComplex>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.ComplexProperty(e => e.Part);
                });
        }
    }

    public class ProxyThing
    {
        public virtual int Id { get; set; }
        public virtual string? Name { get; set; }
        public virtual int Token { get; set; }
        public virtual bool Flag { get; set; }
        public virtual char Letter { get; set; }
        public virtual ulong Big { get; set; }
        public virtual sbyte Small { get; set; }
        public virtual decimal Money { get; set; }
        public virtual DateOnly? Day { get; set; }
        public virtual TimeOnly Time { get; set; }
        public virtual TimeSpan Span { get; set; }
        public virtual DateTimeOffset Moment { get; set; }
        public virtual Guid Code { get; set; }
        public virtual DayOfWeek? Status { get; set; }
        public virtual List<int>? Numbers { get; set; }
        public virtual byte[]? Data { get; set; }
    }

    public class ProxyPrincipal
    {
        public virtual byte[] Id { get; set; } = null!;
    }

    public class ProxyDependent
    {
        public virtual int Id { get; set; }
        public virtual byte[]? PrincipalId { get; set; }
        public virtual ProxyPrincipal? Principal { get; set; }
    }

    public class ProxyWithComplex
    {
        public virtual int Id { get; set; }
        public virtual ProxyPart? Part { get; set; }
    }

    public class ProxyPart
    {
        public virtual string? Text { get; set; }
    }
}
