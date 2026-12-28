// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.QueryVariants;

const string usage =
    """
    Runs variants of a query on two builds of EF Core, and reports what differs and what fails.

    dotnet run --project test/EFCore.QueryVariants/Tool -- --seed SEED --before SOURCE --after SOURCE [options]

      SOURCE              A published version (11.0.1), or the path of a checkout. Add ;NAME to turn on an AppContext switch.
      --only SOURCE       Instead of --before and --after: run one build against the query on objects in memory. --seed can then be
                          "all" or a list with commas.
      --count N           Variants for each model and database. Default: 1000.
      --parallel N        How many runners run at a time.
      --sqlite-only       Don't use SQL Server.
      --list-unsupported  List the queries that no build can translate. With --only, they are always listed.
      --fixing N          The number of the issue that the change fixes. If it is a known issue, its queries are reported like all others.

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
            : args[i] is "--seed" or "--before" or "--after" or "--only" or "--count" or "--parallel" or "--fixing" && i + 1 < args.Length
                ? args[++i]
            : throw new ArgumentException($"Unknown or incomplete option '{args[i]}'.\n\n{usage}");
    }

    string Get(string name) => options.GetValueOrDefault(name) ?? throw new ArgumentException($"{name} is missing.\n\n{usage}");
    var seed = Get("--seed");
    var only = options.GetValueOrDefault("--only");
    if (only != null && (options.ContainsKey("--before") || options.ContainsKey("--after")))
    {
        throw new ArgumentException($"--only can't be used with --before or --after.\n\n{usage}");
    }

    if (only != null && options.ContainsKey("--list-unsupported"))
    {
        throw new ArgumentException("--list-unsupported can't be used with --only, which always lists the queries that can't be translated.");
    }

    var (beforeSource, afterSource) = only == null ? (Get("--before"), Get("--after")) : ("", "");
    if (options.TryGetValue("--parallel", out var parallel))
    {
        Environment.SetEnvironmentVariable(RunnerProcess.ParallelVariable, parallel);
    }

    if (!int.TryParse(options.GetValueOrDefault("--count", "1000"), out var count) || count < 1)
    {
        throw new ArgumentException("--count must be a positive number.");
    }

    var useSqlServer = !options.ContainsKey("--sqlite-only")
        && SqlServerInstance.GetConnectionString(Environment.GetEnvironmentVariable(SqlServerInstance.Variable)) != null;
    string[] databases = useSqlServer ? ["sqlite", "sqlserver"] : ["sqlite"];
    var knownIssues = KnownIssues.Without(KnownIssues.Load(), options.GetValueOrDefault("--fixing", ""));
    if (only != null)
    {
        return await SingleBuild.RunAsync(seed, only, count, databases, models, knownIssues);
    }

    Console.WriteLine("Building...");
    var builds = await Task.WhenAll(
        Builds.PrepareAsync(beforeSource), Builds.PrepareAsync(afterSource), Builds.PrepareAsync("10.0.16"));
    Builds.EnsureDifferent(builds[0], builds[1]);

    var folder = Builds.NewResultsFolder(seed);

    Console.WriteLine($"Running {count} variants on {databases.Length * models.Length} combinations of database and model, for 3 builds...");
    var stopwatch = Stopwatch.StartNew();
    var requests =
        (from build in builds.Zip(["before", "after", "ef10"])
         from database in databases
         from model in models
         select (Build: build.First,
             Request: new RunRequest(seed, model, database, count, Path.Combine(folder, $"{build.Second}-{database}-{model}.jsonl")))).ToList();
    var process = new RunnerProcess();
    var lines = await Task.WhenAll(requests.Select(r => process.RunAsync(r.Build, r.Request)));
    lines = [.. await process.RunSlowAgainAsync(requests.Zip(lines, (r, l) => (r.Build, r.Request, l)).ToList())];
    var results = requests.Zip(lines, (r, l) => new RunResult(r.Request.Database, r.Request.Model, l)).Chunk(databases.Length * models.Length).ToList();

    var compared = Comparison.Compare(results[0], results[1], results[2], knownIssues);
    var groups = Comparison.GroupFailures(compared);

    var fixedInPart = KnownIssues.FindFixedInPart(compared);
    var knownIssuesFile = Path.Combine(folder, "known-issues.json");
    File.WriteAllText(knownIssuesFile, JsonSerializer.Serialize(knownIssues.Where(k => !fixedInPart.Contains(k.Issue))));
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

    if (!Comparison.HasDifferences(compared))
    {
        Console.WriteLine(Report.NoDifference);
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
            => new(seed, original.Model, original.Database, count, Path.Combine(folder, $"shrink-{index}-{number}-{build}.jsonl"))
            {
                KnownIssuesFile = knownIssuesFile
            };
    }
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception is ArgumentException or InvalidOperationException ? exception.Message : exception.ToString());
    return 2;
}
