// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// ReSharper disable MethodHasAsyncOverload

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     New entities of different types whose rows go to one table and have the same columns, so that a provider can put them in one
///     statement. The first row then describes the statement for the others. The rows are ordered by the name of the type, and the
///     columns by the name of the property, so the two types only have the same statement if their names are in the same order.
/// </summary>
public abstract class InsertDifferentTypesTestBase(NonSharedFixture fixture) : SavingTestBase(fixture)
{
    /// <summary>
    ///     Checks how many statements inserted rows into a table since the log was cleared, for a provider that combines rows.
    /// </summary>
    protected virtual void AssertInsertStatements(string table, int expected)
    {
    }

    public static IEnumerable<object[]> CountsData
        => from counts in new[] { (0, 1, 1), (1, 1, 1), (0, 2, 2), (2, 1, 3), (0, 3, 39), (1, 21, 22) }
           from async in new[] { false, true }
           select new object[] { counts.Item1, counts.Item2, counts.Item3, async };

    // The dependents tell which row each entity got the key of
    [Theory, MemberData(nameof(CountsData))]
    public virtual async Task Types_without_properties_of_their_own(int animals, int cats, int dogs, bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Animal>().ToTable("Animals");
                b.Entity<PlainCat>();
                b.Entity<PlainDog>();
            });

        using var context = factory.CreateDbContext();
        var rows = Create(animals, i => new Animal { Name = $"a{i}" })
            .Concat(Create(dogs, i => new PlainDog { Name = $"d{i}" }))
            .Concat(Create(cats, i => new PlainCat { Name = $"c{i}" }))
            .ToList();
        rows.ForEach(r => r.Tags.Add(new AnimalTag { Text = $"{r.GetType().Name} {r.Name}" }));
        context.AddRange(rows);
        ListLoggerFactory.Clear();

        Assert.Equal(2 * rows.Count, await SaveAsync(context, async));

        AssertInsertStatements("Animals", rows.Count > 42 ? 2 : 1);
        await AssertRowsAsync();

        rows.ForEach(r => r.Name = $"{r.Tags[0].Text}+");
        Assert.Equal(rows.Count, await SaveAsync(context, async));
        rows.ForEach(r => r.Tags[0].Text += "+");
        Assert.Equal(rows.Count, await SaveAsync(context, async));
        rows.ForEach(r => r.Name = r.Name!.Split(' ')[1]);
        Assert.Equal(rows.Count, await SaveAsync(context, async));

        await AssertRowsAsync();
        await AssertTrackedAsStoredAsync(context, 2 * rows.Count);

        async Task AssertRowsAsync()
        {
            using var other = factory.CreateDbContext();
            var stored = await other.Set<Animal>().Include(a => a.Tags).ToListAsync();
            Assert.Equal(rows.Count, stored.Count);
            Assert.All(stored, s => Assert.Equal($"{s.GetType().Name} {s.Name}", Assert.Single(s.Tags).Text));
            Assert.All(rows, r => Assert.Equal((r.GetType(), r.Name), stored.Where(s => s.Id == r.Id).Select(s => (s.GetType(), s.Name)).Single()));
        }
    }

    [Theory]
    [InlineData(null, 5)]
    [InlineData(5, null)]
    [InlineData(0, 5)]
    [InlineData(null, null)]
    public virtual async Task Properties_of_two_types_in_one_column(int? purrs, int? tricks)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Animal>().ToTable("Animals");
                b.Entity<Cat>().Property(c => c.Purrs).HasColumnName("Number");
                b.Entity<Dog>().Property(d => d.Tricks).HasColumnName("Number");
            });

        using var context = factory.CreateDbContext();
        var rows = new Animal[]
        {
            new Dog { Name = "d1", Tricks = tricks }, new Cat { Name = "c1", Purrs = purrs }, new Dog { Name = "d2", Tricks = 7 },
            new Cat { Name = "c2", Purrs = 8 }
        };
        context.AddRange(rows.AsEnumerable());
        ListLoggerFactory.Clear();

        Assert.Equal(4, context.SaveChanges());

        AssertInsertStatements("Animals", 1);
        await AssertRowsAsync(factory, NumbersSql, $"c1 {Format(purrs)}", "c2 8", $"d1 {Format(tricks)}", "d2 7");
        await AssertTrackedAsStoredAsync(context, 4);

        // Exchange the values between the types, then remove one of each
        (((Dog)rows[0]).Tricks, ((Cat)rows[1]).Purrs) = (purrs, tricks);
        Assert.Equal(purrs == tricks ? 0 : 2, context.SaveChanges());
        await AssertRowsAsync(factory, NumbersSql, $"c1 {Format(tricks)}", "c2 8", $"d1 {Format(purrs)}", "d2 7");

        context.RemoveRange(rows[1], rows[2]);
        context.Add(new Animal { Name = "b" });
        context.Add(new Cat { Name = "c3", Purrs = tricks });
        Assert.Equal(4, context.SaveChanges());
        await AssertRowsAsync(factory, NumbersSql, "b null", "c2 8", $"c3 {Format(tricks)}", $"d1 {Format(purrs)}");
        await AssertTrackedAsStoredAsync(context, 4);
    }

    private const string NumbersSql = """SELECT "Name", "Number" FROM "Animals" ORDER BY "Name" """;

    public static IEnumerable<object[]> TypePairData
        => from pair in new[]
               {
                   "int, enum", "int, bool", "int, int?", "string, Uri", "string, enum", "string, int", "long, int", "DateTime, DateOnly",
                   "decimal, double", "string, char", "string, int[]", "byte[], Guid"
               }
           from reverse in new[] { false, true }
           from generated in new[] { false, true }
           select new object[] { pair, reverse, generated };

    // The column is written from, or read into, properties of two CLR types. The last value of each type is the default of the column.
    [Theory, MemberData(nameof(TypePairData))]
    public virtual Task Properties_of_two_types_and_CLR_types_in_one_column(string pair, bool reverse, bool generated)
    {
        return pair switch
        {
            "int, enum" => RunAsync<int, Season>([1, 2, 7], [Season.Summer, Season.Winter, (Season)7], "7"),
            "int, bool" => RunAsync<int, bool>([5, 1, 1], [true, false, true], "1", configure2: p => p.HasConversion<int>()),
            "int, int?" => RunAsync<int, int?>([5, 0, 7], [8, null, 7], "7"),
            "string, Uri" => RunAsync<string, Uri>(
                ["a", "b", "g"],
                [new Uri("c", UriKind.Relative), new Uri("https://d.e/f"), new Uri("g", UriKind.Relative)],
                "'g'", ("nvarchar(64)", "TEXT")),
            "string, enum" => RunAsync<string, Season>(
                ["a", "", "Summer"], [Season.Winter, Season.Spring, Season.Summer], "'Summer'", ("nvarchar(64)", "TEXT"),
                p => p.HasConversion<string>()),
            "string, int" => RunAsync<string, int>(
                ["a", "", "7"], [-2, 0, 7], "'7'", ("nvarchar(64)", "TEXT"), p => p.HasConversion<string>()),
            "long, int" => RunAsync<long, int>(
                [long.MaxValue, 0, 7], [int.MinValue, 0, 7], "7", ("bigint", "INTEGER"), p => p.HasConversion<long>()),
            "DateTime, DateOnly" => RunAsync<DateTime, DateOnly>(
                [new DateTime(2020, 2, 29, 1, 2, 3), default, new DateTime(2022, 3, 4)],
                [new DateOnly(2020, 2, 29), default, new DateOnly(2022, 3, 4)],
                "'2022-03-04 00:00:00'", ("datetime2", "TEXT"),
                p => p.HasConversion(d => d.ToDateTime(TimeOnly.MinValue), d => DateOnly.FromDateTime(d))),
            "decimal, double" => RunAsync<decimal, double>(
                [1.25m, 0, 7m], [2.5, -0.75, 7], IsSqliteStore ? "'7.0'" : "7", ("decimal(18,2)", "TEXT"), p => p.HasConversion<decimal>()),
            "string, char" => RunAsync<string, char>(["bcd", "", "x"], ['c', ' ', 'x'], "'x'", ("nvarchar(64)", "TEXT")),
            "string, int[]" => RunAsync<string, int[]>(["a", "[1]", "[7,8]"], [[1, 2], [], [7, 8]], "'[7,8]'", ("nvarchar(64)", "TEXT")),
            "byte[], Guid" => RunAsync<byte[], Guid>(
                [[1], [], [.. Enumerable.Repeat((byte)0x11, 16)]],
                [new Guid("0a0b0c0d-1111-2222-3333-444455556666"), Guid.Empty, new Guid("11111111-1111-1111-1111-111111111111")],
                IsSqliteStore ? "x'11111111111111111111111111111111'" : "0x11111111111111111111111111111111", ("varbinary(16)", "BLOB"),
                p => p.HasConversion<byte[]>()),
            _ => throw new ArgumentException(pair)
        };

        Task RunAsync<T1, T2>(
            T1[] values1,
            T2[] values2,
            string sql,
            (string SqlServer, string Sqlite)? columnType = null,
            Action<PropertyBuilder<T2>>? configure2 = null)
            => reverse
                ? SavePairAsync(values2, values1, generated ? sql : null, columnType, configure2, null)
                : SavePairAsync(values1, values2, generated ? sql : null, columnType, null, configure2);
    }

    private async Task SavePairAsync<T1, T2>(
        T1[] values1,
        T2[] values2,
        string? defaultSql,
        (string SqlServer, string Sqlite)? columnType,
        Action<PropertyBuilder<T1>>? configure1,
        Action<PropertyBuilder<T2>>? configure2)
    {
        var isSqlite = IsSqliteStore;
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Pair>().ToTable("Pairs");
                b.Entity<First<T1>>(e => Configure(e.Property(x => x.Value), configure1));
                b.Entity<Second<T2>>(e => Configure(e.Property(x => x.Worth), configure2));
            });

        void Configure<T>(PropertyBuilder<T> property, Action<PropertyBuilder<T>>? configure)
        {
            property.HasColumnName("Value");
            configure?.Invoke(property);
            if (columnType is { } type)
            {
                property.HasColumnType(isSqlite ? type.Sqlite : type.SqlServer);
            }

            if (defaultSql != null)
            {
                property.HasDefaultValueSql(defaultSql);
            }
        }

        using var context = factory.CreateDbContext();

        // With a default: the rows in the middle leave the value to the database, and are in one statement
        var rows = defaultSql == null
            ? new Pair[]
            {
                new First<T1> { Value = values1[0] }, new First<T1> { Value = values1[1] }, new First<T1> { Value = values1[2] },
                new Second<T2> { Worth = values2[0] }, new Second<T2> { Worth = values2[1] }, new Second<T2> { Worth = values2[2] }
            }
            : [new First<T1> { Value = values1[0] }, new First<T1>(), new Second<T2>(), new Second<T2> { Worth = values2[0] }];
        for (var i = 0; i < rows.Length; i++)
        {
            rows[i].Position = i;
        }

        context.AddRange(rows.AsEnumerable());
        ListLoggerFactory.Clear();

        Assert.Equal(rows.Length, context.SaveChanges());

        AssertInsertStatements("Pairs", defaultSql == null ? 1 : 3);
        await AssertPairsAsync(
            defaultSql == null
                ? [values1[0], values1[1], values1[2], values2[0], values2[1], values2[2]]
                : [values1[0], values1[2], values2[2], values2[0]]);

        // Other values for the first row of each type
        var second = rows.OfType<Second<T2>>().First();
        ((First<T1>)rows[0]).Value = values1[1];
        second.Worth = values2[1];

        context.SaveChanges();

        await AssertPairsAsync(
            defaultSql == null
                ? [values1[1], values1[1], values1[2], values2[1], values2[1], values2[2]]
                : [values1[1], values1[2], values2[1], values2[0]]);
        await AssertTrackedAsStoredAsync(context, rows.Length);

        async Task AssertPairsAsync(object?[] expected)
        {
            Assert.Equal(expected.Select(DescribeValue), rows.Select(Describe));
            using var other = factory.CreateDbContext();
            var stored = await other.Set<Pair>().OrderBy(p => p.Position).ToListAsync();
            Assert.Equal(expected.Select(DescribeValue), stored.Select(Describe));
            Assert.Equal(rows.Select(r => (r.Id, r.GetType())), stored.Select(r => (r.Id, r.GetType())));
        }

        static string Describe(Pair pair)
            => DescribeValue(pair is First<T1> first ? first.Value : ((Second<T2>)pair).Worth);

        static string DescribeValue(object? value)
            => value switch
            {
                int[] numbers => $"[{string.Join(",", numbers)}]",
                decimal number => number.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                _ => $"{value?.GetType().Name} {Format(value)}"
            };
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Properties_of_two_types_with_a_database_default(bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Animal>().ToTable("Animals");
                b.Entity<Cat>().Property(c => c.Purrs).HasColumnName("Number").HasDefaultValue(9);
                b.Entity<Dog>().Property(d => d.Tricks).HasColumnName("Number").HasDefaultValue(9).HasSentinel(-1);
            });

        using var context = factory.CreateDbContext();

        // The statement in the middle has a cat with a value and dogs with values, one of which is null
        var rows = new Animal[]
        {
            new Cat { Name = "c1" }, new Cat { Name = "c2", Purrs = 0 }, new Dog { Name = "d1", Tricks = null },
            new Dog { Name = "d2", Tricks = 3 }, new Dog { Name = "d3", Tricks = -1 }, new Dog { Name = "d4", Tricks = -1 }
        };
        context.AddRange(rows.AsEnumerable());
        ListLoggerFactory.Clear();

        Assert.Equal(6, await SaveAsync(context, async));

        AssertInsertStatements("Animals", 3);
        Assert.Equal([9, 0, null, 3, 9, 9], rows.Select(r => r is Cat cat ? cat.Purrs : ((Dog)r).Tricks));
        await AssertRowsAsync(factory, NumbersSql, "c1 9", "c2 0", "d1 null", "d2 3", "d3 9", "d4 9");
        await AssertTrackedAsStoredAsync(context, 6);

        // Now the default for both types, in one statement
        var more = new Animal[] { new Dog { Name = "e1", Tricks = -1 }, new Cat { Name = "e2" }, new Cat { Name = "e3" } };
        context.AddRange(more.AsEnumerable());
        ListLoggerFactory.Clear();

        Assert.Equal(3, await SaveAsync(context, async));

        AssertInsertStatements("Animals", 1);
        Assert.Equal([9, 9, 9], more.Select(r => r is Cat cat ? cat.Purrs : ((Dog)r).Tricks));
        await AssertRowsAsync(
            factory, NumbersSql, "c1 9", "c2 0", "d1 null", "d2 3", "d3 9", "d4 9", "e1 9", "e2 9", "e3 9");
        await AssertTrackedAsStoredAsync(context, 9);
    }

    // The two types have the same columns, but their properties are in another order. Each value has to get to its own column, and the
    // values that the database gives have to get to their own properties.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public virtual async Task Properties_of_two_types_in_two_columns_in_another_order(bool generated, bool computed)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Plan>().ToTable("Plans");
                b.Entity<LongPlan>(
                    e =>
                    {
                        Configure(e.Property(p => p.A), "X", 11);
                        Configure(e.Property(p => p.B), "Y", 22);
                    });
                b.Entity<ShortPlan>(
                    e =>
                    {
                        Configure(e.Property(p => p.C), "Y", 22);
                        Configure(e.Property(p => p.D), "X", 11);
                    });
            });

        void Configure(PropertyBuilder<int> property, string column, int value)
        {
            property.HasColumnName(column);
            if (computed)
            {
                property.HasComputedColumnSql($"Size + {value}", stored: true);
            }
            else if (generated)
            {
                property.HasDefaultValue(value);
            }
        }

        using var context = factory.CreateDbContext();
        var plans = new Plan[]
        {
            new ShortPlan { Size = 1 }, new LongPlan { Size = 2 }, new ShortPlan { Size = 3 }, new LongPlan { Size = 4 }
        };
        if (!generated)
        {
            foreach (var plan in plans)
            {
                if (plan is LongPlan longPlan)
                {
                    (longPlan.A, longPlan.B) = (11, 22);
                }
                else
                {
                    (((ShortPlan)plan).D, ((ShortPlan)plan).C) = (11, 22);
                }
            }
        }

        context.AddRange(plans.AsEnumerable());

        Assert.Equal(4, context.SaveChanges());

        Assert.Equal(
            computed ? ["12 23", "13 24", "14 25", "15 26"] : ["11 22", "11 22", "11 22", "11 22"],
            plans.Select(p => p is LongPlan l ? $"{l.A} {l.B}" : $"{((ShortPlan)p).D} {((ShortPlan)p).C}"));
        const string sql = """SELECT "Id", "Discriminator", "Size", "X", "Y" FROM "Plans" ORDER BY "Size" """;
        await AssertRowsAsync(
            factory, sql,
            plans.Select(p => $"{p.Id} {p.GetType().Name} {p.Size} {(computed ? $"{p.Size + 11} {p.Size + 22}" : "11 22")}").ToArray());

        // The updates of the two types are in one command, and each of them reads its own columns
        foreach (var plan in plans)
        {
            plan.Size += 100;
        }

        Assert.Equal(4, context.SaveChanges());
        await AssertRowsAsync(
            factory, sql,
            plans.Select(p => $"{p.Id} {p.GetType().Name} {p.Size} {(computed ? $"{p.Size + 11} {p.Size + 22}" : "11 22")}").ToArray());
        await AssertTrackedAsStoredAsync(context, 4);
    }

    // The same columns are written, but the types read back other columns, or write other ones
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Types_that_differ_in_the_columns_that_come_back(bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Machine>().ToTable("Machines");
                b.Entity<Crane>(
                    e =>
                    {
                        e.Property(c => c.Height).HasColumnName("Number");
                        e.Property(c => c.Checks).HasDefaultValue(3);
                    });
                b.Entity<Drill>(
                    e =>
                    {
                        e.Property(c => c.Depth).HasColumnName("Number");
                        e.Property(c => c.Spins).HasDefaultValue(4);
                    });
                b.Entity<Engine>().Property(c => c.Power).HasColumnName("Number");
                b.Entity<Fan>();
            });

        using var context = factory.CreateDbContext();
        var machines = new Machine[]
        {
            new Crane { Height = 1 }, new Drill { Depth = 2 }, new Engine { Power = 3 }, new Fan { Blades = 4 }, new Crane { Height = 5 },
            new Drill { Depth = 6, Spins = 7 }, new Engine { Power = 8 }, new Fan { Blades = 9 }
        };
        context.AddRange(machines.AsEnumerable());
        ListLoggerFactory.Clear();

        Assert.Equal(8, await SaveAsync(context, async));

        AssertInsertStatements("Machines", 5);
        string[] expected = ["Crane 1 3", "Drill 2 4", "Engine 3", "Fan 4", "Crane 5 3", "Drill 6 7", "Engine 8", "Fan 9"];
        Assert.Equal(expected, machines.Select(Describe));
        using (var other = factory.CreateDbContext())
        {
            var stored = await other.Set<Machine>().ToListAsync();
            Assert.Equal(expected, machines.Select(m => Describe(stored.Single(s => s.Id == m.Id))));
        }

        await AssertTrackedAsStoredAsync(context, 8);

        static string Describe(Machine machine)
            => machine switch
            {
                Crane crane => $"Crane {crane.Height} {crane.Checks}",
                Drill drill => $"Drill {drill.Depth} {drill.Spins}",
                Engine engine => $"Engine {engine.Power}",
                _ => $"Fan {((Fan)machine).Blades}"
            };
    }

    [Theory]
    [InlineData(1, 1, false, false)]
    [InlineData(1, 1, true, true)]
    [InlineData(1, 2, true, false)]
    [InlineData(2, 2, true, false)]
    [InlineData(2, 2, true, true)]
    [InlineData(6, 5, true, false)]
    [InlineData(6, 5, true, true)]
    [InlineData(6, 5, false, true)]
    public virtual async Task Computed_values_of_two_types_and_a_trigger(int cats, int dogs, bool trigger, bool guidKey)
    {
        var isSqlite = IsSqliteStore;
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Log>().ToTable("Logs");
                b.Entity<Creature>(
                    e =>
                    {
                        if (trigger)
                        {
                            e.ToTable("Creatures", t => t.HasTrigger("TR_Creatures"));
                            e.Metadata.SetAnnotation("Sqlite:UseSqlReturningClause", false);
                        }
                        else
                        {
                            e.ToTable("Creatures");
                        }

                        if (guidKey)
                        {
                            e.Property(c => c.Id).HasDefaultValueSql(
                                isSqlite
                                    ? "(upper(hex(randomblob(4)) || '-0000-0000-0000-' || hex(randomblob(6))))"
                                    : "newid()");
                        }
                        else
                        {
                            e.Property(c => c.Id).ValueGeneratedNever();
                        }

                        e.Property(c => c.Code).HasDefaultValue("none");
                    });
                b.Entity<Fish>(
                    e =>
                    {
                        e.Property(c => c.Fins).HasColumnName("Number");
                        e.Property(c => c.Score).HasColumnName("Score").HasComputedColumnSql("Number * 2", stored: true);
                    });
                b.Entity<Bird>(
                    e =>
                    {
                        e.Property(c => c.Wings).HasColumnName("Number");
                        e.Property(c => c.Points).HasColumnName("Score").HasComputedColumnSql("Number * 2", stored: true)
                            .HasConversion<int>();
                    });
            },
            seed: context => context.AddRange(Enumerable.Range(0, 100).Select(_ => new Log())),
            sql: !trigger
                ? null
                : isSqlite
                    ? """CREATE TRIGGER TR_Creatures AFTER INSERT ON "Creatures" BEGIN INSERT INTO "Logs" ("Count") VALUES (1); END"""
                    : """
                      CREATE TRIGGER TR_Creatures ON [Creatures] AFTER INSERT AS
                      BEGIN SET NOCOUNT ON; INSERT INTO [Logs] ([Count]) SELECT 1 FROM inserted; END
                      """);

        using var context = factory.CreateDbContext();
        var rows = Create(cats, i => (Creature)new Fish { Fins = i }).Concat(Create(dogs, i => new Bird { Wings = 100 + i })).ToList();
        if (!guidKey)
        {
            rows.ForEach(r => r.Id = Guid.NewGuid());
        }

        context.AddRange(rows);
        ListLoggerFactory.Clear();

        Assert.Equal(rows.Count, context.SaveChanges());

        AssertInsertStatements("Creatures", trigger && !guidKey && rows.Count < 4 ? rows.Count : 1);
        await AssertCreaturesAsync();

        foreach (var row in rows)
        {
            if (row is Fish fish)
            {
                fish.Fins += 1000;
            }
            else
            {
                ((Bird)row).Wings = 0;
            }
        }

        Assert.Equal(rows.Count, context.SaveChanges());
        await AssertCreaturesAsync();
        await AssertTrackedAsStoredAsync(context, rows.Count);

        async Task AssertCreaturesAsync()
        {
            Assert.All(rows, r => Assert.Equal("none", r.Code));
            Assert.All(rows.OfType<Fish>(), f => Assert.Equal(2 * f.Fins, f.Score));
            Assert.All(rows.OfType<Bird>(), b => Assert.Equal($"{2 * b.Wings}", b.Points));

            using var other = factory.CreateDbContext();
            var stored = await other.Set<Creature>().ToListAsync();
            Assert.Equal(rows.Select(Describe).Order(), stored.Select(Describe).Order());
        }

        static string Describe(Creature creature)
            => $"{creature.Id} "
                + (creature is Fish fish ? $"fish {fish.Fins} {fish.Score}" : $"bird {((Bird)creature).Wings} {((Bird)creature).Points}");
    }

    // The trigger gives keys in another table, which must not get to the entities
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(1, 3)]
    [InlineData(5, 4)]
    public virtual async Task Generated_keys_of_two_types_and_a_trigger(int cats, int dogs)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Log>().ToTable("Logs");
                b.Entity<Animal>(
                    e =>
                    {
                        e.ToTable("Animals", t => t.HasTrigger("TR_Animals"));
                        e.Metadata.SetAnnotation("Sqlite:UseSqlReturningClause", false);
                    });
                b.Entity<Cat>().Property(c => c.Purrs).HasColumnName("Number").HasDefaultValue(9);
                b.Entity<Dog>().Property(d => d.Tricks).HasColumnName("Number").HasDefaultValue(9);
            },
            seed: context => context.AddRange(Enumerable.Range(0, 100).Select(_ => new Log())),
            sql: IsSqliteStore
                ? """CREATE TRIGGER TR_Animals AFTER INSERT ON "Animals" BEGIN INSERT INTO "Logs" ("Count") VALUES (1); END"""
                : """
                  CREATE TRIGGER TR_Animals ON [Animals] AFTER INSERT AS
                  BEGIN SET NOCOUNT ON; INSERT INTO [Logs] ([Count]) SELECT 1 FROM inserted; END
                  """);

        using var context = factory.CreateDbContext();

        // First the default for all, then a value for all
        foreach (var (value, stored) in new (int?, int)[] { (null, 9), (5, 5) })
        {
            var rows = Create(dogs, i => (Animal)new Dog { Name = $"d{i} {stored}", Tricks = value })
                .Concat(Create(cats, i => new Cat { Name = $"c{i} {stored}", Purrs = value }))
                .ToList();
            context.AddRange(rows);
            ListLoggerFactory.Clear();

            Assert.Equal(rows.Count, context.SaveChanges());

            AssertInsertStatements("Animals", rows.Count < 4 ? rows.Count : 1);
            Assert.All(rows, r => Assert.Equal(stored, r is Cat cat ? cat.Purrs : ((Dog)r).Tricks));
            Assert.Equal(
                rows.Select(r => $"{r.Id} {r.GetType().Name} {r.Name} {stored}").Order(StringComparer.Ordinal),
                (await ReadRowsAsync(
                    factory, $"""SELECT "Id", "Discriminator", "Name", "Number" FROM "Animals" WHERE "Number" = {stored}"""))
                .Order(StringComparer.Ordinal));
        }

        await AssertTrackedAsStoredAsync(context, 2 * (cats + dogs));
    }

    // The rows of the base table are the same for all types; the rows of the derived tables need the right keys
    [Theory]
    [InlineData("name", false)]
    [InlineData("name", true)]
    [InlineData("default name", false)]
    [InlineData("default name", true)]
    [InlineData("generated guid key", false)]
    [InlineData("only a key", true)]
    [InlineData("client key", false)]
    public virtual async Task Base_table_of_TPT_types(string content, bool async)
    {
        if (content == "generated guid key")
        {
            await TptAsync<Guid>();
        }
        else
        {
            await TptAsync<int>();
        }

        async Task TptAsync<TKey>()
            where TKey : struct
        {
            var isSqlite = IsSqliteStore;
            var factory = await CreateFactoryAsync(
                b =>
                {
                    b.Entity<Vehicle<TKey>>(
                        e =>
                        {
                            e.UseTptMappingStrategy();
                            e.ToTable("Vehicles");
                            switch (content)
                            {
                                case "client key":
                                    e.Property(v => v.Id).ValueGeneratedNever();
                                    break;
                                case "generated guid key":
                                    e.Property(v => v.Id).HasDefaultValueSql(
                                        isSqlite ? "(upper(hex(randomblob(4)) || '-0000-0000-0000-' || hex(randomblob(6))))" : "newid()");
                                    e.Property(v => v.Name).HasDefaultValue("none");
                                    break;
                                case "default name":
                                    e.Property(v => v.Name).HasDefaultValue("none");
                                    break;
                                case "only a key":
                                    e.Ignore(v => v.Name);
                                    break;
                            }
                        });
                    b.Entity<Car<TKey>>().ToTable("Cars");
                    b.Entity<Boat<TKey>>().ToTable("Boats");
                });

            using var context = factory.CreateDbContext();
            var rows = new Vehicle<TKey>[]
            {
                new Car<TKey> { Doors = 1 }, new Boat<TKey> { Sails = 2 }, new Vehicle<TKey>(), new Car<TKey> { Doors = 3 },
                new Boat<TKey> { Sails = 4 }
            };
            if (content is "name" or "client key")
            {
                foreach (var (row, i) in rows.Select((r, i) => (r, i)))
                {
                    row.Name = Describe(row);
                    if (content == "client key")
                    {
                        row.Id = (TKey)(object)(10 - i);
                    }
                }
            }

            context.AddRange(rows.AsEnumerable());
            ListLoggerFactory.Clear();

            await SaveAsync(context, async);

            AssertInsertStatements("Vehicles", content == "only a key" ? 5 : 1);
            Assert.Equal(5, rows.Select(r => r.Id).Distinct().Count());
            var names = content is "default name" or "generated guid key" ? "none" : null;
            await AssertVehiclesAsync(names);

            ((Car<TKey>)rows[0]).Doors = 5;
            ((Boat<TKey>)rows[1]).Sails = 6;
            context.Remove(rows[3]);
            if (content != "only a key")
            {
                rows[0].Name = Describe(rows[0]);
                rows[1].Name = Describe(rows[1]);
                rows[2].Name = Describe(rows[2]);
                rows[4].Name = Describe(rows[4]);
            }

            await SaveAsync(context, async);

            rows = [rows[0], rows[1], rows[2], rows[4]];
            await AssertVehiclesAsync(null);
            await AssertTrackedAsStoredAsync(context, 4);

            async Task AssertVehiclesAsync(string? name)
            {
                using var other = factory.CreateDbContext();
                var stored = await other.Set<Vehicle<TKey>>().ToListAsync();
                Assert.Equal(rows.Length, stored.Count);
                foreach (var row in rows)
                {
                    var match = stored.Single(s => s.Id.Equals(row.Id));
                    Assert.Equal(Describe(row), Describe(match));
                    if (content != "only a key")
                    {
                        Assert.Equal((name ?? Describe(row), name ?? Describe(row)), (row.Name, match.Name));
                    }
                }
            }

            static string Describe(Vehicle<TKey> vehicle)
                => vehicle switch
                {
                    Car<TKey> car => $"car {car.Doors}",
                    Boat<TKey> boat => $"boat {boat.Sails}",
                    _ => "vehicle"
                };
        }
    }

    // Nothing is read back
    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(43)]
    public virtual async Task Types_with_client_keys(int count)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Animal>(
                    e =>
                    {
                        e.ToTable("Animals");
                        e.Property(a => a.Id).ValueGeneratedNever();
                    });
                b.Entity<Cat>().Property(c => c.Purrs).HasColumnName("Number");
                b.Entity<Dog>().Property(d => d.Tricks).HasColumnName("Number");
            });

        using var context = factory.CreateDbContext();
        var rows = Enumerable.Range(1, count)
            .Select(i => i % 2 == 0 ? (Animal)new Cat { Id = -i, Name = $"c{i}", Purrs = i } : new Dog { Id = i, Name = $"d{i}", Tricks = -i })
            .ToList();
        context.AddRange(rows);
        ListLoggerFactory.Clear();

        Assert.Equal(count, context.SaveChanges());

        AssertInsertStatements("Animals", count > 42 ? 2 : 1);
        using (var other = factory.CreateDbContext())
        {
            var stored = await other.Set<Animal>().ToListAsync();
            Assert.Equal(
                rows.Select(Describe).Order(StringComparer.Ordinal), stored.Select(Describe).Order(StringComparer.Ordinal));
        }

        await AssertTrackedAsStoredAsync(context, count);

        static string Describe(Animal animal)
            => $"{animal.Id} {animal.Name} " + (animal is Cat cat ? $"cat {cat.Purrs}" : $"dog {((Dog)animal).Tricks}");
    }

    // The rows with a given key read nothing back, and the ones without do
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Types_with_and_without_a_given_key(bool async)
    {
        var isSqlite = IsSqliteStore;
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Animal>(
                    e =>
                    {
                        e.ToTable("Animals");
                        if (!isSqlite)
                        {
                            b.HasSequence<int>("Numbers").StartsAt(1000);
                            e.Property(a => a.Id).HasDefaultValueSql("NEXT VALUE FOR [Numbers]");
                        }
                    });
                b.Entity<Cat>().Property(c => c.Purrs).HasColumnName("Number");
                b.Entity<Dog>().Property(d => d.Tricks).HasColumnName("Number");
            });

        using var context = factory.CreateDbContext();
        var rows = new Animal[]
        {
            new Dog { Name = "d1", Tricks = 1 }, new Dog { Id = 5, Name = "d2", Tricks = 2 }, new Cat { Name = "c1", Purrs = 3 },
            new Cat { Id = 7, Name = "c2", Purrs = 4 }, new Dog { Id = -8, Name = "d3", Tricks = 5 }, new Cat { Id = 6, Name = "c3", Purrs = 6 }
        };
        foreach (var row in rows)
        {
            row.Tags.Add(new AnimalTag { Text = row.Name });
        }

        context.AddRange(rows.AsEnumerable());

        Assert.Equal(12, await SaveAsync(context, async));

        Assert.Equal([5, 7, -8, 6], new[] { rows[1].Id, rows[3].Id, rows[4].Id, rows[5].Id });
        await AssertRowsAsync(
            factory,
            """
            SELECT a."Id", a."Discriminator", a."Name", a."Number", t."Text" FROM "Animals" a
            JOIN "AnimalTag" t ON t."AnimalId" = a."Id" ORDER BY a."Number"
            """,
            $"{rows[0].Id} Dog d1 1 d1", "5 Dog d2 2 d2", $"{rows[2].Id} Cat c1 3 c1", "7 Cat c2 4 c2", "-8 Dog d3 5 d3", "6 Cat c3 6 c3");
        await AssertTrackedAsStoredAsync(context, 12);
    }

    [Theory]
    [InlineData("int with zero")]
    [InlineData("int with zero and a default")]
    [InlineData("enum")]
    [InlineData("enum as string")]
    [InlineData("char")]
    [InlineData("CLR property")]
    [InlineData("converter")]
    public virtual async Task Discriminator_of(string kind)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Animal>().ToTable("Animals");
                b.Entity<PlainCat>();
                b.Entity<PlainDog>();
                var animal = b.Entity<Animal>();
                switch (kind)
                {
                    case "int with zero" or "int with zero and a default":
                        animal.HasDiscriminator<int>("Kind").HasValue<Animal>(2).HasValue<PlainCat>(1).HasValue<PlainDog>(0);
                        if (kind == "int with zero and a default")
                        {
                            animal.Property<int>("Kind").HasDefaultValue(1);
                        }

                        break;
                    case "enum":
                        animal.HasDiscriminator<Season>("Kind").HasValue<Animal>(Season.Summer).HasValue<PlainCat>(Season.Winter)
                            .HasValue<PlainDog>(Season.Spring);
                        break;
                    case "enum as string":
                        animal.HasDiscriminator<Season>("Kind").HasValue<Animal>(Season.Summer).HasValue<PlainCat>(Season.Winter)
                            .HasValue<PlainDog>(Season.Spring);
                        animal.Property<Season>("Kind").HasConversion<string>();
                        break;
                    case "char":
                        animal.HasDiscriminator<char>("Kind").HasValue<Animal>('A').HasValue<PlainCat>('C').HasValue<PlainDog>('D');
                        break;
                    case "CLR property":
                        animal.HasDiscriminator(a => a.Name).HasValue<Animal>("A").HasValue<PlainCat>("C").HasValue<PlainDog>("D");
                        break;
                    case "converter":
                        animal.HasDiscriminator<string>("Kind").HasValue<Animal>("A").HasValue<PlainCat>("C").HasValue<PlainDog>("");
                        animal.Property<string>("Kind").HasMaxLength(5).HasConversion(v => v + "!", v => v.Substring(0, v.Length - 1));
                        break;
                }
            });

        using var context = factory.CreateDbContext();
        var rows = new[] { new PlainDog(), new Animal(), new PlainCat(), new PlainDog(), new PlainCat() };
        foreach (var row in rows)
        {
            row.Tags.Add(new AnimalTag { Text = row.GetType().Name });
        }

        context.AddRange(rows.AsEnumerable());
        ListLoggerFactory.Clear();

        Assert.Equal(10, context.SaveChanges());

        if (kind == "int with zero and a default")
        {
            await KnownFailure.Run("prolepsis-dotnet/efcore#657", "Stored as another type: PlainDog as PlainCat", CheckAsync);
            return;
        }

        AssertInsertStatements("Animals", 1);
        await CheckAsync();

        async Task CheckAsync()
        {
            using (var other = factory.CreateDbContext())
            {
                var stored = await other.Set<Animal>().Include(a => a.Tags).ToListAsync();
                Assert.Equal(5, stored.Count);
                Assert.All(stored, s => Assert.Single(s.Tags));
                var wrong = stored.Where(s => s.GetType().Name != s.Tags[0].Text).Select(s => $"{s.Tags[0].Text} as {s.GetType().Name}");
                Assert.True(!wrong.Any(), $"Stored as another type: {string.Join(", ", wrong)}");
            }

            await AssertTrackedAsStoredAsync(context, 10);
        }
    }

    // Nothing sets the property of the first two rows, so they get the default
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Shadow_property_with_a_default_of_true(bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Animal>().ToTable("Animals").Property<bool>("IsActive").HasDefaultValue(true);
                b.Entity<PlainCat>();
                b.Entity<PlainDog>();
            });

        using var context = factory.CreateDbContext();
        var rows = new Animal[]
        {
            new PlainCat { Name = "c1" }, new PlainDog { Name = "d1" }, new PlainCat { Name = "c2" }, new PlainDog { Name = "d2" }
        };
        context.AddRange(rows.AsEnumerable());
        context.Entry(rows[2]).Property("IsActive").CurrentValue = false;
        context.Entry(rows[3]).Property("IsActive").CurrentValue = true;

        Assert.Equal(4, await SaveAsync(context, async));

        // The new entities have false instead of the sentinel, which is true, as if false had been set
        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#656", "Stored: c1 False, c2 False, d1 False, d2 True.", async () =>
            {
                using (var other = factory.CreateDbContext())
                {
                    var stored = string.Join(
                        ", ",
                        (await other.Set<Animal>().OrderBy(a => a.Name)
                            .Select(a => new { a.Name, IsActive = EF.Property<bool>(a, "IsActive") }).ToListAsync())
                        .Select(a => $"{a.Name} {a.IsActive}"));
                    Assert.True(stored == "c1 True, c2 False, d1 True, d2 True", $"Stored: {stored}.");
                }

                await AssertTrackedAsStoredAsync(context, 4);
            });
    }

    [Theory]
    [InlineData("columns")]
    [InlineData("json")]
    public virtual async Task Values_of_two_types_in_the_same(string mapping)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Shape>().ToTable("Shapes");
                switch (mapping)
                {
                    case "columns":
                        b.Entity<Circle>().ComplexProperty(
                            c => c.Center, c =>
                            {
                                c.Property(p => p.X).HasColumnName("X");
                                c.Property(p => p.Label).HasColumnName("Label");
                            });
                        b.Entity<Square>().ComplexProperty(
                            c => c.Corner, c =>
                            {
                                c.Property(p => p.Start).HasColumnName("X");
                                c.Property(p => p.Caption).HasColumnName("Label");
                            });
                        break;
                    default:
                        b.Entity<Circle>().ComplexProperty(c => c.Center, c => c.ToJson("Data"));
                        b.Entity<Square>().ComplexProperty(c => c.Corner, c => c.ToJson("Data"));
                        break;
                }
            });

        using var context = factory.CreateDbContext();
        var circles = Enumerable.Range(1, 2).Select(i => new Circle { Name = $"c{i}", Center = new Center { X = i, Label = $"l{i}" } }).ToArray();
        var squares = Enumerable.Range(1, 2).Select(i => new Square { Name = $"s{i}", Corner = new Corner { Start = -i, Caption = null } }).ToArray();
        context.AddRange(squares.AsEnumerable());
        context.AddRange(circles.AsEnumerable());
        ListLoggerFactory.Clear();

        context.SaveChanges();

        AssertInsertStatements("Shapes", 1);
        await AssertShapesAsync("c1 1 l1", "c2 2 l2", "s1 -1 ", "s2 -2 ");

        circles[0].Center.Label = null;
        squares[1].Corner.Caption = "t2";
        squares[0].Corner.Start = 0;

        context.SaveChanges();

        await AssertShapesAsync("c1 1 ", "c2 2 l2", "s1 0 ", "s2 -2 t2");
        await AssertTrackedAsStoredAsync(context);

        async Task AssertShapesAsync(params string[] expected)
        {
            using var other = factory.CreateDbContext();
            var stored = await other.Set<Shape>().OrderBy(s => s.Name).ToListAsync();
            Assert.Equal(
                expected,
                stored.Select(
                    s => $"{s.Name} "
                        + (s is Circle circle
                            ? $"{circle.Center.X} {circle.Center.Label}"
                            : $"{((Square)s).Corner.Start} {((Square)s).Corner.Caption}")));
            Assert.All(circles, c => Assert.Equal(c.Name, stored.OfType<Circle>().Single(s => s.Id == c.Id).Name));
            Assert.All(squares, c => Assert.Equal(c.Name, stored.OfType<Square>().Single(s => s.Id == c.Id).Name));
        }
    }

    // The foreign keys of both types are in one column, and the principals have two types too
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Foreign_keys_of_two_types_in_one_column(bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Person>().ToTable("Persons");
                b.Entity<Adult>();
                b.Entity<Child>();
                b.Entity<Toy>().ToTable("Toys");
                b.Entity<Ball>(
                    e =>
                    {
                        e.Property(t => t.PlayerId).HasColumnName("PersonId");
                        e.HasOne(t => t.Player).WithMany(p => p.Balls).HasForeignKey(t => t.PlayerId).HasConstraintName("FK_Person");
                        e.HasIndex(t => t.PlayerId).HasDatabaseName("IX_Person");
                    });
                b.Entity<Kite>(
                    e =>
                    {
                        e.Property(t => t.OwnerId).HasColumnName("PersonId");
                        e.HasOne(t => t.Owner).WithMany(p => p.Kites).HasForeignKey(t => t.OwnerId).HasConstraintName("FK_Person");
                        e.HasIndex(t => t.OwnerId).HasDatabaseName("IX_Person");
                    });
            });

        using var context = factory.CreateDbContext();
        var persons = new Person[] { new Child { Name = "c1" }, new Adult { Name = "a1" }, new Child { Name = "c2" }, new Adult { Name = "a2" } };
        foreach (var person in persons)
        {
            person.Balls.Add(new Ball { Name = $"ball {person.Name}" });
            person.Kites.Add(new Kite { Name = $"kite {person.Name}" });
        }

        context.AddRange(persons.AsEnumerable());
        context.AddRange(new Ball { Name = "ball" }, new Kite { Name = "kite" });
        ListLoggerFactory.Clear();

        Assert.Equal(14, await SaveAsync(context, async));

        AssertInsertStatements("Persons", 1);

        // The toys that nobody has don't need to wait for the persons
        AssertInsertStatements("Toys", 2);
        await AssertToysAsync(
            "ball null", "ball a1 a1", "ball a2 a2", "ball c1 c1", "ball c2 c2", "kite null", "kite a1 a1", "kite a2 a2", "kite c1 c1",
            "kite c2 c2");

        // The toys change hands, some to a new person
        var last = new Adult { Name = "a3" };
        var (ball, kite) = (persons[0].Balls[0], persons[1].Kites[0]);
        ball.Player = last;
        kite.Owner = persons[2];
        last.Kites.Add(new Kite { Name = "kite a3" });
        last.Balls.Add(new Ball { Name = "ball a3" });
        context.Remove(persons[3].Kites[0]);

        Assert.Equal(6, await SaveAsync(context, async));
        await AssertToysAsync(
            "ball null", "ball a1 a1", "ball a2 a2", "ball a3 a3", "ball c1 a3", "ball c2 c2", "kite null", "kite a1 c2", "kite a3 a3",
            "kite c1 c1", "kite c2 c2");
        await AssertTrackedAsStoredAsync(context, 16);

        async Task AssertToysAsync(params string[] expected)
            => Assert.Equal(
                expected.Order(StringComparer.Ordinal),
                (await ReadRowsAsync(
                    factory,
                    """SELECT t."Name", p."Name" FROM "Toys" t LEFT JOIN "Persons" p ON p."Id" = t."PersonId" """))
                .Order(StringComparer.Ordinal));
    }

    // Some of the rows have values of the second type, which has a table with the first one
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Rows_with_and_without_a_dependent_in_the_same_table(bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Letter>(
                    e =>
                    {
                        e.ToTable("Letters");
                        e.HasOne(l => l.Stamp).WithOne().HasForeignKey<Stamp>(s => s.Id);
                    });
                b.Entity<Stamp>(
                    e =>
                    {
                        e.ToTable("Letters");
                        e.Property(s => s.Motive).IsRequired();
                        e.Property(s => s.Price).HasDefaultValue(5);
                    });
            });

        using var context = factory.CreateDbContext();
        var letters = new[]
        {
            new Letter { Title = "1", Stamp = new Stamp { Motive = "m1", Price = 1 } },
            new Letter { Title = "2", Stamp = new Stamp { Motive = "m2", Price = 2 } },
            new Letter { Title = "3" },
            new Letter { Title = "4" },
            new Letter { Title = "5", Stamp = new Stamp { Motive = "m5" } },
            new Letter { Title = "6", Stamp = new Stamp { Motive = "m6" } }
        };
        context.AddRange(letters.AsEnumerable());

        await SaveAsync(context, async);

        Assert.Equal([1, 2, null, null, 5, 5], letters.Select(l => l.Stamp?.Price));
        await AssertLettersAsync("1 m1 1", "2 m2 2", "3  ", "4  ", "5 m5 5", "6 m6 5");
        Assert.All(letters, l => Assert.True(l.Stamp == null || l.Stamp.Id == l.Id));

        letters[2].Stamp = new Stamp { Motive = "m3", Price = 3 };
        letters[3].Stamp = new Stamp { Motive = "m4" };
        letters[4].Stamp!.Price = 50;
        context.AddRange(new Letter { Title = "7", Stamp = new Stamp { Motive = "m7", Price = 7 } }, new Letter { Title = "8" });

        await SaveAsync(context, async);

        Assert.Equal([1, 2, 3, null, 50, 5], letters.Select((l, i) => i == 3 ? null : l.Stamp?.Price));
        using var other = factory.CreateDbContext();
        Assert.Equal(
            ["1 m1 1", "2 m2 2", "3 m3 3", "5 m5 50", "6 m6 5", "7 m7 7", "8  "],
            (await other.Set<Letter>().Include(l => l.Stamp).Where(l => l.Title != "4").OrderBy(l => l.Title).ToListAsync())
            .Select(l => $"{l.Title} {l.Stamp?.Motive} {l.Stamp?.Price}"));

        async Task AssertLettersAsync(params string[] expected)
        {
            using var reader = factory.CreateDbContext();
            Assert.Equal(
                expected,
                (await reader.Set<Letter>().Include(l => l.Stamp).OrderBy(l => l.Title).ToListAsync())
                .Select(l => $"{l.Title} {l.Stamp?.Motive} {l.Stamp?.Price}"));
        }
    }

    // The limit is reached among the rows of the first type, between the types, or among the rows of the second one
    [Theory]
    [InlineData(1, null)]
    [InlineData(2, null)]
    [InlineData(3, null)]
    [InlineData(4, null)]
    [InlineData(5, null)]
    [InlineData(6, null)]
    [InlineData(null, 20)]
    public virtual async Task Types_that_are_split_by_the_size_of_the_batch(int? maxBatchSize, int? minBatchSize)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Animal>().ToTable("Animals");
                b.Entity<Cat>().Property(c => c.Purrs).HasColumnName("Number");
                b.Entity<Dog>().Property(d => d.Tricks).HasColumnName("Number");
            },
            onConfiguring: b => ConfigureRelational(b, o => o.WithMaxBatchSize(maxBatchSize).WithMinBatchSize(minBatchSize)));

        using var context = factory.CreateDbContext();
        var cats = Create(4, i => new Cat { Name = $"c{i}", Purrs = i }).ToList();
        var dogs = Create(5, i => new Dog { Name = $"d{i}", Tricks = 10 * i }).ToList();
        cats.ForEach(c => c.Tags.Add(new AnimalTag { Text = c.Name }));
        dogs.ForEach(d => d.Tags.Add(new AnimalTag { Text = d.Name }));
        context.AddRange(dogs);
        context.AddRange(cats);

        Assert.Equal(18, context.SaveChanges());
        await AssertAnimalsAsync();

        // The same table has rows that are removed and changed before the new ones
        context.RemoveRange(cats[0], dogs[0]);
        cats.RemoveAt(0);
        dogs.RemoveAt(0);
        cats.ForEach(c => c.Purrs += 100);
        dogs[1].Tricks = null;
        cats.Add(new Cat { Name = "cx", Purrs = null, Tags = { new AnimalTag { Text = "cx" } } });
        dogs.Add(new Dog { Name = "dx", Tricks = 1, Tags = { new AnimalTag { Text = "dx" } } });
        context.AddRange(cats[^1], dogs[^1]);

        Assert.Equal(12, context.SaveChanges());
        await AssertAnimalsAsync();
        await AssertTrackedAsStoredAsync(context, 18);

        async Task AssertAnimalsAsync()
        {
            Assert.Equal(
                cats.Select(c => $"{c.Id} {c.Name} {Format(c.Purrs)} {c.Name}")
                    .Concat(dogs.Select(d => $"{d.Id} {d.Name} {Format(d.Tricks)} {d.Name}"))
                    .Order(StringComparer.Ordinal),
                (await ReadRowsAsync(
                    factory,
                    """
                    SELECT a."Id", a."Name", a."Number", t."Text" FROM "Animals" a LEFT JOIN "AnimalTag" t ON t."AnimalId" = a."Id"
                    """))
                .Order(StringComparer.Ordinal));
        }
    }

    // The rows of both types stay new, and get their keys in the save that works
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Save_again_after_the_row_of_the_second_type_was_refused(bool async)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Animal>().ToTable("Animals");
                b.Entity<Cat>(
                    e =>
                    {
                        e.Property(c => c.Purrs).HasColumnName("Number");
                        e.HasIndex(c => c.Purrs).IsUnique().HasDatabaseName("IX_Number");
                    });
                b.Entity<Dog>(
                    e =>
                    {
                        e.Property(d => d.Tricks).HasColumnName("Number");
                        e.HasIndex(d => d.Tricks).IsUnique().HasDatabaseName("IX_Number");
                    });
            });

        using var context = factory.CreateDbContext();
        var cat = new Cat { Name = "c", Purrs = 5, Tags = { new AnimalTag { Text = "c" } } };
        var dog = new Dog { Name = "d", Tricks = 5, Tags = { new AnimalTag { Text = "d" } } };
        context.AddRange(dog, cat);

        var exception = await SaveFailsAsync<DbUpdateException>(context, async);

        Assert.Contains(dog, exception.Entries.Select(e => e.Entity));
        Assert.Equal((0, 0), (cat.Id, dog.Id));
        Assert.Equal((EntityState.Added, EntityState.Added), (context.Entry(cat).State, context.Entry(dog).State));
        await AssertRowsAsync(factory, NumbersSql);

        dog.Tricks = 6;
        context.Add(new Cat { Name = "e", Purrs = null });
        ListLoggerFactory.Clear();

        Assert.Equal(5, await SaveAsync(context, async));

        AssertInsertStatements("Animals", 1);
        await AssertRowsAsync(factory, NumbersSql, "c 5", "d 6", "e null");
        await AssertRowsAsync(
            factory, """SELECT a."Name", t."Text" FROM "Animals" a JOIN "AnimalTag" t ON t."AnimalId" = a."Id" ORDER BY a."Name" """, "c c", "d d");
        await AssertTrackedAsStoredAsync(context, 5);
    }

    private static IEnumerable<T> Create<T>(int count, Func<int, T> create)
        => Enumerable.Range(1, count).Select(create);

    private static async Task AssertRowsAsync(ContextFactory<DbContext> factory, string sql, params string[] expected)
        => Assert.Equal(expected, await ReadRowsAsync(factory, sql));

    /// <summary>
    ///     The rows as the database has them, with the values separated by a space, and text without quotes.
    /// </summary>
    private static async Task<List<string>> ReadRowsAsync(ContextFactory<DbContext> factory, string sql)
    {
        using var context = factory.CreateDbContext();
        await context.Database.OpenConnectionAsync();
        using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            rows.Add(
                string.Join(
                    " ",
                    Enumerable.Range(0, reader.FieldCount)
                        .Select(i => reader.IsDBNull(i) ? "null" : reader.GetValue(i) is string text ? text : Format(reader.GetValue(i)))));
        }

        return rows;
    }

    private Task<ContextFactory<DbContext>> CreateFactoryAsync(
        Action<ModelBuilder> onModelCreating,
        Action<DbContextOptionsBuilder>? onConfiguring = null,
        Action<DbContext>? seed = null,
        string? sql = null)
        => InitializeNonSharedTest<DbContext>(
            onModelCreating,
            onConfiguring: onConfiguring,
            seed: async context =>
            {
                if (seed != null)
                {
                    seed(context);
                    await context.SaveChangesAsync();
                }

                if (sql != null)
                {
                    await context.Database.ExecuteSqlRawAsync(sql);
                }
            });

    protected class Animal
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public List<AnimalTag> Tags { get; } = [];
    }

    protected class PlainCat : Animal;

    protected class PlainDog : Animal;

    protected class Cat : Animal
    {
        public int? Purrs { get; set; }
    }

    protected class Dog : Animal
    {
        public int? Tricks { get; set; }
    }

    protected class AnimalTag
    {
        public int Id { get; set; }
        public int AnimalId { get; set; }
        public string? Text { get; set; }
    }

    protected abstract class Creature
    {
        public Guid Id { get; set; }
        public string? Code { get; set; }
    }

    protected class Bird : Creature
    {
        public int Wings { get; set; }
        public string? Points { get; set; }
    }

    protected class Fish : Creature
    {
        public int Fins { get; set; }
        public int Score { get; set; }
    }

    protected abstract class Plan
    {
        public int Id { get; set; }
        public int Size { get; set; }
    }

    protected class LongPlan : Plan
    {
        public int A { get; set; }
        public int B { get; set; }
    }

    protected class ShortPlan : Plan
    {
        public int C { get; set; }
        public int D { get; set; }
    }

    protected abstract class Machine
    {
        public int Id { get; set; }
    }

    protected class Crane : Machine
    {
        public int Height { get; set; }
        public int Checks { get; set; }
    }

    protected class Drill : Machine
    {
        public int Depth { get; set; }
        public int Spins { get; set; }
    }

    protected class Engine : Machine
    {
        public int Power { get; set; }
    }

    protected class Fan : Machine
    {
        public int Blades { get; set; }
    }

    protected class Log
    {
        public int Id { get; set; }
        public int Count { get; set; }
    }

    protected abstract class Pair
    {
        public int Id { get; set; }
        public int Position { get; set; }
    }

    protected class First<T> : Pair
    {
        public T Value { get; set; } = default!;
    }

    protected class Second<T> : Pair
    {
        public T Worth { get; set; } = default!;
    }

    protected class Vehicle<TKey>
    {
        public TKey Id { get; set; } = default!;
        public string? Name { get; set; }
    }

    protected class Car<TKey> : Vehicle<TKey>
    {
        public int Doors { get; set; }
    }

    protected class Boat<TKey> : Vehicle<TKey>
    {
        public int Sails { get; set; }
    }

    protected abstract class Shape
    {
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    protected class Circle : Shape
    {
        public Center Center { get; set; } = null!;
    }

    protected class Square : Shape
    {
        public Corner Corner { get; set; } = null!;
    }

    protected class Center
    {
        public int X { get; set; }
        public string? Label { get; set; }
    }

    protected class Corner
    {
        public int Start { get; set; }
        public string? Caption { get; set; }
    }

    protected abstract class Person
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public List<Ball> Balls { get; } = [];
        public List<Kite> Kites { get; } = [];
    }

    protected class Adult : Person;

    protected class Child : Person;

    protected abstract class Toy
    {
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    protected class Ball : Toy
    {
        public int? PlayerId { get; set; }
        public Person? Player { get; set; }
    }

    protected class Kite : Toy
    {
        public int? OwnerId { get; set; }
        public Person? Owner { get; set; }
    }

    protected class Letter
    {
        public int Id { get; set; }
        public string? Title { get; set; }
        public Stamp? Stamp { get; set; }
    }

    protected class Stamp
    {
        public int Id { get; set; }
        public string? Motive { get; set; }
        public int? Price { get; set; }
    }

    protected enum Season
    {
        Spring,
        Summer,
        Winter
    }
}
