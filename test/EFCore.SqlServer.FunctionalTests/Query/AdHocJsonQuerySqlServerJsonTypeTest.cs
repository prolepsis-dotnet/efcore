// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Query;

[ConditionalClass(typeof(SqlServerTestEnvironment), nameof(SqlServerTestEnvironment.IsJsonTypeSupported))]
public class AdHocJsonQuerySqlServerJsonTypeTest(NonSharedFixture fixture)
    : NonSharedModelTestBase(fixture), IClassFixture<NonSharedFixture>
{
    protected override string NonSharedStoreName
        => "AdHocJsonQueryJsonTypeTest";

    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqlServerTestStoreFactory.Instance;

    protected override DbContextOptionsBuilder AddNonSharedOptions(DbContextOptionsBuilder builder)
        => base.AddNonSharedOptions(builder)
            .ConfigureWarnings(w => w.Ignore(RelationalEventId.OwnedEntityMappedToJsonCollectionWarning));

    private TestSqlLoggerFactory TestSqlLoggerFactory
        => (TestSqlLoggerFactory)ListLoggerFactory;

    [Theory] // Issue #39277
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public Task Json_collection_Any_with_nested_scalar_predicate_AzureSql(bool complex, bool subquery, bool async)
        => Json_collection_Any_with_nested_scalar_predicate(complex, azureSql: true, subquery, async);

    [ConditionalTheory(typeof(SqlServerTestEnvironment), nameof(SqlServerTestEnvironment.IsNotAzureSql))] // Issue #39277
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public Task Json_collection_Any_with_nested_scalar_predicate_SqlServer(bool complex, bool subquery, bool async)
        => Json_collection_Any_with_nested_scalar_predicate(complex, azureSql: false, subquery, async);

    private async Task Json_collection_Any_with_nested_scalar_predicate(bool complex, bool azureSql, bool subquery, bool async)
    {
        await using var context = await CreateContext39277(complex, azureSql);
        var entities = context.Set<Context39277.Entity>();
        var query = (subquery
                ? entities.Where(e => e.Document.Entries.OrderBy(entry => entry.Metadata.Number).Take(1).Any(entry
                    => entry.Metadata.Name.ToLower().Contains("driver") && entry.Metadata.Number == 7))
                : entities.Where(e => e.Document.Entries.Any(entry
                    => entry.Metadata.Name.ToLower().Contains("driver") && entry.Metadata.Number == 7)))
            .Select(e => e.Id);

        var result = async ? await query.ToListAsync() : query.ToList();

        Assert.Equal(subquery ? new[] { 1 } : [1, 4], result.Order());

        AssertSql(
            (azureSql, subquery) switch
            {
                (true, false) => """
SELECT [e].[Id]
FROM [Entity] AS [e]
WHERE EXISTS (
    SELECT 1
    FROM OPENJSON([e].[Document], '$.Entries') WITH ([Metadata] nvarchar(max) '$.Metadata' AS JSON) AS [e0]
    WHERE LOWER(JSON_VALUE(CAST([e0].[Metadata] AS json), '$.Name' RETURNING nvarchar(max))) LIKE N'%driver%' AND JSON_VALUE(CAST([e0].[Metadata] AS json), '$.Number' RETURNING int) = 7)
""",
                (false, false) => """
SELECT [e].[Id]
FROM [Entity] AS [e]
WHERE EXISTS (
    SELECT 1
    FROM OPENJSON([e].[Document], '$.Entries') WITH ([Metadata] json '$.Metadata' AS JSON) AS [e0]
    WHERE LOWER(JSON_VALUE([e0].[Metadata], '$.Name' RETURNING nvarchar(max))) LIKE N'%driver%' AND JSON_VALUE([e0].[Metadata], '$.Number' RETURNING int) = 7)
""",
                (true, true) => """
SELECT [e].[Id]
FROM [Entity] AS [e]
WHERE EXISTS (
    SELECT 1
    FROM (
        SELECT TOP(1) [e0].[Metadata]
        FROM OPENJSON([e].[Document], '$.Entries') WITH ([Metadata] nvarchar(max) '$.Metadata' AS JSON) AS [e0]
        ORDER BY JSON_VALUE(CAST([e0].[Metadata] AS json), '$.Number' RETURNING int)
    ) AS [e1]
    WHERE LOWER(JSON_VALUE(CAST([e1].[Metadata] AS json), '$.Name' RETURNING nvarchar(max))) LIKE N'%driver%' AND JSON_VALUE(CAST([e1].[Metadata] AS json), '$.Number' RETURNING int) = 7)
""",
                (false, true) => """
SELECT [e].[Id]
FROM [Entity] AS [e]
WHERE EXISTS (
    SELECT 1
    FROM (
        SELECT TOP(1) [e0].[Metadata]
        FROM OPENJSON([e].[Document], '$.Entries') WITH ([Metadata] json '$.Metadata' AS JSON) AS [e0]
        ORDER BY JSON_VALUE([e0].[Metadata], '$.Number' RETURNING int)
    ) AS [e1]
    WHERE LOWER(JSON_VALUE([e1].[Metadata], '$.Name' RETURNING nvarchar(max))) LIKE N'%driver%' AND JSON_VALUE([e1].[Metadata], '$.Number' RETURNING int) = 7)
"""
            });
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Json_collection_Count_with_nested_scalar_predicate_AzureSql(bool complex)
    {
        await using var context = await CreateContext39277(complex, azureSql: true);

        var result = await context.Set<Context39277.Entity>()
            .Where(e => e.Document.Entries.Count(entry => entry.Metadata.Number > 6) == 2)
            .Select(e => e.Id)
            .ToListAsync();

        Assert.Equal([1], result);

        AssertSql(
            """
SELECT [e].[Id]
FROM [Entity] AS [e]
WHERE (
    SELECT COUNT(*)
    FROM OPENJSON([e].[Document], '$.Entries') WITH ([Metadata] nvarchar(max) '$.Metadata' AS JSON) AS [e0]
    WHERE JSON_VALUE(CAST([e0].[Metadata] AS json), '$.Number' RETURNING int) > 6) = 2
""");
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Json_collection_Sum_of_nested_scalar_AzureSql(bool complex)
    {
        await using var context = await CreateContext39277(complex, azureSql: true);

        var result = await context.Set<Context39277.Entity>()
            .OrderBy(e => e.Id)
            .Select(e => e.Document.Entries.Sum(entry => entry.Metadata.Number))
            .ToListAsync();

        Assert.Equal([15, 8, 7, 13], result);

        AssertSql(
            """
SELECT (
    SELECT ISNULL(SUM(JSON_VALUE(CAST([e0].[Metadata] AS json), '$.Number' RETURNING int)), 0)
    FROM OPENJSON([e].[Document], '$.Entries') WITH ([Metadata] nvarchar(max) '$.Metadata' AS JSON) AS [e0])
FROM [Entity] AS [e]
ORDER BY [e].[Id]
""");
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Json_collection_SelectMany_nested_scalar_AzureSql(bool complex)
    {
        await using var context = await CreateContext39277(complex, azureSql: true);

        var result = await context.Set<Context39277.Entity>()
            .SelectMany(e => e.Document.Entries)
            .Select(entry => entry.Metadata.Number)
            .ToListAsync();

        Assert.Equal([6, 7, 7, 7, 8, 8], result.Order());

        AssertSql(
            """
SELECT JSON_VALUE(CAST([e0].[Metadata] AS json), '$.Number' RETURNING int)
FROM [Entity] AS [e]
CROSS APPLY OPENJSON([e].[Document], '$.Entries') WITH ([Metadata] nvarchar(max) '$.Metadata' AS JSON) AS [e0]
""");
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Json_collection_Distinct_nested_scalar_AzureSql(bool complex)
    {
        await using var context = await CreateContext39277(complex, azureSql: true);

        var result = await context.Set<Context39277.Entity>()
            .OrderBy(e => e.Id)
            .Select(e => e.Document.Entries.Select(entry => entry.Metadata.Number).Distinct().Count())
            .ToListAsync();

        Assert.Equal([2, 1, 1, 2], result);

        AssertSql(
            """
SELECT (
    SELECT COUNT(*)
    FROM (
        SELECT DISTINCT JSON_VALUE(CAST([e0].[Metadata] AS json), '$.Number' RETURNING int) AS [c]
        FROM OPENJSON([e].[Document], '$.Entries') WITH ([Metadata] nvarchar(max) '$.Metadata' AS JSON) AS [e0]
    ) AS [e1])
FROM [Entity] AS [e]
ORDER BY [e].[Id]
""");
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Json_collection_Take_then_Sum_of_nested_scalar_AzureSql(bool complex)
    {
        await using var context = await CreateContext39277(complex, azureSql: true);

        var result = await context.Set<Context39277.Entity>()
            .OrderBy(e => e.Id)
            .Select(e => e.Document.Entries.OrderBy(entry => entry.Metadata.Number).Take(1).Sum(entry => entry.Metadata.Number))
            .ToListAsync();

        Assert.Equal([7, 8, 7, 6], result);

        AssertSql(
            """
SELECT (
    SELECT ISNULL(SUM(JSON_VALUE(CAST([e1].[c] AS json), '$.Number' RETURNING int)), 0)
    FROM (
        SELECT TOP(1) [e0].[Metadata] AS [c]
        FROM OPENJSON([e].[Document], '$.Entries') WITH ([Metadata] nvarchar(max) '$.Metadata' AS JSON) AS [e0]
        ORDER BY JSON_VALUE(CAST([e0].[Metadata] AS json), '$.Number' RETURNING int)
    ) AS [e1])
FROM [Entity] AS [e]
ORDER BY [e].[Id]
""");
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Json_collection_SelectMany_with_Take_nested_scalar_AzureSql(bool complex)
    {
        await using var context = await CreateContext39277(complex, azureSql: true);

        var result = await context.Set<Context39277.Entity>()
            .SelectMany(e => e.Document.Entries.OrderBy(entry => entry.Metadata.Number).Take(1))
            .Select(entry => entry.Metadata.Number)
            .ToListAsync();

        Assert.Equal([6, 7, 7, 8], result.Order());

        AssertSql(
            """
SELECT JSON_VALUE(CAST([e1].[c] AS json), '$.Number' RETURNING int)
FROM [Entity] AS [e]
CROSS APPLY (
    SELECT TOP(1) [e0].[Metadata] AS [c]
    FROM OPENJSON([e].[Document], '$.Entries') WITH ([Metadata] nvarchar(max) '$.Metadata' AS JSON) AS [e0]
    ORDER BY JSON_VALUE(CAST([e0].[Metadata] AS json), '$.Number' RETURNING int)
) AS [e1]
""");
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Json_collection_DefaultIfEmpty_nested_scalar_AzureSql(bool complex)
    {
        await using var context = await CreateContext39277(complex, azureSql: true);

        var result = await context.Set<Context39277.Entity>()
            .OrderBy(e => e.Id)
            .SelectMany(e => e.Document.Entries.Where(entry => entry.Metadata.Number == 8).DefaultIfEmpty(),
                (e, entry) => (int?)entry!.Metadata.Number)
            .ToListAsync();

        Assert.Equal([8, 8, null, null], result);

        AssertSql(
            """
SELECT JSON_VALUE(CAST([e1].[c] AS json), '$.Number' RETURNING int)
FROM [Entity] AS [e]
OUTER APPLY (
    SELECT [e0].[Metadata] AS [c]
    FROM OPENJSON([e].[Document], '$.Entries') WITH ([Metadata] nvarchar(max) '$.Metadata' AS JSON) AS [e0]
    WHERE JSON_VALUE(CAST([e0].[Metadata] AS json), '$.Number' RETURNING int) = 8
) AS [e1]
ORDER BY [e].[Id]
""");
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Json_collection_ExecuteDelete_with_nested_scalar_predicate_AzureSql(bool complex)
    {
        await using var context = await CreateContext39277(complex, azureSql: true);
        var entities = context.Set<Context39277.Entity>();

        Assert.Equal(1, await entities.Where(e => e.Document.Entries.Any(entry => entry.Metadata.Number == 6)).ExecuteDeleteAsync());
        Assert.Equal([1, 2, 3], await entities.Select(e => e.Id).OrderBy(i => i).ToListAsync());

        AssertSql(
            """
SET NOCOUNT OFF;
DELETE FROM [e]
FROM [Entity] AS [e]
WHERE EXISTS (
    SELECT 1
    FROM OPENJSON([e].[Document], '$.Entries') WITH ([Metadata] nvarchar(max) '$.Metadata' AS JSON) AS [e0]
    WHERE JSON_VALUE(CAST([e0].[Metadata] AS json), '$.Number' RETURNING int) = 6)
""",
            //
            """
SELECT [e].[Id]
FROM [Entity] AS [e]
ORDER BY [e].[Id]
""");
    }

    [ConditionalTheory(typeof(SqlServerTestEnvironment), nameof(SqlServerTestEnvironment.IsNotAzureSql)),
     InlineData(false), InlineData(true)]
    public async Task Json_collection_Any_with_nested_scalar_predicate_SqlServer_160(bool complex)
    {
        await using var context = await CreateContext39277(complex, azureSql: false, compatibilityLevel: 160);

        var result = await context.Set<Context39277.Entity>()
            .Where(e => e.Document.Entries.Any(entry => entry.Metadata.Number == 6))
            .Select(e => e.Id)
            .ToListAsync();

        Assert.Equal([4], result);

        AssertSql(
            """
SELECT [e].[Id]
FROM [Entity] AS [e]
WHERE EXISTS (
    SELECT 1
    FROM OPENJSON([e].[Document], '$.Entries') WITH ([Metadata] nvarchar(max) '$.Metadata' AS JSON) AS [e0]
    WHERE JSON_VALUE(CAST([e0].[Metadata] AS json), '$.Number' RETURNING int) = 6)
""");
    }

    private async Task<Context39277> CreateContext39277(bool complex, bool azureSql, int compatibilityLevel = 170)
    {
        var contextFactory = await InitializeNonSharedTest<Context39277>(
            onConfiguring: b => b.UseSqlServerCompatibilityLevel(170),
            onModelCreating: modelBuilder =>
            {
                var entity = modelBuilder.Entity<Context39277.Entity>();
                entity.Property(e => e.Id).ValueGeneratedNever();

                if (complex)
                {
                    entity.ComplexProperty(
                        e => e.Document, document =>
                        {
                            document.ToJson().HasColumnType("json");
                            document.ComplexCollection(d => d.Entries, entry => entry.ComplexProperty(e => e.Metadata));
                        });
                }
                else
                {
                    entity.OwnsOne(
                        e => e.Document, document =>
                        {
                            document.ToJson().HasColumnType("json");
                            document.OwnsMany(d => d.Entries, entry => entry.OwnsOne(e => e.Metadata));
                        });
                }
            },
            seed: context =>
            {
                context.AddRange(
                    new Context39277.Entity
                    {
                        Id = 1,
                        Document = new Context39277.Document
                        {
                            Entries =
                            [
                                new() { Metadata = new() { Name = "Passenger", Number = 8 } },
                                new() { Metadata = new() { Name = new string('x', 4001) + "Driver", Number = 7 } }
                            ]
                        }
                    },
                    new Context39277.Entity
                    {
                        Id = 2,
                        Document = new Context39277.Document
                        {
                            Entries = [new() { Metadata = new() { Name = "Driver", Number = 8 } }]
                        }
                    },
                    new Context39277.Entity
                    {
                        Id = 3,
                        Document = new Context39277.Document
                        {
                            Entries = [new() { Metadata = new() { Name = "Passenger", Number = 7 } }]
                        }
                    },
                    new Context39277.Entity
                    {
                        Id = 4,
                        Document = new Context39277.Document
                        {
                            Entries =
                            [
                                new() { Metadata = new() { Name = "Passenger", Number = 6 } },
                                new() { Metadata = new() { Name = "Driver", Number = 7 } }
                            ]
                        }
                    });

                return context.SaveChangesAsync();
            });

        await using var context = contextFactory.CreateDbContext();
        var optionsBuilder = new DbContextOptionsBuilder<Context39277>()
            .UseModel(context.Model)
            .UseLoggerFactory(TestSqlLoggerFactory);
        var connectionString = ((SqlServerTestStore)NonSharedTestStore).ConnectionString;

        // The query runs with the configuration of the other product, on the same database.
        if (azureSql)
        {
            optionsBuilder.UseAzureSql(connectionString, b => b.UseCompatibilityLevel(compatibilityLevel));
        }
        else
        {
            optionsBuilder.UseSqlServer(connectionString, b => b.UseCompatibilityLevel(compatibilityLevel));
        }

        return new Context39277(optionsBuilder.Options);
    }

    protected class Context39277(DbContextOptions options) : DbContext(options)
    {
        public class Entity
        {
            public int Id { get; set; }
            public Document Document { get; set; } = null!;
        }

        public class Document
        {
            public List<JsonEntry> Entries { get; set; } = null!;
        }

        public class JsonEntry
        {
            public Metadata Metadata { get; set; } = null!;
        }

        public class Metadata
        {
            public string Name { get; set; } = null!;
            public int Number { get; set; }
        }
    }

    private void AssertSql(params string[] expected)
        => TestSqlLoggerFactory.AssertBaseline(expected);
}
