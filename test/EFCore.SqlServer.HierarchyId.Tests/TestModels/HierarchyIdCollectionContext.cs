// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.EntityFrameworkCore.TestUtilities;

namespace Microsoft.EntityFrameworkCore.SqlServer.TestModels;

internal class HierarchyIdCollectionContext : DbContext
{
    private readonly TestSqlLoggerFactory _loggerFactory = new();

    public DbSet<Route> Routes { get; set; } = null!;

    public string Sql
        => _loggerFactory.Sql;

    public void ClearSql()
        => _loggerFactory.Clear();

    protected override void OnConfiguring(DbContextOptionsBuilder options)
        => options
            .UseSqlServer(
                SqlServerTestStore.CreateConnectionString("HierarchyIdCollectionTests"),
                x => x.UseHierarchyId())
            .UseLoggerFactory(_loggerFactory);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Route>().Property(r => r.Id).ValueGeneratedNever();
}

internal class Route
{
    public int Id { get; set; }
    public List<HierarchyId> Stops { get; set; } = [];
}
