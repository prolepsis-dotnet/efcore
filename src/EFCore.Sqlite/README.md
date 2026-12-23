> **Unofficial.** This package is a community build of Entity Framework Core from [Prolepsis](https://prolepsis.oneunicorn.com). It is not affiliated with, endorsed by, or supported by Microsoft. Use it instead of the matching Microsoft package, not together with it.

`Prolepsis.EntityFrameworkCore.Sqlite` is the EF Core database provider package for SQLite.

## Usage

Call the `UseSqlite` method to choose the SQLite database provider for your `DbContext`. For example:

```csharp
protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
{
    optionsBuilder.UseSqlite("Data Source=database.db");
}
```

## Getting started with EF Core

See [Getting started with EF Core](https://learn.microsoft.com/ef/core/get-started/overview/install) for more information about EF NuGet packages, including which to install when getting started. That page uses Microsoft's package names: for these packages, use `Prolepsis.` in place of `Microsoft.`, and `Prolepsis.dotnet-ef` in place of `dotnet-ef`.

## Additional documentation

See [SQLite EF Core Database Provider](https://learn.microsoft.com/ef/core/providers/sqlite/) for more information about the features of this database provider.

## Feedback

If you find a bug or have a problem with this package, please [open an issue](https://github.com/prolepsis-dotnet/efcore/issues) in the Prolepsis repository. Please don't report it to Microsoft.
