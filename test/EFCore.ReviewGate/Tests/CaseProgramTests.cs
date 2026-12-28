// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;

namespace Microsoft.EntityFrameworkCore.ReviewGate;

public class CaseProgramTests(CaseProgramTests.Fixture fixture) : IClassFixture<CaseProgramTests.Fixture>
{
    private static readonly string[] Always =
    [
        "right", "right-decimal", "right-rows", "right-tuple", "wrong-tuple", "right-task", "right-nan", "right-load", "wrong", "throws",
        "throws-lazily", "unjudged"
    ];

    [Fact]
    public async Task Each_case_reports_its_outcome()
    {
        var lines = await fixture.Program.RunAsync([]);

        Assert.Equal([.. Always, "last"], lines.Select(l => l.Case));
        Assert.All(lines.Where(l => l.Case.StartsWith("right") || l.Case == "last"), l => Assert.Equal("right", l.Outcome));
        Assert.Equal("wrong", Find(lines, "wrong-tuple").Outcome);
        Assert.Equal("unjudged", Find(lines, "unjudged").Outcome);
        Assert.Equal("seen", Find(lines, "unjudged").Value!.Value.GetString());

        var wrong = Find(lines, "wrong");
        Assert.Equal(("wrong", 6, 5), (wrong.Outcome, wrong.Value!.Value.GetInt32(), wrong.Expected!.Value.GetInt32()));

        var throws = Find(lines, "throws");
        Assert.Equal(("throws", "InvalidOperationException: First line ---> Exception: Inner"), (throws.Outcome, throws.Error));
        Assert.StartsWith("DivideByZeroException", Find(lines, "throws-lazily").Error);
    }

    [Fact]
    public async Task Crash_is_the_outcome_of_its_case_and_the_rest_runs()
    {
        var lines = await fixture.Program.RunAsync(["overflow"]);

        Assert.Equal([.. Always, "overflow", "last"], lines.Select(l => l.Case));
        Assert.Equal("crashes", Find(lines, "overflow").Outcome);
        Assert.Contains("Stack overflow", Find(lines, "overflow").Error);
        Assert.Equal(5, Find(lines, "overflow").Expected!.Value.GetInt32());
        Assert.Equal("right", Find(lines, "last").Outcome);
    }

    [Fact]
    public async Task Hang_is_the_outcome_of_its_case_and_the_rest_runs()
    {
        var lines = await fixture.Impatient.RunAsync(["hang"]);

        Assert.Equal([.. Always, "hang", "last"], lines.Select(l => l.Case));
        Assert.Equal(("crashes", "The program stopped responding"), (Find(lines, "hang").Outcome, Find(lines, "hang").Error));
    }

    [Fact]
    public async Task Only_the_chosen_cases_run()
        => Assert.Equal(["wrong", "last"], (await fixture.Program.RunAsync(["overflow"], ["last", "wrong"])).Select(l => l.Case));

    [Theory]
    [InlineData("setup-fails", "No database here")]
    [InlineData("twice", "There are two cases with the name 'right'")]
    [InlineData("bad-exit", "exit code 3")]
    [InlineData("bad-load", "Could not load file or assembly 'Missing")]
    public async Task Problem_outside_the_cases_is_not_a_result(string argument, string expected)
        => Assert.Contains(expected, (await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Program.RunAsync([argument]))).Message);

    [Fact]
    public async Task Program_that_does_not_compile_is_explained()
    {
        var path = Path.Combine(fixture.Folder, "Bad.cs");
        await File.WriteAllTextAsync(path, "Nonsense();");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await CaseProgram.CompileAsync(path, await Builds.ResolveAsync("11.0.1", new Options()), new Options()));
        Assert.Contains("CS0103", exception.Message);
    }

    [Fact]
    public async Task Assemblies_of_a_folder_replace_the_published_ones()
    {
        var folder = Directory.CreateDirectory(Path.Combine(fixture.Folder, "assemblies")).FullName;
        foreach (var file in Directory.GetFiles(fixture.Program.Folder, "Microsoft.EntityFrameworkCore*.dll"))
        {
            File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
        }

        // Extra bytes at the end make another file that still loads.
        await File.AppendAllTextAsync(Path.Combine(folder, "Microsoft.EntityFrameworkCore.Relational.dll"), "changed");
        using (var program = await CompileAsync())
        {
            Assert.EndsWith("changed", await File.ReadAllTextAsync(Path.Combine(program.Folder, "Microsoft.EntityFrameworkCore.Relational.dll")));
            Assert.Equal("11.0.1", FileVersionInfo.GetVersionInfo(Path.Combine(program.Folder, "Microsoft.EntityFrameworkCore.dll")).ProductVersion);
        }

        // Without this check, the program would run on a mix of two builds.
        File.Delete(Path.Combine(folder, "Microsoft.EntityFrameworkCore.Sqlite.dll"));
        Assert.Contains(
            "Microsoft.EntityFrameworkCore.Sqlite.dll", (await Assert.ThrowsAsync<InvalidOperationException>(CompileAsync)).Message);

        async Task<CaseProgram> CompileAsync()
            => await CaseProgram.CompileAsync(fixture.Source, await Builds.ResolveAsync(folder, new Options()), new Options());
    }

    [Theory, InlineData("99.0.0", "99.0.0"), InlineData("no-such-folder", "no-such-folder"), InlineData("C:/Windows", "neither")]
    public async Task Bad_source_is_explained(string source, string expected)
        => Assert.Contains(
            expected, (await Assert.ThrowsAsync<InvalidOperationException>(
                async () => await CaseProgram.CompileAsync(
                    fixture.Source, await Builds.ResolveAsync(source, new Options()), new Options()))).Message);

    private static CaseLine Find(IEnumerable<CaseLine> lines, string name)
        => lines.Single(l => l.Case == name);

    public sealed class Fixture : IAsyncLifetime
    {
        public string Folder { get; } = Directory.CreateTempSubdirectory("ReviewGate-").FullName;

        public string Source
            => Path.Combine(Folder, "Modes.cs");

        public CaseProgram Program { get; private set; } = null!;

        public CaseProgram Impatient { get; private set; } = null!;

        public async ValueTask InitializeAsync()
        {
            File.Copy(Path.Combine(Builds.RepoRoot, "test", "EFCore.ReviewGate", "Tests", "Programs", "Modes.cs.txt"), Source);
            var build = await Builds.ResolveAsync("11.0.1", new Options());
            Program = await CaseProgram.CompileAsync(Source, build, new Options());
            Impatient = await CaseProgram.CompileAsync(Source, build, new Options { Patience = TimeSpan.FromSeconds(8) });
        }

        public ValueTask DisposeAsync()
        {
            Program?.Dispose();
            Impatient?.Dispose();
            Directory.Delete(Folder, recursive: true);
            return ValueTask.CompletedTask;
        }
    }
}
