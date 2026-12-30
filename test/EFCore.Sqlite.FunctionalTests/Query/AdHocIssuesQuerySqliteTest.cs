// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Query;

#nullable disable

public class AdHocIssuesQuerySqliteTest(NonSharedFixture fixture) : AdHocIssuesQueryRelationalTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqliteTestStoreFactory.Instance;

    #region Hex_with_a_null_check

    [Fact]
    public virtual async Task Hex_with_a_null_check_is_null_for_null()
    {
        var contextFactory = await InitializeNonSharedTest<ContextHex>(seed: c => c.SeedAsync());

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#592", "Actual:   [\"\", \"0102\"]", async () =>
            {
                using var context = contextFactory.CreateDbContext();

                Assert.Equal(
                    [null, "0102"],
                    await context.Set<ContextHex.Item>().OrderBy(i => i.Id)
                        .Select(i => i.Data != null ? EF.Functions.Hex(i.Data) : null).ToListAsync());
            });
    }

    protected class ContextHex(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Item>().Property(e => e.Id).ValueGeneratedNever();

        public Task SeedAsync()
        {
            AddRange(new Item { Id = 1 }, new Item { Id = 2, Data = [1, 2] });
            return SaveChangesAsync();
        }

        public class Item
        {
            public int Id { get; set; }
            public byte[] Data { get; set; }
        }
    }

    #endregion
}
