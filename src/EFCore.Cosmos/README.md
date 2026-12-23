> **Unofficial.** This package is a community build of Entity Framework Core from [Prolepsis](https://prolepsis.oneunicorn.com). It is not affiliated with, endorsed by, or supported by Microsoft. Use it instead of the matching Microsoft package, not together with it.

`Prolepsis.EntityFrameworkCore.Cosmos` is the EF Core database provider package for Azure Cosmos DB.

## Usage

Call the `UseCosmos` method to choose the Azure Cosmos DB database provider for your `DbContext`. For example:

```csharp
protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    => optionsBuilder.UseCosmos(
        "https://localhost:8081",
        "C2y6yDjf5/R+ob0N8A7Cgv30VRDJIWEHLM+4QDU5DE2nQ9nDuVTqobD4b8mGGyPMbIZnqyMsEcaGQy67XIw/Jw==",
        databaseName: "OrdersDB");
```

## Getting started with EF Core

See [Getting started with EF Core](https://learn.microsoft.com/ef/core/get-started/overview/install) for more information about EF NuGet packages, including which to install when getting started. That page uses Microsoft's package names: for these packages, use `Prolepsis.` in place of `Microsoft.`, and `Prolepsis.dotnet-ef` in place of `dotnet-ef`.

## Additional documentation

See [EF Core Azure Cosmos DB Provider](https://learn.microsoft.com/ef/core/providers/cosmos/) for more information about the features of this database provider.

## Feedback

If you find a bug or have a problem with this package, please [open an issue](https://github.com/prolepsis-dotnet/efcore/issues) in the Prolepsis repository. Please don't report it to Microsoft.
