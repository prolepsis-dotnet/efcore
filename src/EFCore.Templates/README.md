> **Unofficial.** This package is a community build of Entity Framework Core from [Prolepsis](https://prolepsis.oneunicorn.com). It is not affiliated with, endorsed by, or supported by Microsoft. Use it instead of the matching Microsoft package, not together with it.

The `Prolepsis.EntityFrameworkCore.Templates` package contains T4 templates for scaffolding (reverse engineering) a `DbContext` and entity types from an existing database.

## Usage

First, install the templates NuGet package:

```
dotnet new install Prolepsis.EntityFrameworkCore.Templates
```

Next, can templates to your project:

```dotnetcli
dotnet new ef-templates
```

See [_Custom Reverse Engineering Templates_](https://learn.microsoft.com/ef/core/managing-schemas/scaffolding/templates) for more information on using T4 templates with EF Core.

## Getting started with EF Core

See [Getting started with EF Core](https://learn.microsoft.com/ef/core/get-started/overview/install) for more information about EF NuGet packages, including which to install when getting started. That page uses Microsoft's package names: for these packages, use `Prolepsis.` in place of `Microsoft.`, and `Prolepsis.dotnet-ef` in place of `dotnet-ef`.

## Feedback

If you find a bug or have a problem with this package, please [open an issue](https://github.com/prolepsis-dotnet/efcore/issues) in the Prolepsis repository. Please don't report it to Microsoft.
