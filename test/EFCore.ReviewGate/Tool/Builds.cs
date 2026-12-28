// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;

namespace Microsoft.EntityFrameworkCore.ReviewGate;

/// <summary>A build of EF Core. <paramref name="Folder" /> has its assemblies, and is null for a published version.</summary>
public record Build(string Name, string Version, string? Folder, IReadOnlyList<string> Switches);

public record Options
{
    /// <summary>The published version that programs compile against when a build is a checkout or a folder.</summary>
    public string Packages { get; init; } = "11.0.1";

    /// <summary>More packages for the program, such as Proxies.</summary>
    public IReadOnlyList<string> Also { get; init; } = [];

    public TimeSpan Patience { get; init; } = TimeSpan.FromMinutes(1);
}

/// <summary>
///     Finds the builds to compare. A source is a published version, a folder with assemblies, or a checkout, which gets built. Each can be
///     followed by AppContext switches to turn on: <c>11.0.1;Microsoft.EntityFrameworkCore.Issue12345</c>.
/// </summary>
public static class Builds
{
    public static string RepoRoot { get; } = FindRepoRoot();

    public static string OutputRoot { get; } = Path.Combine(RepoRoot, "artifacts", "review-gate");

    public static async Task<Build> ResolveAsync(string source, Options options)
    {
        var parts = source.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var (location, switches) = (parts[0], parts[1..]);
        if (Regex.IsMatch(location, @"^\d+\.\d+\.\d+(-[\w.]+)?$"))
        {
            return new Build(source, location, null, switches);
        }

        location = Path.GetFullPath(location);
        if (File.Exists(Path.Combine(location, "Microsoft.EntityFrameworkCore.dll")))
        {
            return new Build(source, options.Packages, location, switches);
        }

        if (!File.Exists(Path.Combine(location, "eng", "Versions.props")))
        {
            throw new InvalidOperationException(
                $"'{location}' is neither a version, nor a folder with Microsoft.EntityFrameworkCore.dll, nor a checkout of EF Core.");
        }

        var target = Path.Combine(OutputRoot, "checkouts", Guid.NewGuid().ToString("N"));
        await BuildCheckoutAsync(location, target, options);
        return new Build(source, options.Packages, target, switches);
    }

    /// <summary>Builds a checkout and copies the assemblies of EF Core to a folder.</summary>
    public static async Task BuildCheckoutAsync(string checkout, string target, Options options)
    {
        if (Directory.Exists(target))
        {
            throw new InvalidOperationException($"'{target}' exists already.");
        }

        // One after the other, because they share projects.
        var assemblies = new Dictionary<string, string>();
        foreach (var name in (string[])["Sqlite.Core", "SqlServer", .. options.Also])
        {
            var project = "EFCore." + name;
            await BuildAsync(Path.Combine(checkout, "src", project, project + ".csproj"), checkout, "-c", "Release");
            foreach (var file in Directory.GetDirectories(Path.Combine(checkout, "artifacts", "bin", project, "Release"))
                         .SelectMany(f => Directory.GetFiles(f, "Microsoft.EntityFrameworkCore*.dll")))
            {
                assemblies[Path.GetFileName(file)] = file;
            }
        }

        Directory.CreateDirectory(target);
        foreach (var (name, file) in assemblies)
        {
            File.Copy(file, Path.Combine(target, name));
        }
    }

    internal static async Task BuildAsync(string project, string workingFolder, params string[] options)
    {
        var (exitCode, output) = await CommandLine.RunDotnetAsync(
            ["build", project, "-nologo", "-v", "q", "-nodeReuse:false", .. options], workingFolder);
        if (exitCode != 0)
        {
            var errors = output.Split('\n').Where(l => l.Contains("error")).Select(l => l.Trim()).Distinct().Take(8).ToList();
            throw new InvalidOperationException(
                $"Building {project} {string.Join(' ', options)} failed:\n{(errors.Count > 0 ? string.Join('\n', errors) : output)}");
        }
    }

    private static string FindRepoRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
        {
            if (Directory.Exists(Path.Combine(folder.FullName, "test", "EFCore.ReviewGate")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("Run the tool from its checkout: test/EFCore.ReviewGate wasn't found above " + AppContext.BaseDirectory);
    }
}
