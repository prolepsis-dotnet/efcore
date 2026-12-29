// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.ComponentModel.DataAnnotations.Schema;

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Saves changes to owned types that are mapped to the owner's table or to their own tables.
/// </summary>
public abstract class OwnedTableShapesUpdatesTestBase(NonSharedFixture fixture) : ShapesUpdatesTestBase(fixture)
{
    public static readonly IEnumerable<object[]> FromQueryData = [[false], [true]];

    // Home is in the owner's table, Work and the phones are in their own tables.
    protected static void ConfigurePerson(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Person>(b =>
        {
            b.Property(e => e.Id).ValueGeneratedNever();
            b.OwnsOne(e => e.Home, a => a.OwnsOne(x => x.Geo));
            b.OwnsOne(
                e => e.Work, a =>
                {
                    a.ToTable("Work");
                    a.OwnsOne(x => x.Geo);
                });
            b.OwnsMany(
                e => e.Phones, a =>
                {
                    a.ToTable("Phones");
                    a.Property(p => p.Id).ValueGeneratedNever();
                });
        });

    protected static Person CreatePerson(int id, string prefix)
        => new()
        {
            Id = id,
            Name = prefix,
            Home = new Address { Street = prefix + "-home", Number = id, Geo = new Geo { Lat = id } },
            Work = new Address { Street = prefix + "-work", Number = id * 10, Geo = new Geo { Lat = id * 10 } },
            Phones = [new Phone { Id = 1, Text = prefix + "-1" }, new Phone { Id = 2, Text = prefix + "-2" }]
        };

    // The owner is deleted and a new one with the same key is added, with owned entities that are reused, new or missing.
    [Theory, InlineData("reused"), InlineData("new"), InlineData("equal"), InlineData("null"), InlineData("reused swapped"),
     InlineData("reused Work without Geo"), InlineData("reused phones")]
    public virtual async Task Replace_owner_with_same_key(string owned)
    {
        Person Expected()
        {
            var original = CreatePerson(1, "old");
            return owned switch
            {
                "reused" or "equal" => new Person
                {
                    Id = 1,
                    Name = "new",
                    Home = original.Home,
                    Work = original.Work,
                    Phones = original.Phones
                },
                "reused swapped" => new Person { Id = 1, Name = "new", Home = original.Work, Work = original.Home },
                "null" => new Person { Id = 1, Name = "new" },
                "reused Work without Geo" => With(CreatePerson(1, "new"), p => p.Work = WithoutGeo(original).Work),
                "reused phones" => With(CreatePerson(1, "new"), p => p.Phones = original.Phones),
                _ => CreatePerson(1, "new")
            };
        }

        static Person With(Person person, Action<Person> change)
        {
            change(person);
            return person;
        }

        static Person WithoutGeo(Person person)
            => With(person, p => p.Work!.Geo = null);

        var factory = await InitializeShapes(ConfigurePerson);
        var seed = CreatePerson(1, "old");
        await Insert(factory, owned == "reused Work without Geo" ? WithoutGeo(seed) : seed);

        await using var context = factory.CreateDbContext();
        var person = await context.Set<Person>().SingleAsync();

        context.Remove(person);
        var replacement = owned switch
        {
            "reused" => new Person { Id = 1, Name = "new", Home = person.Home, Work = person.Work, Phones = [.. person.Phones] },
            "reused swapped" => new Person { Id = 1, Name = "new", Home = person.Work, Work = person.Home },
            "reused Work without Geo" => With(CreatePerson(1, "new"), p => p.Work = person.Work),
            "reused phones" => With(CreatePerson(1, "new"), p => p.Phones = [.. person.Phones]),
            _ => Expected()
        };

        await RunReplace(
            owned, async () =>
            {
                context.Add(replacement);
                try
                {
                    await context.SaveChangesAsync();
                }
                catch (DbUpdateException e) when (IsDuplicateKey(e, owned == "reused phones" ? "Phones" : "Work"))
                {
                    Assert.Fail("The row of a reused owned entity was inserted again.");
                }

                await Check(factory, context, () => new[] { Expected() });
            });
    }

    // The messages of SQLite and SQL Server for a row that is already there.
    private static bool IsDuplicateKey(DbUpdateException exception, string table)
        => exception.InnerException is { Message: var message }
            && (message.Contains($"UNIQUE constraint failed: {table}.") || message.Contains($"constraint 'PK_{table}'"));

    private static Task RunReplace(string owned, Func<Task> test)
        => owned switch
        {
            "reused" => KnownFailure.Run(
                "prolepsis-dotnet/efcore#507, prolepsis-dotnet/efcore#508",
                "is marked as 'Deleted', but the instance of entity type 'Person.Work#Address' with the key value '{PersonId: 1}' is marked as 'Added'",
                test),
            "reused Work without Geo" or "reused phones"
                => KnownFailure.Run("prolepsis-dotnet/efcore#508", "The row of a reused owned entity was inserted again.", test),
            _ => test()
        };

    // Owned instances move between the navigations of one owner. They can't move to another owner, because the key of the owner
    // is part of their key.
    [Theory, InlineData("Home and Work", false), InlineData("Home and Work", true), InlineData("Geo", false), InlineData("Geo", true),
     InlineData("Home and Work, and their Geo", false), InlineData("Home and Work, and their Geo", true)]
    public virtual async Task Swap_owned_entities_of_one_owner(string swapped, bool fromQuery)
    {
        static void Swap(Person person, string swapped)
        {
            if (swapped != "Geo")
            {
                (person.Home, person.Work) = (person.Work, person.Home);
            }

            if (swapped != "Home and Work")
            {
                (person.Home!.Geo, person.Work!.Geo) = (person.Work.Geo, person.Home.Geo);
            }
        }

        var factory = await InitializeShapes(ConfigurePerson);
        await using var context = factory.CreateDbContext();
        Person person;
        if (fromQuery)
        {
            await Insert(factory, CreatePerson(1, "a"));
            person = await context.Set<Person>().SingleAsync();
        }
        else
        {
            person = CreatePerson(1, "a");
            context.Add(person);
            await context.SaveChangesAsync();
        }

        var expected = CreatePerson(1, "a");
        for (var i = 0; i < 2; i++)
        {
            Swap(person, swapped);
            Swap(expected, swapped);
            await context.SaveChangesAsync();
            await Check(factory, context, () => new[] { expected });

            // The swapped entities can be changed and saved.
            person.Home!.Number += 100;
            expected.Home!.Number += 100;
            person.Work!.Geo!.Lat += 100;
            expected.Work!.Geo!.Lat += 100;
            await context.SaveChangesAsync();
            await Check(factory, context, () => new[] { expected });
        }
    }

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Set_owned_entities_to_null_to_default_values_and_back(bool fromQuery)
    {
        static Person With(Func<Address?> home, Func<Address?> work)
        {
            var person = CreatePerson(1, "a");
            person.Home = home();
            person.Work = work();
            return person;
        }

        Step<Person> Set(Func<Address?> home, Func<Address?> work, bool? hasChanges = true)
            => new(
                (_, l) => (l[0].Home, l[0].Work) = (home(), work()),
                () => [With(home, work)],
                hasChanges);

        return SaveAndCheck(
            ConfigurePerson,
            fromQuery,
            () => [CreatePerson(1, "a")],
            Set(() => null, () => null),
            Set(() => null, () => null, hasChanges: false),
            Set(() => new Address(), () => new Address()),
            // New instances with equal values. Nothing says whether that is a change.
            Set(() => new Address(), () => new Address(), hasChanges: null),
            Set(() => new Address { Geo = new Geo() }, () => new Address { Geo = new Geo() }),
            Set(() => new Address { Street = "" }, () => null),
            Set(() => null, () => new Address { Street = "", Number = int.MinValue }),
            Set(() => new Address { Geo = new Geo { Lat = int.MaxValue } }, () => new Address { Street = "\"'\\\u00e9" }));
    }

    // The owner and the owned type share a column, so the two values must be the same.
    [Theory, InlineData("null and keep"), InlineData("null and change"), InlineData("new and change"),
     InlineData("change both"), InlineData("change owner only"), InlineData("change owned only")]
    public virtual async Task Optional_owned_type_that_shares_a_column_with_the_owner(string change)
    {
        var factory = await InitializeShapes(
            mb => mb.Entity<Person>(b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.Ignore(e => e.Work);
                b.Ignore(e => e.Phones);
                b.Property(e => e.Name).HasColumnName("Title");
                b.OwnsOne(
                    e => e.Home, a =>
                    {
                        a.Ignore(x => x.Geo);
                        a.Property(x => x.Title).HasColumnName("Title");
                    });
            }));

        static Person Create(string name, string? title, int? number)
            => new()
            {
                Id = 1,
                Name = name,
                Home = number == null ? null : new Address { Title = title, Number = number.Value }
            };

        await Insert(factory, change == "new and change" ? Create("a", null, null) : Create("a", "a", 1));

        await using var context = factory.CreateDbContext();
        var person = await context.Set<Person>().SingleAsync();

        switch (change)
        {
            case "null and keep":
                person.Home = null;
                break;
            case "null and change":
                person.Home = null;
                person.Name = "b";
                break;
            case "new and change":
                person.Home = new Address { Title = "b", Number = 2 };
                person.Name = "b";
                break;
            case "change both":
                person.Home!.Title = "b";
                person.Name = "b";
                break;
            case "change owner only":
                person.Name = "b";
                break;
            default:
                person.Home!.Title = "b";
                break;
        }

        // When only one side of the column changes, its value is written. The other side keeps the old value in the context.
        if (change is "change owner only" or "change owned only")
        {
            await context.SaveChangesAsync();
            await CheckDatabase(factory, () => new[] { Create("b", "b", 1) });
            Assert.Equal(0, await context.SaveChangesAsync());
            return;
        }

        if (change == "null and change")
        {
            // Nothing says that removing the owned entity and changing the shared value at once isn't possible.
            await KnownFailure.Run(
                "prolepsis-dotnet/efcore#143",
                "have different property values '{Name: b}' and '{Title: a}' for the column 'Title'.", async () =>
                {
                    await context.SaveChangesAsync();
                    await Check(factory, context, () => new[] { Create("b", null, null) });
                });
            return;
        }

        if (change == "null and keep")
        {
            // Removing the owned entity writes null to the column, although the owner still has its value.
            await KnownFailure.Run(
                "prolepsis-dotnet/efcore#143", "The owner's value of the shared column was lost.", async () =>
                {
                    await context.SaveChangesAsync();
                    var title = Assert.Single(await ReadColumn(factory, "Person", "Title"));
                    Assert.True(title == "a", "The owner's value of the shared column was lost.");
                    await Check(factory, context, () => new[] { Create("a", null, null) });
                });
            return;
        }

        await context.SaveChangesAsync();

        await Check(
            factory, context, () => new[]
            {
                change switch
                {
                    "new and change" => Create("b", "b", 2),
                    _ => Create("b", "b", 1)
                }
            });
    }

    // Only a row of an owned entity is written, and the concurrency token of the owner has been changed by another context.
    // A token is checked when an instance of its entity type is updated or deleted, and the owner isn't.
    [Theory, InlineData("add"), InlineData("change"), InlineData("remove"), InlineData("change nothing")]
    public virtual async Task Change_owned_rows_when_the_token_of_the_owner_has_changed(string change)
    {
        var factory = await InitializeShapes(
            mb =>
            {
                ConfigurePerson(mb);
                mb.Entity<Person>().Property(e => e.Name).IsConcurrencyToken();
            });
        await Insert(factory, CreatePerson(1, "a"));

        await using var context = factory.CreateDbContext();
        var person = await context.Set<Person>().SingleAsync();

        await using (var other = factory.CreateDbContext())
        {
            (await other.Set<Person>().SingleAsync()).Name = "theirs";
            await other.SaveChangesAsync();
        }

        switch (change)
        {
            case "add":
                person.Phones.Add(new Phone { Id = 3, Text = "mine" });
                break;
            case "change":
                person.Phones[0].Text = "mine";
                break;
            case "remove":
                person.Phones.RemoveAt(0);
                break;
        }

        if (change == "change nothing")
        {
            Assert.Equal(0, await context.SaveChangesAsync());
            return;
        }

        await context.SaveChangesAsync();

        var expected = CreatePerson(1, "a");
        expected.Name = "theirs";
        switch (change)
        {
            case "add":
                expected.Phones.Add(new Phone { Id = 3, Text = "mine" });
                break;
            case "change":
                expected.Phones[0].Text = "mine";
                break;
            default:
                expected.Phones.RemoveAt(0);
                break;
        }

        await CheckDatabase(factory, () => new[] { expected });
        Assert.All(context.ChangeTracker.Entries(), e => Assert.Equal(EntityState.Unchanged, e.State));
        Assert.Equal(0, await context.SaveChangesAsync());
    }

    // Owned types that have a complex type and a primitive collection.
    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Change_complex_type_and_list_inside_owned_types(bool fromQuery)
    {
        static Library Create(Action<Library>? change = null)
        {
            var library = new Library
            {
                Id = 1,
                Main = new Hall { Codes = [1, 2] },
                Rooms =
                [
                    new Room { Id = 1, Size = new Size { Width = 2, Unit = "m" }, Codes = [] },
                    new Room { Id = 2, Codes = [3] }
                ]
            };
            change?.Invoke(library);
            return library;
        }

        Step<Library> Then(Action<Library> change, params Action<Library>[] all)
            => new(
                (_, l) => change(l[0]),
                () => [Create(e => Array.ForEach(all, a => a(e)))]);

        Action<Library> first = l => l.Rooms[0].Size!.Width = 5;
        Action<Library> second = l => l.Main!.Codes.Add(3);
        Action<Library> third = l => l.Rooms[1].Size = new Size { Unit = "ft" };
        Action<Library> fourth = l => (l.Rooms[0].Size, l.Rooms[0].Codes) = (null, [0, 0]);
        Action<Library> fifth = l => l.Rooms.RemoveAt(0);

        return SaveAndCheck(
            mb => mb.Entity<Library>(b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.OwnsOne(e => e.Main);
                b.OwnsMany(
                    e => e.Rooms, r =>
                    {
                        r.Property(x => x.Id).ValueGeneratedNever();
                    });
            }),
            fromQuery,
            () => [Create()],
            Then(first, first),
            Then(second, first, second),
            Then(third, first, second, third),
            Then(fourth, first, second, third, fourth),
            Then(fifth, first, second, third, fourth, fifth));
    }

    // An owned type in the owner's table that has a complex property.
    [Fact]
    public virtual async Task Read_owned_type_with_complex_property_in_the_owner_table()
    {
        var factory = await InitializeShapes(
            mb => mb.Entity<Depot>(b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.OwnsOne(e => e.Main);
            }));
        Depot CreateDepot()
            => new() { Id = 1, Main = new Room { Size = new Size { Width = 1 } } };

        await Insert(factory, CreateDepot());

        await KnownFailure.Run(
            "dotnet/efcore#33170", "Room.Size (Size)' was not present in the dictionary.",
            () => CheckDatabase(factory, () => new[] { CreateDepot() }));
    }

    public class Depot
    {
        public int Id { get; set; }
        public Room? Main { get; set; }
    }

    // Owned types in JSON that have complex types. The owned type has one property of its own.
    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Change_owned_type_in_JSON_that_has_complex_members(bool fromQuery)
    {
        var changes = new Action<Note>[]
        {
            n => n.Root!.Sizes![0].Width = 20,
            n => (n.Root!.Name) = "r",
            n => n.Root!.Sizes!.Add(new Size { Unit = "u" }),
            n => n.Root!.Size!.Width = 10,
            n => (n.Root!.Name, n.Root.Size) = ("s", null),
            n => n.Pages[1].Sizes![1].Unit = "m",
            n => n.Pages[1].Sizes = [],
            n => n.Pages[0].Size = new Size()
        };

        Note After(int count)
        {
            var note = CreateNote();
            foreach (var change in changes.Take(count))
            {
                change(note);
            }

            return note;
        }

        return SaveAndCheck(
            ConfigureNote,
            fromQuery,
            () => [CreateNote()],
            changes.Select((change, i) => new Step<Note>((_, l) => change(l[0]), () => [After(i + 1)])).ToArray());
    }

    private static void ConfigureNote(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Note>(b =>
        {
            b.Property(e => e.Id).ValueGeneratedNever();
            b.OwnsOne(e => e.Root, p => p.ToJson());
            b.OwnsMany(e => e.Pages, p => p.ToJson());
        });

    private static Note CreateNote()
        => new()
        {
            Id = 1,
            Root = new Page
            {
                Name = "p",
                Size = new Size { Width = 1 },
                Sizes = [new Size { Width = 2 }]
            },
            Pages =
            [
                new Page { Name = "a", Sizes = [] },
                new Page { Name = "b", Size = new Size { Width = 3 }, Sizes = [new Size { Width = 4 }, new Size { Width = 5 }] }
            ]
        };

    // An owned type in JSON with one property of its own, where that property and the complex collection change together.
    [Theory, InlineData("reference"), InlineData("element")]
    public virtual async Task Change_the_only_property_and_the_complex_collection_of_an_owned_JSON_entity(string where)
    {
        void Change(Note note)
        {
            var page = where == "reference" ? note.Root! : note.Pages[1];
            page.Name = "changed";
            page.Sizes!.Add(new Size { Width = 100 });
        }

        var factory = await InitializeShapes(ConfigureNote);
        await Insert(factory, CreateNote());

        await using var context = factory.CreateDbContext();
        var note = await context.Set<Note>().SingleAsync();
        Change(note);

        await KnownFailure.Run(
            "dotnet/efcore#33170", "Only the property was saved.", async () =>
            {
                await context.SaveChangesAsync();

                var expected = CreateNote();
                Change(expected);
                await using var freshContext = factory.CreateDbContext();
                Assert.True(
                    Dump(expected) == Dump(await freshContext.Set<Note>().SingleAsync()), "Only the property was saved.");
                await Check(factory, context, () => new[] { expected });
            });
    }

    public class Note
    {
        public int Id { get; set; }
        public Page? Root { get; set; }
        public List<Page> Pages { get; set; } = [];
    }

    public class Page
    {
        public string? Name { get; set; }
        public Size? Size { get; set; }
        public List<Size>? Sizes { get; set; }
    }

    // The owned navigation is a field without a property.
    [Theory, InlineData("GetDatabaseValues"), InlineData("Reload")]
    public virtual async Task Read_owned_entity_whose_navigation_is_a_field(string operation)
    {
        var factory = await InitializeShapes(
            mb => mb.Entity<Secretive>(b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.OwnsOne<Geo>("_hidden").ToTable("Hidden");
                b.Navigation("_hidden");
            }));

        var entity = new Secretive { Id = 1 };
        entity.Hide(new Geo { Lat = 1 });
        await Insert(factory, entity);

        await using var context = factory.CreateDbContext();
        var secretive = await context.Set<Secretive>().SingleAsync();
        var owned = context.Entry(secretive).Reference<Geo>("_hidden").TargetEntry!;

        await using (var other = factory.CreateDbContext())
        {
            var theirs = await other.Set<Secretive>().SingleAsync();
            other.Entry(theirs).Reference<Geo>("_hidden").TargetEntry!.Property(e => e.Lat).CurrentValue = 2;
            await other.SaveChangesAsync();
        }

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#509", "Value cannot be null. (Parameter 'member')", async () =>
            {
                if (operation == "Reload")
                {
                    await owned.ReloadAsync();
                    Assert.Equal(2, owned.Entity.Lat);
                    Assert.Equal(EntityState.Unchanged, owned.State);
                }
                else
                {
                    var values = await owned.GetDatabaseValuesAsync();
                    Assert.Equal(2, values!.GetValue<int>(nameof(Geo.Lat)));
                }
            });
    }

    public class Person
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public Address? Home { get; set; }
        public Address? Work { get; set; }
        public List<Phone> Phones { get; set; } = [];
    }

    public class Address
    {
        public string? Street { get; set; }
        public string? Title { get; set; }
        public int Number { get; set; }
        public Geo? Geo { get; set; }
    }

    public class Geo
    {
        public int Lat { get; set; }
    }

    public class Phone
    {
        public int Id { get; set; }
        public string? Text { get; set; }
    }

    public class Library
    {
        public int Id { get; set; }
        public Hall? Main { get; set; }
        public List<Room> Rooms { get; set; } = [];
    }

    public class Hall
    {
        public List<int> Codes { get; set; } = [];
    }

    public class Room
    {
        public int Id { get; set; }
        public Size? Size { get; set; }
        public List<int> Codes { get; set; } = [];
    }

    [ComplexType]
    public class Size
    {
        public int Width { get; set; }
        public string? Unit { get; set; }
    }

    public class Secretive
    {
        private Geo? _hidden;

        public int Id { get; set; }

        public void Hide(Geo geo)
            => _hidden = geo;

        public bool HasHidden()
            => _hidden != null;
    }
}
