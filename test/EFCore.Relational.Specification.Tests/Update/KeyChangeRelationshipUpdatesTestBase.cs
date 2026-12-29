// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Changes key values before they are saved, and moves dependents whose keys are stored or generated in other ways.
/// </summary>
public abstract class KeyChangeRelationshipUpdatesTestBase(NonSharedFixture fixture) : RelationshipUpdatesTestBase(fixture)
{
    protected override string NonSharedStoreName
        => "KeyChangeRelationshipUpdates";

    /// <summary>
    ///     The SQL that makes a new <see cref="Guid" /> in a column default.
    /// </summary>
    protected abstract string NewGuidSql { get; }

    /// <summary>
    ///     Whether the database accepts a foreign key constraint between columns of different types.
    /// </summary>
    protected virtual bool ConstraintAllowsOtherTypes
        => false;

    /// <summary>
    ///     For the warnings that a provider turns into errors in tests, but that don't matter here.
    /// </summary>
    protected virtual void ConfigureProviderWarnings(DbContextOptionsBuilder builder)
    {
    }

    public enum NewKey
    {
        Free,
        Empty,
        OfAnotherOwner
    }

    [Theory,
     InlineData(NewKey.Free, false),
     InlineData(NewKey.Free, true),
     InlineData(NewKey.Empty, false),
     InlineData(NewKey.Empty, true),
     InlineData(NewKey.OfAnotherOwner, false),
     InlineData(NewKey.OfAnotherOwner, true)]
    public virtual async Task Change_key_of_Added_principal_with_dependents(NewKey newKey, bool byEntry)
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Owner>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Pet>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Pet>().HasOne(e => e.Owner).WithMany(e => e.Pets).HasForeignKey(e => e.OwnerId);
            },
            async c =>
            {
                c.Add(new Owner { Id = "one", Pets = { new Pet { Id = 1 }, new Pet { Id = 2 } } });
                await c.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            var one = await context.Set<Owner>().Include(e => e.Pets).SingleAsync();
            var moved = one.Pets.Single(e => e.Id == 1);
            var added = new Pet { Id = 3 };
            var owner = new Owner { Id = "temporary", Pets = { added } };
            context.Add(owner);
            owner.Pets.Add(moved);
            context.ChangeTracker.DetectChanges();

            void SetKey(string value)
            {
                if (byEntry)
                {
                    context.Entry(owner).Property(e => e.Id).CurrentValue = value;
                }
                else
                {
                    owner.Id = value;
                }

                context.ChangeTracker.DetectChanges();
            }

            var expected = newKey == NewKey.Empty ? "" : "free";
            if (newKey == NewKey.OfAnotherOwner)
            {
                // Two owners can't have one key; after the exception the key can still be put right
                var exception = Assert.Throws<InvalidOperationException>(() => SetKey("one"));
                Assert.Contains("cannot be tracked because another instance", exception.Message);
                Assert.Equal("one", one.Id);
                Assert.Equal("one", one.Pets.Single(e => e.Id == 2).OwnerId);
            }

            if (newKey == NewKey.OfAnotherOwner)
            {
                // Entry() would detect the conflicting value again before it could be replaced
                owner.Id = expected;
                context.ChangeTracker.DetectChanges();
            }
            else
            {
                SetKey(expected);
            }

            Assert.Equal(expected, added.OwnerId);
            Assert.Equal(expected, moved.OwnerId);
            AssertNavigationsMatchKeys(context);

            await SaveAndVerifyAsync(context);
            AssertRows(
                [$"1|{expected}", "2|one", $"3|{expected}"], await ReadRowsAsync(context, "Pet", "Id", "OwnerId"));
            AssertRows(
                new[] { expected, "one" }.Order(StringComparer.Ordinal).ToArray(), await ReadRowsAsync(context, "Owner", "Id"));
        }
    }

    [Theory,
     InlineData(false, true),
     InlineData(true, true),
     InlineData(false, false),
     InlineData(true, false)]
    public virtual async Task Move_and_replace_when_key_and_foreign_key_are_stored_as_different_types(
        bool composite,
        bool keyIsText)
    {
        var constrained = ConstraintAllowsOtherTypes;
        var factory = await InitializeAsync(
            b =>
            {
                var depot = b.Entity<Depot>();
                var depotId = depot.Property(e => e.Id).ValueGeneratedNever();
                var depotArea = depot.Property(e => e.Area);
                var crate = b.Entity<Crate>();
                crate.Property(e => e.Id).ValueGeneratedNever();
                var crateId = crate.Property(e => e.DepotId);
                var crateArea = crate.Property(e => e.Area);

                // The key is stored as text and the foreign key as a number, or the other way round
                if (keyIsText)
                {
                    depotId.HasConversion<string>().HasMaxLength(10);
                    depotArea.HasConversion<string>().HasMaxLength(10);
                    crateId.HasConversion<long>();
                    crateArea.HasConversion<long>();
                }
                else
                {
                    depotId.HasConversion<long>();
                    depotArea.HasConversion<long>();
                    crateId.HasConversion<string>().HasMaxLength(10);
                    crateArea.HasConversion<string>().HasMaxLength(10);
                }

                var relationship = crate.HasOne(e => e.Depot).WithMany(e => e.Crates);
                if (composite)
                {
                    depot.HasKey(e => new { e.Area, e.Id });
                    relationship = relationship.HasForeignKey(e => new { e.Area, e.DepotId });
                }
                else
                {
                    depot.HasKey(e => e.Id);
                    relationship = relationship.HasForeignKey(e => e.DepotId);
                }

                relationship.IsConstrained(constrained);
            });

        Func<Task> test = async () =>
        {
            using (var context = factory.CreateDbContext())
            {
                context.Add(new Depot { Area = 7, Id = 1, Code = "a", Crates = { new Crate { Id = 10, Area = 7 } } });
                context.Add(new Depot { Area = 7, Id = 2, Code = "b" });
                var exception = await Record.ExceptionAsync(() => context.SaveChangesAsync());
                Assert.True(exception == null, $"Inserting two depots and a crate failed: {exception?.Message}");
            }

            using (var context = factory.CreateDbContext())
            {
                var depots = await context.Set<Depot>().Include(e => e.Crates).ToListAsync();
                var one = depots.Single(e => e.Id == 1);
                var two = depots.Single(e => e.Id == 2);
                var crate = one.Crates.Single();

                // A new depot with a new crate, the old crate moved there, and the depots it didn't come to removed
                var three = new Depot { Area = 7, Id = 3, Code = "c", Crates = { new Crate { Id = 11, Area = 7 } } };
                context.Add(three);
                three.Crates.Add(crate);
                context.ChangeTracker.DetectChanges();
                context.Remove(one);
                context.Remove(two);

                await SaveAndVerifyAsync(context);
                Assert.Same(three, crate.Depot);
                AssertRows(["10|7|3", "11|7|3"], await ReadRowsAsync(context, "Crate", "Id", "Area", "DepotId"));
                AssertRows(["7|3|c"], await ReadRowsAsync(context, "Depot", "Area", "Id", "Code"));
            }
        };

        await (constrained && keyIsText && !composite
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#496",
                "Inserting two depots and a crate failed: Unable to cast object of type 'System.String' to type 'System.Int64'.",
                test)
            : test());
    }

    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task Dependents_follow_an_alternate_key_that_the_database_generates(bool required)
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Club>().HasAlternateKey(e => e.Code);
                b.Entity<Club>().Property(e => e.Code).HasDefaultValueSql(NewGuidSql);
                b.Entity<Member>().HasOne(e => e.Club).WithMany(e => e.Members)
                    .HasForeignKey(e => e.ClubCode).HasPrincipalKey(e => e.Code).IsRequired(required);
            },
            async c =>
            {
                c.Add(new Club { Name = "old", Members = { new Member { Name = "a" }, new Member { Name = "b" } } });
                await c.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            var old = await context.Set<Club>().Include(e => e.Members).SingleAsync();
            Assert.NotEqual(Guid.Empty, old.Code);
            var oldCode = old.Code;
            var moved = old.Members.Single(e => e.Name == "a");
            var back = old.Members.Single(e => e.Name == "b");
            var added = new Member { Name = "c" };
            var club = new Club { Name = "new", Members = { added } };
            context.Add(club);

            // One member goes to the new club, the other goes there and comes back before anything is saved
            club.Members.Add(moved);
            back.Club = club;
            context.ChangeTracker.DetectChanges();
            back.Club = old;

            await SaveAndVerifyAsync(context);

            Assert.NotEqual(Guid.Empty, club.Code);
            Assert.NotEqual(oldCode, club.Code);
            Assert.Equal(club.Code, moved.ClubCode);
            Assert.Equal(club.Code, added.ClubCode);
            Assert.Equal(oldCode, back.ClubCode);
        }

        using (var context = factory.CreateDbContext())
        {
            var clubs = await context.Set<Club>().Include(e => e.Members).ToListAsync();
            Assert.Equal(["a", "c"], clubs.Single(e => e.Name == "new").Members.Select(e => e.Name).Order());
            Assert.Equal(["b"], clubs.Single(e => e.Name == "old").Members.Select(e => e.Name));
        }
    }

    public enum AlternateType
    {
        Char,
        Decimal,
        UnsignedLong,
        DateTimeOffset,
        DateOnly,
        TimeSpan,
        Bytes,
        Guid,
        EnumAsString
    }

    public enum Grade : short
    {
        Lowest = short.MinValue,
        Middle = 0,
        Highest = short.MaxValue
    }

    [Theory,
     InlineData(AlternateType.Char),
     InlineData(AlternateType.Decimal),
     InlineData(AlternateType.UnsignedLong),
     InlineData(AlternateType.DateTimeOffset),
     InlineData(AlternateType.DateOnly),
     InlineData(AlternateType.TimeSpan),
     InlineData(AlternateType.Bytes),
     InlineData(AlternateType.Guid),
     InlineData(AlternateType.EnumAsString)]
    public virtual Task Move_null_and_delete_with_alternate_key_type(AlternateType type)
        => type switch
        {
            AlternateType.Char => MoveByAlternateKeyAsync<char, char?>('\'', 'é', 'a'),
            AlternateType.Decimal => MoveByAlternateKeyAsync<decimal, decimal?>(
                -0.000001m, 0m, 999999999999.999999m, e => e.HasPrecision(28, 6)),
            AlternateType.UnsignedLong => MoveByAlternateKeyAsync<ulong, ulong?>(ulong.MaxValue, 0, 1),
            AlternateType.DateTimeOffset => MoveByAlternateKeyAsync<DateTimeOffset, DateTimeOffset?>(
                new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.FromHours(-12)),
                DateTimeOffset.MinValue,
                DateTimeOffset.MaxValue),
            AlternateType.DateOnly => MoveByAlternateKeyAsync<DateOnly, DateOnly?>(
                DateOnly.MaxValue, DateOnly.MinValue, new DateOnly(2000, 2, 29)),
            AlternateType.TimeSpan => MoveByAlternateKeyAsync<TimeSpan, TimeSpan?>(
                TimeSpan.FromTicks(1), TimeSpan.Zero, TimeSpan.FromHours(23)),
            AlternateType.Bytes => MoveByAlternateKeyAsync<byte[], byte[]?>([255, 0], [], [1]),
            AlternateType.Guid => MoveByAlternateKeyAsync<Guid, Guid?>(System.Guid.AllBitsSet, System.Guid.Empty, new Guid("12345678-9abc-def0-1234-56789abcdef0")),
            _ => MoveByAlternateKeyAsync<Grade, Grade?>(
                Grade.Lowest, Grade.Middle, Grade.Highest, e => e.HasConversion<string>().HasMaxLength(10))
        };

    // The first holder has cards 1, 2 and 3, the third has card 4
    private async Task MoveByAlternateKeyAsync<TKey, TForeign>(
        TKey first,
        TKey second,
        TKey third,
        Action<PropertyBuilder<TKey>>? configureKey = null)
        where TKey : notnull
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Holder<TKey, TForeign>>().ToTable("Holder").HasAlternateKey(e => e.Key);
                b.Entity<Holder<TKey, TForeign>>().Property(e => e.Id).ValueGeneratedNever();
                var key = b.Entity<Holder<TKey, TForeign>>().Property(e => e.Key);
                key.ValueGeneratedNever();
                configureKey?.Invoke(key);
                b.Entity<Card<TKey, TForeign>>().ToTable("Card").Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Card<TKey, TForeign>>().HasOne(e => e.Holder).WithMany(e => e.Cards)
                    .HasForeignKey(e => e.HolderKey).HasPrincipalKey(e => e.Key)
                    .IsRequired(false).OnDelete(DeleteBehavior.ClientSetNull);
            },
            async c =>
            {
                c.Add(
                    new Holder<TKey, TForeign>
                    {
                        Id = 1,
                        Key = first,
                        Cards = { new() { Id = 1 }, new() { Id = 2 }, new() { Id = 3 } }
                    });
                c.Add(new Holder<TKey, TForeign> { Id = 2, Key = second });
                c.Add(new Holder<TKey, TForeign> { Id = 3, Key = third, Cards = { new() { Id = 4 } } });
                await c.SaveChangesAsync();
            },
            ConfigureProviderWarnings);

        using (var context = factory.CreateDbContext())
        {
            var holders = await context.Set<Holder<TKey, TForeign>>().Include(e => e.Cards).OrderBy(e => e.Id).ToListAsync();
            var (one, two, three) = (holders[0], holders[1], holders[2]);
            var cards = holders.SelectMany(e => e.Cards).OrderBy(e => e.Id).ToList();

            cards[0].Holder = two;
            context.Entry(cards[1]).Property("HolderKey").CurrentValue = second;
            cards[2].HolderKey = default!;
            context.Remove(three);

            await SaveAndVerifyAsync(context);
            Assert.Equal([1, 2], two.Cards.Select(e => e.Id).Order());
            Assert.Empty(one.Cards);
            Assert.Null(cards[3].Holder);
        }

        using (var context = factory.CreateDbContext())
        {
            var holders = await context.Set<Holder<TKey, TForeign>>().Include(e => e.Cards).OrderBy(e => e.Id).ToListAsync();
            Assert.Equal([1, 2], holders.Select(e => e.Id));
            Assert.Equal([1, 2], holders[1].Cards.Select(e => e.Id).Order());
            AssertRows(
                ["3", "4"],
                (await context.Set<Card<TKey, TForeign>>().Where(e => e.HolderKey == null).OrderBy(e => e.Id).ToListAsync())
                .Select(e => e.Id.ToString(CultureInfo.InvariantCulture)).ToList());
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task Move_null_and_delete_with_bool_key(bool required)
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Side>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Coin>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Coin>().HasOne(e => e.Side).WithMany(e => e.Coins).HasForeignKey(e => e.SideId).IsRequired(required);
            },
            async c =>
            {
                c.Add(new Side { Id = false, Coins = { new Coin { Id = 1 }, new Coin { Id = 2 }, new Coin { Id = 3 } } });
                c.Add(new Side { Id = true, Coins = { new Coin { Id = 4 } } });
                await c.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            var sides = await context.Set<Side>().Include(e => e.Coins).OrderBy(e => e.Id).ToListAsync();
            var (tails, heads) = (sides[0], sides[1]);
            var coins = sides.SelectMany(e => e.Coins).OrderBy(e => e.Id).ToList();

            coins[0].SideId = true;
            coins[1].Side = heads;
            coins[2].Side = null;
            coins[3].Side = tails;

            await SaveAndVerifyAsync(context);
            AssertRows(
                required ? ["1|True", "2|True", "4|False"] : ["1|True", "2|True", "3|null", "4|False"],
                await ReadCoinsAsync(factory));

            // Deleting the side with the default value of the type
            context.Remove(tails);
            await SaveAndVerifyAsync(context);
            AssertRows(
                required ? ["1|True", "2|True"] : ["1|True", "2|True", "3|null", "4|null"],
                await ReadCoinsAsync(factory));
        }
    }

    // Read as CLR values, since providers don't store bool the same way
    private static async Task<List<string>> ReadCoinsAsync(ContextFactory<DbContext> factory)
    {
        using var context = factory.CreateDbContext();

        return (await context.Set<Coin>().OrderBy(e => e.Id).ToListAsync())
            .Select(e => $"{e.Id}|{Format(e.SideId)}").ToList();
    }

    protected class Owner
    {
        public string Id { get; set; } = null!;
        public List<Pet> Pets { get; set; } = [];
    }

    protected class Pet
    {
        public int Id { get; set; }
        public string? OwnerId { get; set; }
        public Owner? Owner { get; set; }
    }

    protected class Depot
    {
        public int Area { get; set; }
        public int Id { get; set; }
        public string? Code { get; set; }
        public List<Crate> Crates { get; set; } = [];
    }

    protected class Crate
    {
        public int Id { get; set; }
        public int Area { get; set; }
        public int DepotId { get; set; }
        public Depot? Depot { get; set; }
    }

    protected class Club
    {
        public int Id { get; set; }
        public Guid Code { get; set; }
        public string? Name { get; set; }
        public List<Member> Members { get; set; } = [];
    }

    protected class Member
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public Guid? ClubCode { get; set; }
        public Club? Club { get; set; }
    }

    protected class Holder<TKey, TForeign>
    {
        public int Id { get; set; }
        public TKey Key { get; set; } = default!;
        public List<Card<TKey, TForeign>> Cards { get; set; } = [];
    }

    protected class Card<TKey, TForeign>
    {
        public int Id { get; set; }
        public TForeign HolderKey { get; set; } = default!;
        public Holder<TKey, TForeign>? Holder { get; set; }
    }

    protected class Side
    {
        public bool Id { get; set; }
        public List<Coin> Coins { get; set; } = [];
    }

    protected class Coin
    {
        public int Id { get; set; }
        public bool? SideId { get; set; }
        public Side? Side { get; set; }
    }
}
