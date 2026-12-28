// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public record RunRequest(string Seed, string Model, string Database, int Count, string OutputFile)
{
    /// <summary>When not empty, only the queries with these paths run. See the shrink command of the runner.</summary>
    public IReadOnlyList<string> Paths { get; init; } = [];

    public IReadOnlyList<string> ExtraOptions { get; init; } = [];

    /// <summary>While a query is shrunk, it must not turn into one of these.</summary>
    public string KnownIssuesFile { get; init; } = KnownIssues.FilePath;
}

/// <summary>
///     Runs queries in a process of their own. When a query takes the process down, or makes it hang, that is the query's outcome, and the
///     remaining queries run in a new process.
/// </summary>
public class RunnerProcess(TimeSpan? patience = null)
{
    /// <summary>An environment variable that limits how many runners run at a time.</summary>
    public const string ParallelVariable = "QUERY_VARIANTS_PARALLEL";

    private static readonly Lazy<SemaphoreSlim> Slots = new(
        () => new SemaphoreSlim(
            int.TryParse(Environment.GetEnvironmentVariable(ParallelVariable), out var parallel) && parallel > 0
                ? parallel
                : Math.Max(2, Environment.ProcessorCount / 3)));

    private readonly TimeSpan _patience = patience ?? TimeSpan.FromMinutes(1);

    public Task<IReadOnlyList<RunLine>> RunAsync(Build build, RunRequest request)
        => RunAsync("run", build, request);

    /// <summary>Returns smaller queries that fail in the same way as the one with the given path, the smallest last.</summary>
    public Task<IReadOnlyList<RunLine>> ShrinkAsync(Build build, RunRequest request, string path, IReadOnlyList<string> excluded)
        => RunAsync(
            "shrink", build,
            request with
            {
                ExtraOptions =
                [
                    "--id", path, .. excluded.SelectMany(e => new[] { "--exclude", e }), "--known-issues", request.KnownIssuesFile,
                    .. request.ExtraOptions
                ]
            });

    /// <summary>
    ///     On a busy machine, a query can take too long although nothing is wrong with it. So the slow ones get more time, and nothing else runs
    ///     with them: call this when all other runs are done. Some of them have a real cause, and it would take too long to run them all.
    /// </summary>
    public async Task<IReadOnlyList<IReadOnlyList<RunLine>>> RunSlowAgainAsync(
        IReadOnlyList<(Build Build, RunRequest Request, IReadOnlyList<RunLine> Lines)> runs)
    {
        const int maxForEachRun = 5;
        const int maxStillSlow = 5;

        var results = new List<IReadOnlyList<RunLine>>();
        var stillSlow = 0;
        foreach (var (build, request, lines) in runs)
        {
            var slow = lines.Where(l => ErrorText.IsTimeout(l.Error)).Select(l => l.Id).Take(maxForEachRun).ToList();
            if (slow.Count == 0 || stillSlow >= maxStillSlow)
            {
                results.Add(lines);
                continue;
            }

            var again = await new RunnerProcess(_patience * 2).RunAsync(
                "run", build,
                request with
                {
                    Paths = slow, OutputFile = request.OutputFile + ".again", ExtraOptions = [.. request.ExtraOptions, "--command-timeout", "60"]
                });
            stillSlow += again.Count(l => ErrorText.IsTimeout(l.Error));

            var merged = lines.Select(l => again.FirstOrDefault(a => a.Id == l.Id) ?? l).ToList();
            await File.WriteAllLinesAsync(request.OutputFile, merged.Select(l => JsonSerializer.Serialize(l)));
            File.Delete(request.OutputFile + ".again");
            results.Add(merged);
        }

        return results;
    }

    private async Task<IReadOnlyList<RunLine>> RunAsync(string command, Build build, RunRequest request)
    {
        await Slots.Value.WaitAsync();
        try
        {
            return await RunAllAsync(command, build, request);
        }
        finally
        {
            Slots.Value.Release();
        }
    }

    private async Task<IReadOnlyList<RunLine>> RunAllAsync(string command, Build build, RunRequest request)
    {
        var currentFile = request.OutputFile + ".current";
        File.Delete(request.OutputFile);
        File.Delete(currentFile);

        var runner = Path.Combine(build.RunnerFolder, "EFCore.QueryVariants.Runner.dll");
        var folder = Path.GetDirectoryName(Path.GetFullPath(request.OutputFile))!;
        string[] database = request.Database == "sqlserver" ? ["--database-name", "QueryVariants_" + Guid.NewGuid().ToString("N")] : [];
        List<string> options =
        [
            runner, command, "--seed", request.Seed, "--model", request.Model, "--database", request.Database, "--count", $"{request.Count}",
            "--output", request.OutputFile, .. database, .. request.Paths.SelectMany(p => new[] { "--path", p }), .. request.ExtraOptions
        ];

        string[] resume = [];
        while (true)
        {
            using var stop = new CancellationTokenSource();
            var running = CommandLine.RunDotnetAsync([.. options, .. resume], folder, stop.Token);
            var hangs = await WatchAsync(running, currentFile, stop);
            var (exitCode, output) = await running;
            if (exitCode == 0)
            {
                File.Delete(currentFile);
                return Read(request.OutputFile);
            }

            // The runner drops its database, except when it goes down.
            var current = File.Exists(currentFile) ? JsonSerializer.Deserialize<RunLine>(await File.ReadAllTextAsync(currentFile)) : null;
            var isCrash = (hangs || exitCode != 2) && current != null && resume.LastOrDefault() != current.Id;
            if (exitCode != 2 && database.Length > 0)
            {
                await CommandLine.RunDotnetAsync([runner, "drop", .. database], folder);
            }

            if (!isCrash)
            {
                throw new InvalidOperationException($"The runner for {build.Name} ({request.Database}, {request.Model}) failed:\n{output}");
            }

            if (command == "shrink")
            {
                // A smaller query took the process down. That is another failure, so keep what was found before it.
                return File.Exists(request.OutputFile) ? Read(request.OutputFile) : [];
            }

            var line = hangs ? current! with { Error = ErrorText.NotResponding } : current!;
            await File.AppendAllTextAsync(request.OutputFile, JsonSerializer.Serialize(line) + "\n");
            resume = ["--skip-to-after", line.Id];
        }
    }

    // The runner writes the current file before each query, so when that stops changing, a query hangs.
    private async Task<bool> WatchAsync(Task running, string currentFile, CancellationTokenSource stop)
    {
        var (lastChange, lastSeen) = (DateTime.MinValue, DateTime.UtcNow);
        while (await Task.WhenAny(running, Task.Delay(TimeSpan.FromSeconds(1))) != running)
        {
            var change = File.GetLastWriteTimeUtc(currentFile);
            if (change != lastChange)
            {
                (lastChange, lastSeen) = (change, DateTime.UtcNow);
            }
            else if (DateTime.UtcNow - lastSeen > _patience)
            {
                await stop.CancelAsync();
                return true;
            }
        }

        return false;
    }

    private static List<RunLine> Read(string file)
        => File.ReadLines(file).Select(line => JsonSerializer.Deserialize<RunLine>(line)!).ToList();
}
