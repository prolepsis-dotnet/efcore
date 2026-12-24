// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;
using System.Globalization;
using Microsoft.EntityFrameworkCore.QueryVariants;

const string usage =
    """
    Runs variants of a query on two builds of EF Core, and reports what differs and what fails.

    dotnet run --project test/EFCore.QueryVariants/Tool -- --seed SEED --before SOURCE --after SOURCE [options]

      SOURCE              A published version (11.0.1), or the path of a checkout. Add ;NAME to turn on an AppContext switch.
      --count N           Variants for each model and database. Default: 1000.
      --sqlite-only       Don't use SQL Server.
      --list-unsupported  List the queries that no build can translate.

    Set QUERY_VARIANTS_SQLSERVER to a connection string to run on SQL Server too.
    Exit codes: 0 nothing is newly or still broken, 1 something is, 2 the tool failed.
    """;
string[] models = ["Plain", "Filtered", "RequiredFiltered"];

try
{
    var options = new Dictionary<string, string>();
    for (var i = 0; i < args.Length; i++)
    {
        options[args[i]] = args[i] is "--sqlite-only" or "--list-unsupported" ? ""
            : args[i] is "--seed" or "--before" or "--after" or "--count" && i + 1 < args.Length ? args[++i]
            : throw new ArgumentException($"Unknown or incomplete option '{args[i]}'.\n\n{usage}");
    }

    string Get(string name) => options.GetValueOrDefault(name) ?? throw new ArgumentException($"{name} is missing.\n\n{usage}");
    var (seed, beforeSource, afterSource) = (Get("--seed"), Get("--before"), Get("--after"));
    if (!int.TryParse(options.GetValueOrDefault("--count", "1000"), out var count) || count < 1)
    {
        throw new ArgumentException("--count must be a positive number.");
    }

    var useSqlServer = !options.ContainsKey("--sqlite-only")
        && SqlServerInstance.GetConnectionString(Environment.GetEnvironmentVariable(SqlServerInstance.Variable)) != null;
    string[] databases = useSqlServer ? ["sqlite", "sqlserver"] : ["sqlite"];
    var knownIssues = KnownIssues.Load();

    Console.WriteLine("Building...");
    var builds = await Task.WhenAll(
        Builds.PrepareAsync(beforeSource), Builds.PrepareAsync(afterSource), Builds.PrepareAsync("10.0.16"));
    Builds.EnsureDifferent(builds[0], builds[1]);

    var folder = Path.Combine(
        Builds.RepoRoot, "artifacts", "query-variants",
        $"{seed}-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}");
    Directory.CreateDirectory(folder);

    Console.WriteLine($"Running {count} variants on {databases.Length * models.Length} combinations of database and model, for 3 builds...");
    var stopwatch = Stopwatch.StartNew();
    var results = await Task.WhenAll(
        builds.Zip(["before", "after", "ef10"]).Select(
            build => Task.WhenAll(
                databases.SelectMany(database => models.Select(model => (database, model))).Select(
                    async r => new RunResult(
                        r.database, r.model,
                        await new RunnerProcess().RunAsync(
                            build.First,
                            new RunRequest(seed, r.model, r.database, count, Path.Combine(folder, $"{build.Second}-{r.database}-{r.model}.jsonl"))))))));

    var compared = Comparison.Compare(results[0], results[1], results[2], knownIssues);
    var groups = Comparison.GroupFailures(compared);
    if (groups.Count > 0)
    {
        Console.WriteLine($"Shrinking a query for each of {groups.Count} groups of failures...");
        groups = Comparison.Merge(await Task.WhenAll(groups.Select(ShrinkAsync)));
    }

    var report = Report.Write(
        new ReportData(
            seed, beforeSource, afterSource, count, compared, groups, KnownIssues.FindFixed(compared, knownIssues),
            options.ContainsKey("--list-unsupported")));
    var path = Path.Combine(folder, "report.md");
    File.WriteAllText(path, report);

    Console.WriteLine($"Done in {stopwatch.Elapsed.TotalSeconds:0} seconds.");
    if (!useSqlServer)
    {
        Console.WriteLine("SQL Server was not run.");
    }

    foreach (var (category, number) in compared.CountBy(c => c.Category).OrderBy(c => c.Key))
    {
        Console.WriteLine($"{number,7} {category}");
    }

    Console.WriteLine(path);
    return groups.Count > 0 ? 1 : 0;

    async Task<FailureGroup> ShrinkAsync(FailureGroup group, int index)
    {
        // Only a query whose right result is known can be judged while shrinking.
        var original = group.Items.Where(i => i.After.Outcome != Outcome.Unchecked).MinBy(i => i.After.CSharp.Length);
        if (original == null)
        {
            return group;
        }

        var process = new RunnerProcess();
        var round = 0;
        var shrunk = await GroupShrinker.ShrinkAsync(
            original,
            (start, excluded) => process.ShrinkAsync(builds[1], CreateRequest("after", ++round), start, excluded),
            async paths =>
            {
                var replays = await Task.WhenAll(
                    process.RunAsync(builds[0], CreateRequest("before", round) with { Paths = paths }),
                    process.RunAsync(builds[2], CreateRequest("ef10", round) with { Paths = paths }));
                return (replays[0], replays[1]);
            });
        return group with { Shrunk = shrunk };

        RunRequest CreateRequest(string build, int number)
            => new(seed, original.Model, original.Database, count, Path.Combine(folder, $"shrink-{index}-{number}-{build}.jsonl"));
    }
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception is ArgumentException or InvalidOperationException ? exception.Message : exception.ToString());
    return 2;
}
