// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Moves, nulls and deletes dependents whose foreign keys have less usual types and values.
/// </summary>
public abstract class KeyTypeRelationshipUpdatesTestBase(NonSharedFixture fixture) : RelationshipUpdatesTestBase(fixture)
{
    protected override string NonSharedStoreName
        => "KeyTypeRelationshipUpdates";

    /// <summary>
    ///     A collation that ignores case, or <see langword="null" /> if the database already does.
    /// </summary>
    protected virtual string? CaseInsensitiveCollation
        => null;

    /// <summary>
    ///     A part of the message of the database when a command breaks a foreign key constraint.
    /// </summary>
    protected virtual string ForeignKeyViolation
        => "conflicted with the REFERENCE constraint";

    /// <summary>
    ///     For the warnings that a provider turns into errors in tests, but that don't matter here.
    /// </summary>
    protected virtual void ConfigureProviderWarnings(DbContextOptionsBuilder builder)
    {
    }

    public enum ByteColor : byte
    {
        Black = 0,
        Red = 1,
        White = byte.MaxValue
    }

    public enum LongColor : long
    {
        Low = long.MinValue,
        None = 0,
        High = long.MaxValue
    }

    public enum SignedColor : sbyte
    {
        Low = sbyte.MinValue,
        None = 0,
        High = sbyte.MaxValue
    }

    [Theory,
     InlineData(typeof(char)),
     InlineData(typeof(sbyte)),
     InlineData(typeof(byte)),
     InlineData(typeof(short)),
     InlineData(typeof(ushort)),
     InlineData(typeof(uint)),
     InlineData(typeof(long)),
     InlineData(typeof(ulong)),
     InlineData(typeof(decimal)),
     InlineData(typeof(float)),
     InlineData(typeof(double)),
     InlineData(typeof(DateTime)),
     InlineData(typeof(DateTimeOffset)),
     InlineData(typeof(DateOnly)),
     InlineData(typeof(TimeOnly)),
     InlineData(typeof(TimeSpan)),
     InlineData(typeof(Guid)),
     InlineData(typeof(string)),
     InlineData(typeof(byte[]))]
    public virtual Task Move_null_and_delete_with_foreign_key_type(Type type)
    {
        if (type == typeof(char))
        {
            return MoveNullAndDeleteAsync<char, char?>('a', '\'', 'é');
        }

        if (type == typeof(sbyte))
        {
            return MoveNullAndDeleteAsync<sbyte, sbyte?>(0, sbyte.MinValue, sbyte.MaxValue);
        }

        if (type == typeof(byte))
        {
            return MoveNullAndDeleteAsync<byte, byte?>(0, 1, byte.MaxValue);
        }

        if (type == typeof(short))
        {
            return MoveNullAndDeleteAsync<short, short?>(0, short.MinValue, short.MaxValue);
        }

        if (type == typeof(ushort))
        {
            return MoveNullAndDeleteAsync<ushort, ushort?>(0, 1, ushort.MaxValue);
        }

        if (type == typeof(uint))
        {
            return MoveNullAndDeleteAsync<uint, uint?>(0, 1, uint.MaxValue);
        }

        if (type == typeof(long))
        {
            return MoveNullAndDeleteAsync<long, long?>(0, long.MinValue, long.MaxValue);
        }

        if (type == typeof(ulong))
        {
            return MoveNullAndDeleteAsync<ulong, ulong?>(0, 1, ulong.MaxValue);
        }

        if (type == typeof(decimal))
        {
            return MoveNullAndDeleteAsync<decimal, decimal?>(
                0m, -999999999999.999999m, 999999999999.999999m, e => e.HasPrecision(28, 6));
        }

        if (type == typeof(float))
        {
            return MoveNullAndDeleteAsync<float, float?>(0, float.MinValue, float.MaxValue);
        }

        if (type == typeof(double))
        {
            return MoveNullAndDeleteAsync<double, double?>(0, double.MinValue, double.MaxValue);
        }

        if (type == typeof(DateTime))
        {
            return MoveNullAndDeleteAsync<DateTime, DateTime?>(
                DateTime.MinValue, new DateTime(2000, 1, 1, 12, 0, 0).AddTicks(1), DateTime.MaxValue);
        }

        if (type == typeof(DateTimeOffset))
        {
            return MoveNullAndDeleteAsync<DateTimeOffset, DateTimeOffset?>(
                DateTimeOffset.MinValue,
                new DateTimeOffset(2000, 1, 1, 12, 0, 0, TimeSpan.FromMinutes(330)),
                DateTimeOffset.MaxValue);
        }

        if (type == typeof(DateOnly))
        {
            return MoveNullAndDeleteAsync<DateOnly, DateOnly?>(DateOnly.MinValue, new DateOnly(2024, 2, 29), DateOnly.MaxValue);
        }

        if (type == typeof(TimeOnly))
        {
            return MoveNullAndDeleteAsync<TimeOnly, TimeOnly?>(
                TimeOnly.MinValue, new TimeOnly(12, 0).Add(TimeSpan.FromTicks(1)), TimeOnly.MaxValue);
        }

        if (type == typeof(TimeSpan))
        {
            return MoveNullAndDeleteAsync<TimeSpan, TimeSpan?>(
                TimeSpan.Zero, TimeSpan.FromTicks(1), TimeSpan.FromDays(1) - TimeSpan.FromTicks(1));
        }

        if (type == typeof(Guid))
        {
            return MoveNullAndDeleteAsync<Guid, Guid?>(Guid.Empty, new Guid("00000000-0000-0000-0000-000000000001"), Guid.AllBitsSet);
        }

        if (type == typeof(string))
        {
            return MoveNullAndDeleteAsync<string, string?>("", "a'b", "ü✓");
        }

        return MoveNullAndDeleteAsync<byte[], byte[]?>([], [1], [255, 0, 7]);
    }

    public enum Converted
    {
        ByteEnumAsString,
        LongEnum,
        SignedEnum,
        StructOverUlong,
        ClassOverString
    }

    [Theory,
     InlineData(Converted.ByteEnumAsString),
     InlineData(Converted.LongEnum),
     InlineData(Converted.SignedEnum),
     InlineData(Converted.StructOverUlong),
     InlineData(Converted.ClassOverString)]
    public virtual Task Move_null_and_delete_with_converted_foreign_key_type(Converted converted)
        => converted switch
        {
            Converted.ByteEnumAsString => MoveNullAndDeleteAsync<ByteColor, ByteColor?>(
                ByteColor.Black, ByteColor.Red, ByteColor.White, e => e.HasConversion<string>().HasMaxLength(10),
                async (context, round) =>
                {
                    // What is stored, as the database sees it
                    AssertRows(
                        round == 1 ? ["1|Red", "2|Red", "3|null", "4|null"] : ["1|Black", "2|null", "3|null", "4|null"],
                        await ReadRowsAsync(context, "Pet", "Id", "OwnerId"));
                    AssertRows(
                        round == 1 ? ["1|Red", "2|Red"] : ["1|Black"],
                        await ReadRowsAsync(context, "Toy", "Id", "OwnerId"));
                }),
            Converted.LongEnum => MoveNullAndDeleteAsync<LongColor, LongColor?>(LongColor.None, LongColor.Low, LongColor.High),
            Converted.SignedEnum => MoveNullAndDeleteAsync<SignedColor, SignedColor?>(
                SignedColor.None, SignedColor.Low, SignedColor.High),
            Converted.StructOverUlong => MoveNullAndDeleteAsync<Serial, Serial?>(
                new Serial(0), new Serial(1), new Serial(ulong.MaxValue),
                e => e.HasConversion(v => unchecked((long)v.Value), v => new Serial(unchecked((ulong)v)))),
            _ => MoveNullAndDeleteAsync<Sku, Sku?>(
                new Sku(""), new Sku("a'b"), new Sku("ü✓"), e => e.HasConversion(v => v.Value, v => new Sku(v)).HasMaxLength(10))
        };

    // Owners after seeding: first has pets 1, 2, 3 and toys 1, 2; third has pet 4 and toy 3
    private async Task MoveNullAndDeleteAsync<TKey, TForeign>(
        TKey first,
        TKey second,
        TKey third,
        Action<PropertyBuilder<TKey>>? configureKey = null,
        Func<DbContext, int, Task>? verifyColumns = null)
        where TKey : notnull
    {
        var factory = await InitializeAsync(
            b =>
            {
                var key = b.Entity<Owner<TKey, TForeign>>().ToTable("Owner").Property(e => e.Id);
                key.ValueGeneratedNever();
                configureKey?.Invoke(key);
                b.Entity<Pet<TKey, TForeign>>().ToTable("Pet").Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Toy<TKey, TForeign>>().ToTable("Toy").Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Pet<TKey, TForeign>>().HasOne(e => e.Owner).WithMany(e => e.Pets).HasForeignKey(e => e.OwnerId)
                    .IsRequired(false);
                b.Entity<Toy<TKey, TForeign>>().HasOne(e => e.Owner).WithMany(e => e.Toys).HasForeignKey(e => e.OwnerId)
                    .IsRequired();
            },
            async c =>
            {
                c.AddRange(
                    new Owner<TKey, TForeign>
                    {
                        Id = first,
                        Pets = { new() { Id = 1 }, new() { Id = 2 }, new() { Id = 3 } },
                        Toys = { new() { Id = 1 }, new() { Id = 2 } }
                    },
                    new Owner<TKey, TForeign> { Id = second },
                    new Owner<TKey, TForeign>
                    {
                        Id = third,
                        Pets = { new() { Id = 4 } },
                        Toys = { new() { Id = 3 } }
                    });
                await c.SaveChangesAsync();
            },
            ConfigureProviderWarnings);

        using (var context = factory.CreateDbContext())
        {
            var owners = await context.Set<Owner<TKey, TForeign>>().Include(e => e.Pets).Include(e => e.Toys).ToListAsync();
            Assert.Equal(3, owners.Count);
            var one = owners.Single(e => e.Pets.Count == 3);
            var two = owners.Single(e => e.Pets.Count == 0);
            var three = owners.Single(e => e.Pets.Count == 1);
            var pets = owners.SelectMany(e => e.Pets).OrderBy(e => e.Id).ToList();
            var toys = owners.SelectMany(e => e.Toys).OrderBy(e => e.Id).ToList();

            pets[0].Owner = two;
            two.Pets.Add(pets[1]);
            pets[2].OwnerId = default!;
            context.Entry(toys[0]).Property(e => e.OwnerId).CurrentValue = second;
            one.Toys.Remove(toys[1]);
            two.Toys.Add(toys[1]);
            context.Remove(three);

            await SaveAndVerifyAsync(context);
            await VerifyOwnersAsync(
                factory, [first, second], [(1, second), (2, second), (3, null), (4, null)], [(1, second), (2, second)]);
            if (verifyColumns != null)
            {
                await verifyColumns(context, 1);
            }

            // Back again, and the second owner goes while it still has one of each
            pets[0].Owner = one;
            toys[0].OwnerId = first;
            context.Remove(two);

            await SaveAndVerifyAsync(context);
            await VerifyOwnersAsync(factory, [first], [(1, first), (2, null), (3, null), (4, null)], [(1, first)]);
            if (verifyColumns != null)
            {
                await verifyColumns(context, 2);
            }
        }

        static async Task VerifyOwnersAsync(
            ContextFactory<DbContext> factory,
            TKey[] owners,
            (int, object?)[] pets,
            (int, object?)[] toys)
        {
            using var context = factory.CreateDbContext();

            var storedOwners = await context.Set<Owner<TKey, TForeign>>().ToListAsync();
            Assert.Equal(owners.Select(e => Exact(e)).Order(), storedOwners.Select(e => Exact(e.Id)).Order());

            var storedPets = await context.Set<Pet<TKey, TForeign>>().OrderBy(e => e.Id).ToListAsync();
            Assert.Equal(pets.Select(e => (e.Item1, Exact(e.Item2))), storedPets.Select(e => (e.Id, Exact(e.OwnerId))));

            var storedToys = await context.Set<Toy<TKey, TForeign>>().OrderBy(e => e.Id).ToListAsync();
            Assert.Equal(toys.Select(e => (e.Item1, Exact(e.Item2))), storedToys.Select(e => (e.Id, Exact(e.OwnerId))));

            // The dependents found by the key are the ones that the rows say
            foreach (var owner in await context.Set<Owner<TKey, TForeign>>().Include(e => e.Pets).Include(e => e.Toys).ToListAsync())
            {
                Assert.Equal(
                    pets.Where(e => Exact(e.Item2) == Exact(owner.Id)).Select(e => e.Item1),
                    owner.Pets.Select(e => e.Id).Order());
                Assert.Equal(
                    toys.Where(e => Exact(e.Item2) == Exact(owner.Id)).Select(e => e.Item1),
                    owner.Toys.Select(e => e.Id).Order());
            }
        }
    }

    private static string Exact(object? value)
        => value switch
        {
            null => "null",
            byte[] bytes => "0x" + Convert.ToHexString(bytes),
            DateTime or DateTimeOffset or DateOnly or TimeOnly => ((IFormattable)value).ToString("O", CultureInfo.InvariantCulture),
            float or double => ((IFormattable)value).ToString("R", CultureInfo.InvariantCulture),
            decimal d => d.ToString("0.############################", CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture)!
        };

    [Theory, InlineData(typeof(int)), InlineData(typeof(string))]
    public virtual Task Insert_move_and_delete_with_nullable_key_property(Type type)
        => type == typeof(int)
            ? MoveWithNullableKeyAsync<int?, int>(1, 2, 0)
            : MoveWithNullableKeyAsync<string?, string>("a", "b", "");

    // The key property can hold null, but the foreign key of the required relationship can't
    private async Task MoveWithNullableKeyAsync<TKey, TForeign>(TForeign first, TForeign second, TForeign added)
        where TForeign : notnull
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Holder<TKey, TForeign>>().ToTable("Holder").Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Badge<TKey, TForeign>>().ToTable("Badge").Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Badge<TKey, TForeign>>().HasOne(e => e.Holder).WithMany(e => e.Badges).HasForeignKey(e => e.HolderId)
                    .IsRequired();
            },
            async c =>
            {
                c.Add(
                    new Holder<TKey, TForeign>
                    {
                        Id = (TKey)(object)first,
                        Badges = { new() { Id = 1 }, new() { Id = 2 }, new() { Id = 3 }, new() { Id = 4 } }
                    });
                c.Add(new Holder<TKey, TForeign> { Id = (TKey)(object)second });
                await c.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            var holders = await context.Set<Holder<TKey, TForeign>>().Include(e => e.Badges).ToListAsync();
            var one = holders.Single(e => e.Badges.Count == 4);
            var two = holders.Single(e => e.Badges.Count == 0);
            var badges = one.Badges.OrderBy(e => e.Id).ToList();

            var three = new Holder<TKey, TForeign> { Id = (TKey)(object)added, Badges = { new() { Id = 5 } } };
            context.Add(three);
            Assert.Equal(added, three.Badges[0].HolderId);

            badges[0].Holder = three;
            two.Badges.Add(badges[1]);
            badges[2].HolderId = added;

            // The first holder still has badge 4, which goes with it
            context.Remove(one);

            await SaveAndVerifyAsync(context);
            AssertRows(
                [$"1|{Format(added)}", $"2|{Format(second)}", $"3|{Format(added)}", $"5|{Format(added)}"],
                await ReadRowsAsync(context, "Badge", "Id", "HolderId"));

            two.Badges.Clear();
            await SaveAndVerifyAsync(context);
            AssertRows(
                [$"1|{Format(added)}", $"3|{Format(added)}", $"5|{Format(added)}"],
                await ReadRowsAsync(context, "Badge", "Id", "HolderId"));
        }
    }

    public enum SentinelChange
    {
        Reference,
        Collection,
        ForeignKey,
        AddedWithReference
    }

    // -1 is the configured sentinel of a nullable foreign key; 0 is the value that a plain required one has when not set
    [Theory,
     InlineData(SentinelChange.Reference, -1),
     InlineData(SentinelChange.Collection, -1),
     InlineData(SentinelChange.ForeignKey, -1),
     InlineData(SentinelChange.AddedWithReference, -1),
     InlineData(SentinelChange.Reference, 0),
     InlineData(SentinelChange.Collection, 0),
     InlineData(SentinelChange.ForeignKey, 0),
     InlineData(SentinelChange.AddedWithReference, 0)]
    public virtual Task Move_to_and_from_principal_whose_key_is_a_special_value(SentinelChange change, int special)
        => special == 0
            ? MoveToSpecialAsync<Rivet>(change, special, b => { })
            : MoveToSpecialAsync<Part>(change, special, b => b.Property(e => e.BinId).HasSentinel(-1));

    private async Task MoveToSpecialAsync<TPart>(SentinelChange change, int special, Action<EntityTypeBuilder<TPart>> configure)
        where TPart : class, IPart<TPart>, new()
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Bin<TPart>>().ToTable("Bin").Property(e => e.Id).ValueGeneratedNever();
                b.Entity<TPart>().ToTable("Part").Property(e => e.Id).ValueGeneratedNever();
                configure(b.Entity<TPart>());
                b.Entity<TPart>().HasOne(e => e.Bin).WithMany(e => e.Parts).HasForeignKey("BinId");
            },
            async c =>
            {
                c.Add(new Bin<TPart> { Id = special });
                c.Add(new Bin<TPart> { Id = 5, Parts = { new TPart { Id = 1 }, new TPart { Id = 2 } } });
                await c.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            var bins = await context.Set<Bin<TPart>>().Include(e => e.Parts).ToListAsync();
            var other = bins.Single(e => e.Id == 5);
            var target = bins.Single(e => e.Id == special);
            var part = other.Parts.Single(e => e.Id == 1);

            switch (change)
            {
                case SentinelChange.Reference:
                    part.Bin = target;
                    break;
                case SentinelChange.Collection:
                    target.Parts.Add(part);
                    break;
                case SentinelChange.ForeignKey:
                    context.Entry(part).Property("BinId").CurrentValue = special;
                    break;
                default:
                    part = new TPart { Id = 3, Bin = target };
                    context.Add(part);
                    break;
            }

            await SaveAndVerifyAsync(context);
            Assert.Equal(special, context.Entry(part).Property("BinId").CurrentValue);
            Assert.Same(target, part.Bin);
            AssertRows(
                change == SentinelChange.AddedWithReference
                    ? ["1|5", "2|5", $"3|{special}"]
                    : [$"1|{special}", "2|5"],
                await ReadRowsAsync(context, "Part", "Id", "BinId"));

            // And away again, then the bin with the special key is deleted with nothing in it
            part.Bin = other;
            await SaveAndVerifyAsync(context);
            Assert.Equal(5, context.Entry(part).Property("BinId").CurrentValue);
            context.Remove(target);
            await SaveAndVerifyAsync(context);
            AssertRows(["5"], await ReadRowsAsync(context, "Bin", "Id"));
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public virtual async Task Foreign_key_set_to_an_equal_value_in_another_instance(bool useEntry)
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Blob>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Chunk>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Money>().Property(e => e.Id).ValueGeneratedNever().HasPrecision(18, 4);
                b.Entity<Coin>().Property(e => e.Id).ValueGeneratedNever();
            },
            async c =>
            {
                c.Add(new Blob { Id = [1, 2], Chunks = { new Chunk { Id = 1 } } });
                c.Add(new Blob { Id = [3, 4] });
                c.Add(new Money { Id = 1.5m, Coins = { new Coin { Id = 1 } } });
                await c.SaveChangesAsync();
            },
            ConfigureProviderWarnings);

        using (var context = factory.CreateDbContext())
        {
            var blobs = await context.Set<Blob>().Include(e => e.Chunks).ToListAsync();
            var from = blobs.Single(e => e.Id[0] == 1);
            var to = blobs.Single(e => e.Id[0] == 3);
            var chunk = from.Chunks.Single();
            var money = await context.Set<Money>().Include(e => e.Coins).SingleAsync();
            var coin = money.Coins.Single();

            void SetBlob(byte[] value)
            {
                if (useEntry)
                {
                    context.Entry(chunk).Property(e => e.BlobId).CurrentValue = value;
                }
                else
                {
                    chunk.BlobId = value;
                }
            }

            // The same values as before, written another way
            SetBlob([1, 2]);
            if (useEntry)
            {
                context.Entry(coin).Property(e => e.MoneyId).CurrentValue = 1.5000m;
            }
            else
            {
                coin.MoneyId = 1.5000m;
            }

            Assert.Equal(0, await context.SaveChangesAsync());
            Assert.Same(from, chunk.Blob);
            Assert.Same(money, coin.Money);
            Assert.Equal([chunk], from.Chunks);

            // A new instance with the key of the other principal
            SetBlob([3, 4]);
            await SaveAndVerifyAsync(context);
            Assert.Same(to, chunk.Blob);
            Assert.Empty(from.Chunks);
            AssertRows(["1|0304"], await ReadRowsAsync(context, "Chunk", "Id", "BlobId"));

            // And back with yet another instance
            SetBlob([1, 2]);
            await SaveAndVerifyAsync(context);
            Assert.Same(from, chunk.Blob);
            Assert.Equal([chunk], from.Chunks);
            Assert.Empty(to.Chunks);
            AssertRows(["1|0102"], await ReadRowsAsync(context, "Chunk", "Id", "BlobId"));
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task Foreign_key_set_to_the_same_instant_with_another_offset(bool useEntry)
    {
        var first = new DateTimeOffset(2000, 6, 1, 10, 0, 0, TimeSpan.Zero);
        var other = first.ToOffset(TimeSpan.FromHours(2));
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Moment>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Note>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Note>().HasOne(e => e.Moment).WithMany(e => e.Notes).HasForeignKey(e => e.MomentId)
                    .IsConstrained(false);
            },
            async c =>
            {
                c.Add(new Moment { Id = first, Notes = { new Note { Id = 1 } } });
                await c.SaveChangesAsync();
            });

        bool trackedHasMoment;
        using (var context = factory.CreateDbContext())
        {
            var moment = await context.Set<Moment>().Include(e => e.Notes).SingleAsync();
            var note = moment.Notes.Single();
            if (useEntry)
            {
                context.Entry(note).Property(e => e.MomentId).CurrentValue = other;
            }
            else
            {
                note.MomentId = other;
            }

            // Another offset is a change that must be saved
            Assert.Equal(1, await context.SaveChangesAsync());
            Assert.Equal(EntityState.Unchanged, context.Entry(note).State);
            Assert.Equal(TimeSpan.FromHours(2), context.Entry(note).Property(e => e.MomentId).OriginalValue!.Value.Offset);
            Assert.Equal(0, await context.SaveChangesAsync());
            trackedHasMoment = note.Moment != null;
        }

        using (var context = factory.CreateDbContext())
        {
            var note = await context.Set<Note>().Include(e => e.Moment).SingleAsync();
            Assert.Equal(TimeSpan.FromHours(2), note.MomentId!.Value.Offset);

            // Whatever the offset means for the relationship, the context that saved and a new query agree
            Assert.True(
                trackedHasMoment == (note.Moment != null),
                $"After saving, the note has a moment: {trackedHasMoment}; a query finds one: {note.Moment != null}.");
        }
    }

    public enum CaseKey
    {
        String,
        Wrapped,
        WrappedWithProviderComparer
    }

    [Theory,
     InlineData(CaseKey.String, DeleteBehavior.Cascade, false),
     InlineData(CaseKey.String, DeleteBehavior.ClientCascade, false),
     InlineData(CaseKey.String, DeleteBehavior.ClientSetNull, false),
     InlineData(CaseKey.String, DeleteBehavior.Cascade, true),
     InlineData(CaseKey.String, DeleteBehavior.ClientCascade, true),
     InlineData(CaseKey.String, DeleteBehavior.ClientSetNull, true),
     InlineData(CaseKey.Wrapped, DeleteBehavior.Cascade, false),
     InlineData(CaseKey.Wrapped, DeleteBehavior.ClientCascade, false),
     InlineData(CaseKey.Wrapped, DeleteBehavior.ClientSetNull, false),
     InlineData(CaseKey.Wrapped, DeleteBehavior.Cascade, true),
     InlineData(CaseKey.Wrapped, DeleteBehavior.ClientCascade, true),
     InlineData(CaseKey.Wrapped, DeleteBehavior.ClientSetNull, true),
     InlineData(CaseKey.WrappedWithProviderComparer, DeleteBehavior.Cascade, false),
     InlineData(CaseKey.WrappedWithProviderComparer, DeleteBehavior.ClientCascade, false),
     InlineData(CaseKey.WrappedWithProviderComparer, DeleteBehavior.ClientSetNull, false),
     InlineData(CaseKey.WrappedWithProviderComparer, DeleteBehavior.Cascade, true),
     InlineData(CaseKey.WrappedWithProviderComparer, DeleteBehavior.ClientCascade, true),
     InlineData(CaseKey.WrappedWithProviderComparer, DeleteBehavior.ClientSetNull, true)]
    public virtual Task Move_and_delete_with_key_that_ignores_case(CaseKey kind, DeleteBehavior behavior, bool byNavigation)
    {
        var text = new ValueComparer<string>(
            (l, r) => string.Equals(l, r, StringComparison.OrdinalIgnoreCase),
            v => StringComparer.OrdinalIgnoreCase.GetHashCode(v),
            v => v);
        var wrapped = new ValueComparer<CodeName>(
            (l, r) => string.Equals(l!.Value, r!.Value, StringComparison.OrdinalIgnoreCase),
            v => StringComparer.OrdinalIgnoreCase.GetHashCode(v.Value),
            v => new CodeName(v.Value));

        return kind == CaseKey.String
            ? MoveAndDeleteIgnoringCaseAsync<string>(
                kind, behavior, byNavigation, v => v, v => v, p => p.Metadata.SetValueComparer(text))
            : MoveAndDeleteIgnoringCaseAsync<CodeName>(
                kind,
                behavior,
                byNavigation,
                v => new CodeName(v),
                v => v.Value,
                p => p.HasConversion(
                    v => v.Value, v => new CodeName(v), wrapped, kind == CaseKey.WrappedWithProviderComparer ? text : null));
    }

    private async Task MoveAndDeleteIgnoringCaseAsync<TKey>(
        CaseKey kind,
        DeleteBehavior behavior,
        bool byNavigation,
        Func<string, TKey> create,
        Func<TKey, string> read,
        Action<PropertyBuilder<TKey>> configureKey)
        where TKey : class
    {
        var collation = CaseInsensitiveCollation;
        var factory = await InitializeAsync(
            b =>
            {
                var key = b.Entity<Label<TKey>>().ToTable("Label").Property(e => e.Id);
                configureKey(key);
                key.HasMaxLength(20).ValueGeneratedNever();
                var foreignKey = b.Entity<Tag<TKey>>().ToTable("Tag").Property(e => e.LabelId);
                configureKey(foreignKey!);
                foreignKey.HasMaxLength(20);
                if (collation != null)
                {
                    key.UseCollation(collation);
                    foreignKey.UseCollation(collation);
                }

                b.Entity<Tag<TKey>>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Tag<TKey>>().HasOne(e => e.Label).WithMany(e => e.Tags).HasForeignKey(e => e.LabelId)
                    .IsRequired(false).OnDelete(behavior);
            },
            async c =>
            {
                c.Add(new Label<TKey> { Id = create("Alpha") });
                c.Add(new Label<TKey> { Id = create("Beta") });
                c.Add(new Tag<TKey> { Id = 1, LabelId = create("ALPHA") });
                c.Add(new Tag<TKey> { Id = 2, LabelId = create("alpha") });
                await c.SaveChangesAsync();
            });

        Func<Task> test = () => MoveAndDeleteIgnoringCaseTest(factory, behavior, byNavigation, create, read);

        // The mark is put here, so that it doesn't cover the seeding
        await (kind == CaseKey.Wrapped
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#626",
                "Moving a tag and deleting its old label failed: "
                + (behavior == DeleteBehavior.Cascade ? "the tag to update was not there." : "a foreign key was violated."),
                test)
            : test());
    }

    private async Task MoveAndDeleteIgnoringCaseTest<TKey>(
        ContextFactory<DbContext> factory,
        DeleteBehavior behavior,
        bool byNavigation,
        Func<string, TKey> create,
        Func<TKey, string> read)
        where TKey : class
    {
        using (var context = factory.CreateDbContext())
        {
            var labels = await context.Set<Label<TKey>>().Include(e => e.Tags).ToListAsync();
            var alpha = labels.Single(e => read(e.Id) == "Alpha");
            var beta = labels.Single(e => read(e.Id) == "Beta");
            var tags = alpha.Tags.OrderBy(e => e.Id).ToList();
            Assert.Equal(2, tags.Count);

            if (byNavigation)
            {
                tags[0].Label = beta;
            }
            else
            {
                tags[0].LabelId = create("bETA");
            }

            context.ChangeTracker.DetectChanges();
            Assert.Same(beta, tags[0].Label);
            Assert.Equal([tags[0]], beta.Tags);
            Assert.Equal([tags[1]], alpha.Tags);

            context.Remove(alpha);

            var exception = await Record.ExceptionAsync(() => context.SaveChangesAsync());
            Assert.True(exception == null, $"Moving a tag and deleting its old label failed: {Reason(exception)}");

            await VerifySavedAsync(context);
            Assert.Equal(
                behavior == DeleteBehavior.ClientSetNull ? EntityState.Unchanged : EntityState.Detached,
                context.Entry(tags[1]).State);
        }

        using (var context = factory.CreateDbContext())
        {
            var beta = await context.Set<Label<TKey>>().Include(e => e.Tags).SingleAsync();
            Assert.Equal("Beta", read(beta.Id));
            Assert.Equal(1, beta.Tags.Single().Id);

            // The navigation gives the principal's spelling; a value that was set is stored as set
            var moved = byNavigation ? "1|Beta" : "1|bETA";
            AssertRows(
                behavior == DeleteBehavior.ClientSetNull ? [moved, "2|null"] : [moved],
                await ReadRowsAsync(context, "Tag", "Id", "LabelId"));
        }
    }

    private string Reason(Exception? exception)
        => exception switch
        {
            null => "",
            DbUpdateConcurrencyException => "the tag to update was not there.",
            DbUpdateException { InnerException: { } inner } when inner.Message.Contains(ForeignKeyViolation, StringComparison.Ordinal)
                => "a foreign key was violated.",
            _ => exception.ToString()
        };

    public readonly record struct Serial(ulong Value) : IComparable<Serial>
    {
        public int CompareTo(Serial other)
            => Value.CompareTo(other.Value);

        public override string ToString()
            => Value.ToString(CultureInfo.InvariantCulture);
    }

    public sealed record Sku(string Value) : IComparable<Sku>
    {
        public int CompareTo(Sku? other)
            => string.CompareOrdinal(Value, other?.Value);

        public override string ToString()
            => Value;
    }

    public sealed class CodeName(string value) : IComparable<CodeName>
    {
        public string Value { get; } = value;

        public int CompareTo(CodeName? other)
            => string.Compare(Value, other?.Value, StringComparison.OrdinalIgnoreCase);
    }

    protected class Owner<TKey, TForeign>
    {
        public TKey Id { get; set; } = default!;
        public List<Pet<TKey, TForeign>> Pets { get; set; } = [];
        public List<Toy<TKey, TForeign>> Toys { get; set; } = [];
    }

    protected class Pet<TKey, TForeign>
    {
        public int Id { get; set; }
        public TForeign OwnerId { get; set; } = default!;
        public Owner<TKey, TForeign>? Owner { get; set; }
    }

    protected class Toy<TKey, TForeign>
    {
        public int Id { get; set; }
        public TKey OwnerId { get; set; } = default!;
        public Owner<TKey, TForeign>? Owner { get; set; }
    }

    protected class Holder<TKey, TForeign>
    {
        public TKey Id { get; set; } = default!;
        public List<Badge<TKey, TForeign>> Badges { get; set; } = [];
    }

    protected class Badge<TKey, TForeign>
    {
        public int Id { get; set; }
        public TForeign HolderId { get; set; } = default!;
        public Holder<TKey, TForeign>? Holder { get; set; }
    }

    protected class Bin<TPart>
        where TPart : class
    {
        public int Id { get; set; }
        public List<TPart> Parts { get; set; } = [];
    }

    protected interface IPart<TPart>
        where TPart : class
    {
        int Id { get; set; }
        Bin<TPart>? Bin { get; set; }
    }

    protected class Part : IPart<Part>
    {
        public int Id { get; set; }
        public int? BinId { get; set; }
        public Bin<Part>? Bin { get; set; }
    }

    protected class Rivet : IPart<Rivet>
    {
        public int Id { get; set; }
        public int BinId { get; set; }
        public Bin<Rivet>? Bin { get; set; }
    }

    protected class Blob
    {
        public byte[] Id { get; set; } = null!;
        public List<Chunk> Chunks { get; set; } = [];
    }

    protected class Chunk
    {
        public int Id { get; set; }
        public byte[]? BlobId { get; set; }
        public Blob? Blob { get; set; }
    }

    protected class Moment
    {
        public DateTimeOffset Id { get; set; }
        public List<Note> Notes { get; set; } = [];
    }

    protected class Note
    {
        public int Id { get; set; }
        public DateTimeOffset? MomentId { get; set; }
        public Moment? Moment { get; set; }
    }

    protected class Money
    {
        public decimal Id { get; set; }
        public List<Coin> Coins { get; set; } = [];
    }

    protected class Coin
    {
        public int Id { get; set; }
        public decimal? MoneyId { get; set; }
        public Money? Money { get; set; }
    }

    protected class Label<TKey>
    {
        public TKey Id { get; set; } = default!;
        public List<Tag<TKey>> Tags { get; set; } = [];
    }

    protected class Tag<TKey>
    {
        public int Id { get; set; }
        public TKey? LabelId { get; set; }
        public Label<TKey>? Label { get; set; }
    }
}
