// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

public class AdHocIssuesMigrationsSqlServerTest(NonSharedFixture fixture) : AdHocIssuesMigrationsTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqlServerTestStoreFactory.Instance;

    protected override TestHelpers TestHelpers
        => SqlServerTestHelpers.Instance;

    #region Idempotent_script_with_GO_in_a_Sql_operation_is_valid

    [Fact]
    public virtual async Task Idempotent_script_with_GO_in_a_Sql_operation_is_valid()
    {
        var contextFactory = await InitializeNonSharedTest<ContextGoInIdempotentScript>(seed: CreateTableForValues);

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#214", "Incorrect syntax near", async () =>
            {
                using var context = contextFactory.CreateDbContext();

                await RunScript(context.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent));

                Assert.Equal(["a", "b"], await GetValues(context));
            });
    }

    protected class ContextGoInIdempotentScript(DbContextOptions options) : DbContext(options)
    {
        [DbContext(typeof(ContextGoInIdempotentScript)), Migration("20260101000000_First")]
        public class First : Migration
        {
            protected override void Up(MigrationBuilder migrationBuilder)
                => migrationBuilder.Sql("INSERT T VALUES ('a');\nGO\nINSERT T VALUES ('b');");
        }
    }

    #endregion

    #region Script_with_GO_and_a_count_runs_the_batch_that_many_times

    [Fact]
    public virtual async Task Script_with_GO_and_a_count_runs_the_batch_that_many_times()
    {
        var contextFactory = await InitializeNonSharedTest<ContextGoWithCount>(seed: CreateTableForValues);

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#214", "Actual:   []", async () =>
            {
                using var context = contextFactory.CreateDbContext();

                await RunScript(context.GetService<IMigrator>().GenerateScript());

                Assert.Equal(["a", "a", "a"], await GetValues(context));
            });
    }

    protected class ContextGoWithCount(DbContextOptions options) : DbContext(options)
    {
        [DbContext(typeof(ContextGoWithCount)), Migration("20260101000000_First")]
        public class First : Migration
        {
            protected override void Up(MigrationBuilder migrationBuilder)
                => migrationBuilder.Sql("INSERT T VALUES ('a');\nGO 3");
        }
    }

    #endregion

    #region Migrate_keeps_the_line_endings_of_a_Sql_operation

    private const string TextWithBothLineEndings = "a\nb\r\nc";

    [Fact]
    public virtual async Task Migrate_keeps_the_line_endings_of_a_Sql_operation()
    {
        var contextFactory = await InitializeNonSharedTest<ContextLineEndings>(seed: CreateTableForValues);

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#216", "The line endings changed", async () =>
            {
                using var context = contextFactory.CreateDbContext();

                await context.Database.MigrateAsync();

                Assert.True(TextWithBothLineEndings == (await GetValues(context)).Single(), "The line endings changed");
            });
    }

    protected class ContextLineEndings(DbContextOptions options) : DbContext(options)
    {
        [DbContext(typeof(ContextLineEndings)), Migration("20260101000000_First")]
        public class First : Migration
        {
            protected override void Up(MigrationBuilder migrationBuilder)
                => migrationBuilder.Sql($"INSERT T VALUES (N'{TextWithBothLineEndings}');");
        }
    }

    #endregion

    #region Idempotent_script_does_not_indent_text_in_a_Sql_operation

    [Fact]
    public virtual async Task Idempotent_script_does_not_indent_text_in_a_Sql_operation()
    {
        var contextFactory = await InitializeNonSharedTest<ContextIndentedText>(seed: CreateTableForValues);

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#216", "a\\n    b", async () =>
            {
                using var context = contextFactory.CreateDbContext();

                await RunScript(context.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent));

                Assert.Equal("a\nb", (await GetValues(context)).Single().ReplaceLineEndings("\n"));
            });
    }

    protected class ContextIndentedText(DbContextOptions options) : DbContext(options)
    {
        [DbContext(typeof(ContextIndentedText)), Migration("20260101000000_First")]
        public class First : Migration
        {
            protected override void Up(MigrationBuilder migrationBuilder)
                => migrationBuilder.Sql("INSERT T VALUES (N'a\nb');");
        }
    }

    #endregion

    // The history table stays when the database is cleaned, and all the migrations here have the same ID
    private static Task CreateTableForValues(DbContext context)
        => context.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS __EFMigrationsHistory; CREATE TABLE T (V nvarchar(100))");

    private static Task<List<string>> GetValues(DbContext context)
        => context.Database.SqlQueryRaw<string>("SELECT V AS Value FROM T").ToListAsync();

    // Runs a script as sqlcmd and SSMS do: one connection, one batch for each GO, and 'GO n' runs the batch n times
    private async Task RunScript(string script)
    {
        var connectionString = new SqlConnectionStringBuilder(
            SqlServerTestStore.CreateConnectionString(NonSharedStoreName, multipleActiveResultSets: false))
        {
            Pooling = false
        }.ConnectionString;

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        var batch = new StringBuilder();
        foreach (var line in script.Split('\n').Append("GO"))
        {
            var go = Regex.Match(line, @"^\s*GO\s*(\d*)\s*$", RegexOptions.IgnoreCase);
            if (!go.Success)
            {
                batch.Append(line).Append('\n');
                continue;
            }

            var count = go.Groups[1].Value == "" ? 1 : int.Parse(go.Groups[1].Value);
            for (var i = 0; i < count && !string.IsNullOrWhiteSpace(batch.ToString()); i++)
            {
                await using var command = new SqlCommand(batch.ToString(), connection);
                await command.ExecuteNonQueryAsync();
            }

            batch.Clear();
        }
    }
}
