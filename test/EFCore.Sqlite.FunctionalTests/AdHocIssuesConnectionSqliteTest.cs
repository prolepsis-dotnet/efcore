// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Data.Sqlite;

namespace Microsoft.EntityFrameworkCore;

#nullable disable

public class AdHocIssuesConnectionSqliteTest
{
    #region SaveChanges_does_not_report_success_when_the_commit_is_busy

    [Fact]
    public virtual async Task SaveChanges_does_not_report_success_when_the_commit_is_busy()
    {
        using var file = new DatabaseFile(";Default Timeout=1;Pooling=False");
        var options = new DbContextOptionsBuilder().UseSqlite(file.ConnectionString).Options;

        using (var context = new ContextBusyCommit(options))
        {
            await context.Database.EnsureCreatedAsync();

            // EnsureCreated turns on WAL, where a reader does not block a commit
            await context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = DELETE");
            context.Add(new ContextBusyCommit.Item());
            await context.SaveChangesAsync();
        }

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#165", "Actual:   1", async () =>
            {
                Exception exception;
                using (var readerConnection = new SqliteConnection(file.ConnectionString))
                {
                    await readerConnection.OpenAsync();
                    using var command = readerConnection.CreateCommand();
                    command.CommandText = "SELECT Id FROM Item";
                    using var reader = await command.ExecuteReaderAsync();
                    Assert.True(await reader.ReadAsync());

                    using var context = new ContextBusyCommit(options);
                    context.Add(new ContextBusyCommit.Item());
                    exception = await Record.ExceptionAsync(() => context.SaveChangesAsync());
                }

                using (var context = new ContextBusyCommit(options))
                {
                    var count = await context.Set<ContextBusyCommit.Item>().CountAsync();

                    Assert.Equal(exception == null ? 2 : 1, count);
                }
            });
    }

    protected class ContextBusyCommit(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Item>().ToTable("Item");

        public class Item
        {
            public int Id { get; set; }
        }
    }

    #endregion

    #region Connection_from_the_pool_behaves_like_a_new_one

    [Fact]
    public virtual async Task Connection_from_the_pool_enforces_foreign_keys()
    {
        using var file = new DatabaseFile();

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#224", "Actual:   0", async () =>
            {
                await ExecuteScalar(file, "PRAGMA foreign_keys = 0");

                Assert.Equal(1L, await ExecuteScalar(file, "PRAGMA foreign_keys"));
            });
    }

    [Fact]
    public virtual async Task Connection_from_the_pool_has_the_built_in_functions()
    {
        using var file = new DatabaseFile();

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#224", "wrong number of arguments to function upper()", async () =>
            {
                using (var connection = new SqliteConnection(file.ConnectionString))
                {
                    await connection.OpenAsync();
                    connection.CreateFunction("upper", (string s) => s.ToUpperInvariant());
                }

                Assert.Equal("A", await ExecuteScalar(file, "SELECT upper('a')"));
            });
    }

    #endregion

    private static async Task<object> ExecuteScalar(DatabaseFile file, string sql)
    {
        using var connection = new SqliteConnection(file.ConnectionString);
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;

        return await command.ExecuteScalarAsync();
    }

    // A file of its own for each test, so that no other test shares the pool or the locks
    private sealed class DatabaseFile(string settings = "") : IDisposable
    {
        private readonly string _path = Path.GetRandomFileName() + ".db";

        public string ConnectionString
            => "Data Source=" + _path + settings;

        public void Dispose()
        {
            using (var connection = new SqliteConnection(ConnectionString))
            {
                SqliteConnection.ClearPool(connection);
            }

            File.Delete(_path);
        }
    }
}
