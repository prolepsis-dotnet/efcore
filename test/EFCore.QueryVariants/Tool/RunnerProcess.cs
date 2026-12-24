// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public record RunRequest(string Seed, string Model, string Database, int Count, string OutputFile)
{
    /// <summary>When not empty, only the queries with these paths run. See the shrink command of the runner.</summary>
    public IReadOnlyList<string> Paths { get; init; } = [];

    public IReadOnlyList<string> ExtraOptions { get; init; } = [];
}

/// <summary>
///     Runs queries in a process of their own. When a query takes the process down, or makes it hang, that is the query's outcome, and the
///     remaining queries run in a new process.
/// </summary>
public class RunnerProcess(TimeSpan? patience = null)
{
    private static readonly SemaphoreSlim Slots = new(Math.Max(2, Environment.ProcessorCount / 3));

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
                    "--id", path, .. excluded.SelectMany(e => new[] { "--exclude", e }), "--known-issues", KnownIssues.FilePath,
                    .. request.ExtraOptions
                ]
            });

    private async Task<IReadOnlyList<RunLine>> RunAsync(string command, Build build, RunRequest request)
    {
        await Slots.WaitAsync();
        try
        {
            return await RunAllAsync(command, build, request);
        }
        finally
        {
            Slots.Release();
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
                return command == "run" ? await RunSlowAgainAsync(build, request) : Read(request.OutputFile);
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

            var line = hangs ? current! with { Error = "The process stopped responding" } : current!;
            await File.AppendAllTextAsync(request.OutputFile, JsonSerializer.Serialize(line) + "\n");
            resume = ["--skip-to-after", line.Id];
        }
    }

    // On a busy machine, a query can take too long although nothing is wrong with it. So it gets more time, and nothing else runs with it. Many
    // of them have a real cause, and it would take too long to run them all.
    private async Task<IReadOnlyList<RunLine>> RunSlowAgainAsync(Build build, RunRequest request)
    {
        var lines = Read(request.OutputFile);
        var slow = lines.Where(l => ErrorText.IsTimeout(l.Error)).Select(l => l.Id).Take(5).ToList();
        if (slow.Count == 0 || request.ExtraOptions.Contains("--command-timeout"))
        {
            return lines;
        }

        var again = await new RunnerProcess(TimeSpan.FromMinutes(2)).RunAllAsync(
            "run", build,
            request with
            {
                Paths = slow, OutputFile = request.OutputFile + ".again", ExtraOptions = [.. request.ExtraOptions, "--command-timeout", "60"]
            });
        lines = lines.Select(l => again.FirstOrDefault(a => a.Id == l.Id) ?? l).ToList();
        await File.WriteAllLinesAsync(request.OutputFile, lines.Select(l => JsonSerializer.Serialize(l)));
        File.Delete(request.OutputFile + ".again");
        return lines;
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
