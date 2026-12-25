// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Query;

#nullable disable

public class AdHocJoinCardinalityQuerySqlServerTest(NonSharedFixture fixture) : AdHocJoinCardinalityQueryRelationalTestBase(fixture)
{
    protected override string BinaryCollation
        => "Latin1_General_100_BIN2";

    protected override string CaseInsensitiveCollation
        => "Latin1_General_100_CI_AS";

    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqlServerTestStoreFactory.Instance;

    [Fact]
    public virtual async Task LeftJoin_with_TemporalAll_keeps_all_matches()
    {
        await using var context = await CreateTemporalContext();

        var names = await context.Employees
            .LeftJoin(context.Departments.TemporalAll(), e => e.DepartmentId, d => d.Id, (e, d) => e.Name)
            .ToListAsync();

        // The department has two versions.
        Assert.Equal(["Eve", "Eve"], names);
    }

    [Fact]
    public virtual async Task Join_with_TemporalAsOf_removes_rows()
    {
        await using var context = await CreateTemporalContext();

        var names = await context.Employees
            .Join(
                context.Departments.TemporalAsOf(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
                e => e.DepartmentId, d => d.Id, (e, d) => e.Name)
            .ToListAsync();

        // The department didn't exist yet.
        Assert.Empty(names);
    }

    [Fact]
    public virtual async Task Join_from_TemporalAll_removes_rows_without_principal()
    {
        await using var context = await CreateTemporalContext();

        var names = await context.Employees.TemporalAll()
            .Join(context.Departments, e => e.DepartmentId, d => d.Id, (e, d) => e.Name)
            .ToListAsync();

        // Adam and their department were deleted.
        Assert.Equal(["Eve"], names);
    }

    [Fact]
    public virtual async Task LeftJoin_with_TemporalAsOf_on_key_is_removed()
    {
        await using var context = await CreateTemporalContext();

        // At one point in time, there's only one version of each department.
        await AssertNoJoin(
            context.Employees.LeftJoin(
                context.Departments.TemporalAsOf(DateTime.UtcNow), e => e.DepartmentId, d => d.Id, (e, d) => e.Name),
            ["Eve"]);
    }

    private async Task<TemporalJoinContext> CreateTemporalContext()
        => (await InitializeNonSharedTest<TemporalJoinContext>(
                onModelCreating: modelBuilder =>
                {
                    modelBuilder.Entity<Department>().ToTable("Departments", t => t.IsTemporal());
                    modelBuilder.Entity<Employee>(b =>
                    {
                        b.ToTable("Employees", t => t.IsTemporal());
                        b.HasOne<Department>().WithMany().HasForeignKey(e => e.DepartmentId);
                    });
                },
                seed: async context =>
                {
                    var department = new Department { Name = "Sales" };
                    var deletedDepartment = new Department { Name = "Fax" };
                    context.AddRange(department, deletedDepartment);
                    await context.SaveChangesAsync();

                    var deletedEmployee = new Employee { Name = "Adam", DepartmentId = deletedDepartment.Id };
                    context.AddRange(new Employee { Name = "Eve", DepartmentId = department.Id }, deletedEmployee);
                    await context.SaveChangesAsync();

                    department.Name = "Marketing";
                    context.Remove(deletedEmployee);
                    await context.SaveChangesAsync();

                    context.Remove(deletedDepartment);
                    await context.SaveChangesAsync();
                }))
            .CreateDbContext();

    protected class TemporalJoinContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Department> Departments { get; set; }
        public DbSet<Employee> Employees { get; set; }
    }

    protected class Department
    {
        public int Id { get; set; }
        public string Name { get; set; }
    }

    protected class Employee
    {
        public int Id { get; set; }
        public int DepartmentId { get; set; }
        public string Name { get; set; }
    }
}
