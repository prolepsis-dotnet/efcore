// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>In alphabetical order, so that values stored as text are ordered in the same way as in C#.</summary>
public enum Channel { Email, Phone, Web }

public enum Status { Open, Shipped }

public class Ticket
{
    public int Id { get; set; }
    public Channel Channel { get; set; }

    /// <summary>Stored as a string.</summary>
    public Channel Source { get; set; }

    public bool IsOpen { get; set; }
    public int Priority { get; set; }
    public int? Score { get; set; }
    public string? Title { get; set; }
    public int? OrderId { get; set; }

    /// <summary>An optional reference.</summary>
    public Order? Order { get; set; }

    public int AgentId { get; set; }

    /// <summary>A required reference.</summary>
    public Agent Agent { get; set; } = null!;

    public List<Comment> Comments { get; set; } = [];

    public int? AssetId { get; set; }

    /// <summary>A reference to a hierarchy.</summary>
    public Asset? Asset { get; set; }

    public int? LoanerId { get; set; }

    /// <summary>A reference to a derived type.</summary>
    public Laptop? Loaner { get; set; }

    public int CustomerId { get; set; }

    /// <summary>A required reference to a hierarchy.</summary>
    public Party Customer { get; set; } = null!;

    public int? ContactId { get; set; }
    public Person? Contact { get; set; }
    public List<Payment> Payments { get; set; } = [];

    /// <summary>A required complex type.</summary>
    public Address Address { get; set; } = new();

    /// <summary>An optional complex type.</summary>
    public Address? Billing { get; set; }

    /// <summary>An optional owned type.</summary>
    public Caller? Caller { get; set; }

    /// <summary>A required owned type.</summary>
    public Stamp Stamp { get; set; } = new();

    public List<Note> Notes { get; set; } = [];

    /// <summary>A required complex type in a JSON column.</summary>
    public Profile Profile { get; set; } = new();

    /// <summary>An optional complex type in a JSON column.</summary>
    public Profile? Draft { get; set; }

    // Primitive collections.
    public List<int> Codes { get; set; } = [];
    public string[] Words { get; set; } = [];
    public List<int?> Gaps { get; set; } = [];

    /// <summary>Many-to-many.</summary>
    public List<Label> Labels { get; set; } = [];
}

public class Order
{
    public int Id { get; set; }
    public Status Status { get; set; }
    public int Total { get; set; }
    public int? Discount { get; set; }
    public bool Hidden { get; set; }
    public int? RegionId { get; set; }
    public Region? Region { get; set; }
    public List<Line> Lines { get; set; } = [];
}

public class Label
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int Weight { get; set; }
    public List<Ticket> Tickets { get; set; } = [];
}

public class Region
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public class Line
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public int Quantity { get; set; }
}

public class Agent
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int Level { get; set; }
    public List<Skill> Skills { get; set; } = [];
    public List<Asset> Assets { get; set; } = [];

    // Owned types in JSON columns are here, and not on tickets, because EF Core can't combine entities that have them as sets.

    /// <summary>An optional owned type in a JSON column.</summary>
    public Meta? Meta { get; set; }

    /// <summary>An owned collection in a JSON column.</summary>
    public List<Alert> Alerts { get; set; } = [];
}

public class Skill
{
    public int Id { get; set; }
    public int AgentId { get; set; }
    public int Rank { get; set; }
}

public class Comment
{
    public int Id { get; set; }
    public int TicketId { get; set; }
    public int Length { get; set; }
    public bool Hidden { get; set; }
    public int? AuthorId { get; set; }
    public Agent? Author { get; set; }
}

public enum ModelKind
{
    /// <summary>No query filters.</summary>
    Plain,

    /// <summary>Filters on an optional reference and on collections.</summary>
    Filtered,

    /// <summary>
    ///     A filter on a required reference. EF Core may leave out the rows that refer to a hidden one, by design, and LINQ to Objects has no
    ///     equivalent, so queries that use the reference are only compared between builds.
    /// </summary>
    RequiredFiltered
}

public class HelpDesk(ModelKind kind, Action<DbContextOptionsBuilder> configure) : DbContext
{
    private static readonly Type[] EntityTypes
        =
        [
            typeof(Ticket), typeof(Order), typeof(Region), typeof(Line), typeof(Agent), typeof(Skill), typeof(Comment),
            typeof(Asset), typeof(Device), typeof(Laptop), typeof(Licence), typeof(Party), typeof(Person), typeof(Company),
            typeof(Payment), typeof(Card), typeof(Transfer), typeof(Label)
        ];

    public ModelKind Kind { get; } = kind;

    public DbSet<Ticket> Tickets
        => Set<Ticket>();

    public DbSet<Order> Orders
        => Set<Order>();

    public DbSet<Region> Regions
        => Set<Region>();

    public DbSet<Line> Lines
        => Set<Line>();

    public DbSet<Agent> Agents
        => Set<Agent>();

    public DbSet<Skill> Skills
        => Set<Skill>();

    public DbSet<Comment> Comments
        => Set<Comment>();

    public DbSet<Asset> Assets
        => Set<Asset>();

    public DbSet<Device> Devices
        => Set<Device>();

    public DbSet<Laptop> Laptops
        => Set<Laptop>();

    public DbSet<Licence> Licences
        => Set<Licence>();

    public DbSet<Party> Parties
        => Set<Party>();

    public DbSet<Person> People
        => Set<Person>();

    public DbSet<Company> Companies
        => Set<Company>();

    public DbSet<Payment> Payments
        => Set<Payment>();

    public DbSet<Card> Cards
        => Set<Card>();

    public DbSet<Transfer> Transfers
        => Set<Transfer>();

    public DbSet<Label> Labels
        => Set<Label>();

    private static readonly Type[] ComplexTypes = [typeof(Address), typeof(Geo), typeof(Profile), typeof(Spot), typeof(Entry)];

    private static readonly Type[] OwnedTypes
        = [typeof(Caller), typeof(Visit), typeof(Stamp), typeof(Note), typeof(Meta), typeof(Tag), typeof(Alert)];

    public static bool IsComplex(Type type)
        => ComplexTypes.Contains(type);

    public static bool IsOwned(Type type)
        => OwnedTypes.Contains(type);

    /// <summary>Whether a value of this type has members that a query can read: an entity, or an owned or complex type.</summary>
    public static bool HasMembers(Type type)
        => IsEntity(type) || IsOwned(type) || IsComplex(type);

    /// <summary>The name of the property with the table of a type, as a query in C# uses it.</summary>
    public static string GetSetName(Type type)
        => typeof(HelpDesk).GetProperties().Single(p => p.PropertyType == typeof(DbSet<>).MakeGenericType(type)).Name;

    /// <summary>The entity types that derive from this one, directly or not.</summary>
    public static IReadOnlyList<Type> GetDerivedTypes(Type type)
        => IsEntity(type) ? EntityTypes.Where(t => t.IsSubclassOf(type)).ToList() : [];

    /// <summary>All entity types except the one that queries start with.</summary>
    public static IReadOnlyList<Type> OtherTypes { get; } = EntityTypes[1..];

    public static bool IsEntity(Type type)
        => EntityTypes.Contains(type);

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        configure(optionsBuilder);
        optionsBuilder.ReplaceService<IModelCacheKeyFactory, KindModelCacheKeyFactory>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        foreach (var type in EntityTypes)
        {
            var entity = modelBuilder.Entity(type);
            if (!IsEntity(type.BaseType!))
            {
                entity.Property<int>("Id").ValueGeneratedNever();
            }
        }

        modelBuilder.Entity<Ticket>(
            b =>
            {
                b.ComplexProperty(t => t.Address, a => a.ComplexProperty(x => x.Geo));
                b.ComplexProperty(t => t.Billing, a => a.ComplexProperty(x => x.Geo));
                b.OwnsOne(t => t.Caller, c => c.OwnsOne(x => x.Visit));
                b.OwnsOne(t => t.Stamp);
                b.Navigation(t => t.Stamp).IsRequired();
                b.OwnsMany(t => t.Notes, n => n.Property(x => x.Id).ValueGeneratedNever());
                b.ComplexProperty(
                    t => t.Profile, p =>
                    {
                        p.ToJson();
                        p.ComplexProperty(x => x.Origin);
                        p.ComplexCollection(x => x.Entries);
                    });
                b.ComplexProperty(
                    t => t.Draft, p =>
                    {
                        p.ToJson();
                        p.ComplexProperty(x => x.Origin);
                        p.ComplexCollection(x => x.Entries);
                    });
            });
        modelBuilder.Entity<Agent>(
            b =>
            {
                b.OwnsOne(
                    t => t.Meta, m =>
                    {
                        m.ToJson();
                        m.OwnsOne(x => x.Main);
                        m.OwnsMany(x => x.Tags);
                    });
                b.OwnsMany(t => t.Alerts, a => a.ToJson());
            });
        modelBuilder.Entity<Asset>().ComplexProperty(a => a.Place);
        modelBuilder.Entity<Licence>().OwnsOne(l => l.Terms);
        modelBuilder.Entity<Person>().ComplexProperty(p => p.Home, a => a.ComplexProperty(x => x.Geo));
        modelBuilder.Entity<Company>().OwnsMany(c => c.Offices, n => n.Property(x => x.Id).ValueGeneratedNever());
        modelBuilder.Entity<Card>().ComplexProperty(c => c.Limit);
        modelBuilder.Entity<Ticket>().HasMany(t => t.Labels).WithMany(l => l.Tickets);
        modelBuilder.Entity<Party>().UseTptMappingStrategy();
        modelBuilder.Entity<Payment>().UseTpcMappingStrategy();
        modelBuilder.Entity<Ticket>().HasOne(t => t.Asset).WithMany().HasForeignKey(t => t.AssetId);
        modelBuilder.Entity<Ticket>().HasOne(t => t.Loaner).WithMany().HasForeignKey(t => t.LoanerId);
        modelBuilder.Entity<Ticket>().HasOne(t => t.Customer).WithMany().HasForeignKey(t => t.CustomerId);
        modelBuilder.Entity<Ticket>().HasOne(t => t.Contact).WithMany().HasForeignKey(t => t.ContactId);
        modelBuilder.Entity<Ticket>().HasMany(t => t.Payments).WithOne().HasForeignKey(p => p.TicketId);
        modelBuilder.Entity<Asset>().HasOne(a => a.Owner).WithMany(a => a.Assets).HasForeignKey(a => a.OwnerId);
        modelBuilder.Entity<Licence>().HasOne(l => l.Vendor).WithMany(c => c.Licences).HasForeignKey(l => l.VendorId);
        modelBuilder.Entity<Person>().HasOne(p => p.Employer).WithMany(c => c.Staff).HasForeignKey(p => p.EmployerId);
        modelBuilder.Entity<Transfer>().HasOne(t => t.Payer).WithMany().HasForeignKey(t => t.PayerId);

        modelBuilder.Entity<Ticket>().Property(t => t.Source).HasConversion<string>();
        modelBuilder.Entity<Ticket>().HasOne(t => t.Agent).WithMany().OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<Comment>().HasOne(t => t.Author).WithMany().OnDelete(DeleteBehavior.NoAction);

        if (Kind == ModelKind.Filtered)
        {
            modelBuilder.Entity<Order>().HasQueryFilter(o => !o.Hidden);
            modelBuilder.Entity<Line>().HasQueryFilter(l => l.Quantity != Data.HiddenQuantity);
            modelBuilder.Entity<Comment>().HasQueryFilter(c => !c.Hidden);
            modelBuilder.Entity<Asset>().HasQueryFilter(a => !a.Retired);
            modelBuilder.Entity<Payment>().HasQueryFilter(p => p.Amount != Data.HiddenAmount);
            modelBuilder.Entity<Label>().HasQueryFilter(l => l.Weight != Data.HiddenWeight);
        }
        else if (Kind == ModelKind.RequiredFiltered)
        {
            modelBuilder.Entity<Agent>().HasQueryFilter(a => a.Level != 3);
        }

        // SQL Server refuses foreign keys with more than one way to cascade a delete.
        foreach (var foreignKey in modelBuilder.Model.GetEntityTypes().SelectMany(t => t.GetDeclaredForeignKeys()))
        {
            if (!foreignKey.IsOwnership && !foreignKey.IsBaseLinking())
            {
                foreignKey.DeleteBehavior = DeleteBehavior.NoAction;
            }
        }
    }

    // Without this, all kinds of model would share the first one that was built.
    private sealed class KindModelCacheKeyFactory : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime)
            => (typeof(HelpDesk), ((HelpDesk)context).Kind, designTime);
    }
}

public interface IRow
{
    object?[] Values { get; }
}

/// <summary>
///     Projections use these instead of anonymous types, so that a query can be changed to project values of other types.
/// </summary>
public record Row<TA>(TA A) : IRow
{
    public object?[] Values
        => [A];
}

public record Row<TA, TB>(TA A, TB B) : IRow
{
    public object?[] Values
        => [A, B];
}

/// <summary>The result of a left join: <see cref="B" /> is null when there is no match.</summary>
public record OptionalRow<TA, TB>(TA A, TB? B) : IRow
{
    public object?[] Values
        => [A, B];
}

public record Row<TA, TB, TC>(TA A, TB B, TC C) : IRow
{
    public object?[] Values
        => [A, B, C];
}

public record Row<TA, TB, TC, TD>(TA A, TB B, TC C, TD D) : IRow
{
    public object?[] Values
        => [A, B, C, D];
}
