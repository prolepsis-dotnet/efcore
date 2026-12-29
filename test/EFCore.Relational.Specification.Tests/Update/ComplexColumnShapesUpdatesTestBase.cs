// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Saves changes to complex types that are mapped to columns of the entity's table.
/// </summary>
public abstract class ComplexColumnShapesUpdatesTestBase(NonSharedFixture fixture) : ShapesUpdatesTestBase(fixture)
{
    public static readonly IEnumerable<object[]> FromQueryData = [[false], [true]];

    protected static void ConfigureCar(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Car>(b =>
        {
            b.Property(e => e.Id).ValueGeneratedNever();
            b.ComplexProperty(e => e.Engine, c => c.ComplexProperty(x => x.Turbo));
            b.ComplexProperty(e => e.Spare, c => c.ComplexProperty(x => x.Turbo));
            b.ComplexProperty(e => e.Location);
        });

    protected static Car CreateCar()
        => new()
        {
            Id = 1,
            Name = "car",
            Color = "red",
            Engine = new Engine { Power = 1, Name = "e", Turbo = new Turbo { Stage = 2, Maker = "m" } },
            Spare = new Engine { Power = 3, Name = "s" },
            Location = new Point { X = 4, Y = 5 }
        };

    private static Func<Car[]> Expect(Action<Car> change)
        => () =>
        {
            var car = CreateCar();
            change(car);
            return [car];
        };

    [Theory, InlineData("to null"), InlineData("from null"), InlineData("replace"), InlineData("nested to null"),
     InlineData("struct"), InlineData("struct to null"), InlineData("in place")]
    public virtual async Task Reject_changes_to_complex_property(string change)
    {
        Car CreateOriginal()
        {
            var car = CreateCar();
            if (change == "from null")
            {
                car.Engine = null;
            }

            return car;
        }

        var factory = await InitializeShapes(ConfigureCar);
        await Insert(factory, CreateOriginal());

        await using var context = factory.CreateDbContext();
        var tracked = await context.Set<Car>().SingleAsync();
        switch (change)
        {
            case "to null":
                tracked.Engine = null;
                break;
            case "from null":
                tracked.Engine = new Engine { Power = 9 };
                break;
            case "replace":
                tracked.Engine = new Engine { Power = 9, Name = "new" };
                break;
            case "nested to null":
                tracked.Engine!.Turbo = null;
                break;
            case "struct":
                tracked.Location = new Point { X = 40, Y = 50 };
                break;
            case "struct to null":
                tracked.Location = null;
                break;
            default:
                tracked.Engine!.Turbo!.Stage = 7;
                tracked.Spare.Name = null;
                break;
        }

        if (change == "struct")
        {
            KnownFailure.Run(
                "prolepsis-dotnet/efcore#418", "Point.<X>k__BackingField' is not defined for type 'System.Nullable`1",
                () => context.Entry(tracked).State = EntityState.Unchanged);
            return;
        }

        context.Entry(tracked).State = EntityState.Unchanged;

        Assert.False(context.ChangeTracker.HasChanges());
        await Check(factory, context, () => new[] { CreateOriginal() });

        // A change after the rejected one is saved.
        tracked.Spare.Power = 33;
        await context.SaveChangesAsync();
        var expected = CreateOriginal();
        expected.Spare.Power = 33;
        await Check(factory, context, () => new[] { expected });
    }

    // The discriminator of a complex type is a shadow property.
    [Theory, MemberData(nameof(FromQueryData))]
    public virtual async Task Save_complex_type_with_discriminator_several_times(bool fromQuery)
    {
        var factory = await InitializeShapes(
            mb => mb.Entity<Car>(b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.ComplexProperty(
                    e => e.Engine, c =>
                    {
                        c.HasDiscriminator();
                        c.ComplexProperty(x => x.Turbo, t => t.HasDiscriminator());
                    });
                b.ComplexProperty(e => e.Spare, c => c.ComplexProperty(x => x.Turbo));
                b.ComplexProperty(e => e.Location);
            }));

        await using var context = factory.CreateDbContext();
        Car car;
        if (fromQuery)
        {
            await Insert(factory, CreateCar());
            car = await context.Set<Car>().SingleAsync();
        }
        else
        {
            car = CreateCar();
            context.Add(car);
            await context.SaveChangesAsync();
        }

        // The number of the save after which there were still changes, where 0 is the insert or the load.
        var changedAfter = new List<int>();
        var saves = 0;
        void AddIfChanged()
        {
            if (context.ChangeTracker.HasChanges())
            {
                changedAfter.Add(saves);
            }
        }

        AddIfChanged();
        var expected = CreateCar();
        foreach (var change in new Action<Car>[]
                 {
                     e => e.Name = "n",
                     e => e.Engine!.Turbo!.Stage = 6,
                     e => e.Engine = null,
                     e => e.Name = "m",
                     e => e.Engine = new Engine { Power = 8 },
                     e => e.Engine!.Turbo = new Turbo(),
                     e => e.Engine!.Turbo = null,
                     e => e.Color = "blue"
                 })
        {
            change(car);
            change(expected);
            await context.SaveChangesAsync();
            await CheckDatabase(factory, () => new[] { expected });
            Assert.Equal(Dump(expected), Dump(car));
            saves++;
            AddIfChanged();
        }

        // The original value of a shadow discriminator isn't kept, so after an insert, and after the complex property was null,
        // the entity always looks changed.
        KnownFailure.Run(
            "prolepsis-dotnet/efcore#144", $"Still changed after saves {(fromQuery ? "5,6,7,8" : "0,1,2,5,6,7,8")}.",
            () => Assert.True(changedAfter.Count == 0, $"Still changed after saves {string.Join(",", changedAfter)}."));
    }

    // A nullable struct, and a nullable complex type that has a nullable complex type with a value type inside.
    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Change_nullable_complex_types_between_null_default_and_values(bool fromQuery)
    {
        static Car With(Point? location, Engine? engine)
        {
            var car = CreateCar();
            car.Location = location;
            car.Engine = engine;
            return car;
        }

        Step<Car> Set(Point? location, Func<Engine?> engine, bool hasChanges = true)
            => new(
                (_, l) =>
                {
                    l[0].Location = location;
                    l[0].Engine = engine();
                },
                () => [With(location, engine())],
                hasChanges);

        return SaveAndCheck(
            ConfigureCar,
            fromQuery,
            () => [CreateCar()],
            Set(null, () => null),
            Set(null, () => null, hasChanges: false),
            Set(new Point(), () => new Engine()),
            Set(new Point(), () => new Engine(), hasChanges: false),
            Set(new Point { Y = -1 }, () => new Engine { Turbo = new Turbo() }),
            Set(new Point { X = int.MinValue, Y = int.MaxValue }, () => new Engine { Turbo = new Turbo { Stage = int.MinValue } }),
            Set(new Point { X = int.MinValue, Y = 0 }, () => new Engine()),
            Set(null, () => new Engine { Turbo = new Turbo { Maker = "" } }),
            Set(new Point(), () => null),
            Set(null, () => new Engine { Name = "" }));
    }

    // Two complex properties of one entity use the same columns, so their values must be the same.
    [Theory, InlineData("both"), InlineData("first"), InlineData("second"), InlineData("different")]
    public virtual async Task Change_complex_properties_that_share_columns(string changed)
    {
        var factory = await InitializeShapes(
            mb => mb.Entity<Pair>(b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.ComplexProperty(
                    e => e.First, c =>
                    {
                        c.Property(p => p.Stage).HasColumnName("Stage");
                        c.Property(p => p.Maker).HasColumnName("Maker");
                    });
                b.ComplexProperty(
                    e => e.Second, c =>
                    {
                        c.Property(p => p.Stage).HasColumnName("Stage");
                        c.Property(p => p.Maker).HasColumnName("Maker");
                    });
            }));

        static Pair CreatePair(int first, int second)
            => new() { Id = 1, First = new Turbo { Stage = first }, Second = new Turbo { Stage = second } };

        await Insert(factory, CreatePair(1, 1));

        await using var context = factory.CreateDbContext();
        var pair = await context.Set<Pair>().SingleAsync();
        if (changed != "second")
        {
            pair.First.Stage = 2;
        }

        if (changed != "first")
        {
            pair.Second.Stage = changed == "different" ? 3 : 2;
        }

        if (changed == "both")
        {
            await context.SaveChangesAsync();
            await Check(factory, context, () => new[] { CreatePair(2, 2) });
            return;
        }

        // Saving only one of two different values for a column would lose the other one.
        if (changed == "different")
        {
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync());
            Assert.Contains("'{Stage: 2}' and '{Stage: 3}' for the column 'Stage'", exception.Message);
            await CheckDatabase(factory, () => new[] { CreatePair(1, 1) });
            return;
        }

        // A change on one side only is saved, as with a column that two entities share. The other side keeps its old value in the
        // context.
        await context.SaveChangesAsync();
        await CheckDatabase(factory, () => new[] { CreatePair(2, 2) });
        Assert.All(context.ChangeTracker.Entries(), e => Assert.Equal(EntityState.Unchanged, e.State));
        Assert.Equal(0, await context.SaveChangesAsync());
    }

    public class Pair
    {
        public int Id { get; set; }
        public Turbo First { get; set; } = null!;
        public Turbo Second { get; set; } = null!;
    }

    public class CarDto
    {
        public int Id { get; set; }
        public string? Color { get; set; }
        public string? Name { get; set; }
        public EngineDto? Engine { get; set; }
        public EngineDto? Spare { get; set; }
    }

    public class EngineDto
    {
        public string? Name { get; set; }
        public int Power { get; set; }
        public TurboDto? Turbo { get; set; }
    }

    public class TurboDto
    {
        public string? Maker { get; set; }
        public int Stage { get; set; }
    }

    private static CarDto CreateDto(string content)
        => new()
        {
            Id = 1,
            Color = "dto color",
            Name = "dto name",
            Engine = content switch
            {
                "null engine" => null,
                "null turbo" => new EngineDto { Name = "dto", Power = 10 },
                _ => new EngineDto { Name = "dto", Power = 10, Turbo = new TurboDto { Maker = "dm", Stage = 20 } }
            },
            Spare = new EngineDto { Name = "ds", Power = 30 }
        };

    private static Dictionary<string, object?> ToDictionary(CarDto dto)
    {
        static Dictionary<string, object?>? Engine(EngineDto? engine)
            => engine == null
                ? null
                : new Dictionary<string, object?>
                {
                    ["Name"] = engine.Name,
                    ["Power"] = engine.Power,
                    ["Turbo"] = engine.Turbo == null
                        ? null
                        : new Dictionary<string, object?> { ["Maker"] = engine.Turbo.Maker, ["Stage"] = engine.Turbo.Stage }
                };

        return new Dictionary<string, object?>
        {
            ["Id"] = dto.Id,
            ["Color"] = dto.Color,
            ["Name"] = dto.Name,
            ["Engine"] = Engine(dto.Engine),
            ["Spare"] = Engine(dto.Spare)
        };
    }

    private static Car Apply(CarDto dto)
    {
        static Engine? Engine(EngineDto? engine)
            => engine == null
                ? null
                : new Engine
                {
                    Name = engine.Name,
                    Power = engine.Power,
                    Turbo = engine.Turbo == null ? null : new Turbo { Maker = engine.Turbo.Maker, Stage = engine.Turbo.Stage }
                };

        var car = CreateCar();
        (car.Color, car.Name, car.Engine, car.Spare) = (dto.Color, dto.Name, Engine(dto.Engine), Engine(dto.Spare)!);
        return car;
    }

    public static readonly IEnumerable<object[]> SetValuesData =
        (from content in new[] { "full", "null turbo", "null engine" }
         from dictionary in new[] { false, true }
         select new object[] { content, dictionary }).ToList();

    // SetValues with an object that isn't the entity type, and has objects for the complex properties.
    [Theory, MemberData(nameof(SetValuesData))]
    public virtual async Task SetValues_with_nested_objects_on_the_entry(string content, bool dictionary)
    {
        var factory = await InitializeShapes(ConfigureCar);
        await Insert(factory, CreateCar());

        await using var context = factory.CreateDbContext();
        var car = await context.Set<Car>().SingleAsync();

        await RunSetValues(
            content, dictionary, clone: false, async () =>
            {
                if (dictionary)
                {
                    context.Entry(car).CurrentValues.SetValues(ToDictionary(CreateDto(content)));
                }
                else
                {
                    // A debug build asserts, and a release build throws NullReferenceException at the same place.
                    try
                    {
                        context.Entry(car).CurrentValues.SetValues(CreateDto(content));
                    }
                    catch (UnreachableException e) when (e.Message.Contains("is not a collection"))
                    {
                        Assert.Fail("SetValues threw for a nested object of the DTO.");
                    }
                    catch (NullReferenceException e) when (e.StackTrace!.Contains("CreateComplexObjectFromDto"))
                    {
                        Assert.Fail("SetValues threw for a nested object of the DTO.");
                    }
                }

                await context.SaveChangesAsync();

                // There's no Location in the object, so it keeps its value.
                await CheckValues(factory, context, Apply(CreateDto(content)));
            });
    }

    // The same, but the values go to a clone first. The entity type and the complex type both have a property "Name".
    [Theory, MemberData(nameof(SetValuesData))]
    public virtual async Task SetValues_with_nested_objects_on_a_clone(string content, bool dictionary)
    {
        var factory = await InitializeShapes(ConfigureCar);
        await Insert(factory, CreateCar());

        await using var context = factory.CreateDbContext();
        var car = await context.Set<Car>().SingleAsync();
        var clone = context.Entry(car).CurrentValues.Clone();

        await RunSetValues(
            content, dictionary, clone: true, async () =>
            {
                if (dictionary)
                {
                    clone.SetValues(ToDictionary(CreateDto(content)));
                }
                else
                {
                    clone.SetValues(CreateDto(content));
                }

                context.Entry(car).CurrentValues.SetValues(clone);
                await context.SaveChangesAsync();

                await CheckValues(factory, context, Apply(CreateDto(content)));
            });
    }

    private async Task CheckValues(ContextFactory<DbContext> factory, DbContext context, Car expected)
    {
        await using (var freshContext = factory.CreateDbContext())
        {
            var stored = await freshContext.Set<Car>().SingleAsync();
            Assert.True(Dump(expected) == Dump(stored), $"Saved {Describe(stored)} instead of {Describe(expected)}.");
        }

        await Check(factory, context, () => new[] { expected });
    }

    private static string Describe(Car car)
    {
        static string Engine(Engine? e)
            => e == null ? "null" : $"{e.Name}:{e.Power}:{(e.Turbo == null ? "null" : $"{e.Turbo.Maker}:{e.Turbo.Stage}")}";

        return $"[{car.Name}, {car.Color}, engine {Engine(car.Engine)}, spare {Engine(car.Spare)}, "
            + $"location {(car.Location == null ? "null" : "set")}]";
    }

    private static Task RunSetValues(string content, bool dictionary, bool clone, Func<Task> test)
    {
        var failure = (content, dictionary, clone) switch
        {
            // On the entry, nested objects that aren't complex types can't be used at all.
            (_, false, false) => "SetValues threw for a nested object of the DTO.",
            // On a clone, the values of the nested objects are ignored, and the root's "Name" is put into the complex types.
            ("full", false, true) => "Saved [dto name, dto color, engine dto name:1:m:2, spare dto name:3:null, location set]",
            ("null turbo", false, true) => "Saved [dto name, dto color, engine dto name:1:null, spare dto name:3:null, location set]",
            ("null engine", false, true) => "Saved [dto name, dto color, engine null, spare dto name:3:null, location set]",
            // On a clone, a complex property that the dictionary doesn't have becomes null.
            ("full", true, true) => "Saved [dto name, dto color, engine dto:10:dm:20, spare ds:30:null, location null]",
            ("null turbo", true, true) => "Saved [dto name, dto color, engine dto:10:null, spare ds:30:null, location null]",
            ("null engine", true, true) => "Saved [dto name, dto color, engine null, spare ds:30:null, location null]",
            _ => null
        };

        return failure == null ? test() : KnownFailure.Run(
                (dictionary, clone) switch
                {
                    (_, false) => "dotnet/efcore#40067",
                    (false, _) => "prolepsis-dotnet/efcore#506",
                    _ => "prolepsis-dotnet/efcore#242"
                },
                failure, test);
    }

    [Theory, MemberData(nameof(AllValueNames))]
    public virtual async Task Change_only_one_value_of_complex_type(string name)
    {
        var factory = await InitializeShapes(ConfigureValueHolder);
        await Insert(factory, CreateValueHolder());

        var failures = new List<string>();
        foreach (var value in AllValues.GetValues(name))
        {
            await TryChange(d => d.Column, "column");
            await TryChange(d => d.Elements[1], "element");

            async Task TryChange(Func<ValueHolder, AllValues> getTarget, string where)
            {
                try
                {
                    string before;
                    await using (var context = factory.CreateDbContext())
                    {
                        var holder = await context.Set<ValueHolder>().SingleAsync();
                        getTarget(holder).With(name, value);
                        before = Dump(holder);
                        await context.SaveChangesAsync();
                        Assert.Equal(0, await context.SaveChangesAsync());
                    }

                    await using (var context = factory.CreateDbContext())
                    {
                        if (before != Dump(await context.Set<ValueHolder>().SingleAsync()))
                        {
                            failures.Add($"{where} {Dump(value)}: different value");
                        }
                    }
                }
                catch (Exception e)
                {
                    failures.Add($"{where} {Dump(value)}: {(e.InnerException ?? e).GetType().Name}");

                    await using var context = factory.CreateDbContext();
                    await context.Set<ValueHolder>().ExecuteDeleteAsync();
                    context.Add(CreateValueHolder());
                    await context.SaveChangesAsync();
                }
            }
        }

        Assert.True(failures.Count == 0, "Failed: " + string.Join("; ", failures) + ".");
    }

    private static ValueHolder CreateValueHolder()
        => new() { Id = 1, Column = AllValues.Create(), Elements = [AllValues.Create(), AllValues.Create(), AllValues.Create()] };

    private static void ConfigureValueHolder(ModelBuilder modelBuilder)
        => modelBuilder.Entity<ValueHolder>(b =>
        {
            b.Property(e => e.Id).ValueGeneratedNever();
            b.ComplexProperty(
                e => e.Column, c => ConfigureAllValues(
                    (n, p, s) =>
                    {
                        c.Property(n).Metadata.SetPrecision(p);
                        c.Property(n).Metadata.SetScale(s);
                    },
                    (n, v) => c.Property(n).Metadata.SetValueConverter(v)));
            b.ComplexCollection(
                e => e.Elements, c =>
                {
                    c.ToJson();
                    ConfigureAllValues(
                        (n, p, s) =>
                        {
                            c.Property(n).Metadata.SetPrecision(p);
                            c.Property(n).Metadata.SetScale(s);
                        },
                        (n, v) => c.Property(n).Metadata.SetValueConverter(v));
                });
        });

    // A complex type that is a dictionary.
    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Change_property_bag_complex_type(bool fromQuery)
    {
        static Dictionary<string, object?> Bag(int count, string? text)
            => new() { ["Count"] = count, ["Text"] = text };

        static Holder Create(Dictionary<string, object?>? optional, int count = 1, string? text = "a")
            => new() { Id = 1, Optional = optional, Required = Bag(count, text)! };

        return SaveAndCheck(
            mb => mb.Entity<Holder>(b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.ComplexProperty(
                    e => e.Required, c =>
                    {
                        c.Property<int>("Count");
                        c.Property<string>("Text");
                    });
                b.ComplexProperty(
                    e => e.Optional, c =>
                    {
                        c.Property<int>("Count");
                        c.Property<string>("Text");
                    });
            }),
            fromQuery,
            () => [Create(Bag(2, "b"))],
            new Step<Holder>((_, l) => l[0].Required["Count"] = 5, () => [Create(Bag(2, "b"), 5)]),
            new Step<Holder>((_, l) => l[0].Required["Text"] = null!, () => [Create(Bag(2, "b"), 5, null)]),
            new Step<Holder>((_, l) => l[0].Optional!["Count"] = 0, () => [Create(Bag(0, "b"), 5, null)]),
            new Step<Holder>((_, l) => l[0].Optional = null, () => [Create(null, 5, null)]),
            new Step<Holder>((_, l) => l[0].Optional = Bag(0, null), () => [Create(Bag(0, null), 5, null)]),
            new Step<Holder>(
                (_, l) => l[0].Required = Bag(5, null)!, () => [Create(Bag(0, null), 5, null)], HasChanges: false));
    }

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual async Task Change_complex_values_and_change_them_back(bool fromQuery)
    {
        var factory = await InitializeShapes(ConfigureCar);
        await using var context = factory.CreateDbContext();
        Car car;
        if (fromQuery)
        {
            await Insert(factory, CreateCar());
            car = await context.Set<Car>().SingleAsync();
        }
        else
        {
            car = CreateCar();
            context.Add(car);
            await context.SaveChangesAsync();
        }

        // Without DetectChanges in between, nothing has changed.
        var engine = car.Engine!;
        engine.Power = 100;
        engine.Power = 1;
        car.Engine = null;
        car.Engine = CreateCar().Engine;
        car.Location = null;
        car.Location = new Point { X = 4, Y = 5 };
        Assert.False(context.ChangeTracker.HasChanges());
        await Check(factory, context, () => new[] { CreateCar() });

        // With DetectChanges in between, the values must still be the right ones after saving.
        car.Engine = null;
        context.ChangeTracker.DetectChanges();
        car.Engine = engine;
        car.Location = null;
        context.ChangeTracker.DetectChanges();
        car.Location = new Point { X = 4, Y = 5 };
        await context.SaveChangesAsync();
        var expected = CreateCar();
        await Check(factory, context, () => new[] { expected });
    }

    public class Car
    {
        public int Id { get; set; }
        public string? Color { get; set; }
        public string? Name { get; set; }
        public Engine? Engine { get; set; }
        public Engine Spare { get; set; } = null!;
        public Point? Location { get; set; }
    }

    public class Engine
    {
        public string? Name { get; set; }
        public int Power { get; set; }
        public Turbo? Turbo { get; set; }
    }

    public class Turbo
    {
        public string? Maker { get; set; }
        public int Stage { get; set; }
    }

    public struct Point
    {
        public int X { get; set; }
        public int Y { get; set; }
    }

    public class ValueHolder
    {
        public int Id { get; set; }
        public AllValues Column { get; set; } = null!;
        public List<AllValues> Elements { get; set; } = [];
    }

    public class Holder
    {
        public int Id { get; set; }
        public Dictionary<string, object?>? Optional { get; set; }
        public Dictionary<string, object> Required { get; set; } = null!;
    }
}
