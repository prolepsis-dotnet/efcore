// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;

// ReSharper disable MethodHasAsyncOverload

namespace Microsoft.EntityFrameworkCore.Update;

public class InsertDifferentTypesSqlServerTest(NonSharedFixture fixture) : InsertDifferentTypesTestBase(fixture)
{
    // MERGE isn't used for these tables, and there is another statement for keys that aren't an identity
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public virtual Task Types_in_a_memory_optimized_table(bool guidKey)
    {
        if (!SqlServerTestEnvironment.IsMemoryOptimizedTablesSupported)
        {
            Assert.Skip("Memory-optimized tables are not supported");
        }

        return guidKey ? SaveMemoryOptimizedAsync<Guid>() : SaveMemoryOptimizedAsync<int>();
    }

    private async Task SaveMemoryOptimizedAsync<TKey>()
        where TKey : struct
    {
        var factory = await InitializeNonSharedTest<DbContext>(
            b =>
            {
                b.Entity<Vehicle<TKey>>(
                    e =>
                    {
                        e.ToTable("Vehicles", t => t.IsMemoryOptimized());
                        if (typeof(TKey) == typeof(Guid))
                        {
                            e.Property(v => v.Id).HasDefaultValueSql("newid()");
                        }

                        e.Property(v => v.Name).HasDefaultValue("none");
                    });
                b.Entity<Car<TKey>>().ToTable("Vehicles", t => t.IsMemoryOptimized()).Property(c => c.Doors).HasColumnName("Number");
                b.Entity<Boat<TKey>>().ToTable("Vehicles", t => t.IsMemoryOptimized()).Property(c => c.Sails).HasColumnName("Number");
            },
            createTestStore: () => SqlServerTestStore.Create("InsertDifferentTypesMemoryOptimized", multipleActiveResultSets: false));

        using var context = factory.CreateDbContext();
        var rows = new Vehicle<TKey>[]
        {
            new Car<TKey> { Doors = 1 }, new Boat<TKey> { Sails = 2 }, new Car<TKey> { Doors = 3 }, new Boat<TKey> { Sails = 4 },
            new Boat<TKey> { Sails = 5, Name = "own" }
        };
        context.AddRange(rows.AsEnumerable());

        Assert.Equal(5, context.SaveChanges());

        Assert.Equal(["none", "none", "none", "none", "own"], rows.Select(r => r.Name));
        await AssertVehiclesAsync();

        rows[0].Name = "a";
        ((Boat<TKey>)rows[1]).Sails = 0;
        context.Remove(rows[2]);

        Assert.Equal(3, context.SaveChanges());

        rows = [rows[0], rows[1], rows[3], rows[4]];
        await AssertVehiclesAsync();
        await AssertTrackedAsStoredAsync(context, 4);

        async Task AssertVehiclesAsync()
        {
            using var other = factory.CreateDbContext();
            var stored = await other.Set<Vehicle<TKey>>().ToListAsync();
            Assert.Equal(rows.Select(Describe).Order(StringComparer.Ordinal), stored.Select(Describe).Order(StringComparer.Ordinal));
        }

        static string Describe(Vehicle<TKey> vehicle)
            => $"{vehicle.Id} {vehicle.Name} " + (vehicle is Car<TKey> car ? $"car {car.Doors}" : $"boat {((Boat<TKey>)vehicle).Sails}");
    }

    protected override void AssertInsertStatements(string table, int expected)
        => Assert.Equal(
            expected,
            Regex.Count(((TestSqlLoggerFactory)ListLoggerFactory).Sql, $@"^(MERGE|INSERT INTO) \[{table}\]", RegexOptions.Multiline));

    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqlServerTestStoreFactory.Instance;

    // Savepoints are not used with MARS, which the test store otherwise turns on at random
    protected override TestStore CreateTestStore()
        => SqlServerTestStore.Create(NonSharedStoreName, multipleActiveResultSets: false);
}
