// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public record RunRequest(string Seed, string Model, string Database, int Count, string OutputFile)
{
    public IReadOnlyList<string> ExtraOptions { get; init; } = [];
}

/// <summary>
///     Runs queries in a process of their own. When a query takes the process down, or makes it hang, that is the query's outcome, and the
///     remaining queries run in a new process.
/// </summary>
public class RunnerProcess(TimeSpan? patience = null)
{
    private static readonly SemaphoreSlim Slots = new(Math.Max(2, Environment.ProcessorCount / 4));

    private readonly TimeSpan _patience = patience ?? TimeSpan.FromMinutes(1);

    public async Task<IReadOnlyList<RunLine>> RunAsync(Build build, RunRequest request)
    {
        await Slots.WaitAsync();
        try
        {
            return await RunAllAsync(build, request);
        }
        finally
        {
            Slots.Release();
        }
    }

    private async Task<IReadOnlyList<RunLine>> RunAllAsync(Build build, RunRequest request)
    {
        var currentFile = request.OutputFile + ".current";
        File.Delete(request.OutputFile);
        File.Delete(currentFile);

        var runner = Path.Combine(build.RunnerFolder, "EFCore.QueryVariants.Runner.dll");
        var folder = Path.GetDirectoryName(Path.GetFullPath(request.OutputFile))!;
        string[] database = request.Database == "sqlserver" ? ["--database-name", "QueryVariants_" + Guid.NewGuid().ToString("N")] : [];
        List<string> options =
        [
            runner, "run", "--seed", request.Seed, "--model", request.Model, "--database", request.Database, "--count", $"{request.Count}",
            "--output", request.OutputFile, .. database, .. request.ExtraOptions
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

            var line = hangs ? current! with { Error = "The process stopped responding" } : current!;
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
