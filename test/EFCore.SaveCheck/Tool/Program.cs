// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json;
using Microsoft.EntityFrameworkCore.SaveCheck;

const string usage = """
    Reads what the check after save wrote.

    <after>                      The directory that EF_SAVE_CHECK named. Prints everything in it.
    --before <directory>         Prints only what is not in this one: what the change caused. Can be the same directory, with the next option.
    --builds <before> <after>    The two builds, when one directory has the reports of both. Each is a published version
                                 or a folder with the assemblies.
    --all                        Prints every finding, not only the first 40.

    Exit code: 0 nothing (new) found, 1 something found, 2 the check didn't run or didn't work.
    """;

string? after = null, before = null, beforeBuild = null, afterBuild = null;
var limit = 40;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--before" when i + 1 < args.Length:
            before = args[++i];
            break;
        case "--builds" when i + 2 < args.Length:
            (beforeBuild, afterBuild) = (args[++i], args[++i]);
            break;
        case "--all":
            limit = int.MaxValue;
            break;
        case var arg when after == null && !arg.StartsWith('-'):
            after = arg;
            break;
        default:
            Console.Error.WriteLine(usage);
            return 2;
    }
}

if (after == null)
{
    Console.Error.WriteLine(usage);
    return 2;
}

try
{
    if (beforeBuild != null)
    {
        before ??= after;
    }

    var now = Reports.Read(after, afterBuild);
    var old = before == null ? null : Reports.Read(before, beforeBuild);
    var works = Describe("after", now) & (old == null || Describe("before", old));

    var found = now.Findings.Where(f => old == null || !old.Findings.ContainsKey(f.Key)).OrderBy(f => f.Key.Test, StringComparer.Ordinal)
        .ThenBy(f => f.Key.Check).ToList();
    if (old == null)
    {
        Print("Findings", found);
    }
    else
    {
        Print("New: the test or case was checked before, without this finding", found.Where(f => old.Tests.Contains(f.Key.Test)).ToList());
        Print("In a test or case that wasn't checked before", found.Where(f => !old.Tests.Contains(f.Key.Test)).ToList());
        Print(
            "Gone",
            old.Findings.Where(f => now.Tests.Contains(f.Key.Test) && !now.Findings.ContainsKey(f.Key))
                .OrderBy(f => f.Key.Test, StringComparer.Ordinal).ToList());
        var missing = old.Tests.Except(now.Tests).Order(StringComparer.Ordinal).ToList();
        if (missing.Count > 0)
        {
            Console.WriteLine($"\nChecked before and not now: {missing.Count}, such as {missing[0]}");
        }

        var errors = now.Errors.Where(e => !old.Errors.ContainsKey(e.Key)).ToList();
        if (errors.Count > 0)
        {
            Console.WriteLine($"\nNew errors in the check itself. A query that fails can be the change's fault: {errors.Count}");
            errors.ForEach(e => Console.WriteLine($"  {e.Value} x {e.Key}"));
        }
    }

    return !works ? 2 : found.Count > 0 ? 1 : 0;
}
catch (InvalidOperationException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 2;
}

bool Describe(string name, Reports reports)
{
    Console.WriteLine(
        $"{name}: {reports.Checked} saves checked in {reports.Tests.Count} tests or cases, {reports.Findings.Count} findings, "
        + $"{reports.SkipReasons.Values.Sum()} saves skipped, {reports.Errors.Values.Sum()} errors in the check itself");
    foreach (var (reason, count) in reports.SkipReasons)
    {
        Console.WriteLine($"  skipped {count}: {reason}");
    }

    foreach (var (error, count) in reports.Errors.OrderByDescending(e => e.Value).Take(limit == int.MaxValue ? limit : 5))
    {
        Console.WriteLine($"  error {count} x {error}");
    }

    foreach (var broken in reports.Broken.Distinct())
    {
        Console.WriteLine($"  THE CHECK DOESN'T WORK WITH THIS BUILD: {broken}");
    }

    if (reports.Builds.Count > 1)
    {
        Console.WriteLine($"  THE REPORTS ARE OF {reports.Builds.Count} BUILDS. Use --builds, or a new directory for each run.");
        return false;
    }

    if (reports.Checked == 0)
    {
        Console.WriteLine("  NOTHING WAS CHECKED. Were both variables set, and did the run save anything?");
        return false;
    }

    return reports.Broken.Count == 0;
}

void Print(string title, List<KeyValuePair<Signature, JsonElement>> findings)
{
    Console.WriteLine($"\n{title}: {findings.Count}");
    foreach (var (signature, record) in findings.Take(limit))
    {
        Console.WriteLine($"  {signature}\n    tracked {record.GetProperty("tracked")}, found {record.GetProperty("database")}, key {record.GetProperty("key")}");
    }

    if (findings.Count > limit)
    {
        Console.WriteLine($"  and {findings.Count - limit} more, see --all");
    }
}
