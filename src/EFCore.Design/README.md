> **Unofficial.** This package is a community build of Entity Framework Core from [Prolepsis](https://prolepsis.oneunicorn.com). It is not affiliated with, endorsed by, or supported by Microsoft. Use it instead of the matching Microsoft package, not together with it.

The Entity Framework Core tools help with design-time development tasks. They're primarily used to manage Migrations and to scaffold a `DbContext` and entity types by reverse engineering the schema of a database.

The `Prolepsis.EntityFrameworkCore.Design` package is required for either command-line or Package Manager Console-based tooling, and is a dependency of [Prolepsis.dotnet-ef](https://www.nuget.org/packages/Prolepsis.dotnet-ef) and [Prolepsis.EntityFrameworkCore.Tools](https://www.nuget.org/packages/Prolepsis.EntityFrameworkCore.Tools).

## Usage

Install the package into your project and then use either [Prolepsis.dotnet-ef](https://www.nuget.org/packages/Prolepsis.dotnet-ef) or [Prolepsis.EntityFrameworkCore.Tools](https://www.nuget.org/packages/Prolepsis.EntityFrameworkCore.Tools).

By default, the package will install with `PrivateAssets="All" `so that the tooling assembly will not be included with your published app. For example:

```xml
<PackageReference Include="Prolepsis.EntityFrameworkCore.Design" Version="11.1.1.1">
    <PrivateAssets>all</PrivateAssets>
    <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
</PackageReference>
```

## Getting started with EF Core

See [Getting started with EF Core](https://learn.microsoft.com/ef/core/get-started/overview/install) for more information about EF NuGet packages, including which to install when getting started. That page uses Microsoft's package names: for these packages, use `Prolepsis.` in place of `Microsoft.`, and `Prolepsis.dotnet-ef` in place of `dotnet-ef`.

## Feedback

If you find a bug or have a problem with this package, please [open an issue](https://github.com/prolepsis-dotnet/efcore/issues) in the Prolepsis repository. Please don't report it to Microsoft.
