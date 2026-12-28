// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Microsoft.EntityFrameworkCore.ReviewGate;

/// <summary>What a case did on the build before the change and on one build after it. <paramref name="Line" /> is what it did there.</summary>
public record Judged(CaseLine Line, Verdict Verdict);

public record CaseResult(CaseLine Before, IReadOnlyList<Judged> After);

public static class Gate
{
    public const string Usage =
        """
        Runs a program on the builds of EF Core before and after a change, and says for each of its cases whether the change caused what it does.

        dotnet run --project test/EFCore.ReviewGate/Tool -- PROGRAM --before SOURCE --after SOURCE [options] [-- arguments for the program]
        dotnet run --project test/EFCore.ReviewGate/Tool -- prepare CHECKOUT FOLDER [--also NAME]

          PROGRAM             A C# file, or a folder with C# files. README.md says how it reports its cases.
          SOURCE              A published version (11.0.1), a folder with the assemblies of EF Core, or the path of a checkout, which gets built.
                              Add ;NAME to turn on an AppContext switch. Repeat --after to compare several builds with the one before.
          --also NAME         Another package for the program, such as Proxies. Can be repeated.
          --packages VERSION  The published version that supplies everything that isn't EF Core. Default: 11.0.1.
          --patience SECONDS  How long a case can take before it counts as hanging. Default: 60.

        "prepare" builds a checkout and puts its assemblies in a folder, which can then be used as a SOURCE many times.
        Set QUERY_VARIANTS_SQLSERVER to a connection string to give the program a SQL Server.
        Exit codes: 0 nothing blocks the merge, 1 something does, 2 the tool or the program failed, 3 nothing blocks, but something needs judgment.
        """;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public static async Task<int> RunAsync(IReadOnlyList<string> arguments, TextWriter output)
    {
        try
        {
            return await RunCoreAsync(arguments, output);
        }
        catch (Exception exception)
        {
            await output.WriteLineAsync(
                exception is ArgumentException or InvalidOperationException ? exception.Message : exception.ToString());
            return 2;
        }
    }

    private static async Task<int> RunCoreAsync(IReadOnlyList<string> arguments, TextWriter output)
    {
        var separator = arguments.ToList().IndexOf("--");
        var programArguments = separator < 0 ? [] : arguments.Skip(separator + 1).ToList();
        var (positional, named) = Parse(separator < 0 ? arguments : arguments.Take(separator).ToList());

        var options = new Options { Also = named["--also"].ToList() };
        if (named["--packages"].LastOrDefault() is { } packages)
        {
            options = options with { Packages = packages };
        }

        if (named["--patience"].LastOrDefault() is { } patience)
        {
            options = int.TryParse(patience, out var seconds) && seconds > 0
                ? options with { Patience = TimeSpan.FromSeconds(seconds) }
                : throw new ArgumentException("--patience must be a positive number of seconds.");
        }

        if (positional is ["prepare", var checkout, var folder])
        {
            await Builds.BuildCheckoutAsync(Path.GetFullPath(checkout), Path.GetFullPath(folder), options);
            await output.WriteLineAsync(Path.GetFullPath(folder));
            return 0;
        }

        if (positional is not [var path]
            || named["--before"].ToList() is not [var before]
            || !named["--after"].Any())
        {
            throw new ArgumentException("One program, one --before and at least one --after are needed.\n\n" + Usage);
        }

        var sources = named["--after"].Prepend(before).ToList();
        var programs = new List<CaseProgram>();
        try
        {
            // One after the other: a build uses many cores, and two checkouts can be the same one.
            foreach (var source in sources)
            {
                programs.Add(await CaseProgram.CompileAsync(path, await Builds.ResolveAsync(source, options), options));
            }

            for (var i = 1; i < programs.Count; i++)
            {
                if (programs[i].Hash == programs[0].Hash)
                {
                    throw new InvalidOperationException(
                        $"'{sources[0]}' and '{sources[i]}' have the same EF Core assemblies and switches, so there is nothing to compare.");
                }
            }

            var runs = await RunAllAsync(programs, programArguments, only: null);
            var results = Judge(runs, path);

            // A difference counts only if the case does the same again, on its own.
            var differences = results.Where(r => r.After.Any(a => a.Verdict is not Verdict.Unchanged and not Verdict.AlreadyThere))
                .Select(r => r.Before.Case).ToList();
            if (differences.Count > 0)
            {
                var again = await RunAllAsync(programs, programArguments, differences);
                results = results.Select(r => differences.Contains(r.Before.Case) ? Confirm(r, again) : r).ToList();
            }

            return await ReportAsync(results, sources, path, output);
        }
        finally
        {
            programs.ForEach(p => p.Dispose());
        }
    }

    private static (IReadOnlyList<string> Positional, ILookup<string, string> Named) Parse(IReadOnlyList<string> arguments)
    {
        var positional = new List<string>();
        var named = new List<(string Name, string Value)>();
        for (var i = 0; i < arguments.Count; i++)
        {
            if (!arguments[i].StartsWith("--", StringComparison.Ordinal))
            {
                positional.Add(arguments[i]);
            }
            else if (arguments[i] is "--before" or "--after" or "--also" or "--packages" or "--patience" && i + 1 < arguments.Count)
            {
                named.Add((arguments[i], arguments[++i]));
            }
            else
            {
                throw new ArgumentException($"Unknown or incomplete option '{arguments[i]}'.\n\n{Usage}");
            }
        }

        return (positional, named.ToLookup(n => n.Name, n => n.Value));
    }

    private static async Task<IReadOnlyList<IReadOnlyList<CaseLine>>> RunAllAsync(
        IReadOnlyList<CaseProgram> programs, IReadOnlyList<string> arguments, IReadOnlyList<string>? only)
    {
        // Two at a time: the machine can be shared, and a busy one makes cases look like they hang.
        using var slots = new SemaphoreSlim(2);
        return await Task.WhenAll(programs.Select(async program =>
        {
            await slots.WaitAsync();
            try
            {
                return await program.RunAsync(arguments, only);
            }
            finally
            {
                slots.Release();
            }
        }));
    }

    private static List<CaseResult> Judge(IReadOnlyList<IReadOnlyList<CaseLine>> runs, string path)
    {
        if (runs.All(r => r.Count == 0))
        {
            throw new InvalidOperationException($"'{path}' has no cases. Report each one with Case.Run.");
        }

        var names = runs[0].Select(l => l.Case).ToList();
        foreach (var run in runs)
        {
            var different = names.Except(run.Select(l => l.Case)).Concat(run.Select(l => l.Case).Except(names)).ToList();
            if (different.Count > 0)
            {
                throw new InvalidOperationException(
                    "These cases ran on only some of the builds: " + string.Join(", ", different) + ". Every build must run the same cases.");
            }
        }

        return runs[0].Select(before => new CaseResult(
            before,
            runs.Skip(1).Select(r => r.Single(l => l.Case == before.Case)).Select(l => new Judged(l, Verdicts.Compare(before, l))).ToList()))
            .ToList();
    }

    private static CaseResult Confirm(CaseResult result, IReadOnlyList<IReadOnlyList<CaseLine>> again)
    {
        var beforeIsStable = IsSame(result.Before, again[0]);
        return result with
        {
            After = result.After.Select((a, i) =>
                beforeIsStable && IsSame(a.Line, again[i + 1]) ? a : a with { Verdict = Verdict.Unstable }).ToList()
        };

        static bool IsSame(CaseLine line, IReadOnlyList<CaseLine> lines)
            => lines.Single(l => l.Case == line.Case) is var other && line.Outcome == other.Outcome && Verdicts.SameValue(line, other);
    }

    private static async Task<int> ReportAsync(
        IReadOnlyList<CaseResult> results, IReadOnlyList<string> sources, string path, TextWriter output)
    {
        var name = $"{Path.GetFileNameWithoutExtension(path)}-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{Guid.NewGuid().ToString("N")[..6]}";
        var folder = Directory.CreateDirectory(Path.Combine(Builds.OutputRoot, "results", name)).FullName;
        var resultsFile = Path.Combine(folder, "results.jsonl");
        await File.WriteAllLinesAsync(
            resultsFile,
            results.Select(r => JsonSerializer.Serialize(
                new
                {
                    r.Before.Case,
                    r.Before.Expected,
                    Before = new { Source = sources[0], r.Before.Outcome, r.Before.Value, r.Before.Error },
                    After = r.After.Select((a, i) => new { Source = sources[i + 1], a.Verdict, a.Line.Outcome, a.Line.Value, a.Line.Error })
                }, Json)));

        await output.WriteLineAsync($"Before: {sources[0]}");
        for (var i = 1; i < sources.Count; i++)
        {
            await output.WriteLineAsync($"After:  {sources[i]}");
            foreach (var group in results.GroupBy(r => r.After[i - 1].Verdict).OrderBy(g => g.Key))
            {
                await output.WriteLineAsync($"  {group.Key}: {group.Count()}");
                if (group.Key != Verdict.Unchanged)
                {
                    foreach (var result in group)
                    {
                        await output.WriteLineAsync($"    {result.Before.Case}");
                        await output.WriteLineAsync($"      before: {Describe(result.Before)}");
                        await output.WriteLineAsync($"      after:  {Describe(result.After[i - 1].Line)}");
                        if (result.Before.Expected is { } expected)
                        {
                            await output.WriteLineAsync($"      right:  {Shorten(expected.GetRawText())}");
                        }
                    }
                }
            }

            var verdicts = results.Select(r => r.After[i - 1].Verdict).ToList();
            var blocking = verdicts.Count(Verdicts.Blocks);
            var unclear = verdicts.Count(NeedsPerson);
            await output.WriteLineAsync(blocking > 0 ? $"  {Count(blocking, "block")} the merge." : "  Nothing blocks the merge.");
            if (unclear > 0)
            {
                await output.WriteLineAsync($"  {Count(unclear, "need")} judgment.");
            }
        }

        await output.WriteLineAsync(resultsFile);
        var all = results.SelectMany(r => r.After).Select(a => a.Verdict).ToList();
        return all.Any(Verdicts.Blocks) ? 1 : all.Any(NeedsPerson) ? 3 : 0;

        static bool NeedsPerson(Verdict verdict)
            => verdict is Verdict.NeedsJudgment or Verdict.Unstable;

        static string Count(int count, string verb)
            => count == 1 ? $"1 case {verb}s" : $"{count} cases {verb}";
    }

    private static string Describe(CaseLine line)
        => line.Error != null ? $"{line.Outcome}: {Shorten(line.Error)}" : $"{line.Outcome}: {Shorten(line.Value?.GetRawText() ?? "")}";

    private static string Shorten(string text)
        => text.Length > 240 ? text[..240] + "…" : text;
}
