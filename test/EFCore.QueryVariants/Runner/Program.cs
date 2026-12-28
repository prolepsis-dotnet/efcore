// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.QueryVariants;

// Started by the tool, not by hand.
//   run    --seed S --model M --database sqlite|sqlserver --count N --output F [--database-name D] [--command-timeout SECONDS] [--skip-to-after ID] [--path P ...]
//   shrink the same, with --id PATH, --known-issues F and [--exclude PATH ...]; writes the smaller queries that fail in the same way, the smallest last
//   drop   --database-name D
//   seeds  writes the names of the starting queries
// With --path, only the queries with those paths run.
// Exit codes: 0 all queries ran, whatever their outcome; 2 the run itself failed. Anything else is a crash.
try
{
    var options = args.Skip(1).Chunk(2).ToLookup(pair => pair[0], pair => pair[1]);
    string? Find(string name) => options["--" + name].LastOrDefault();
    string Get(string name) => Find(name) ?? throw new ArgumentException($"--{name} is missing.");

    switch (args.FirstOrDefault())
    {
        case "drop":
            using (var db = new HelpDesk(ModelKind.Plain, SqlServer(Get("database-name"))))
            {
                db.Database.EnsureDeleted();
            }

            return 0;

        case "seeds":
            foreach (var name in Seeds.All.Keys)
            {
                Console.WriteLine(name);
            }

            return 0;

        case "run" or "shrink":
            var kind = Enum.Parse<ModelKind>(Get("model"));
            using (var connection = new SqliteConnection("Data Source=:memory:"))
            {
                var isSqlServer = Get("database") == "sqlserver";
                connection.Open();
                Action<DbContextOptionsBuilder> configure = isSqlServer ? SqlServer(Get("database-name")) : b => b.UseSqlite(connection);
                Run(kind, configure, isSqlServer);
            }

            return 0;

        default:
            throw new ArgumentException("The first argument must be 'run', 'shrink', 'seeds' or 'drop'.");
    }

    void Run(ModelKind kind, Action<DbContextOptionsBuilder> configure, bool isSqlServer)
    {
        var variants = Generator.Generate(Get("seed"), int.Parse(Get("count")));
        if (options["--path"].ToList() is [_, ..] paths)
        {
            variants = paths.Select(p => Shrinker.Find(variants, p)).ToList();
        }

        if (Find("skip-to-after") is { } last)
        {
            variants = variants.SkipWhile(v => v.Id != last).Skip(1).ToList();
        }

        using var db = new HelpDesk(kind, configure);
        if (isSqlServer)
        {
            // A crash can have left it behind.
            db.Database.EnsureDeleted();
        }

        try
        {
            Data.Seed(db);
            var commandTimeout = int.Parse(Find("command-timeout") ?? $"{Executor.DefaultCommandTimeout}");
            var executor = new Executor(kind, configure, commandTimeout);
            using var output = new StreamWriter(Get("output"), append: true) { AutoFlush = true };
            if (args[0] == "shrink")
            {
                var database = Get("database");
                var knownIssues = JsonSerializer.Deserialize<List<KnownIssue>>(File.ReadAllText(Get("known-issues")))!;
                foreach (var line in Shrinker.Shrink(
                             Shrinker.Find(variants, Get("id")), v => RunOne(v), l => knownIssues.Any(k => k.Matches(l, database, kind.ToString(), worksOnEF10: null)),
                             options["--exclude"].ToList()))
                {
                    output.WriteLine(JsonSerializer.Serialize(line));
                }
            }
            else
            {
                foreach (var variant in variants)
                {
                    output.WriteLine(JsonSerializer.Serialize(RunOne(variant)));
                }
            }

            RunLine RunOne(Variant variant)
            {
                // What to report if this query takes the process down.
                File.WriteAllText(
                    Get("output") + ".current",
                    JsonSerializer.Serialize(
                        new RunLine(
                            variant.Id, variant.Mutations.ToArray(), CSharpPrinter.Print(variant.Body), Outcome.Throws,
                            Error: "The process crashed")));

                if (variant.Id == Find("crash-on"))
                {
                    Environment.FailFast("Asked to crash.");
                }

                if (variant.Id == Find("hang-on"))
                {
                    Thread.Sleep(Timeout.Infinite);
                }

                if (variant.Id == Find("timeout-on") && commandTimeout == Executor.DefaultCommandTimeout)
                {
                    return new RunLine(
                        variant.Id, variant.Mutations.ToArray(), CSharpPrinter.Print(variant.Body), Outcome.Throws,
                        Error: "Win32Exception: The wait operation timed out.");
                }

                return executor.Run(variant);
            }
        }
        finally
        {
            if (isSqlServer)
            {
                db.Database.EnsureDeleted();
            }
        }
    }
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception is ArgumentException ? exception.Message : exception.ToString());
    return 2;
}

static Action<DbContextOptionsBuilder> SqlServer(string database)
{
    var connectionString = SqlServerInstance.GetConnectionString(Environment.GetEnvironmentVariable(SqlServerInstance.Variable))
        ?? throw new ArgumentException($"{SqlServerInstance.Variable} is not set.");
    var builder = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = database };
    return b => b.UseSqlServer(builder.ConnectionString);
}
