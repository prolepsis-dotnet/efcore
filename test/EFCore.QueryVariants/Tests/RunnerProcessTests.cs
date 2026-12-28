// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class RunnerProcessTests(BuildsFixture fixture) : IClassFixture<BuildsFixture>
{
    [Fact]
    public async Task Crash_is_reported_and_the_rest_runs()
    {
        var variants = Generator.Generate("SelectScalars", 20);

        var lines = await RunAsync("--crash-on", variants[7].Id);

        Assert.Equal(variants.Select(v => v.Id), lines.Select(l => l.Id));
        Assert.Equal((Outcome.Throws, "The process crashed"), (lines[7].Outcome, lines[7].Error));
        Assert.Equal(CSharpPrinter.Print(variants[7].Body), lines[7].CSharp);
        Assert.Equal(Expected(20).Where((_, i) => i != 7), lines.Where((_, i) => i != 7).Select(l => l.Outcome));
    }

    [Fact]
    public async Task Timeout_is_run_again_with_more_time()
    {
        var variants = Generator.Generate("SelectScalars", 20);

        var build = await Builds.PrepareAsync("11.0.1");
        var request = fixture.Request("SelectScalars", 20) with { ExtraOptions = ["--timeout-on", variants[7].Id] };
        var process = new RunnerProcess();

        var first = await process.RunAsync(build, request);
        Assert.True(ErrorText.IsTimeout(first[7].Error));

        var lines = Assert.Single(await process.RunSlowAgainAsync([(build, request, first)]));

        Assert.Equal(variants.Select(v => v.Id), lines.Select(l => l.Id));
        Assert.Equal(Expected(20), lines.Select(l => l.Outcome));
        Assert.All(lines, l => Assert.Null(l.Error));
    }

    [Fact]
    public async Task Problem_with_the_run_itself_stops_it()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync("--seed", "Nope"));

        Assert.Contains("There is no starting query 'Nope'", exception.Message);
    }

    [Theory, InlineData("localhost,14331"), InlineData("tcp:127.0.0.1,14332"), InlineData("127.0.0.1, 14331")]
    public void Authors_instances_are_refused(string server)
        => Assert.Contains(
            "another checkout",
            Assert.Throws<InvalidOperationException>(() => SqlServerInstance.GetConnectionString($"Server={server};User ID=sa")).Message);

    [Fact]
    public void Missing_variable_means_no_sql_server()
    {
        Assert.Null(SqlServerInstance.GetConnectionString(null));
        Assert.Null(SqlServerInstance.GetConnectionString(" "));
        Assert.Contains("14334", SqlServerInstance.GetConnectionString("Data Source=127.0.0.1,14334;User ID=sa"));
    }

    // The outcome of each variant of SelectScalars on 11.0.1. Variant 17 compares a cast with null:
    // https://github.com/prolepsis-dotnet/efcore/issues/257
    private static IEnumerable<Outcome> Expected(int count)
        => Enumerable.Range(0, count).Select(i => i == 17 ? Outcome.Wrong : Outcome.Ok);

    private Task<IReadOnlyList<RunLine>> RunAsync(params string[] options)
        => fixture.RunAsync(20, new RunnerProcess(), options);
}

// In a class of its own, because classes run in parallel and this one is slow.
public class HangingRunnerTests(BuildsFixture fixture) : IClassFixture<BuildsFixture>
{
    [Fact]
    public async Task Hang_is_reported_and_the_rest_runs()
    {
        var variants = Generator.Generate("SelectScalars", 10);

        var lines = await fixture.RunAsync(10, new RunnerProcess(patience: TimeSpan.FromSeconds(10)), "--hang-on", variants[9].Id);

        Assert.Equal(variants.Select(v => v.Id), lines.Select(l => l.Id));
        Assert.Equal((Outcome.Throws, "The process stopped responding"), (lines[9].Outcome, lines[9].Error));
        Assert.True(ErrorText.IsTimeout(lines[9].Error));
    }
}
