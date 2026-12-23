> **Unofficial.** This package is a community build of Entity Framework Core from [Prolepsis](https://prolepsis.oneunicorn.com). It is not affiliated with, endorsed by, or supported by Microsoft. Use it instead of the matching Microsoft package, not together with it.

The `Prolepsis.EntityFrameworkCore.Proxies` package contains implementations of dynamic proxies for [lazy-loading](https://learn.microsoft.com/ef/core/querying/related-data/lazy#lazy-loading-with-proxies) and/or [change-tracking](https://learn.microsoft.com/ef/core/change-tracking/change-detection#change-tracking-proxies).

## Usage

Call `UseLazyLoadingProxies` when configuring your `DbContext` to enable lazy-loading proxies. For example:

```csharp
protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    => optionsBuilder.UseLazyLoadingProxies();
```

Call `UseChangeTrackingProxies` when configuring your `DbContext` to enable change-tracking proxies. For example:

```csharp
protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    => optionsBuilder.UseChangeTrackingProxies();
```

Call both methods for proxies that implement both lazy-loading and change-tracking. For example:

```csharp
protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    => optionsBuilder
        .UseLazyLoadingProxies()
        .UseChangeTrackingProxies();
```

## Getting started with EF Core

See [Getting started with EF Core](https://learn.microsoft.com/ef/core/get-started/overview/install) for more information about EF NuGet packages, including which to install when getting started. That page uses Microsoft's package names: for these packages, use `Prolepsis.` in place of `Microsoft.`, and `Prolepsis.dotnet-ef` in place of `dotnet-ef`.

## Feedback

If you find a bug or have a problem with this package, please [open an issue](https://github.com/prolepsis-dotnet/efcore/issues) in the Prolepsis repository. Please don't report it to Microsoft.
