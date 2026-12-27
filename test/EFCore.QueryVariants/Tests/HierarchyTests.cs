// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class HierarchyTests
{
    [Theory, InlineData(ModelKind.Plain), InlineData(ModelKind.Filtered)]
    public void Database_and_graph_hold_the_same_hierarchies(ModelKind kind)
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using (var db = new HelpDesk(kind, b => b.UseSqlite(connection)))
        {
            Data.Seed(db);
        }

        using var context = new HelpDesk(kind, b => b.UseSqlite(connection));
        var graph = Data.Graph(kind);

        Assert.Equal(
            graph.All<Asset>().Select(Describe).Order(), context.Assets.AsNoTracking().ToList().Select(Describe).Order());
        Assert.Equal(
            graph.All<Party>().Select(Describe).Order(), context.Parties.AsNoTracking().ToList().Select(Describe).Order());
        Assert.Equal(
            graph.All<Payment>().Select(Describe).Order(), context.Payments.AsNoTracking().ToList().Select(Describe).Order());
        Assert.Equal(
            graph.Tickets.Select(t => $"{t.Id} {t.Asset?.Id} {t.Loaner?.Id} {t.Customer.Id} {t.Contact?.Id} {t.Payments.Count}").Order(),
            context.Tickets.AsNoTracking().Include(t => t.Asset).Include(t => t.Loaner).Include(t => t.Customer).Include(t => t.Contact)
                .Include(t => t.Payments).AsSplitQuery().ToList()
                .Select(t => $"{t.Id} {t.Asset?.Id} {t.Loaner?.Id} {t.Customer.Id} {t.Contact?.Id} {t.Payments.Count}").Order());

        static string Describe(object entity)
            => entity.GetType().Name + " " + string.Join(
                ", ", entity.GetType().GetProperties().Where(p => Expressions.IsScalar(p.PropertyType)).Select(p => $"{p.Name}={p.GetValue(entity)}"));
    }

    [Theory,
     InlineData("TphCast", @" is Laptop\b"), InlineData("TphCast", @" as (Device|Laptop|Licence)\b"),
     InlineData("TphCast", @"\((Device|Laptop|Licence)\)t\d+\.Asset\)"), InlineData("TptNavigation", @"GetType\(\) [!=]= typeof\((Person|Company)\)"),
     InlineData("TpcCollection", @"OfType<(Card|Transfer)>\(\)"), InlineData("TphTable", @"OfType<Laptop>\(\)"),
     InlineData("JoinDerived", @"db\.(Companies|Laptops|Transfers|People)\b"),
     InlineData("TptNavigation", @"new \{ A = .*, B = .*\.(Asset|Loaner|Contact|Customer) \}")]
    public void Hierarchies_are_generated(string seed, string pattern)
    {
        var count = Generator.Generate(seed, 3000).Count(v => Regex.IsMatch(CSharpPrinter.Print(v.Body), pattern));

        Assert.True(count >= 3, $"{seed} {pattern}: {count}");
    }
}
