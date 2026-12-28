// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json;
using System.Text.RegularExpressions;

namespace Microsoft.EntityFrameworkCore.ReviewGate;

// Real builds and real bugs. Upstream broke or worsened these queries between 10.0.16 and 11.0.1.
public class GateTests(GateTests.Fixture fixture) : IClassFixture<GateTests.Fixture>
{
    [Fact]
    public async Task Change_that_breaks_queries_is_blocked()
    {
        var (exitCode, output, verdicts) = await fixture.RunAsync("Regressions", "--before", "10.0.16", "--after", "11.0.1");

        Assert.Equal(1, exitCode);
        Assert.Equal(
            ["pruned-join: CausedByChange", "short-key: MadeWorse", "distinct-null: AlreadyThere", "plain: Unchanged"], verdicts);
        Assert.Contains("2 cases block the merge", output);
    }

    [Fact]
    public async Task Change_that_only_improves_queries_passes()
    {
        var (exitCode, output, verdicts) = await fixture.RunAsync("Regressions", "--before", "11.0.1", "--after", "10.0.16");

        Assert.Equal(0, exitCode);
        Assert.Equal(["pruned-join: Fixed", "short-key: Better", "distinct-null: AlreadyThere", "plain: Unchanged"], verdicts);
        Assert.Contains("Nothing blocks the merge", output);
    }

    [Fact]
    public async Task Each_build_after_has_its_own_verdicts()
    {
        var (exitCode, _, verdicts) = await fixture.RunAsync(
            "Regressions", "--before", "10.0.16", "--after", "11.0.1", "--after", "10.0.15");

        Assert.Equal(1, exitCode);
        Assert.Equal(
            [
                "pruned-join: CausedByChange, Unchanged", "short-key: MadeWorse, AlreadyThere", "distinct-null: AlreadyThere, AlreadyThere",
                "plain: Unchanged, Unchanged"
            ], verdicts);
    }

    [Fact]
    public async Task Result_that_differs_from_run_to_run_is_not_blamed_on_the_change()
    {
        var (exitCode, output, verdicts) = await fixture.RunAsync("Random", "--before", "10.0.16", "--after", "11.0.1");

        Assert.Equal(3, exitCode);
        Assert.Equal(["random: Unstable", "version: NeedsJudgment"], verdicts);
        Assert.Contains("2 cases need judgment", output);
    }

    [Fact]
    public async Task Same_build_twice_is_refused()
    {
        var (exitCode, output, _) = await fixture.RunAsync("Regressions", "--before", "11.0.1", "--after", "11.0.1");

        Assert.Equal(2, exitCode);
        Assert.Contains("the same EF Core assemblies", output);
    }

    [Fact]
    public async Task Program_without_cases_is_refused()
    {
        var (exitCode, output, _) = await fixture.RunAsync("Empty", "--before", "10.0.16", "--after", "11.0.1");

        Assert.Equal(2, exitCode);
        Assert.Contains("has no cases", output);
    }

    [Theory, InlineData("--befor", "Unknown or incomplete option '--befor'"), InlineData("--sqlite", "Unknown or incomplete option '--sqlite'")]
    public async Task Bad_option_is_explained(string option, string expected)
    {
        var (exitCode, output, _) = await fixture.RunAsync("Regressions", option);

        Assert.Equal(2, exitCode);
        Assert.Contains(expected, output);
    }

    [Fact]
    public async Task Prepared_checkout_can_be_compared()
    {
        var folder = Path.Combine(fixture.Folder, "prepared");
        var output = new StringWriter();
        Assert.Equal(0, await Gate.RunAsync(["prepare", Builds.RepoRoot, folder], output));
        Assert.Contains(folder, output.ToString());

        // The fork has fixed the first of these.
        var (exitCode, _, verdicts) = await fixture.RunAsync("Regressions", "--before", "11.0.1", "--after", folder);

        Assert.Equal(0, exitCode);
        Assert.Equal(["pruned-join: Fixed", "short-key: AlreadyThere", "distinct-null: AlreadyThere", "plain: Unchanged"], verdicts);
    }

    public sealed class Fixture : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("ReviewGate-").FullName;

        public string Folder
            => _folder;

        public Fixture()
        {
            File.Copy(
                Path.Combine(Builds.RepoRoot, "test", "EFCore.ReviewGate", "Tests", "Programs", "Regressions.cs.txt"),
                Path.Combine(_folder, "Regressions.cs"));
            File.WriteAllText(Path.Combine(_folder, "Empty.cs"), "return 0;");
            File.WriteAllText(
                Path.Combine(_folder, "Random.cs"),
                """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.ReviewGate;

                Case.Run("random", 0, () => Guid.NewGuid());
                Case.Look("version", () => typeof(DbContext).Assembly.GetName().Version!.ToString());
                """);
        }

        public async Task<(int ExitCode, string Output, IReadOnlyList<string> Verdicts)> RunAsync(string program, params string[] options)
        {
            var output = new StringWriter();
            var exitCode = await Gate.RunAsync([Path.Combine(_folder, program + ".cs"), .. options], output);
            var results = Regex.Match(output.ToString(), @"\S+results\.jsonl").Value;
            var verdicts = results.Length == 0
                ? []
                : (await File.ReadAllLinesAsync(results)).Select(l => JsonDocument.Parse(l).RootElement).Select(e =>
                    e.GetProperty("case").GetString() + ": "
                    + string.Join(", ", e.GetProperty("after").EnumerateArray().Select(a => a.GetProperty("verdict").GetString()))).ToList();
            return (exitCode, output.ToString(), verdicts);
        }

        public void Dispose()
            => Directory.Delete(_folder, recursive: true);
    }
}
