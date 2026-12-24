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
        = [typeof(Ticket), typeof(Order), typeof(Region), typeof(Line), typeof(Agent), typeof(Skill), typeof(Comment)];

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
            modelBuilder.Entity(type).Property<int>("Id").ValueGeneratedNever();
        }

        modelBuilder.Entity<Ticket>().Property(t => t.Source).HasConversion<string>();
        modelBuilder.Entity<Ticket>().HasOne(t => t.Agent).WithMany().OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<Comment>().HasOne(t => t.Author).WithMany().OnDelete(DeleteBehavior.NoAction);

        if (Kind == ModelKind.Filtered)
        {
            modelBuilder.Entity<Order>().HasQueryFilter(o => !o.Hidden);
            modelBuilder.Entity<Line>().HasQueryFilter(l => l.Quantity != Data.HiddenQuantity);
            modelBuilder.Entity<Comment>().HasQueryFilter(c => !c.Hidden);
        }
        else if (Kind == ModelKind.RequiredFiltered)
        {
            modelBuilder.Entity<Agent>().HasQueryFilter(a => a.Level != 3);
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
