> **Unofficial.** This package is a community build of Entity Framework Core from [Prolepsis](https://prolepsis.oneunicorn.com). It is not affiliated with, endorsed by, or supported by Microsoft. Use it instead of the matching Microsoft package, not together with it.

Entity Framework Core (EF Core) is a modern object-database mapper that lets you build a clean, portable, and high-level data access layer with .NET (C#) across a variety of databases, including SQL Server (on-premises and Azure), SQLite, MySQL, PostgreSQL, Oracle, and Azure Cosmos DB. It supports LINQ queries, change tracking, updates, and schema migrations.

## Getting started

### Prerequisites

Make sure to install the same version of all Prolepsis EF Core packages. For example, if version 11.1.1.1 of Prolepsis.EntityFrameworkCore.SqlServer is installed, then all other Prolepsis.EntityFrameworkCore.* packages must also be at 11.1.1.1.

## Usage

To use Prolepsis.EntityFrameworkCore in your application, you will typically need to create a class that inherits from [DbContext](https://learn.microsoft.com/dotnet/api/microsoft.entityframeworkcore.dbcontext), which represents your database session. You can then define classes that represent your database entities, and use LINQ queries to interact with the database.

Here's an example of how you might define a database context and an entity:

```c#
using Microsoft.EntityFrameworkCore;

public class MyDbContext : DbContext
{
    public DbSet<Customer> Customers { get; set; }
}

public class Customer
{
    public int Id { get; set; }
    public string Name { get; set; }
}
```

You can then use the MyDbContext class to interact with the database:

```c#
using var context = new MyDbContext();

// Add a new customer
context.Customers.Add(new Customer { Name = "John Doe" });
context.SaveChanges();

// Retrieve all customers
var customers = context.Customers.ToList();
```

Prolepsis.EntityFrameworkCore supports multiple [database providers](https://learn.microsoft.com/ef/core/providers/), including SQL Server, MySQL, PostgreSQL, SQLite, and others. You will need to install the provider package for your chosen database. For example, to use SQL Server, you would install the [Prolepsis.EntityFrameworkCore.SqlServer package](https://www.nuget.org/packages/Prolepsis.EntityFrameworkCore.SqlServer).

You would then configure your database context to use the SQL Server provider:

```c#
using Microsoft.EntityFrameworkCore;

public class MyDbContext : DbContext
{
    protected override void OnConfiguring(DbContextOptionsBuilder options)
        => options.UseSqlServer(@"Data Source=(localdb)\MSSQLLocalDB;Initial Catalog=MyDatabase");

    public DbSet<Customer> Customers { get; set; }
}

public class Customer
{
    public int Id { get; set; }
    public string Name { get; set; }
}
```

## Additional documentation

- [Getting Started with Entity Framework Core](https://learn.microsoft.com/ef/core/get-started/overview/first-app).
- Follow the [ASP.NET Core Tutorial](https://learn.microsoft.com/aspnet/core/data/ef-rp/intro?view=aspnetcore-7.0&tabs=visual-studio) to use EF Core in a web app.
- [Releases and planning(roadmap)](https://learn.microsoft.com/ef/core/what-is-new/)
- [How to write an EF Core provider](https://learn.microsoft.com/ef/core/providers/writing-a-provider)

## Feedback

If you find a bug or have a problem with this package, please [open an issue](https://github.com/prolepsis-dotnet/efcore/issues) in the Prolepsis repository. Please don't report it to Microsoft.
