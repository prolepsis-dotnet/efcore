> **Unofficial.** This package is a community build of Entity Framework Core from [Prolepsis](https://prolepsis.oneunicorn.com). It is not affiliated with, endorsed by, or supported by Microsoft. Use it instead of the matching Microsoft package, not together with it.

`Prolepsis.EntityFrameworkCore.Sqlite.NetTopologySuite` enables use of [SpatiaLite spatial data for SQLite](https://www.gaia-gis.it/fossil/libspatialite/index) with [Entity Framework Core](https://www.nuget.org/packages/Prolepsis.EntityFrameworkCore/) and [NetTopologySuite](https://www.nuget.org/packages/NetTopologySuite/).

## Usage

Call `UseNetTopologySuite` inside the call to `UseSqlite` when configuring the SQLite database provider for your `DbContext`. For example:

```csharp
protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    => options.UseSqlite("Data Source=spatialdata.dat", b => b.UseNetTopologySuite());
```

For more information on using spatial data with EF Core and SQLite, see:

- [Spatial Data in EF Core](https://learn.microsoft.com/ef/core/modeling/spatial)
- [Spatial Data in the SQLite EF Core Provider](https://learn.microsoft.com/ef/core/providers/sqlite/spatial)

## Getting started with EF Core

See [Getting started with EF Core](https://learn.microsoft.com/ef/core/get-started/overview/install) for more information about EF NuGet packages, including which to install when getting started. That page uses Microsoft's package names: for these packages, use `Prolepsis.` in place of `Microsoft.`, and `Prolepsis.dotnet-ef` in place of `dotnet-ef`.

## Feedback

If you find a bug or have a problem with this package, please [open an issue](https://github.com/prolepsis-dotnet/efcore/issues) in the Prolepsis repository. Please don't report it to Microsoft.
