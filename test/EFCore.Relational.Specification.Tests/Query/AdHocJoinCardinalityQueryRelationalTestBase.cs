// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.ComponentModel.DataAnnotations.Schema;

namespace Microsoft.EntityFrameworkCore.Query;

#nullable disable

/// <summary>
///     Tests for joins that may be treated as "to-one", or removed when nothing refers to the inner side. Both change the results if the
///     inner side can have more or fewer matches than the model promises. See https://redirect.github.com/dotnet/efcore/issues/40126.
/// </summary>
public abstract class AdHocJoinCardinalityQueryRelationalTestBase(NonSharedFixture fixture)
    : NonSharedModelTestBase(fixture), IClassFixture<NonSharedFixture>
{
    protected override string NonSharedStoreName
        => "AdHocJoinCardinalityTests";

    #region More than one match

    [Fact]
    public virtual async Task LeftJoin_on_filtered_unique_index_keeps_all_matches()
    {
        await using var context = await CreateContext();

        var names = await context.Customers
            .LeftJoin(context.Orders, c => c.Id, o => o.CustomerId, (c, o) => c.Name)
            .ToListAsync();

        Assert.Equal(["Alice", "Alice", "Bob", "Carol"], names.Order());
    }

    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task Join_on_filtered_unique_index_keeps_collections_apart(bool split)
    {
        await using var context = await CreateContext();

        var query = context.Customers
            .Join(
                context.Orders, c => c.Id, o => o.CustomerId,
                (c, o) => new { o.Name, Lines = o.Lines.Select(l => l.Text).ToList() });

        var orders = await (split ? query.AsSplitQuery() : query.AsSingleQuery()).ToListAsync();

        Assert.Equal(
            ["A1: eraser, pen", "A2: ink", "B1: "],
            orders.Select(o => $"{o.Name}: {string.Join(", ", o.Lines.Order())}").Order());
    }

    [Fact]
    public virtual async Task LeftJoin_on_unique_index_of_TPC_base_type_keeps_all_matches()
    {
        await using var context = await CreateContext();

        var names = await context.Customers
            .LeftJoin(context.Vehicles, c => c.Id, v => v.Code, (c, v) => c.Name)
            .ToListAsync();

        Assert.Equal(["Alice", "Alice", "Bob", "Carol"], names.Order());
    }

    [Fact]
    public virtual async Task LeftJoin_on_alternate_key_of_TPC_base_type_keeps_all_matches()
    {
        await using var context = await CreateContext();

        var names = await context.Customers
            .LeftJoin(context.Vehicles, c => c.Id, v => v.Number, (c, v) => c.Name)
            .ToListAsync();

        Assert.Equal(["Alice", "Alice", "Bob", "Carol"], names.Order());
    }

    [Fact]
    public virtual async Task LeftJoin_with_Concat_keeps_all_matches()
    {
        await using var context = await CreateContext();

        var names = await context.Orders
            .LeftJoin(context.Customers.Concat(context.Customers), o => o.CustomerId, c => c.Id, (o, c) => o.Name)
            .ToListAsync();

        Assert.Equal(["A1", "A1", "A2", "A2", "B1", "B1"], names.Order());
    }

    [Fact]
    public virtual async Task LeftJoin_with_FromSql_keeps_all_matches()
    {
        await using var context = await CreateContext();

        var names = await context.Orders
            .LeftJoin(
                context.Customers.FromSqlRaw("SELECT Id, Name FROM Customers UNION ALL SELECT Id, Name FROM Customers"),
                o => o.CustomerId, c => c.Id, (o, c) => o.Name)
            .ToListAsync();

        Assert.Equal(["A1", "A1", "A2", "A2", "B1", "B1"], names.Order());
    }

    [Fact]
    public virtual async Task LeftJoin_on_composite_unique_index_with_nulls_keeps_all_matches()
    {
        await using var context = await CreateContext();

        // Null equals null here, and the index allows several rows with nulls.
        var ids = await context.Tickets
            .LeftJoin(
                context.Seats, t => new object[] { t.Row, t.Number }, s => new object[] { s.Row, s.Number }, (t, s) => t.Id)
            .ToListAsync();

        Assert.Equal([1, 1, 2], ids.Order());
    }

    [Fact]
    public virtual async Task LeftJoin_with_case_insensitive_comparison_keeps_all_matches()
    {
        await using var context = await CreateContext();

        var ids = await context.Sales
            .LeftJoin(
                context.Products, s => EF.Functions.Collate(s.ProductCode, CaseInsensitiveCollation), p => p.Code, (s, p) => s.Id)
            .ToListAsync();

        Assert.Equal([1, 1, 2], ids.Order());
    }

    #endregion

    #region No match

    [Fact]
    public virtual async Task Join_with_required_dependent_removes_rows()
    {
        await using var context = await CreateContext();

        // The database can't enforce that each customer has a passport.
        var names = await context.Customers
            .Join(context.Passports, c => c.Id, p => p.CustomerId, (c, p) => c.Name)
            .ToListAsync();

        Assert.Equal(["Alice", "Bob"], names.Order());
    }

    [Fact]
    public virtual async Task Join_on_foreign_key_without_constraint_removes_rows()
    {
        await using var context = await CreateContext();

        // There's no constraint for a foreign key to a TPC base type.
        var ids = await context.Loans
            .Join(context.Tools, l => l.ToolId, t => t.Id, (l, t) => l.Id)
            .ToListAsync();

        Assert.Equal([1], ids);
    }

    [Fact]
    public virtual async Task Join_with_filtering_FromSql_removes_rows()
    {
        await using var context = await CreateContext();

        var names = await context.Orders
            .Join(
                context.Customers.FromSqlRaw("SELECT Id, Name FROM Customers WHERE Id > 1"),
                o => o.CustomerId, c => c.Id, (o, c) => o.Name)
            .ToListAsync();

        Assert.Equal(["B1"], names);
    }

    [Fact]
    public virtual async Task Join_from_FromSql_removes_rows_without_principal()
    {
        await using var context = await CreateContext();

        var ids = await context.Orders
            .FromSqlRaw("SELECT Id, CustomerId + 2 AS CustomerId, Name, Active FROM Orders")
            .Join(context.Customers, o => o.CustomerId, c => c.Id, (o, c) => o.Name)
            .ToListAsync();

        Assert.Equal(["A1", "A2"], ids.Order());
    }

    [Fact]
    public virtual async Task Join_with_TPC_base_type_filtered_by_type_removes_rows()
    {
        await using var context = await CreateContext();

        var ids = await context.Trips
            .Join(context.Vehicles.Where(v => v is Car), t => t.VehicleId, v => v.Id, (t, v) => t.Id)
            .ToListAsync();

        Assert.Equal([1], ids);
    }

    [Fact]
    public virtual async Task Join_with_Except_removes_rows()
    {
        await using var context = await CreateContext();

        var names = await context.Orders
            .Join(
                context.Customers.Except(context.Customers.Where(c => c.Id == 1)),
                o => o.CustomerId, c => c.Id, (o, c) => o.Name)
            .ToListAsync();

        Assert.Equal(["B1"], names);
    }

    [Fact]
    public virtual async Task Join_with_Intersect_removes_rows()
    {
        await using var context = await CreateContext();

        var names = await context.Orders
            .Join(
                context.Customers.Intersect(context.Customers.Where(c => c.Id == 2)),
                o => o.CustomerId, c => c.Id, (o, c) => o.Name)
            .ToListAsync();

        Assert.Equal(["B1"], names);
    }

    [Fact]
    public virtual async Task Join_with_Take_in_subquery_removes_rows()
    {
        await using var context = await CreateContext();

        var names = await context.Orders
            .Join(
                context.Customers.OrderByDescending(c => c.Id).Take(2).OrderBy(c => c.Name),
                o => o.CustomerId, c => c.Id, (o, c) => o.Name)
            .ToListAsync();

        Assert.Equal(["B1"], names);
    }

    [Fact]
    public virtual async Task Join_from_nullable_entity_removes_rows()
    {
        await using var context = await CreateContext();

        var names = await context.Customers
            .LeftJoin(context.Orders, c => c.Id, o => o.CustomerId, (c, o) => o)
            .Distinct()
            .Join(context.Customers, o => o.CustomerId, c => c.Id, (o, c) => o.Name)
            .ToListAsync();

        Assert.Equal(["A1", "A2", "B1"], names.Order());
    }

    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task Include_of_principal_hidden_by_view_keeps_other_collections(bool split)
    {
        await using var context = await CreateContext();

        var query = context.ViewOrders.Include(o => o.Customer).Include(o => o.Lines).OrderBy(o => o.Id);

        var orders = await (split ? query.AsSplitQuery() : query.AsSingleQuery()).ToListAsync();

        // The customer of order 1 isn't in the view.
        var order = Assert.Single(orders);
        Assert.Equal(2, order.Id);
        Assert.Equal("Bob", order.Customer.Name);
        Assert.Equal(["cup"], order.Lines.Select(l => l.Text));
    }

    #endregion

    #region Key selectors

    [Fact]
    public virtual async Task LeftJoin_on_complex_property_named_like_the_key_keeps_all_matches()
    {
        await using var context = await CreateContext();

        var names = await context.Customers
            .LeftJoin(context.Shops, c => c.Id, s => s.Address.Id, (c, s) => c.Name)
            .ToListAsync();

        Assert.Equal(["Alice", "Alice", "Bob", "Carol"], names.Order());
    }

    [Fact]
    public virtual async Task Join_from_complex_property_named_like_the_foreign_key_removes_rows()
    {
        await using var context = await CreateContext();

        var ids = await context.Shops
            .Join(context.Customers, s => s.Address.OwnerId, c => c.Id, (s, c) => s.Id)
            .ToListAsync();

        Assert.Equal([1], ids);
    }

    [Fact]
    public virtual async Task LeftJoin_on_key_with_lossy_conversion_keeps_all_matches()
    {
        await using var context = await CreateContext();

        var ids = await context.Measurements
            .LeftJoin(context.Measurements, m => (double)m.Id, m => (double)m.Id, (m, m2) => m.Id)
            .ToListAsync();

        Assert.Equal([1L << 53, 1L << 53, (1L << 53) + 1, (1L << 53) + 1], ids.Order());
    }

    #endregion

    #region Joins that are still removed

    [Fact]
    public virtual async Task Join_on_required_foreign_key_is_removed()
    {
        await using var context = await CreateContext();

        await AssertNoJoin(
            context.Orders.Join(context.Customers, o => o.CustomerId, c => c.Id, (o, c) => o.Name),
            ["A1", "A2", "B1"]);
    }

    [Fact]
    public virtual async Task LeftJoin_on_optional_one_to_one_foreign_key_is_removed()
    {
        await using var context = await CreateContext();

        // On SQL Server, this index has the filter [CustomerId] IS NOT NULL by default. Rows outside of it never match.
        await AssertNoJoin(
            context.Customers.LeftJoin(context.Lockers, c => c.Id, l => l.CustomerId, (c, l) => c.Name),
            ["Alice", "Bob", "Carol"]);
    }

    [Fact]
    public virtual async Task LeftJoin_with_subquery_on_key_is_removed()
    {
        await using var context = await CreateContext();

        await AssertNoJoin(
            context.Orders.LeftJoin(
                context.Customers.OrderByDescending(c => c.Id).Take(2).OrderBy(c => c.Name),
                o => o.CustomerId, c => c.Id, (o, c) => o.Name),
            ["A1", "A2", "B1"]);
    }

    [Fact]
    public virtual async Task Joins_with_TPT_type_are_removed()
    {
        await using var context = await CreateContext();

        await AssertNoJoin(
            context.Owners.Join(context.Animals, o => o.AnimalId, a => a.Id, (o, a) => o.Name), ["Olga", "Omar"]);
        await AssertNoJoin(
            context.Owners.LeftJoin(context.Set<Dog>(), o => o.AnimalId, a => a.Id, (o, a) => o.Name), ["Olga", "Omar"]);
    }

    [Fact]
    public virtual async Task LeftJoin_with_TPC_base_type_on_key_is_removed()
    {
        await using var context = await CreateContext();

        await AssertNoJoin(context.Trips.LeftJoin(context.Vehicles, t => t.VehicleId, v => v.Id, (t, v) => t.Name), ["T1", "T2"]);
    }

    [Fact]
    public virtual async Task LeftJoin_on_key_with_widening_conversion_is_removed()
    {
        await using var context = await CreateContext();

        await AssertNoJoin(
            context.Orders.LeftJoin(context.Customers, o => (long)o.CustomerId, c => (long)c.Id, (o, c) => o.Name),
            ["A1", "A2", "B1"]);
    }

    protected static async Task AssertNoJoin(IQueryable<string> query, IEnumerable<string> expected)
    {
        Assert.Equal(expected, (await query.ToListAsync()).Order());
        Assert.DoesNotContain("JOIN", query.ToQueryString());
    }

    #endregion

    protected abstract string BinaryCollation { get; }

    protected abstract string CaseInsensitiveCollation { get; }

    protected virtual async Task<JoinCardinalityContext> CreateContext()
        => (await InitializeNonSharedTest<JoinCardinalityContext>(
                onModelCreating: OnModelCreating,
                seed: Seed))
            .CreateDbContext();

    protected virtual void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Order>(b =>
        {
            b.HasOne<Customer>().WithMany().HasForeignKey(o => o.CustomerId);
            // At most one active order for each customer, and any number of inactive ones.
            b.HasIndex(o => o.CustomerId).IsUnique().HasFilter("CustomerId IS NOT NULL AND Active = 1");
            b.HasMany(o => o.Lines).WithOne().HasForeignKey(l => l.OrderId);
        });

        modelBuilder.Entity<Locker>().HasOne<Customer>().WithOne().HasForeignKey<Locker>(l => l.CustomerId);

        modelBuilder.Entity<Customer>(b =>
        {
            b.HasOne(c => c.Passport).WithOne().HasForeignKey<Passport>(p => p.CustomerId);
            b.Navigation(c => c.Passport).IsRequired();
        });

        modelBuilder.Entity<Product>(b =>
        {
            b.HasKey(p => p.Code);
            b.Property(p => p.Code).UseCollation(BinaryCollation);
        });

        modelBuilder.Entity<Tool>().UseTpcMappingStrategy();
        modelBuilder.Entity<Hammer>();
        modelBuilder.Entity<Loan>().HasOne<Tool>().WithMany().HasForeignKey(l => l.ToolId);

        modelBuilder.Entity<Shop>(b =>
        {
            b.ComplexProperty(s => s.Address);
            b.HasOne<Customer>().WithMany().HasForeignKey(s => s.OwnerId);
        });

        modelBuilder.Entity<Seat>().HasIndex(s => new { s.Row, s.Number }).IsUnique();

        modelBuilder.Entity<Vehicle>(b =>
        {
            b.UseTpcMappingStrategy();
            b.HasIndex(v => v.Code).IsUnique();
            b.HasAlternateKey(v => v.Number);
        });
        modelBuilder.Entity<Car>();
        modelBuilder.Entity<Bike>();
        modelBuilder.Entity<Trip>().HasOne<Vehicle>().WithMany().HasForeignKey(t => t.VehicleId);

        modelBuilder.Entity<Animal>().UseTptMappingStrategy();
        modelBuilder.Entity<Dog>();
        modelBuilder.Entity<Owner>().HasOne<Animal>().WithMany().HasForeignKey(o => o.AnimalId);

        modelBuilder.Entity<ViewCustomer>().ToView("VisibleCustomers");
        modelBuilder.Entity<ViewOrder>(b =>
        {
            b.HasOne(o => o.Customer).WithMany().HasForeignKey(o => o.CustomerId).IsRequired();
            b.HasMany(o => o.Lines).WithOne().HasForeignKey(l => l.OrderId);
        });
    }

    protected virtual async Task Seed(JoinCardinalityContext context)
    {
        await context.Database.ExecuteSqlRawAsync("CREATE VIEW VisibleCustomers AS SELECT Id, Name FROM Customers WHERE Id > 1");

        context.AddRange(
            new Customer { Id = 1, Name = "Alice" },
            new Customer { Id = 2, Name = "Bob" },
            new Customer { Id = 3, Name = "Carol" },
            new Order { Id = 1, CustomerId = 1, Name = "A1", Active = true },
            new Order { Id = 2, CustomerId = 1, Name = "A2" },
            new Order { Id = 3, CustomerId = 2, Name = "B1", Active = true },
            new Line { Id = 1, OrderId = 1, Text = "pen" },
            new Line { Id = 2, OrderId = 1, Text = "eraser" },
            new Line { Id = 3, OrderId = 2, Text = "ink" },
            new Passport { Id = 1, CustomerId = 1 },
            new Passport { Id = 2, CustomerId = 2 },
            new Product { Code = "abc" },
            new Sale { Id = 1, ProductCode = "abc" },
            new Sale { Id = 2, ProductCode = "xyz" },
            new Hammer { Id = 1 },
            new Loan { Id = 1, ToolId = 1 },
            new Loan { Id = 2, ToolId = 99 },
            new Locker { Id = 1, CustomerId = 1 },
            new Locker { Id = 2 },
            new Locker { Id = 3 },
            new Shop { Id = 1, OwnerId = 1, Address = new ShopAddress { Id = 1, OwnerId = 1 } },
            new Shop { Id = 2, OwnerId = 1, Address = new ShopAddress { Id = 1, OwnerId = 99 } },
            new Measurement { Id = 1L << 53 },
            new Measurement { Id = (1L << 53) + 1 },
            new Ticket { Id = 1, Row = 1, Number = null },
            new Ticket { Id = 2, Row = 1, Number = 1 },
            new Seat { Id = 1, Row = 1, Number = 1 },
            new Seat { Id = 2, Row = 1 },
            new Seat { Id = 3, Row = 1 },
            new Car { Id = 1, Code = 1, Number = 1 },
            new Trip { Id = 1, VehicleId = 1, Name = "T1" },
            new Trip { Id = 2, VehicleId = 2, Name = "T2" },
            new Dog { Id = 1, Name = "Rex" },
            new Animal { Id = 2, Name = "Tom" },
            new Owner { Id = 1, AnimalId = 1, Name = "Olga" },
            new Owner { Id = 2, AnimalId = 2, Name = "Omar" },
            new ViewOrder { Id = 1, CustomerId = 1 },
            new ViewOrder { Id = 2, CustomerId = 2 },
            new ViewLine { Id = 1, OrderId = 1, Text = "hat" },
            new ViewLine { Id = 2, OrderId = 2, Text = "cup" });

        await context.SaveChangesAsync();

        // The change tracker doesn't allow these together with the entities above, but the database does: each type in a TPC hierarchy has
        // its own table, and the column for the product code is case-sensitive.
        context.ChangeTracker.Clear();
        context.AddRange(new Bike { Id = 2, Code = 1, Number = 1 }, new Product { Code = "ABC" });
        await context.SaveChangesAsync();
    }

    protected class JoinCardinalityContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Customer> Customers { get; set; }
        public DbSet<Order> Orders { get; set; }
        public DbSet<Line> Lines { get; set; }
        public DbSet<Locker> Lockers { get; set; }
        public DbSet<Passport> Passports { get; set; }
        public DbSet<Product> Products { get; set; }
        public DbSet<Sale> Sales { get; set; }
        public DbSet<Tool> Tools { get; set; }
        public DbSet<Loan> Loans { get; set; }
        public DbSet<Shop> Shops { get; set; }
        public DbSet<Measurement> Measurements { get; set; }
        public DbSet<Ticket> Tickets { get; set; }
        public DbSet<Seat> Seats { get; set; }
        public DbSet<Vehicle> Vehicles { get; set; }
        public DbSet<Trip> Trips { get; set; }
        public DbSet<Animal> Animals { get; set; }
        public DbSet<Owner> Owners { get; set; }
        public DbSet<ViewOrder> ViewOrders { get; set; }
    }

    protected class Customer
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }

        public string Name { get; set; }
        public Passport Passport { get; set; }
    }

    protected class Passport
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }

        public int CustomerId { get; set; }
    }

    protected class Product
    {
        public string Code { get; set; }
    }

    protected class Sale
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }

        public string ProductCode { get; set; }
    }

    protected abstract class Tool
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }
    }

    protected class Hammer : Tool;

    protected class Loan
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }

        public int ToolId { get; set; }
    }

    protected class Order
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }

        public int CustomerId { get; set; }
        public string Name { get; set; }
        public bool Active { get; set; }
        public List<Line> Lines { get; } = [];
    }

    protected class Line
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }

        public int OrderId { get; set; }
        public string Text { get; set; }
    }

    protected class Locker
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }

        public int? CustomerId { get; set; }
    }

    protected class Shop
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }

        public int OwnerId { get; set; }
        public ShopAddress Address { get; set; }
    }

    protected class ShopAddress
    {
        public int Id { get; set; }
        public int OwnerId { get; set; }
    }

    protected class Measurement
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public long Id { get; set; }
    }

    protected class Ticket
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }

        public int? Row { get; set; }
        public int? Number { get; set; }
    }

    protected class Seat
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }

        public int? Row { get; set; }
        public int? Number { get; set; }
    }

    protected abstract class Vehicle
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }

        public int Code { get; set; }
        public int Number { get; set; }
    }

    protected class Car : Vehicle;

    protected class Bike : Vehicle;

    protected class Trip
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }

        public int VehicleId { get; set; }
        public string Name { get; set; }
    }

    protected class Animal
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }

        public string Name { get; set; }
    }

    protected class Dog : Animal
    {
        public bool Barks { get; set; }
    }

    protected class Owner
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }

        public int AnimalId { get; set; }
        public string Name { get; set; }
    }

    protected class ViewCustomer
    {
        public int Id { get; set; }
        public string Name { get; set; }
    }

    protected class ViewOrder
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }

        public int CustomerId { get; set; }
        public ViewCustomer Customer { get; set; }
        public List<ViewLine> Lines { get; } = [];
    }

    protected class ViewLine
    {
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }

        public int OrderId { get; set; }
        public string Text { get; set; }
    }
}
