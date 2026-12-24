// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>A runner with one build of EF Core. <paramref name="Hash" /> covers the EF Core assemblies and the AppContext switches.</summary>
public record Build(string Name, string RunnerFolder, string Hash);

/// <summary>
///     Prepares runners. A source is a published version, or the path of a checkout, which gets built. Either can be followed by AppContext
///     switches to turn on: <c>11.0.1;Microsoft.EntityFrameworkCore.Issue12345</c>.
/// </summary>
public static class Builds
{
    private static readonly HttpClient Http = new();

    private static readonly ConcurrentDictionary<string, Lazy<Task<string>>> Folders = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<Task<IReadOnlyList<string>>> PublishedVersions = new(GetPublishedVersionsAsync);

    public static string RepoRoot { get; } = FindRepoRoot();

    private static string OutputRoot
        => Path.Combine(RepoRoot, "artifacts", "query-variants");

    public static void EnsureDifferent(Build before, Build after)
    {
        if (before.Hash == after.Hash)
        {
            throw new InvalidOperationException(
                $"'{before.Name}' and '{after.Name}' have the same EF Core assemblies and switches, so there is nothing to compare. "
                + "Check the paths, and that the change is in the 'after' checkout.");
        }
    }

    public static async Task<Build> PrepareAsync(string source)
    {
        var parts = source.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var (location, switches) = (parts[0], parts[1..]);
        var isVersion = Regex.IsMatch(location, @"^\d+\.\d+\.\d+(-[\w.]+)?$");
        if (!isVersion)
        {
            location = Path.GetFullPath(location);
        }

        var folder = await Folders.GetOrAdd(
            location, l => new Lazy<Task<string>>(() => isVersion ? BuildRunnerAsync(l) : BuildCheckoutAsync(l))).Value;
        return Store(source, folder, switches);
    }

    /// <summary>Creates a folder that no other run uses, even if it starts in the same second.</summary>
    public static string NewResultsFolder(string seed)
    {
        var name = $"{seed}-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{Guid.NewGuid().ToString("N")[..6]}";
        return Directory.CreateDirectory(Path.Combine(OutputRoot, name)).FullName;
    }

    /// <summary>Waits until no other run of the tool has the lock. If a run is stopped, the operating system releases its locks.</summary>
    internal static async Task<IDisposable> LockAsync(string name)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(OutputRoot, "locks")).FullName, name);
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (Exception exception) when (exception is IOException and not DirectoryNotFoundException)
            {
                await Task.Delay(200);
            }
        }
    }

    internal static string PickRunnerVersion(string checkoutVersion, IReadOnlyList<string> published)
        => published.Contains(checkoutVersion)
            ? checkoutVersion
            : published.Where(v => !v.Contains('-') && v.Split('.')[0] == checkoutVersion.Split('.')[0]).MaxBy(Version.Parse)
            ?? throw new InvalidOperationException($"No published version of EF Core has the same major version as {checkoutVersion}.");

    private static async Task<string> BuildRunnerAsync(string version)
    {
        using var _ = await LockAsync("build-" + version);
        await BuildAsync(Path.Combine(RepoRoot, "test", "EFCore.QueryVariants", "Runner", "Runner.csproj"), RepoRoot, $"-p:EFVersion={version}");
        return Store(version, Directory.GetDirectories(Path.Combine(OutputRoot, "build", version, "Runner", "bin", "Release")).Single(), []).RunnerFolder;
    }

    private static async Task<string> BuildCheckoutAsync(string checkout)
    {
        var versions = Path.Combine(checkout, "eng", "Versions.props");
        if (!File.Exists(versions))
        {
            throw new InvalidOperationException($"'{checkout}' is neither a version nor a checkout of EF Core: {versions} doesn't exist.");
        }

        var version = XDocument.Load(versions).Descendants("VersionPrefix").First().Value;
        var runner = Folders.GetOrAdd(
            PickRunnerVersion(version, await PublishedVersions.Value), v => new Lazy<Task<string>>(() => BuildRunnerAsync(v))).Value;

        using var _ = await LockAsync("checkout-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(checkout.ToUpperInvariant())))[..16]);

        // One after the other, because they share projects.
        var assemblies = new Dictionary<string, string>();
        foreach (var project in new[] { "EFCore.Sqlite.Core", "EFCore.SqlServer" })
        {
            await BuildAsync(Path.Combine(checkout, "src", project, project + ".csproj"), checkout);
            foreach (var file in Directory.GetDirectories(Path.Combine(checkout, "artifacts", "bin", project, "Release"))
                         .SelectMany(f => Directory.GetFiles(f, "*.dll")).Where(IsFromEF))
            {
                assemblies[Path.GetFileName(file)] = file;
            }
        }

        var folder = CopyToNewFolder(await runner);
        foreach (var (name, file) in assemblies)
        {
            File.Copy(file, Path.Combine(folder, name), overwrite: true);
        }

        var stored = Store(checkout, folder, []).RunnerFolder;
        Directory.Delete(folder, recursive: true);
        return stored;
    }

    private static async Task BuildAsync(string project, string workingFolder, params string[] options)
    {
        var (exitCode, output) = await CommandLine.RunDotnetAsync(
            ["build", project, "-c", "Release", "-nologo", "-v", "q", "-nodeReuse:false", .. options], workingFolder);
        if (exitCode != 0)
        {
            var errors = output.Split('\n').Where(l => l.Contains("error")).Distinct().Take(5).ToList();
            throw new InvalidOperationException(
                $"Building {project} {string.Join(' ', options)} failed:\n{(errors.Count > 0 ? string.Join('\n', errors) : output)}");
        }
    }

    // Runners are stored under a hash of their content. That way two runs of the tool never write to a runner that the other one uses.
    private static Build Store(string source, string folder, string[] switches)
    {
        var temporary = CopyToNewFolder(folder);
        if (switches.Length > 0)
        {
            var path = Path.Combine(temporary, "EFCore.QueryVariants.Runner.runtimeconfig.json");
            var config = JsonNode.Parse(File.ReadAllText(path))!;
            var options = config["runtimeOptions"]!.AsObject();
            var properties = options["configProperties"] as JsonObject ?? [];
            options["configProperties"] = properties;
            foreach (var name in switches)
            {
                properties[name] = true;
            }

            File.WriteAllText(path, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }

        var files = Directory.GetFiles(temporary, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();
        var target = Path.Combine(OutputRoot, "runners", HashOf(files, [])[..16]);
        if (!Directory.Exists(target))
        {
            try
            {
                Directory.Move(temporary, target);
            }
            catch (IOException) when (Directory.Exists(target))
            {
                // Another run was faster.
            }
        }

        if (Directory.Exists(temporary))
        {
            Directory.Delete(temporary, recursive: true);
        }

        return new Build(
            source, target, HashOf(Directory.GetFiles(target, "*.dll").Where(IsFromEF).Order(StringComparer.Ordinal), switches.Order()));
    }

    private static string HashOf(IEnumerable<string> files, IEnumerable<string> extra)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in files)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(Path.GetFileName(file)));
            hash.AppendData(SHA256.HashData(File.ReadAllBytes(file)));
        }

        foreach (var text in extra)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(text));
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static bool IsFromEF(string file)
        => Path.GetFileName(file) is var name && (name.StartsWith("Microsoft.EntityFrameworkCore") || name == "Microsoft.Data.Sqlite.dll");

    private static string CopyToNewFolder(string source)
    {
        var target = Directory.CreateDirectory(Path.Combine(OutputRoot, "runners", "new-" + Guid.NewGuid().ToString("N"))).FullName;
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }

        return target;
    }

    private static async Task<IReadOnlyList<string>> GetPublishedVersionsAsync()
    {
        using var index = JsonDocument.Parse(
            await Http.GetStringAsync("https://api.nuget.org/v3-flatcontainer/microsoft.entityframeworkcore/index.json"));
        return index.RootElement.GetProperty("versions").EnumerateArray().Select(v => v.GetString()!).ToList();
    }

    private static string FindRepoRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
        {
            if (Directory.Exists(Path.Combine(folder.FullName, "test", "EFCore.QueryVariants")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("Run the tool from its checkout: test/EFCore.QueryVariants wasn't found above " + AppContext.BaseDirectory);
    }
}
