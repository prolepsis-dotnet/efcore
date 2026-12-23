> **Unofficial.** This package is a community build of Entity Framework Core from [Prolepsis](https://prolepsis.oneunicorn.com). It is not affiliated with, endorsed by, or supported by Microsoft. Use it instead of the matching Microsoft package, not together with it.

`Prolepsis.EntityFrameworkCore.SqlServer.Abstractions` is a small package containing abstractions which may be useful for applications in places where a dependency on the full `Prolepsis.EntityFrameworkCore.SqlServer` is not desirable.

## Usage

This package is included automatically as a dependency of the main [Prolepsis.EntityFrameworkCore.SqlServer](https://www.nuget.org/packages/Prolepsis.EntityFrameworkCore.SqlServer) package. Usually, the abstractions package is only explicitly installed in places where it is undesirable to use the main package. For example, it can be installed to use `HierarchyId` in POCO entity types which are otherwise independent of EF Core.

## Getting started with EF Core

See [Getting started with EF Core](https://learn.microsoft.com/ef/core/get-started/overview/install) for more information about EF NuGet packages, including which to install when getting started. That page uses Microsoft's package names: for these packages, use `Prolepsis.` in place of `Microsoft.`, and `Prolepsis.dotnet-ef` in place of `dotnet-ef`.

## Feedback

If you find a bug or have a problem with this package, please [open an issue](https://github.com/prolepsis-dotnet/efcore/issues) in the Prolepsis repository. Please don't report it to Microsoft.
