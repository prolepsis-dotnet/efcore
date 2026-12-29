// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Microsoft.EntityFrameworkCore.Update;

public abstract class AdHocIssuesUpdatesRelationalTestBase(NonSharedFixture fixture)
    : NonSharedModelTestBase(fixture), IClassFixture<NonSharedFixture>
{
    protected override string NonSharedStoreName
        => "AdHocIssuesUpdatesTest";

    #region Replaced_owned_object_and_database_agree_on_member_with_default

    [Fact]
    public virtual async Task Replaced_owned_object_and_database_agree_on_member_with_default()
    {
        var contextFactory = await InitializeNonSharedTest<ReplacedOwnedContext>(
            seed: async c =>
            {
                c.Add(new ReplacedOwnedContext.Shop { Id = 1, Address = new ReplacedOwnedContext.Address { City = "Oslo", Floor = 7 } });
                await c.SaveChangesAsync();
            });

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#141", "Actual:   7", async () =>
            {
                int floor;
                using (var context = contextFactory.CreateDbContext())
                {
                    var shop = await context.Shops.SingleAsync();
                    shop.Address = new ReplacedOwnedContext.Address { City = "Oslo" };
                    await context.SaveChangesAsync();
                    floor = shop.Address.Floor;
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    Assert.Equal(floor, (await context.Shops.SingleAsync()).Address!.Floor);
                }
            });
    }

    protected class ReplacedOwnedContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Shop> Shops
            => Set<Shop>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Shop>(b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.OwnsOne(e => e.Address, a => a.Property(e => e.Floor).HasDefaultValue(1));
            });

        public class Shop
        {
            public int Id { get; set; }
            public Address? Address { get; set; }
        }

        public class Address
        {
            public string City { get; set; } = "";
            public int Floor { get; set; }
        }
    }

    #endregion

    #region Change_to_complex_property_projected_next_to_its_entity_is_saved

    [Fact]
    public virtual async Task Change_to_complex_property_projected_next_to_its_entity_is_saved()
    {
        var contextFactory = await InitializeNonSharedTest<ProjectedComplexContext>(
            seed: async c =>
            {
                c.Add(new ProjectedComplexContext.Customer { Address = new ProjectedComplexContext.Address { City = "Oslo" } });
                await c.SaveChangesAsync();
            });

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#236", "Actual:   \"Oslo\"", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    var result = await context.Customers.Select(c => new { Customer = c, c.Address }).SingleAsync();
                    result.Address.City = "Rome";
                    await context.SaveChangesAsync();
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    Assert.Equal("Rome", (await context.Customers.SingleAsync()).Address.City);
                }
            });
    }

    protected class ProjectedComplexContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Customer> Customers
            => Set<Customer>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Customer>().ComplexProperty(e => e.Address);

        public class Customer
        {
            public int Id { get; set; }
            public Address Address { get; set; } = null!;
        }

        public class Address
        {
            public string City { get; set; } = "";
        }
    }

    #endregion

    #region Adding_entity_to_shared_row_keeps_shared_column_values

    [Fact]
    public virtual async Task Adding_entity_to_shared_row_keeps_shared_column_values()
    {
        var contextFactory = await InitializeNonSharedTest<SharedRowContext>(
            onConfiguring: b => b.ConfigureWarnings(w => w.Log(RelationalEventId.OptionalDependentWithoutIdentifyingPropertyWarning)),
            seed: async c =>
            {
                c.Add(new SharedRowContext.Order { Id = 1, Status = "Paid" });
                await c.SaveChangesAsync();
            });

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#239", "Actual:   null", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    var order = await context.Orders.SingleAsync();
                    order.Details = new SharedRowContext.OrderDetails { Address = "Street 1" };
                    await context.SaveChangesAsync();
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    Assert.Equal("Paid", (await context.Orders.SingleAsync()).Status);
                }
            });
    }

    protected class SharedRowContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Order> Orders
            => Set<Order>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Order>(b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.Property(e => e.Status).HasColumnName("Status");
                b.HasOne(e => e.Details).WithOne().HasForeignKey<OrderDetails>(e => e.Id);
            });
            modelBuilder.Entity<OrderDetails>(b =>
            {
                b.ToTable("Orders");
                b.Property(e => e.Status).HasColumnName("Status");
            });
        }

        public class Order
        {
            public int Id { get; set; }
            public string? Status { get; set; }
            public OrderDetails? Details { get; set; }
        }

        public class OrderDetails
        {
            public int Id { get; set; }
            public string? Status { get; set; }
            public string? Address { get; set; }
        }
    }

    #endregion

    #region SetValues_copies_optional_complex_object

    [Fact]
    public virtual async Task SetValues_copies_optional_complex_object()
    {
        var contextFactory = await InitializeNonSharedTest<CopiedComplexContext>(
            seed: async c =>
            {
                c.AddRange(
                    new CopiedComplexContext.Customer { Id = 1, Home = new CopiedComplexContext.Address { City = "Oslo" } },
                    new CopiedComplexContext.Customer { Id = 2, Home = new CopiedComplexContext.Address { City = "Rome" } });
                await c.SaveChangesAsync();
            });

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#241", "Actual:   \"Paris\"", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    var source = await context.Customers.SingleAsync(e => e.Id == 1);
                    var target = await context.Customers.SingleAsync(e => e.Id == 2);
                    context.Entry(target).CurrentValues.SetValues(new CopiedComplexContext.Customer { Id = 2, Home = source.Home });
                    await context.SaveChangesAsync();

                    source.Home!.City = "Paris";
                    await context.SaveChangesAsync();
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    Assert.Equal("Oslo", (await context.Customers.SingleAsync(e => e.Id == 2)).Home!.City);
                }
            });
    }

    protected class CopiedComplexContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Customer> Customers
            => Set<Customer>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Customer>(b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.ComplexProperty(e => e.Home);
            });

        public class Customer
        {
            public int Id { get; set; }
            public Address? Home { get; set; }
        }

        public class Address
        {
            public string City { get; set; } = "";
        }
    }

    #endregion

    #region Setting_one_new_owned_object_on_two_tracked_entities_does_not_save_null

    [Fact]
    public virtual async Task Setting_one_new_owned_object_on_two_tracked_entities_does_not_save_null()
    {
        var contextFactory = await InitializeNonSharedTest<SharedOwnedContext>(
            seed: async c =>
            {
                c.AddRange(
                    new SharedOwnedContext.Customer { Id = 1, Home = new SharedOwnedContext.Address { City = "Paris" } },
                    new SharedOwnedContext.Customer { Id = 2, Home = new SharedOwnedContext.Address { City = "Oslo" } });
                await c.SaveChangesAsync();
            });

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#268", "Actual:   null", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    var customers = await context.Customers.OrderBy(e => e.Id).ToListAsync();
                    var address = new SharedOwnedContext.Address { City = "Rome" };
                    customers[0].Home = address;
                    customers[1].Home = address;
                    try
                    {
                        await context.SaveChangesAsync();
                    }
                    catch (InvalidOperationException)
                    {
                        // Refusing the shared object is right too
                        return;
                    }
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    Assert.Equal("Rome", (await context.Customers.SingleAsync(e => e.Id == 1)).Home?.City);
                }
            });
    }

    protected class SharedOwnedContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Customer> Customers
            => Set<Customer>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Customer>(b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.OwnsOne(e => e.Home);
            });

        public class Customer
        {
            public int Id { get; set; }
            public Address? Home { get; set; }
        }

        public class Address
        {
            public string City { get; set; } = "";
        }
    }

    #endregion

    #region JSON_null_with_converter_that_converts_nulls

    [Fact]
    public virtual async Task Stored_JSON_null_is_read_as_null_by_converter_that_converts_nulls()
    {
        var contextFactory = await InitializeNonSharedTest<NullConverterContext>(seed: NullConverterContext.SeedAsync);

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#287", "Actual:   0", async () =>
            {
                using var context = contextFactory.CreateDbContext();
                Assert.Null((await context.Orders.OrderBy(e => e.Id).FirstAsync()).Details.Priority);
            });
    }

    [Fact]
    public virtual async Task Comparing_JSON_property_with_null_finds_all_nulls_for_converter_that_converts_nulls()
    {
        var contextFactory = await InitializeNonSharedTest<NullConverterContext>(seed: NullConverterContext.SeedAsync);

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#287", "Actual:   [1]", async () =>
            {
                using var context = contextFactory.CreateDbContext();
                Assert.Equal(
                    [1, 2],
                    await context.Orders.Where(e => e.Details.Note == null).OrderBy(e => e.Id).Select(e => e.Id).ToListAsync());
            });
    }

    protected class NullConverterContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Order> Orders
            => Set<Order>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Order>().ComplexProperty(
                e => e.Details, b =>
                {
                    b.ToJson();
                    b.Property(e => e.Priority).HasConversion(
                        new ValueConverter<int?, int>(v => v ?? -1, v => v == -1 ? null : v, convertsNulls: true));
                    b.Property(e => e.Note).HasConversion(
                        new ValueConverter<string?, string>(v => v ?? "none", v => v == "none" ? null : v, convertsNulls: true));
                });

        public static async Task SeedAsync(NullConverterContext context)
        {
            // The first document is as EF Core 10 saved it, with JSON nulls; the second one is saved by the current version
            var document = """{"Priority":null,"Note":null}""";
            await context.Database.ExecuteSqlAsync($"INSERT INTO Orders (Details) VALUES ({document})");

            context.Add(new Order { Details = new Details() });
            await context.SaveChangesAsync();
        }

        public class Order
        {
            public int Id { get; set; }
            public Details Details { get; set; } = null!;
        }

        public class Details
        {
            public int? Priority { get; set; }
            public string? Note { get; set; }
        }
    }

    #endregion

    #region Changed_list_in_owned_JSON_type_configured_with_Property_can_be_read_back

    [Fact]
    public virtual async Task Changed_list_in_owned_JSON_type_configured_with_Property_can_be_read_back()
    {
        var contextFactory = await InitializeNonSharedTest<OwnedJsonListContext>(
            seed: async c =>
            {
                c.Add(new OwnedJsonListContext.Blog { Info = new OwnedJsonListContext.Info { Tags = ["a", "b"] } });
                await c.SaveChangesAsync();
            });

        using (var context = contextFactory.CreateDbContext())
        {
            (await context.Blogs.SingleAsync()).Info.Tags.Add("c");
            await context.SaveChangesAsync();
        }

        using (var context = contextFactory.CreateDbContext())
        {
            Assert.Equal(["a", "b", "c"], (await context.Blogs.SingleAsync()).Info.Tags);
        }
    }

    protected class OwnedJsonListContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Blog> Blogs
            => Set<Blog>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Blog>().OwnsOne(
                e => e.Info, b =>
                {
                    b.ToJson();
                    b.Property(e => e.Tags);
                });

        public class Blog
        {
            public int Id { get; set; }
            public Info Info { get; set; } = null!;
        }

        public class Info
        {
            public List<string> Tags { get; set; } = [];
        }
    }

    #endregion

    #region Index_through_reference_navigation_is_rejected

    [Fact]
    public virtual Task Index_through_reference_navigation_is_rejected()
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#302", "Assert.ThrowsAny() Failure: No exception was thrown",
            () => Assert.ThrowsAnyAsync<Exception>(() => InitializeNonSharedTest<NavigationIndexContext>()));

    protected class NavigationIndexContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Order> Orders
            => Set<Order>();

        public DbSet<Customer> Customers
            => Set<Customer>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Order>().HasIndex(e => e.Customer!.Name);

        public class Order
        {
            public int Id { get; set; }
            public Customer? Customer { get; set; }
        }

        public class Customer
        {
            public int Id { get; set; }
            public string Name { get; set; } = "";
        }
    }

    #endregion

    #region Element_converter_of_primitive_collection_survives_later_Property_call

    [Fact]
    public virtual async Task Element_converter_of_primitive_collection_survives_later_Property_call()
    {
        var contextFactory = await InitializeNonSharedTest<ElementConverterContext>(
            seed: c => c.Database.ExecuteSqlRawAsync("INSERT INTO Items (Id, Codes) VALUES (1, '[500]')"));

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#317", "Actual:   [500]", async () =>
            {
                using var context = contextFactory.CreateDbContext();
                Assert.Equal([5], (await context.Items.SingleAsync()).Codes);
            });
    }

    protected class ElementConverterContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Item> Items
            => Set<Item>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Item>(b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.PrimitiveCollection(e => e.Codes).ElementType().HasConversion<Times100>();
                b.Property(e => e.Codes).HasColumnName("Codes");
            });

        public class Item
        {
            public int Id { get; set; }
            public List<int> Codes { get; set; } = [];
        }

        private class Times100() : ValueConverter<int, int>(v => v * 100, v => v / 100);
    }

    #endregion

    #region Second_SaveChanges_keeps_value_of_property_with_sentinel_and_nullable_backing_field

    [Fact]
    public virtual async Task Second_SaveChanges_keeps_value_of_property_with_sentinel_and_nullable_backing_field()
    {
        var contextFactory = await InitializeNonSharedTest<SentinelContext>();

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#395", "Actual:   0", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    context.Add(new SentinelContext.Item { Number = 5 });
                    await context.SaveChangesAsync();
                    await context.SaveChangesAsync();
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    Assert.Equal(5, await context.Items.Select(e => e.Number).SingleAsync());
                }
            });
    }

    protected class SentinelContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Item> Items
            => Set<Item>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Item>().Property(e => e.Number).HasDefaultValue(5).HasSentinel(5);

        public class Item
        {
            private int? _number;

            public int Id { get; set; }

            public int Number
            {
                get => _number ?? 5;
                set => _number = value;
            }
        }
    }

    #endregion

    #region Removing_owned_object_mapped_to_JSON

    [Fact]
    public virtual async Task Removing_owned_object_mapped_to_JSON_removes_it()
    {
        var contextFactory = await InitializeNonSharedTest<RemovedJsonContext>(
            onConfiguring: b => b.ConfigureWarnings(w => w.Log(RelationalEventId.OwnedEntityMappedToJsonCollectionWarning)),
            seed: RemovedJsonContext.SeedAsync);

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#436", "Assert.Null() Failure: Value is not null", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    context.Remove((await context.Items.SingleAsync()).One!);
                    await context.SaveChangesAsync();
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    Assert.Null((await context.Items.SingleAsync()).One);
                }
            });
    }

    [Fact]
    public virtual async Task Deleting_item_of_owned_JSON_collection_removes_it()
    {
        var contextFactory = await InitializeNonSharedTest<RemovedJsonContext>(
            onConfiguring: b => b.ConfigureWarnings(w => w.Log(RelationalEventId.OwnedEntityMappedToJsonCollectionWarning)),
            seed: RemovedJsonContext.SeedAsync);

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#436", "__synthesizedOrdinal' is part of a key", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    context.Entry((await context.Items.SingleAsync()).Many[0]).State = EntityState.Deleted;
                    await context.SaveChangesAsync();
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    Assert.Equal([2], (await context.Items.SingleAsync()).Many.Select(e => e.X));
                }
            });
    }

    protected class RemovedJsonContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Item> Items
            => Set<Item>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Item>(b =>
            {
                b.OwnsOne(e => e.One, o => o.ToJson());
                b.OwnsMany(e => e.Many, o => o.ToJson());
            });

        public static async Task SeedAsync(RemovedJsonContext context)
        {
            context.Add(new Item { One = new Part { X = 1 }, Many = [new Part { X = 1 }, new Part { X = 2 }] });
            await context.SaveChangesAsync();
        }

        public class Item
        {
            public int Id { get; set; }
            public Part? One { get; set; }
            public List<Part> Many { get; set; } = [];
        }

        public class Part
        {
            public int X { get; set; }
        }
    }

    #endregion

    #region Read_only_list_in_JSON_is_loaded_with_detailed_errors

    [Fact]
    public virtual async Task Read_only_list_in_JSON_is_loaded_with_detailed_errors()
    {
        var contextFactory = await InitializeNonSharedTest<ReadOnlyListContext>(
            onConfiguring: b => b.EnableDetailedErrors(),
            seed: async c =>
            {
                c.Add(new ReadOnlyListContext.Item { Part = new ReadOnlyListContext.Part { Numbers = [1, 2] } });
                await c.SaveChangesAsync();
            });

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#443", "Actual:   List<int>   []", async () =>
            {
                using var context = contextFactory.CreateDbContext();
                Assert.Equal([1, 2], (await context.Items.SingleAsync()).Part.Numbers);
            });
    }

    protected class ReadOnlyListContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Item> Items
            => Set<Item>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Item>().OwnsOne(e => e.Part, b => b.ToJson());

        public class Item
        {
            public int Id { get; set; }
            public Part Part { get; set; } = null!;
        }

        public class Part
        {
            public IReadOnlyList<int>? Numbers { get; set; }
        }
    }

    #endregion

    #region Replacing_nested_owned_JSON_object_after_adding_an_element_is_saved

    [Fact]
    public virtual async Task Replacing_nested_owned_JSON_object_after_adding_an_element_is_saved()
    {
        var contextFactory = await InitializeNonSharedTest<NestedJsonContext>(
            onConfiguring: b => b.ConfigureWarnings(w => w.Log(RelationalEventId.OwnedEntityMappedToJsonCollectionWarning)),
            seed: async c =>
            {
                c.Add(new NestedJsonContext.Doc { Items = [new NestedJsonContext.Item { One = new NestedJsonContext.Part { V = 1 } }] });
                await c.SaveChangesAsync();
            });

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#446", "Actual:   1", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    var doc = await context.Docs.SingleAsync();
                    doc.Items.Add(new NestedJsonContext.Item { One = new NestedJsonContext.Part { V = 3 } });
                    await context.SaveChangesAsync();

                    doc.Items[0].One = new NestedJsonContext.Part { V = 7 };
                    await context.SaveChangesAsync();
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    Assert.Equal(7, (await context.Docs.SingleAsync()).Items[0].One!.V);
                }
            });
    }

    protected class NestedJsonContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Doc> Docs
            => Set<Doc>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Doc>().OwnsMany(
                e => e.Items, b =>
                {
                    b.ToJson();
                    b.OwnsOne(e => e.One);
                });

        public class Doc
        {
            public int Id { get; set; }
            public List<Item> Items { get; set; } = [];
        }

        public class Item
        {
            public Part? One { get; set; }
        }

        public class Part
        {
            public int V { get; set; }
        }
    }

    #endregion

    #region New_entity_referencing_itself_is_not_saved_with_its_temporary_key

    [Fact]
    public virtual async Task New_entity_referencing_itself_is_not_saved_with_its_temporary_key()
    {
        var contextFactory = await InitializeNonSharedTest<SelfReferenceContext>();

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#465", "FOREIGN KEY", async () =>
            {
                using (var context = contextFactory.CreateDbContext())
                {
                    var node = new SelfReferenceContext.Node();
                    node.Parent = node;
                    context.Add(node);
                    try
                    {
                        await context.SaveChangesAsync();
                    }
                    catch (InvalidOperationException)
                    {
                        // Refusing to save it is right too
                        return;
                    }
                }

                using (var context = contextFactory.CreateDbContext())
                {
                    var node = await context.Nodes.SingleAsync();
                    Assert.Equal(node.Id, node.ParentId);
                }
            });
    }

    protected class SelfReferenceContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Node> Nodes
            => Set<Node>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Node>().HasOne(e => e.Parent).WithMany().HasForeignKey(e => e.ParentId);

        public class Node
        {
            public int Id { get; set; }
            public int? ParentId { get; set; }
            public Node? Parent { get; set; }
        }
    }

    #endregion
}
