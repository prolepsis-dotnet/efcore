// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json;
using System.Text.RegularExpressions;

namespace Microsoft.EntityFrameworkCore.SaveCheck;

/// <summary>What the check found, without what differs from run to run. Two findings with the same signature count as one.</summary>
public sealed record Signature(string Test, int Check, string Kind, string EntityType, string Member)
{
    public override string ToString()
        => $"{Test}\n    check {Check}, {Kind}: {EntityType}{(Member == "" ? "" : "." + Member)}";
}

/// <summary>The files that the check wrote to one directory.</summary>
public sealed partial class Reports
{
    private Reports(string directory)
        => Directory = directory;

    public string Directory { get; }

    /// <summary>The findings, each with its first record.</summary>
    public Dictionary<Signature, JsonElement> Findings { get; } = [];

    /// <summary>The tests, or cases of a program, in which at least one save was checked.</summary>
    public HashSet<string> Tests { get; } = [];

    /// <summary>What went wrong in the check itself, so that a part of a save wasn't checked.</summary>
    public Dictionary<string, int> Errors { get; } = [];

    public Dictionary<string, int> SkipReasons { get; } = [];

    /// <summary>Why the check couldn't run at all, such as a version of EF Core that it doesn't know.</summary>
    public List<string> Broken { get; } = [];

    public int Checked { get; private set; }

    /// <summary>The builds of EF Core, each as its version and the hashes of its assemblies.</summary>
    public List<Dictionary<string, string>> Builds { get; } = [];

    /// <param name="directory">The directory that EF_SAVE_CHECK named.</param>
    /// <param name="build">When not null, only the processes that ran with this build: a version, or a folder with the assemblies.</param>
    public static Reports Read(string directory, string? build = null)
    {
        var reports = new Reports(directory);
        if (!System.IO.Directory.Exists(directory))
        {
            throw new InvalidOperationException($"There is no directory '{directory}'.");
        }

        reports.Broken.AddRange(System.IO.Directory.GetFiles(directory, "broken-*.txt").Select(f => File.ReadLines(f).First()));

        var isBuild = build == null ? _ => true : IsBuild(build);
        foreach (var buildFile in System.IO.Directory.GetFiles(directory, "build-*.jsonl"))
        {
            var hashes = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(buildFile))!;
            if (!isBuild(hashes))
            {
                continue;
            }

            if (!reports.Builds.Any(b => b.Count == hashes.Count && b.All(h => hashes.GetValueOrDefault(h.Key) == h.Value)))
            {
                reports.Builds.Add(hashes);
            }

            reports.ReadProcess(directory, Path.GetFileName(buildFile)["build-".Length..]);
        }

        return reports;
    }

    private void ReadProcess(string directory, string suffix)
    {
        foreach (var line in Lines("stats"))
        {
            var isChecked = line.GetProperty("checked").GetInt32();
            Checked += isChecked;
            if (isChecked > 0)
            {
                Tests.Add(Stable(line.GetProperty("test").GetString()!));
            }

            foreach (var reason in line.GetProperty("skipReasons").EnumerateObject())
            {
                SkipReasons[reason.Name] = SkipReasons.GetValueOrDefault(reason.Name) + reason.Value.GetInt32();
            }
        }

        foreach (var line in Lines("counts"))
        {
            var signature = line.GetProperty("signature").GetString()!;
            if (signature.StartsWith("error|", StringComparison.Ordinal))
            {
                Errors[signature["error|".Length..]] = Errors.GetValueOrDefault(signature["error|".Length..]) + line.GetProperty("count").GetInt32();
            }
        }

        foreach (var line in Lines("violations"))
        {
            Findings.TryAdd(
                new Signature(
                    Stable(line.GetProperty("test").GetString()!),
                    line.GetProperty("check").GetInt32(),
                    line.GetProperty("kind").GetString()!,
                    line.GetProperty("entityType").GetString()!,
                    Position().Replace(line.GetProperty("member").GetString()!, "[]")),
                line);
        }

        IEnumerable<JsonElement> Lines(string kind)
        {
            var file = Path.Combine(directory, $"{kind}-{suffix}");
            return File.Exists(file) ? File.ReadLines(file).Select(l => JsonDocument.Parse(l).RootElement) : [];
        }
    }

    private static Func<Dictionary<string, string>, bool> IsBuild(string build)
    {
        if (!System.IO.Directory.Exists(build))
        {
            return hashes => hashes["version"].Split('+')[0] == build;
        }

        var wanted = System.IO.Directory.GetFiles(build, "Microsoft.EntityFrameworkCore*.dll").ToDictionary(
            f => Path.GetFileName(f), f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))));
        return hashes => hashes.All(h => h.Key == "version" || wanted.GetValueOrDefault(h.Key) == h.Value);
    }

    // A test can have a new Guid in its name in every run.
    private static string Stable(string test)
        => Id().Replace(test, "<guid>");

    [GeneratedRegex(@"\[\d+\]")]
    private static partial Regex Position();

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex Id();
}
