// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;

namespace Microsoft.EntityFrameworkCore.SaveCheck;

/// <summary>Runs the sample program with the check on, as a user would, and reads the reports.</summary>
public sealed class SaveCheckTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "save-check-" + Guid.NewGuid().ToString("N"));

    [Theory, InlineData("correct"), InlineData("replaced-service")]
    public async Task Correct_saves_are_checked_and_nothing_is_found(string scenario)
    {
        var (reports, queries) = await RunAsync(scenario);

        Assert.Equal(3, reports.Checked);
        Assert.Empty(reports.Findings);
        Assert.Empty(reports.Errors);
        Assert.Equal("0", queries); // The program's own log doesn't show the queries of the check.
    }

    // When anyone else subscribes to all events of EF Core, the check gets them all too.
    [Theory, InlineData("database-differs"), InlineData("database-differs all-events")]
    public async Task Differences_from_the_database_are_found(string scenario)
        => await FindsAsync(
            scenario,
            "1 value-differs Name", "1 value-differs Primitive", "1 value-differs Text", "1 value-differs Complex.Text",
            "1 complex-element-value-differs ComplexJson[].Text", "1 not-in-database ", "1 deleted-but-still-in-database ");

    [Fact]
    public async Task Changes_that_a_second_save_would_write_are_found()
        => await FindsAsync(
            "second-save-would-write",
            "2 current-differs-from-original Name", "2 current-differs-from-original Complex.Text", "2 navigation-differs-from-snapshot Posts",
            "3 navigation-holds-untracked Posts");

    [Fact]
    public async Task Navigations_that_disagree_with_keys_are_found()
        => await FindsAsync(
            "navigations-disagree",
            "3 reference-disagrees-with-fk Blog", "3 dependent-missing-from-principal-navigation Posts",
            "3 join-entry-missing-from-skip-navigation Tags");

    [Fact]
    public async Task A_save_that_silently_saves_nothing_is_found()
        => await FindsAsync("nothing-saved", "1 value-differs Name", "2 state-Modified Name");

    [Theory, InlineData("not-accepted", "acceptAllChangesOnSuccess=false"), InlineData("suppressed", "suppressed by interceptor")]
    public async Task Saves_that_do_not_accept_changes_are_skipped(string scenario, string reason)
    {
        var (reports, _) = await RunAsync(scenario);

        Assert.Equal(0, reports.Checked);
        Assert.Equal(reason, Assert.Single(reports.SkipReasons).Key);
        Assert.Empty(reports.Findings);
    }

    [Theory, InlineData("failed-then-saved"), InlineData("in-memory")]
    public async Task One_save_is_checked(string scenario)
    {
        var (reports, _) = await RunAsync(scenario);

        Assert.Equal(1, reports.Checked);
        Assert.Empty(reports.Findings);
        Assert.Empty(reports.Errors);
    }

    [Fact]
    public async Task Nothing_is_written_when_the_check_is_off()
    {
        await StartAsync("database-differs", on: false);

        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public async Task The_report_compares_two_runs()
    {
        var (before, after, nothing) = (Path.Combine(_directory, "before"), Path.Combine(_directory, "after"), Path.Combine(_directory, "nothing"));
        await Task.WhenAll(
            StartAsync("correct", directory: before),
            StartAsync("database-differs", directory: after),
            StartAsync("no-save", directory: nothing));

        await Task.WhenAll(
            ExitsWithAsync(1, after, "--before", before),
            ExitsWithAsync(0, after, "--before", after),
            ExitsWithAsync(0, before),
            ExitsWithAsync(1, after),
            ExitsWithAsync(2, nothing),
            ExitsWithAsync(2, after, "--before", nothing),
            ExitsWithAsync(1, after, "--builds", Output("Sample"), Output("Sample"), "--before", before),
            ExitsWithAsync(1, after, "--builds", "11.0.1", "11.0.1", "--before", before),
            ExitsWithAsync(2, after, "--builds", Output("Tool"), Output("Tool")),
            ExitsWithAsync(2, after, "--builds", "11.0.1", "11.0.2"));
    }

    private async Task FindsAsync(string scenario, params string[] expected)
    {
        var (reports, _) = await RunAsync(scenario);

        Assert.Empty(reports.Errors);
        var found = reports.Findings.Keys.Select(f => $"{f.Check} {f.Kind} {f.Member}").ToHashSet();
        Assert.True(expected.All(found.Contains), "Found only:\n" + string.Join('\n', found.Order()));
    }

    private async Task<(Reports, string)> RunAsync(string scenario)
    {
        var output = await StartAsync(scenario);
        var reports = Reports.Read(_directory);
        Assert.Empty(reports.Broken);
        return (reports, output);
    }

    private async Task<string> StartAsync(string scenario, bool on = true, string? directory = null)
    {
        var (exitCode, output) = await DotnetAsync(
            [Path.Combine(Output("Sample"), "EFCore.SaveCheck.Sample.dll"), .. scenario.Split(' ')],
            on
                ? new Dictionary<string, string>
                {
                    ["DOTNET_STARTUP_HOOKS"] = Path.Combine(Output("Hook"), "EFCore.SaveCheck.Hook.dll"),
                    ["EF_SAVE_CHECK"] = directory ?? _directory
                }
                : []);
        Assert.True(exitCode == 0, output);
        return output.Trim();
    }

    private static async Task ExitsWithAsync(int expected, params string[] arguments)
    {
        var (exitCode, output) = await DotnetAsync([Path.Combine(Output("Tool"), "EFCore.SaveCheck.Tool.dll"), .. arguments], []);
        Assert.True(exitCode == expected, $"{string.Join(' ', arguments)}: {exitCode} instead of {expected}\n{output}");
    }

    private static async Task<(int ExitCode, string Output)> DotnetAsync(string[] arguments, Dictionary<string, string> environment)
    {
        var start = new ProcessStartInfo("dotnet", arguments) { RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment.Remove("DOTNET_STARTUP_HOOKS");
        start.Environment.Remove("EF_SAVE_CHECK");
        foreach (var (name, value) in environment)
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, output + await error);
    }

    // .../build/<project>/bin/<configuration>/<framework>/
    private static string Output(string project)
        => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", project, "bin", "Debug", "net11.0");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
