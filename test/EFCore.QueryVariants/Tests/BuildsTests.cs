// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;
using System.Text.Json;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class BuildsTests
{
    [Theory, InlineData("10.0.16"), InlineData("11.0.1")]
    public async Task Version_gives_a_runner_with_that_version(string version)
    {
        var build = await Builds.PrepareAsync(version);

        Assert.Equal(version, build.Name);
        Assert.Equal(
            version, FileVersionInfo.GetVersionInfo(Path.Combine(build.RunnerFolder, "Microsoft.EntityFrameworkCore.dll")).ProductVersion);
    }

    [Fact]
    public async Task Switch_is_turned_on_in_the_runner()
    {
        var build = await Builds.PrepareAsync("11.0.1;Microsoft.EntityFrameworkCore.Issue1;Microsoft.EntityFrameworkCore.Issue2");

        using var config = JsonDocument.Parse(
            await File.ReadAllTextAsync(
                Path.Combine(build.RunnerFolder, "EFCore.QueryVariants.Runner.runtimeconfig.json"), TestContext.Current.CancellationToken));
        var properties = config.RootElement.GetProperty("runtimeOptions").GetProperty("configProperties");
        Assert.True(properties.GetProperty("Microsoft.EntityFrameworkCore.Issue1").GetBoolean());
        Assert.True(properties.GetProperty("Microsoft.EntityFrameworkCore.Issue2").GetBoolean());
        Assert.NotEqual(build.Hash, (await Builds.PrepareAsync("11.0.1")).Hash);
    }

    [Fact]
    public async Task Runner_folder_is_used_again()
    {
        var first = await Builds.PrepareAsync("11.0.1");

        Assert.Equal(first.RunnerFolder, (await Builds.PrepareAsync("11.0.1")).RunnerFolder);
        Assert.NotEqual(first.RunnerFolder, (await Builds.PrepareAsync("11.0.1;Microsoft.EntityFrameworkCore.Issue1")).RunnerFolder);
    }

    [Fact]
    public async Task Two_tools_dont_build_the_same_runner_at_the_same_time()
    {
        var name = "test-" + Guid.NewGuid().ToString("N");
        Task<IDisposable> second;
        using (await Builds.LockAsync(name))
        {
            using var other = await Builds.LockAsync(name + "-other");
            second = Builds.LockAsync(name);
            await Task.Delay(500, TestContext.Current.CancellationToken);
            Assert.False(second.IsCompleted);
        }

        (await second.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).Dispose();
    }

    [Fact]
    public void Runs_that_start_in_the_same_second_have_their_own_folders()
    {
        var folders = Enumerable.Range(0, 20).Select(_ => Builds.NewResultsFolder("Test")).ToList();
        try
        {
            Assert.Equal(folders.Count, folders.Distinct().Count());
            Assert.All(folders, f => Assert.StartsWith("Test-", Path.GetFileName(f)));
            Assert.All(folders, f => Assert.Empty(Directory.GetFileSystemEntries(f)));
        }
        finally
        {
            folders.Distinct().ToList().ForEach(Directory.Delete);
        }
    }

    [Fact]
    public async Task Same_assemblies_are_refused()
    {
        var before = await Builds.PrepareAsync("11.0.1");
        var after = await Builds.PrepareAsync("11.0.1");

        Assert.Contains(
            "the same EF Core assemblies",
            Assert.Throws<InvalidOperationException>(() => Builds.EnsureDifferent(before, after)).Message);
        Builds.EnsureDifferent(before, await Builds.PrepareAsync("10.0.16"));
    }

    [Theory, InlineData("99.0.0", "99.0.0"), InlineData("no-such-folder", "no-such-folder"), InlineData("C:/Windows", "Versions.props")]
    public async Task Bad_source_is_explained(string source, string expected)
        => Assert.Contains(
            expected, (await Assert.ThrowsAsync<InvalidOperationException>(() => Builds.PrepareAsync(source))).Message);

    [Theory, InlineData("11.0.1", "11.0.1"), InlineData("11.0.7", "11.0.1"), InlineData("10.0.16", "10.0.16"), InlineData("10.0.99", "10.0.17")]
    public void Runner_version_is_the_nearest_published_one(string checkout, string expected)
        => Assert.Equal(expected, Builds.PickRunnerVersion(checkout, ["10.0.9", "10.0.16", "10.0.17", "11.0.0-rc.3.26522.148", "11.0.0", "11.0.1"]));
}

// In a class of its own, because classes run in parallel and this one is slow.
public class CheckoutBuildTests(BuildsFixture fixture) : IClassFixture<BuildsFixture>
{
    [Fact]
    public async Task Checkout_replaces_the_ef_assemblies()
    {
        var build = await Builds.PrepareAsync(Builds.RepoRoot);

        foreach (var name in new[]
                 {
                     "Microsoft.EntityFrameworkCore", "Microsoft.EntityFrameworkCore.Abstractions", "Microsoft.EntityFrameworkCore.Relational",
                     "Microsoft.EntityFrameworkCore.Sqlite", "Microsoft.EntityFrameworkCore.SqlServer", "Microsoft.Data.Sqlite"
                 })
        {
            var project = name.EndsWith("SqlServer") ? "EFCore.SqlServer" : "EFCore.Sqlite.Core";
            var built = Path.Combine(Builds.RepoRoot, "artifacts", "bin", project, "Release", "net11.0", name + ".dll");
            Assert.True(
                File.ReadAllBytes(built).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(build.RunnerFolder, name + ".dll"))), name);
        }

        var line = Assert.Single(await new RunnerProcess().RunAsync(build, fixture.Request("WhereEnum", count: 1)));
        Assert.Equal(Outcome.Ok, line.Outcome);
    }
}

public sealed class BuildsFixture : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "QueryVariants-" + Guid.NewGuid().ToString("N"));

    public BuildsFixture()
        => Directory.CreateDirectory(_folder);

    public RunRequest Request(string seed, int count)
        => new(seed, nameof(ModelKind.Plain), "sqlite", count, Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".jsonl"));

    public async Task<IReadOnlyList<RunLine>> RunAsync(int count, RunnerProcess process, params string[] options)
        => await process.RunAsync(await Builds.PrepareAsync("11.0.1"), Request("SelectScalars", count) with { ExtraOptions = options });

    public void Dispose()
        => Directory.Delete(_folder, recursive: true);
}
