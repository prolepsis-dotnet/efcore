// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Microsoft.EntityFrameworkCore.ReviewGate;

/// <summary>A reviewer's program, compiled for one build of EF Core.</summary>
public sealed class CaseProgram : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string _root;
    private readonly Options _options;
    private int _runs;

    private CaseProgram(string root, Options options)
        => (_root, _options, Folder) = (root, options, Path.Combine(root, "bin"));

    /// <summary>The folder that the program runs from.</summary>
    public string Folder { get; }

    /// <summary>Covers the assemblies of EF Core and the AppContext switches, to notice when two builds are the same.</summary>
    public string Hash { get; private set; } = "";

    /// <param name="path">A C# file, or a folder whose C# files are compiled together.</param>
    public static async Task<CaseProgram> CompileAsync(string path, Build build, Options options)
    {
        path = Path.GetFullPath(path);
        var files = Directory.Exists(path) ? Directory.GetFiles(path, "*.cs") : File.Exists(path) ? [path] : [];
        if (files.Length == 0)
        {
            throw new InvalidOperationException($"There is no C# file at '{path}'.");
        }

        var program = new CaseProgram(
            Directory.CreateDirectory(Path.Combine(Builds.OutputRoot, "programs", Guid.NewGuid().ToString("N"))).FullName, options);
        try
        {
            await program.BuildAsync(files, build);
            return program;
        }
        catch
        {
            program.Dispose();
            throw;
        }
    }

    private async Task BuildAsync(IEnumerable<string> files, Build build)
    {
        var sources = Path.Combine(Builds.RepoRoot, "test", "EFCore.ReviewGate");
        foreach (var name in (string[])["Directory.Build.targets", "Directory.Packages.props", "NuGet.config"])
        {
            File.Copy(Path.Combine(sources, name), Path.Combine(_root, name));
        }

        await File.WriteAllTextAsync(Path.Combine(_root, "Directory.Build.props"), "<Project />");
        var framework = build.Version.StartsWith("10.", StringComparison.Ordinal) ? "net10.0" : "net11.0";
        var packages = (string[])["Sqlite", "SqlServer", .. _options.Also];
        await File.WriteAllTextAsync(
            Path.Combine(_root, "Program.csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>{framework}</TargetFramework>
                <RuntimeIdentifier>{RuntimeInformation.RuntimeIdentifier}</RuntimeIdentifier>
                <SelfContained>false</SelfContained>
                <OutputPath>bin/</OutputPath>
                <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
                <AppendRuntimeIdentifierToOutputPath>false</AppendRuntimeIdentifierToOutputPath>
                <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
                <LangVersion>14</LangVersion>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
                <WarningLevel>0</WarningLevel>
                <TreatWarningsAsErrors>false</TreatWarningsAsErrors>
                <NoWarn>$(NoWarn);EF1001;EF1002;EF1003;EF8001;EF9100;CS8618</NoWarn>
                <NuGetAudit>false</NuGetAudit>
                <SuppressNETCoreSdkPreviewMessage>true</SuppressNETCoreSdkPreviewMessage>
              </PropertyGroup>
              <ItemGroup>
            {string.Join('\n', files.Append(Path.Combine(sources, "Kit", "Case.cs")).Select(f => $"    <Compile Include=\"{SecurityElement.Escape(f)}\" />"))}
            {string.Join('\n', packages.Select(p => $"    <PackageReference Include=\"Microsoft.EntityFrameworkCore.{p}\" Version=\"{build.Version}\" />"))}
              </ItemGroup>
            </Project>
            """);
        await Builds.BuildAsync(Path.Combine(_root, "Program.csproj"), _root, "-m:2");

        var assemblies = Directory.GetFiles(Folder, "Microsoft.EntityFrameworkCore*.dll").Order(StringComparer.Ordinal).ToList();
        if (build.Folder != null)
        {
            var missing = assemblies.Select(Path.GetFileName).Where(n => !File.Exists(Path.Combine(build.Folder, n!))).ToList();
            if (missing.Count > 0)
            {
                throw new InvalidOperationException(
                    $"'{build.Folder}' doesn't have {string.Join(", ", missing)}. The program would run on a mix of two builds.");
            }

            foreach (var file in assemblies)
            {
                File.Copy(Path.Combine(build.Folder, Path.GetFileName(file)), file, overwrite: true);
            }
        }

        TurnOn(build.Switches);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        assemblies.ForEach(f => hash.AppendData(SHA256.HashData(File.ReadAllBytes(f))));
        Hash = Convert.ToHexString(hash.GetHashAndReset()) + string.Join(';', build.Switches.Order());
    }

    private void TurnOn(IReadOnlyList<string> switches)
    {
        if (switches.Count == 0)
        {
            return;
        }

        var path = Path.Combine(Folder, "Program.runtimeconfig.json");
        var config = JsonNode.Parse(File.ReadAllText(path))!;
        var runtimeOptions = config["runtimeOptions"]!.AsObject();
        var properties = runtimeOptions["configProperties"] as JsonObject ?? [];
        runtimeOptions["configProperties"] = properties;
        foreach (var name in switches)
        {
            properties[name] = true;
        }

        File.WriteAllText(path, config.ToJsonString());
    }

    /// <summary>
    ///     Runs the program and returns what its cases did. When a case takes the process down, or makes it hang, that is the outcome of the
    ///     case, and the program runs again for the remaining ones.
    /// </summary>
    /// <param name="arguments">Passed on to the program.</param>
    /// <param name="only">When not null, only the cases with these names run.</param>
    public async Task<IReadOnlyList<CaseLine>> RunAsync(IReadOnlyList<string> arguments, IReadOnlyList<string>? only = null)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "run" + Interlocked.Increment(ref _runs))).FullName;
        var outputFile = Path.Combine(folder, "cases.jsonl");
        var currentFile = outputFile + ".current";
        var environment = new Dictionary<string, string> { ["REVIEW_GATE_OUTPUT"] = outputFile };
        if (only != null)
        {
            environment["REVIEW_GATE_ONLY"] = JsonSerializer.Serialize(only);
        }

        var server = SqlServerInstance.GetConnectionString(Environment.GetEnvironmentVariable(SqlServerInstance.Variable));
        if (server != null)
        {
            environment["REVIEW_GATE_SQLSERVER"] = $"{server.TrimEnd(';')};Database=ReviewGate_{Guid.NewGuid():N}";
        }

        List<string> command = [Path.Combine(Folder, "Program.dll"), .. arguments];
        try
        {
            while (true)
            {
                using var stop = new CancellationTokenSource();
                var running = CommandLine.RunDotnetAsync(command, folder, stop.Token, environment);
                var hangs = await WatchAsync(running, outputFile, currentFile, stop);
                var (exitCode, output) = await running;

                if (File.Exists(currentFile))
                {
                    var line = JsonSerializer.Deserialize<CaseLine>(await File.ReadAllTextAsync(currentFile), Json)! with
                    {
                        Outcome = "crashes",
                        Error = hangs ? "The program stopped responding" : "The process went down: " + FirstError(output)
                    };
                    await File.AppendAllTextAsync(outputFile, JsonSerializer.Serialize(line, Json) + "\n");
                    File.Delete(currentFile);
                }
                else if (hangs || exitCode != 0)
                {
                    throw new InvalidOperationException(
                        $"The program failed outside its cases ({(hangs ? "it stopped responding" : "exit code " + exitCode)}), so nothing was judged. "
                        + $"Work that can fail belongs in a case.\n{Excerpt(output)}");
                }
                else
                {
                    return File.Exists(outputFile)
                        ? File.ReadLines(outputFile).Select(l => JsonSerializer.Deserialize<CaseLine>(l, Json)!).ToList()
                        : [];
                }
            }
        }
        finally
        {
            if (server != null)
            {
                environment["REVIEW_GATE_DROP"] = "1";
                await CommandLine.RunDotnetAsync(command, folder, environment: environment);
            }
        }
    }

    // The message of an unhandled exception comes before its stack trace, which can be long.
    private static string Excerpt(string output)
    {
        var start = output.IndexOf("Unhandled exception", StringComparison.Ordinal);
        return string.Join('\n', start >= 0 ? output[start..].Split('\n').Take(20) : output.TrimEnd().Split('\n').TakeLast(20));
    }

    private static string FirstError(string output)
        => output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('{')
            && (l.Contains("overflow") || l.Contains("Unhandled") || l.Contains("Fatal"))) ?? "no message";

    // The program writes a file before each case and another one after it. When neither changes, it hangs.
    private async Task<bool> WatchAsync(Task running, string outputFile, string currentFile, CancellationTokenSource stop)
    {
        var (lastChange, lastSeen) = (default((DateTime, DateTime)), DateTime.UtcNow);
        while (await Task.WhenAny(running, Task.Delay(500)) != running)
        {
            var change = (File.GetLastWriteTimeUtc(outputFile), File.GetLastWriteTimeUtc(currentFile));
            if (change != lastChange)
            {
                (lastChange, lastSeen) = (change, DateTime.UtcNow);
            }
            else if (DateTime.UtcNow - lastSeen > _options.Patience)
            {
                await stop.CancelAsync();
                return true;
            }
        }

        return false;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Something still has a file open, such as a virus scanner. The folder is in artifacts, so it can stay.
        }
    }
}
