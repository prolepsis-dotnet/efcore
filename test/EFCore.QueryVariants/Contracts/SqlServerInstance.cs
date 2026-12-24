// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Data.Common;
using System.Text.RegularExpressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public static class SqlServerInstance
{
    public const string Variable = "QUERY_VARIANTS_SQLSERVER";

    private static readonly string[] ServerKeys = ["Data Source", "Server", "Address", "Addr", "Network Address"];

    /// <summary>
    ///     Returns the connection string to use, or null for none. Other checkouts have their own instances on ports 14331 and 14332, and those
    ///     are refused.
    /// </summary>
    public static string? GetConnectionString(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var builder = new DbConnectionStringBuilder { ConnectionString = value };
        foreach (var key in ServerKeys)
        {
            if (builder.TryGetValue(key, out var server)
                && Regex.Match(server.ToString()!, @"[,:]\s*(1433[12])\s*$") is { Success: true } match)
            {
                throw new InvalidOperationException(
                    $"{Variable} points at port {match.Groups[1].Value}, which belongs to another checkout. Use another SQL Server instance.");
            }
        }

        return value;
    }
}
