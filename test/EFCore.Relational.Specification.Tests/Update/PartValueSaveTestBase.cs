// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// ReSharper disable MethodHasAsyncOverload

using System.ComponentModel.DataAnnotations.Schema;

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Generated values, converters, tokens and triggers for the parts of an entity.
/// </summary>
public abstract class PartValueSaveTestBase(NonSharedFixture fixture) : SavingTestBase(fixture)
{
    public static IEnumerable<object[]> PartData
        => from mapping in new[] { PartMapping.OwnedSameTable, PartMapping.OwnedOwnTable, PartMapping.Complex }
           from async in new[] { false, true }
           select new object[] { mapping, async };

    [Theory, MemberData(nameof(PartData))]
    public virtual async Task Database_values_inside_a_part_are_read_back(PartMapping mapping, bool async)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Box>(
                e =>
                {
                    e.ToTable("Boxes");
                    switch (mapping)
                    {
                        case PartMapping.OwnedSameTable:
                        case PartMapping.OwnedOwnTable:
                            e.Ignore(x => x.Measure);
                            e.OwnsOne(
                                x => x.Part, p =>
                                {
                                    if (mapping == PartMapping.OwnedOwnTable)
                                    {
                                        p.ToTable("Parts");
                                    }

                                    p.Property(x => x.Level).HasColumnName("Level").HasDefaultValue(5);
                                    p.Property(x => x.Doubled).HasColumnName("Doubled")
                                        .HasComputedColumnSql("Level * 2", stored: true);
                                });
                            break;
                        default:
                            e.Ignore(x => x.Part);
                            e.ComplexProperty(
                                x => x.Measure, p =>
                                {
                                    p.Property(x => x.Level).HasColumnName("Level").HasDefaultValue(5);
                                    p.Property(x => x.Doubled).HasColumnName("Doubled")
                                        .HasComputedColumnSql("Level * 2", stored: true);
                                });
                            break;
                    }
                }));

        using var context = factory.CreateDbContext();
        var unset = new Box { Name = "unset" };
        var set = new Box { Name = "set" };
        SetPart(unset, mapping, new BoxPart { Label = "a" });
        SetPart(set, mapping, new BoxPart { Label = "b", Level = 9 });
        context.AddRange(unset, set);
        await SaveAsync(context, async);

        await AssertPartsAsync("set b 9 18", "unset a 5 10");

        // Only a member of the part changes, and the computed value follows
        GetPart(unset, mapping).Level = 11;
        GetPart(set, mapping).Label = "c";
        await SaveAsync(context, async);
        await AssertPartsAsync("set c 9 18", "unset a 11 22");

        // Another instance takes the place of the part
        SetPart(unset, mapping, new BoxPart { Label = "d", Level = 2 });
        await SaveAsync(context, async);
        await AssertPartsAsync("set c 9 18", "unset d 2 4");

        async Task AssertPartsAsync(params string[] expected)
        {
            Assert.Equal(
                expected,
                new[] { set, unset }.Select(b => Describe(b, mapping)));

            using var other = factory.CreateDbContext();
            var boxes = await other.Set<Box>().OrderBy(b => b.Name).ToListAsync();
            Assert.Equal(expected, boxes.Select(b => Describe(b, mapping)));
            await AssertTrackedAsStoredAsync(context, expectedEntries: mapping == PartMapping.Complex ? 2 : 4);
        }
    }

    private static void SetPart(Box box, PartMapping mapping, BoxPart part)
    {
        if (mapping == PartMapping.Complex)
        {
            box.Measure = new Measure { Label = part.Label, Level = part.Level };
        }
        else
        {
            box.Part = part;
        }
    }

    private static IMeasured GetPart(Box box, PartMapping mapping)
        => mapping == PartMapping.Complex ? box.Measure : box.Part!;

    private static string Describe(Box box, PartMapping mapping)
    {
        var part = GetPart(box, mapping);
        return $"{box.Name} {part.Label} {part.Level} {part.Doubled}";
    }

    [Theory]
    [InlineData(JsonMapping.Owned)]
    [InlineData(JsonMapping.Complex)]
    [InlineData(JsonMapping.OwnedCollection)]
    [InlineData(JsonMapping.ComplexCollection)]
    public virtual async Task Converted_values_in_JSON_are_saved_and_changed_one_at_a_time(JsonMapping mapping)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Holder>(
                e =>
                {
                    e.ToTable("Holders");
                    switch (mapping)
                    {
                        case JsonMapping.Owned:
                            e.Ignore(h => h.Values);
                            e.OwnsOne(
                                h => h.Value, p =>
                                {
                                    p.ToJson();
                                    p.Property(v => v.Flag).HasConversion(v => v ? "Y" : "N", v => v == "Y");
                                    p.Property(v => v.Shade).HasConversion<string>();
                                    p.Property(v => v.Big).HasConversion<string>();
                                    p.Property(v => v.When).HasConversion(v => v.Ticks, v => new DateTime(v));
                                    p.Property(v => v.Letter).HasConversion<int>();
                                    p.Property(v => v.Maybe).HasConversion(v => "#" + v, v => int.Parse(v.Substring(1)));
                                });
                            break;
                        case JsonMapping.OwnedCollection:
                            e.Ignore(h => h.Value);
                            e.OwnsMany(
                                h => h.Values, p =>
                                {
                                    p.ToJson();
                                    p.Property(v => v.Flag).HasConversion(v => v ? "Y" : "N", v => v == "Y");
                                    p.Property(v => v.Shade).HasConversion<string>();
                                    p.Property(v => v.Big).HasConversion<string>();
                                    p.Property(v => v.When).HasConversion(v => v.Ticks, v => new DateTime(v));
                                    p.Property(v => v.Letter).HasConversion<int>();
                                    p.Property(v => v.Maybe).HasConversion(v => "#" + v, v => int.Parse(v.Substring(1)));
                                });
                            break;
                        case JsonMapping.Complex:
                            e.Ignore(h => h.Values);
                            e.ComplexProperty(
                                h => h.Value, p =>
                                {
                                    p.ToJson();
                                    p.Property(v => v.Flag).HasConversion(v => v ? "Y" : "N", v => v == "Y");
                                    p.Property(v => v.Shade).HasConversion<string>();
                                    p.Property(v => v.Big).HasConversion<string>();
                                    p.Property(v => v.When).HasConversion(v => v.Ticks, v => new DateTime(v));
                                    p.Property(v => v.Letter).HasConversion<int>();
                                    p.Property(v => v.Maybe).HasConversion(v => "#" + v, v => int.Parse(v.Substring(1)));
                                });
                            break;
                        default:
                            e.Ignore(h => h.Value);
                            e.ComplexCollection(
                                h => h.Values, p =>
                                {
                                    p.ToJson();
                                    p.Property(v => v.Flag).HasConversion(v => v ? "Y" : "N", v => v == "Y");
                                    p.Property(v => v.Shade).HasConversion<string>();
                                    p.Property(v => v.Big).HasConversion<string>();
                                    p.Property(v => v.When).HasConversion(v => v.Ticks, v => new DateTime(v));
                                    p.Property(v => v.Letter).HasConversion<int>();
                                    p.Property(v => v.Maybe).HasConversion(v => "#" + v, v => int.Parse(v.Substring(1)));
                                });
                            break;
                    }
                }));

        var isCollection = mapping is JsonMapping.OwnedCollection or JsonMapping.ComplexCollection;
        var column = isCollection ? "Values" : "Value";

        using var context = factory.CreateDbContext();
        var holder = new Holder { Id = 1 };
        var value = new Converted
        {
            Flag = true, Shade = Shade.Dark, Big = ulong.MaxValue, When = DateTime.MaxValue, Letter = '"', Maybe = int.MinValue
        };
        if (isCollection)
        {
            holder.Values = [value];
        }
        else
        {
            holder.Value = value;
        }

        context.Add(holder);
        context.SaveChanges();
        await AssertValueAsync();

        // One member at a time, which updates only a part of the document
        foreach (var change in new Action<Converted>[]
                 {
                     v => v.Flag = false,
                     v => v.Shade = Shade.None,
                     v => v.Big = 0,
                     v => v.When = DateTime.MinValue,
                     v => v.Letter = 'é',
                     v => v.Maybe = null,
                     v => v.Maybe = 0
                 })
        {
            value = isCollection ? holder.Values![0] : holder.Value!;
            change(value);
            Assert.Equal(1, context.SaveChanges());
            await AssertValueAsync();
        }

        async Task AssertValueAsync()
        {
            var expected = Text(isCollection ? holder.Values![0] : holder.Value!);
            using var other = factory.CreateDbContext();
            var stored = await other.Set<Holder>().SingleAsync();
            Assert.Equal(expected, Text(isCollection ? stored.Values![0] : stored.Value!));

            // The document has the values of the store
            var json = await other.Database
                .SqlQueryRaw<string>($"SELECT CAST(\"{column}\" AS nvarchar(4000)) AS \"Value\" FROM \"Holders\"").SingleAsync();
            var tracked = isCollection ? holder.Values![0] : holder.Value!;
            Assert.Contains($"\"Flag\":\"{(tracked.Flag ? "Y" : "N")}\"", json);
            Assert.Contains($"\"Shade\":\"{tracked.Shade}\"", json);
            Assert.Contains($"\"Big\":\"{tracked.Big}\"", json);
            Assert.Contains($"\"When\":{tracked.When.Ticks}", json);
            Assert.Contains($"\"Letter\":{(int)tracked.Letter}", json);
            Assert.Contains(tracked.Maybe == null ? "\"Maybe\":null" : $"\"Maybe\":\"#{tracked.Maybe}\"", json);
            Assert.False(context.ChangeTracker.HasChanges());
        }

        static string Text(Converted v)
            => $"{v.Flag} {v.Shade} {v.Big} {v.When.Ticks} {(int)v.Letter} {v.Maybe}";
    }

    public static IEnumerable<object[]> SharedTokenData
        => from change in Enum.GetValues<PartChange>()
           from stale in new[] { false, true }
           select new object[] { change, stale };

    [Theory, MemberData(nameof(SharedTokenData))]
    public virtual Task Change_the_owned_part_of_a_row_with_a_shared_token(PartChange change, bool stale)
        // The token of the removed part must agree with the token of the owner, though its column is going to be written by the owner
        => change == PartChange.Remove
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#630",
                "have different property values '{Version: 2}' and '{Version: 1}' for the column 'Version'",
                () => ChangeOwnedPartAsync(change, stale))
            : ChangeOwnedPartAsync(change, stale);

    private async Task ChangeOwnedPartAsync(PartChange change, bool stale)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Office>(
                e =>
                {
                    e.ToTable("Offices");
                    e.Property(o => o.Id).ValueGeneratedNever();
                    e.Property(o => o.Version).HasColumnName("Version").IsConcurrencyToken();
                    e.OwnsOne(o => o.Desk, p => p.Property(d => d.Version).HasColumnName("Version").IsConcurrencyToken());
                }),
            async context =>
            {
                context.Add(new Office { Id = 1, Version = 1, Name = "o", Desk = new OfficeDesk { Color = "red", Version = 1 } });
                await context.SaveChangesAsync();
            });

        using var context = factory.CreateDbContext();
        var office = await context.Set<Office>().SingleAsync();

        if (stale)
        {
            using var other = factory.CreateDbContext();
            var theirs = await other.Set<Office>().SingleAsync();
            theirs.Version = 7;
            theirs.Desk!.Version = 7;
            other.SaveChanges();
        }

        office.Version = 2;
        switch (change)
        {
            case PartChange.Member:
                office.Desk!.Color = "blue";
                office.Desk.Version = 2;
                break;
            case PartChange.Replace:
                office.Desk = new OfficeDesk { Color = "blue", Version = 2 };
                break;
            case PartChange.RemoveAfterSettingItsToken:
                office.Desk!.Version = 2;
                context.ChangeTracker.DetectChanges();
                office.Desk = null;
                break;
            default:
                office.Desk = null;
                break;
        }

        if (stale)
        {
            Assert.Throws<DbUpdateConcurrencyException>(() => context.SaveChanges());
        }
        else
        {
            context.SaveChanges();
        }

        using var check = factory.CreateDbContext();
        var stored = await check.Set<Office>().SingleAsync();
        var expected = stale
            ? "7 red"
            : change is PartChange.Remove or PartChange.RemoveAfterSettingItsToken
                ? "2 -"
                : "2 blue";
        Assert.Equal(expected, $"{stored.Version} {stored.Desk?.Color ?? "-"}");

        if (!stale)
        {
            await AssertTrackedAsStoredAsync(
                context, expectedEntries: change is PartChange.Member or PartChange.Replace ? 2 : 1);
        }
    }

    public static IEnumerable<object[]> TwoTableTriggerData
        => from split in new[] { false, true }
           from onFirstTable in new[] { false, true }
           from rows in new[] { 1, 4 }
           select new object[] { split, onFirstTable, rows };

    [Theory, MemberData(nameof(TwoTableTriggerData))]
    public virtual async Task Trigger_on_one_table_of_an_entity_with_two_tables(bool split, bool onFirstTable, int rows)
    {
        var triggered = onFirstTable ? "Papers" : "Extras";
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Paper>(
                    e =>
                    {
                        e.ToTable(
                            "Papers", t =>
                            {
                                if (onFirstTable)
                                {
                                    t.HasTrigger("TR_Papers");
                                }
                            });
                        e.Property(p => p.Doubled).HasComputedColumnSql("Size * 2", stored: true);
                        if (split)
                        {
                            e.SplitToTable(
                                "Extras", t =>
                                {
                                    t.Property(p => p.Note);
                                    if (!onFirstTable)
                                    {
                                        t.HasTrigger("TR_Extras");
                                    }
                                });
                        }
                        else
                        {
                            e.Ignore(p => p.Note);
                        }

                        if (IsSqliteStore)
                        {
                            e.Metadata.SetAnnotation("Sqlite:UseSqlReturningClause", false);
                        }
                    });
                if (!split)
                {
                    b.Entity<Poster>().ToTable(
                        "Extras", t =>
                        {
                            if (!onFirstTable)
                            {
                                t.HasTrigger("TR_Extras");
                            }
                        });
                }
            },
            async context =>
            {
                await context.Database.ExecuteSqlRawAsync(
                    IsSqlite(context)
                        ? $"CREATE TRIGGER TR_{triggered} AFTER INSERT ON \"{triggered}\" BEGIN SELECT 1; END"
                        : $"CREATE TRIGGER TR_{triggered} ON [{triggered}] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; END");
            });

        // The trigger of a split table is registered for the main table, so the OUTPUT clause is still used for its own table
        await (split && !onFirstTable && !IsSqliteStore
            ? KnownFailure.Run("prolepsis-dotnet/efcore#517", "the target table has database triggers", Body)
            : Body());

        async Task Body()
        {
            using var context = factory.CreateDbContext();
            var papers = Enumerable.Range(0, rows)
                .Select(
                    i => split
                        ? new Paper { Size = 10 + i, Note = $"n{i}" }
                        : new Poster { Size = 10 + i, Color = $"n{i}" })
                .ToList();
            context.AddRange(papers);
            context.SaveChanges();
            await AssertPapersAsync();

            foreach (var paper in papers)
            {
                paper.Size += 100;
                if (paper is Poster poster)
                {
                    poster.Color += "+";
                }
                else
                {
                    paper.Note += "+";
                }
            }

            context.SaveChanges();
            await AssertPapersAsync();

            context.RemoveRange(papers);
            context.SaveChanges();
            await AssertStoreAsync(factory, c => c.Set<Paper>().Select(p => p.Id));

            async Task AssertPapersAsync()
            {
                Assert.All(papers, p => Assert.Equal(2 * p.Size, p.Doubled));
                using var other = factory.CreateDbContext();
                var stored = await other.Set<Paper>().ToListAsync();
                Assert.Equal(
                    papers.OrderBy(p => p.Id).Select(Text),
                    stored.OrderBy(p => p.Id).Select(Text));
                await AssertTrackedAsStoredAsync(context, expectedEntries: rows);
            }

            static string Text(Paper p)
                => $"{p.Id} {p.Size} {p.Doubled} {(p is Poster poster ? poster.Color : p.Note)}";
        }
    }

    // SQL Server only: a column of this type keeps the type of each value. DateTime has a test of its own.
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(9)]
    public virtual async Task Values_of_different_types_in_one_sql_variant_column(int rows)
    {
        var factory = await CreateVariantFactoryAsync();

        var values = new (object? Value, string? Type)[]
        {
            (int.MinValue, "int"), ("é'\"", "nvarchar"), (short.MinValue, "smallint"), (12.50m, "numeric"),
            (Guid.Empty, "uniqueidentifier"), (null, null), (true, "bit"), (long.MaxValue, "bigint"), (1.5, "float")
        };

        using var context = factory.CreateDbContext();
        var variants = values.Take(rows).Select(v => new Variant { Value = v.Value }).ToList();
        context.AddRange(variants);
        context.SaveChanges();
        await AssertVariantsAsync(values.Take(rows).ToList());

        // Each row gets a value of the type that its neighbour had
        var rotated = values.Take(rows).Skip(1).Concat(values.Skip(rows).Take(1)).ToList();
        while (rotated.Count < rows)
        {
            rotated.Add(((byte)7, "tinyint"));
        }

        foreach (var (variant, i) in variants.Select((v, i) => (v, i)))
        {
            variant.Value = rotated[i].Value;
        }

        context.SaveChanges();
        await AssertVariantsAsync(rotated);

        async Task AssertVariantsAsync(List<(object? Value, string? Type)> expected)
        {
            using var other = factory.CreateDbContext();
            var stored = await other.Set<Variant>().OrderBy(v => v.Id).ToListAsync();
            Assert.Equal(expected.Count, stored.Count);
            for (var i = 0; i < expected.Count; i++)
            {
                Assert.True(
                    Equals(expected[i].Value, stored[i].Value),
                    $"Row {i}: {Show(stored[i].Value)} instead of {Show(expected[i].Value)}");
            }

            var types = await other.Database
                .SqlQueryRaw<string?>(
                    "SELECT CAST(SQL_VARIANT_PROPERTY([Value], 'BaseType') AS nvarchar(100)) AS [Value] FROM [Variants] ORDER BY [Id]")
                .ToListAsync();
            Assert.Equal(expected.Select(e => e.Type), types);
            Assert.False(context.ChangeTracker.HasChanges());
        }

        static string Show(object? value)
            => value is DateTime time ? time.ToString("O") : Format(value);
    }

    // A DateTime in a sql_variant is sent as datetime, which keeps less than the value has
    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    public virtual async Task DateTime_in_a_sql_variant_column_is_stored_as_datetime(int rows, bool changed)
    {
        var factory = await CreateVariantFactoryAsync();

        var value = new DateTime(2000, 2, 29, 1, 2, 3, 456);
        using var context = factory.CreateDbContext();
        var variants = Enumerable.Range(0, rows).Select(_ => new Variant { Value = changed ? 1 : value }).ToList();
        context.AddRange(variants);
        context.SaveChanges();
        if (changed)
        {
            variants.ForEach(v => v.Value = value);
            context.SaveChanges();
        }

        using var other = factory.CreateDbContext();
        var stored = await other.Set<Variant>().Select(v => v.Value).ToListAsync();
        Assert.Equal(Enumerable.Repeat<object?>(value.AddMilliseconds(1), rows), stored);

        var types = await other.Database
            .SqlQueryRaw<string>(
                "SELECT CAST(SQL_VARIANT_PROPERTY([Value], 'BaseType') AS nvarchar(100)) AS [Value] FROM [Variants]")
            .ToListAsync();
        Assert.Equal(Enumerable.Repeat("datetime", rows), types);
        Assert.False(context.ChangeTracker.HasChanges());
    }

    private async Task<ContextFactory<DbContext>> CreateVariantFactoryAsync()
    {
        if (IsSqliteStore)
        {
            Assert.Skip("SQLite has no sql_variant");
        }

        return await CreateFactoryAsync(
            b => b.Entity<Variant>(
                e =>
                {
                    e.ToTable("Variants");
                    e.Property(v => v.Value).HasColumnType("sql_variant");
                }));
    }

    public enum PartMapping
    {
        OwnedSameTable,
        OwnedOwnTable,
        Complex
    }

    public enum JsonMapping
    {
        Owned,
        Complex,
        OwnedCollection,
        ComplexCollection
    }

    public enum PartChange
    {
        Member,
        Replace,
        Remove,
        RemoveAfterSettingItsToken
    }

    public enum Shade : byte
    {
        None,
        Dark = 255
    }

    private Task<ContextFactory<DbContext>> CreateFactoryAsync(
        Action<ModelBuilder> onModelCreating,
        Func<DbContext, Task>? seed = null)
        => InitializeNonSharedTest<DbContext>(onModelCreating, seed: seed);

    protected interface IMeasured
    {
        string? Label { get; set; }
        int Level { get; set; }
        int Doubled { get; }
    }

    protected class Box
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public BoxPart? Part { get; set; }

        public Measure Measure { get; set; } = new();
    }

    protected class BoxPart : IMeasured
    {
        public string? Label { get; set; }
        public int Level { get; set; }
        public int Doubled { get; set; }
    }

    protected class Measure : IMeasured
    {
        public string? Label { get; set; }
        public int Level { get; set; }
        public int Doubled { get; set; }
    }

    protected class Holder
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }

        public Converted? Value { get; set; }
        public List<Converted>? Values { get; set; }
    }

    protected class Converted
    {
        public bool Flag { get; set; }
        public Shade Shade { get; set; }
        public ulong Big { get; set; }
        public DateTime When { get; set; }
        public char Letter { get; set; }
        public int? Maybe { get; set; }
    }

    protected class Office
    {
        public int Id { get; set; }
        public int Version { get; set; }
        public string? Name { get; set; }
        public OfficeDesk? Desk { get; set; }
    }

    protected class OfficeDesk
    {
        public string? Color { get; set; }
        public int Version { get; set; }
    }

    protected class Paper
    {
        public int Id { get; set; }
        public int Size { get; set; }
        public int Doubled { get; set; }
        public string? Note { get; set; }
    }

    protected class Poster : Paper
    {
        public string? Color { get; set; }
    }

    protected class Variant
    {
        public int Id { get; set; }
        public object? Value { get; set; }
    }
}
