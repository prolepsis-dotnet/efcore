// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class ValueObjectTests
{
    // Entities that are loaded on their own must be written like those of the graph: nothing may differ.
    [Theory, InlineData(ModelKind.Plain), InlineData(ModelKind.Filtered)]
    public void Database_and_graph_hold_the_same_values(ModelKind kind)
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using (var db = new HelpDesk(kind, b => b.UseSqlite(connection)))
        {
            Data.Seed(db);
        }

        using var context = new HelpDesk(kind, b => b.UseSqlite(connection));
        var graph = Data.Graph(kind);

        Check(context.Tickets.AsNoTracking().ToList());
        Check(context.Assets.AsNoTracking().ToList());
        Check(context.Parties.AsNoTracking().ToList());
        Check(context.Payments.AsNoTracking().ToList());

        void Check<T>(List<T> loaded)
            where T : class
        {
            Assert.Equal(graph.All(typeof(T)).Count, loaded.Count);
            Assert.All(loaded, e => Assert.DoesNotContain("=", Executor.Format(e, graph)));
        }
    }

    [Fact]
    public void Values_have_the_awkward_cases()
    {
        var tickets = Data.Graph(ModelKind.Plain).Tickets;

        Assert.Contains(tickets, t => t.Billing == null);
        Assert.Contains(tickets, t => t.Billing != null && t.Billing.Equals(t.Address));
        Assert.Contains(tickets, t => t.Billing != null && !t.Billing.Equals(t.Address));
        Assert.Contains(tickets, t => t.Address.Geo == null);
        Assert.Contains(tickets, t => t.Caller == null);
        Assert.Contains(tickets, t => t.Caller is { Visit: null });
        Assert.Contains(tickets, t => t.Notes.Count == 0);
        Assert.Contains(tickets, t => t.Notes.Count > 1);
    }

    [Theory,
     InlineData("ComplexWhere", @"\.(Billing|Address|Draft|Profile)(\.\w+)? [!=]= p\d"), InlineData("ComplexEquality", @"\.Address == "),
     InlineData("ComplexProjection", @"new \{ A = .*, B = [\w.]+\.(Billing|Address)(\.Geo)? \}"),
     InlineData("OwnedWhere", @"\.Caller(\.Visit)? [!=]= null"), InlineData("OwnedProjection", @"AsNoTracking\(\)"),
     InlineData("OwnedCollection", @"\.Notes\.(Any|All|Count|Sum)\("), InlineData("OwnedSelectMany", @"SelectMany\([^,]*\.Offices"),
     InlineData("HierarchyValues", @"\.(Place|Home|Limit|Terms)\b")]
    public void Complex_and_owned_types_are_generated(string seed, string pattern)
    {
        var count = Generator.Generate(seed, 3000).Count(v => Regex.IsMatch(CSharpPrinter.Print(v.Body), pattern));

        Assert.True(count >= 2, $"{seed} {pattern}: {count}");
    }
}
