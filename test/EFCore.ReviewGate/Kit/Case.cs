// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// This file is compiled into every program that the review gate runs. See README.md.

using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;

namespace Microsoft.EntityFrameworkCore.ReviewGate;

/// <summary>
///     Runs the cases of a program. Each case writes one line of JSON: its name, its outcome, and its value and expected value, or its error.
/// </summary>
public static class Case
{
    private static readonly JsonSerializerOptions Json = new()
    {
        // Tuples have fields.
        IncludeFields = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        ReferenceHandler = ReferenceHandler.IgnoreCycles
    };

    private static readonly string? OutputFile = Environment.GetEnvironmentVariable("REVIEW_GATE_OUTPUT");
    private static readonly HashSet<string>? Only = Read(Environment.GetEnvironmentVariable("REVIEW_GATE_ONLY"));
    private static readonly HashSet<string> Seen = [];

    // Cases that already have a result. After a crash, the program starts again and leaves them out.
    private static readonly HashSet<string> Done = OutputFile != null && File.Exists(OutputFile)
        ? File.ReadLines(OutputFile).Select(l => JsonDocument.Parse(l).RootElement.GetProperty("case").GetString()!).ToHashSet()
        : [];

    /// <summary>
    ///     A connection string for a database that belongs to this run and doesn't exist yet, or null if there is no SQL Server. It is dropped
    ///     after the run. For more databases, add to its name: they are dropped if their names start with it.
    /// </summary>
    public static string? SqlServer { get; } = Environment.GetEnvironmentVariable("REVIEW_GATE_SQLSERVER");

    /// <summary>Compares the value with what is expected. Both are compared as JSON, so 5 equals 5.0, and the order of rows counts.</summary>
    public static void Run(string name, object? expected, Func<object?> actual)
        => Execute(name, JsonSerializer.SerializeToElement(expected, Json), actual);

    /// <summary>For a case whose right value isn't known. When its value changes, somebody has to judge it.</summary>
    public static void Look(string name, Func<object?> actual)
        => Execute(name, null, actual);

    private static void Execute(string name, JsonElement? expected, Func<object?> actual)
    {
        if (!Seen.Add(name))
        {
            throw new InvalidOperationException($"There are two cases with the name '{name}'.");
        }

        if (Done.Contains(name)
            || Only?.Contains(name) == false)
        {
            return;
        }

        var line = new Dictionary<string, object?> { ["case"] = name };
        if (expected != null)
        {
            line["expected"] = expected;
        }

        // If the case takes the process down, the tool finds out here which one it was.
        var currentFile = OutputFile + ".current";
        if (OutputFile != null)
        {
            File.WriteAllText(currentFile, JsonSerializer.Serialize(line, Json));
        }

        try
        {
            var value = actual();
            if (value is Task task)
            {
                task.GetAwaiter().GetResult();
                value = task.GetType().GetProperty("Result")?.GetValue(task);
            }

            var json = JsonSerializer.SerializeToElement(value, Json);
            line["outcome"] = expected is not { } e ? "unjudged" : JsonElement.DeepEquals(json, e) ? "right" : "wrong";
            line["value"] = json;
        }
        catch (Exception exception) when (!IsLoadFailure(exception))
        {
            line["outcome"] = "throws";
            line["error"] = Describe(exception);
        }

        var text = JsonSerializer.Serialize(line, Json);
        Console.WriteLine(text);
        if (OutputFile != null)
        {
            File.AppendAllText(OutputFile, text + "\n");
            File.Delete(currentFile);
        }
    }

    // The program can't use this build at all, which says nothing about the case. The exception takes the program down, and the tool reports that.
    private static bool IsLoadFailure(Exception? exception)
    {
        for (; exception != null; exception = exception.InnerException)
        {
            if (exception is FileNotFoundException or FileLoadException or BadImageFormatException
                && exception.Message.Contains("Could not load file or assembly"))
            {
                File.Delete(OutputFile + ".current");
                return true;
            }
        }

        return false;
    }

    private static string Describe(Exception exception)
        => $"{exception.GetType().Name}: {exception.Message.Split('\n')[0].TrimEnd('\r')}"
            + (exception.InnerException is { } inner ? " ---> " + Describe(inner) : "");

    private static HashSet<string>? Read(string? names)
        => names == null ? null : JsonSerializer.Deserialize<HashSet<string>>(names);

    // A checkout that is based on a release tag of upstream builds EF Core against version 42.42.42.42 of Microsoft.Data.Sqlite.
    [ModuleInitializer]
    internal static void LoadAnyVersion()
        => AssemblyLoadContext.Default.Resolving += (context, name) =>
            Path.Combine(AppContext.BaseDirectory, name.Name + ".dll") is var path && File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;

    // The tool starts the program once more to drop its databases, because a program that crashed can't do that.
    [ModuleInitializer]
    internal static void DropDatabases()
    {
        if (Environment.GetEnvironmentVariable("REVIEW_GATE_DROP") == null)
        {
            return;
        }

        var builder = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("REVIEW_GATE_SQLSERVER"));
        var prefix = builder.InitialCatalog;
        builder.InitialCatalog = "master";
        using var connection = new SqlConnection(builder.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            DECLARE @sql nvarchar(max) = N'';
            SELECT @sql += N'ALTER DATABASE ' + QUOTENAME(name) + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE ' + QUOTENAME(name) + N';'
            FROM sys.databases WHERE LEFT(name, LEN(@prefix)) = @prefix;
            EXEC(@sql);
            """;
        command.Parameters.AddWithValue("@prefix", prefix);
        command.ExecuteNonQuery();
        Environment.Exit(0);
    }
}
