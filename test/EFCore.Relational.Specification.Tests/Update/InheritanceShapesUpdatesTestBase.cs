// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Saves changes to entities in TPH, TPT and TPC hierarchies that have parts.
/// </summary>
public abstract class InheritanceShapesUpdatesTestBase(NonSharedFixture fixture) : ShapesUpdatesTestBase(fixture)
{
    public static readonly IEnumerable<object[]> Strategies = [["TPH"], ["TPT"], ["TPC"]];

    // Info and Json are declared on the base type, Toy, Den and Doc on derived types.
    private static void ConfigureAnimals(ModelBuilder modelBuilder, string strategy)
    {
        modelBuilder.Entity<Animal>(b =>
        {
            b.ToTable("Animals");
            b.Property(e => e.Id).ValueGeneratedNever();
            b.ComplexProperty(e => e.Info);
            b.ComplexProperty(e => e.Json, c => c.ToJson());
            if (strategy == "TPT")
            {
                b.UseTptMappingStrategy();
            }
            else if (strategy == "TPC")
            {
                b.UseTpcMappingStrategy();
            }
        });
        modelBuilder.Entity<Cat>(b =>
        {
            b.ComplexProperty(e => e.Toy);
            b.OwnsOne(e => e.Den);
            b.ComplexProperty(e => e.Doc, c => c.ToJson());
        });
        modelBuilder.Entity<Dog>(b => b.ComplexProperty(e => e.Log, c => c.ToJson("Log")));
        modelBuilder.Entity<Puppy>();

        if (strategy != "TPH")
        {
            modelBuilder.Entity<Cat>().ToTable("Cats");
            modelBuilder.Entity<Dog>().ToTable("Dogs");
            modelBuilder.Entity<Puppy>().ToTable("Puppies");
        }
    }

    private static Part CreatePart(string text)
        => new() { Text = text, Number = text.Length };

    private static Animal CreateAnimal(string type, int id = 1, string name = "a")
    {
        Animal animal = type switch
        {
            "Cat" => new Cat
            {
                Lives = 9,
                Toy = CreatePart("toy"),
                Den = new Den { Depth = 3 },
                Doc = CreatePart("doc"),
                Marks = [1, 2]
            },
            "Dog" => new Dog { Bark = "woof", Log = CreatePart("log") },
            "Puppy" => new Puppy { Bark = "yip", Log = CreatePart("puppy log"), Age = 1 },
            _ => new Animal()
        };
        animal.Id = id;
        animal.Name = name;
        animal.Info = CreatePart("info " + type);
        animal.Json = CreatePart("json " + type);
        return animal;
    }

    public static readonly IEnumerable<object[]> FromQueryData =
        (from strategy in new[] { "TPH", "TPT", "TPC" }
         from fromQuery in new[] { false, true }
         select new object[] { strategy, fromQuery }).ToList();

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Change_parts_declared_on_each_level(string strategy, bool fromQuery)
    {
        var changes = new Action<Animal[]>[]
        {
            a => a[0].Name = "n",
            a => ((Puppy)a[0]).Age = 2,
            a => ((Puppy)a[0]).Bark = null,
            a => a[0].Info!.Text = "i2",
            a => a[0].Json!.Number = 0,
            a => ((Puppy)a[0]).Log = null,
            a => ((Cat)a[1]).Toy = null,
            a => ((Cat)a[1]).Den!.Depth = 0,
            a => ((Cat)a[1]).Doc!.Text = null,
            a => ((Cat)a[1]).Marks.Add(3),
            a => (a[0].Info, a[1].Json) = (null, null),
            a => ((Puppy)a[0]).Log = new Part(),
            a => (((Cat)a[1]).Den, ((Cat)a[1]).Doc) = (null, null),
            a => (((Cat)a[1]).Toy, ((Cat)a[1]).Den) = (new Part(), new Den()),
            a => (a[0].Json, ((Cat)a[1]).Lives) = (null, int.MinValue)
        };

        Animal[] After(int count)
        {
            Animal[] animals = [CreateAnimal("Puppy"), CreateAnimal("Cat", 2)];
            foreach (var change in changes.Take(count))
            {
                change(animals);
            }

            return animals;
        }

        return SaveAndCheck(
            mb => ConfigureAnimals(mb, strategy),
            fromQuery,
            () => After(0),
            changes.Select((change, i) => new Step<Animal>((_, l) => change([.. l.OrderBy(e => e.Id)]), () => After(i + 1)))
                .ToArray());
    }

    public static readonly IEnumerable<object[]> ReplaceData =
        (from strategy in new[] { "TPH", "TPT", "TPC" }
         from types in new[] { "Cat Dog", "Dog Cat", "Dog Puppy", "Puppy Dog", "Puppy Cat", "Cat Animal", "Animal Puppy" }
         select new object[] { strategy, types.Split(' ')[0], types.Split(' ')[1] }).ToList();

    [Theory, MemberData(nameof(ReplaceData))]
    public virtual async Task Replace_entity_with_another_type(string strategy, string from, string to)
    {
        var factory = await InitializeShapes(mb => ConfigureAnimals(mb, strategy));
        await Insert(factory, CreateAnimal(from));

        await using var context = factory.CreateDbContext();
        var old = await context.Set<Animal>().SingleAsync();
        context.Remove(old);
        context.Add(CreateAnimal(to, name: "new"));

        if (strategy != "TPH" && from == "Cat")
        {
            // The owned entity shares the table of the old type.
            await KnownFailure.Run(
                "prolepsis-dotnet/efcore#458", "is not mapped to the store object 'Cats'.", () => context.SaveChangesAsync());
            return;
        }

        await context.SaveChangesAsync();

        await Check(factory, context, () => new[] { CreateAnimal(to, name: "new") });

        // Nothing of the old entity is left in the tables, or in the columns that only its type has.
        if (strategy == "TPH")
        {
            var oldColumns = (from, to) switch
            {
                ("Cat", _) => new[] { "Lives", "Doc", "Toy_Text", "Den_Depth", "Marks" },
                ("Puppy", "Cat" or "Animal") => ["Bark", "Log", "Age"],
                ("Dog", "Cat" or "Animal") => ["Bark", "Log"],
                ("Puppy", "Dog") => ["Age"],
                _ => []
            };

            var left = new List<string>();
            foreach (var column in oldColumns)
            {
                if (Assert.Single(await ReadColumn(factory, "Animals", column)) != null)
                {
                    left.Add(column);
                }
            }

            if (oldColumns.Length > 0)
            {
                // The den is an owned entity that is deleted with the cat, which clears its column
                var columns = string.Join(", ", oldColumns.Where(c => c != "Den_Depth"));
                KnownFailure.Run(
                    "prolepsis-dotnet/efcore#633", $"Old values left in: {columns}.",
                    () => Assert.True(left.Count == 0, $"Old values left in: {string.Join(", ", left)}."));
            }
        }
        else
        {
            Assert.Equal(to == "Cat" ? 1 : 0, await CountRows(factory, "Cats"));
            Assert.Equal(to is "Dog" || (strategy == "TPT" && to == "Puppy") ? 1 : 0, await CountRows(factory, "Dogs"));
            Assert.Equal(to == "Puppy" ? 1 : 0, await CountRows(factory, "Puppies"));
            if (strategy == "TPT")
            {
                Assert.Equal(1, await CountRows(factory, "Animals"));
            }
            else
            {
                Assert.Equal(to == "Animal" ? 1 : 0, await CountRows(factory, "Animals"));
            }
        }
    }

    // Bark, declared on Dog, is a concurrency token, so only one type of the replaced pair has it.
    [Theory, InlineData("Cat", "Dog", false), InlineData("Dog", "Cat", false), InlineData("Dog", "Dog", false),
     InlineData("Dog", "Puppy", false), InlineData("Dog", "Cat", true), InlineData("Puppy", "Animal", true),
     InlineData("Dog", "Dog", true)]
    public virtual async Task Replace_entity_of_TPH_type_with_concurrency_token(string from, string to, bool changedElsewhere)
    {
        var factory = await InitializeShapes(
            mb =>
            {
                ConfigureAnimals(mb, "TPH");
                mb.Entity<Dog>().Property(e => e.Bark).IsConcurrencyToken();
            });
        await Insert(factory, CreateAnimal(from));

        await using var context = factory.CreateDbContext();
        var old = await context.Set<Animal>().SingleAsync();

        if (changedElsewhere)
        {
            await using var other = factory.CreateDbContext();
            ((Dog)await other.Set<Animal>().SingleAsync()).Bark = "theirs";
            await other.SaveChangesAsync();
        }

        context.Remove(old);
        context.Add(CreateAnimal(to, name: "new"));

        if (changedElsewhere)
        {
            Func<Task> test = async () =>
            {
                var thrown = false;
                try
                {
                    await context.SaveChangesAsync();
                }
                catch (DbUpdateConcurrencyException)
                {
                    thrown = true;
                }

                Assert.True(thrown, "The token of the deleted entity wasn't checked.");
            };

            // The new type doesn't have the token property.
            await (to == "Dog"
                ? test()
                : KnownFailure.Run("prolepsis-dotnet/efcore#511", "The token of the deleted entity wasn't checked.", test));
        }
        else
        {
            Func<Task> test = async () =>
            {
                await context.SaveChangesAsync();
                await Check(factory, context, () => new[] { CreateAnimal(to, name: "new") });
            };

            // The old type doesn't have the token property.
            await (from == "Cat"
                ? KnownFailure.Run(
                    "prolepsis-dotnet/efcore#510",
                    "The property 'Bark' belongs to the type 'Dog', but is being used with an instance of type 'Cat'.", test)
                : test());
        }
    }

    // All properties are written to all tables, and all rows are deleted, without reading the entity first.
    [Theory, MemberData(nameof(Strategies))]
    public virtual async Task Update_and_remove_detached_derived_entity(string strategy)
    {
        var factory = await InitializeShapes(mb => ConfigureAnimals(mb, strategy));
        await Insert(factory, CreateAnimal("Puppy"), CreateAnimal("Cat", 2));

        static Puppy CreateDetached()
            => new()
            {
                Id = 1,
                Name = null,
                Info = null,
                Json = CreatePart("new json"),
                Bark = "new",
                Log = null,
                Age = 0
            };

        await using (var context = factory.CreateDbContext())
        {
            context.Update(CreateDetached());
            await context.SaveChangesAsync();
            await CheckDatabase<Animal>(factory, () => [CreateDetached(), CreateAnimal("Cat", 2)]);
        }

        await using (var context = factory.CreateDbContext())
        {
            // The owned entity is in the same row, so it has to be attached with its owner.
            context.Remove(new Puppy { Id = 1 });
            context.Remove(new Cat { Id = 2, Den = new Den { Depth = 3 } });
            await context.SaveChangesAsync();
            Assert.Empty(context.ChangeTracker.Entries());
            await CheckDatabase<Animal>(factory, () => []);
        }
    }

    // A dependent of a derived type, and one of the base type.
    [Theory, MemberData(nameof(Strategies))]
    public virtual async Task Add_move_and_delete_principals_and_dependents(string strategy)
    {
        var factory = await InitializeShapes(
            mb =>
            {
                ConfigureAnimals(mb, strategy);
                mb.Entity<Collar>(b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.HasOne<Dog>().WithMany().HasForeignKey(e => e.DogId).OnDelete(DeleteBehavior.Cascade);
                    b.HasOne<Animal>().WithMany().HasForeignKey(e => e.AnimalId).OnDelete(DeleteBehavior.ClientSetNull);
                });
            });

        await using var context = factory.CreateDbContext();

        var dog = CreateAnimal("Dog");
        context.AddRange(
            new Collar { Id = 1, DogId = 1, AnimalId = 2 },
            new Collar { Id = 2, DogId = 1, AnimalId = 1 },
            CreateAnimal("Animal", 2),
            dog);
        await context.SaveChangesAsync();
        await CheckCollars("1:1:2 2:1:1");

        // A new principal takes over one dependent, the old principal is deleted with the other one.
        context.Add(CreateAnimal("Puppy", 3));
        var collars = await context.Set<Collar>().OrderBy(e => e.Id).ToListAsync();
        collars[0].DogId = 3;
        collars[0].AnimalId = 3;
        context.Remove(dog);
        await context.SaveChangesAsync();
        await CheckCollars("1:3:3");

        // The principal is replaced by one of another type with the same key.
        var second = await context.Set<Animal>().SingleAsync(e => e.Id == 2);
        context.Remove(second);
        context.Add(CreateAnimal("Puppy", 2));
        collars[0].DogId = 2;
        collars[0].AnimalId = 2;
        await context.SaveChangesAsync();
        await CheckCollars("1:2:2");

        await CheckDatabase<Animal>(factory, () => [CreateAnimal("Puppy", 2), CreateAnimal("Puppy", 3)]);
        Assert.Equal(0, await context.SaveChangesAsync());

        async Task CheckCollars(string expected)
        {
            await using var freshContext = factory.CreateDbContext();
            Assert.Equal(
                expected,
                string.Join(
                    " ",
                    await freshContext.Set<Collar>().OrderBy(e => e.Id)
                        .Select(e => e.Id + ":" + e.DogId + ":" + e.AnimalId).ToListAsync()));
            Assert.All(context.ChangeTracker.Entries(), e => Assert.Equal(EntityState.Unchanged, e.State));
        }
    }

    public class Animal
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public Part? Info { get; set; }
        public Part? Json { get; set; }
    }

    public class Cat : Animal
    {
        public int Lives { get; set; }
        public Part? Toy { get; set; }
        public Den? Den { get; set; }
        public Part? Doc { get; set; }
        public List<int> Marks { get; set; } = [];
    }

    public class Dog : Animal
    {
        public string? Bark { get; set; }
        public Part? Log { get; set; }
    }

    public class Puppy : Dog
    {
        public int Age { get; set; }
    }

    public class Part
    {
        public string? Text { get; set; }
        public int Number { get; set; }
    }

    public class Den
    {
        public int Depth { get; set; }
    }

    public class Collar
    {
        public int Id { get; set; }
        public int? DogId { get; set; }
        public int? AnimalId { get; set; }
    }
}
