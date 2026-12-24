// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Data.Sqlite;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class ModelTests
{
    [Theory, InlineData(ModelKind.Plain), InlineData(ModelKind.Filtered)]
    public void Database_and_graph_hold_the_same_data(ModelKind kind)
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using (var db = new HelpDesk(kind, b => b.UseSqlite(connection)))
        {
            Data.Seed(db);
        }

        using var context = new HelpDesk(kind, b => b.UseSqlite(connection));
        var actual = context.Tickets.AsNoTracking()
            .Include(t => t.Order!.Region).Include(t => t.Order!.Lines)
            .Include(t => t.Agent.Skills)
            .Include(t => t.Comments).ThenInclude(c => c.Author)
            .AsSplitQuery().ToList();

        Assert.Equal(Data.Graph(kind).Tickets.Select(Describe).Order(), actual.Select(Describe).Order());
    }

    [Fact]
    public void Data_has_the_awkward_cases()
    {
        var tickets = Data.Graph(ModelKind.Plain).Tickets;

        Assert.Contains(tickets, t => t.Order == null);
        Assert.Contains(tickets, t => t.Order is { Region: null });
        Assert.Contains(tickets, t => t.Comments.Count == 0);
        Assert.Contains(tickets, t => t.Score == null);
        Assert.Contains(tickets, t => t.Title == null);
        Assert.Contains(tickets.GroupBy(t => t.Channel), g => g.Count() == 1);
        Assert.True(tickets.Select(t => t.Priority).Distinct().Count() < tickets.Count);
    }

    [Fact]
    public void Filters_hide_something()
    {
        var plain = Data.Graph(ModelKind.Plain).Tickets;
        var filtered = Data.Graph(ModelKind.Filtered).Tickets;

        Assert.True(filtered.Count(t => t.Order == null) > plain.Count(t => t.Order == null));
        Assert.True(filtered.Sum(t => t.Comments.Count) < plain.Sum(t => t.Comments.Count));
        Assert.True(filtered.Sum(t => t.Order?.Lines.Count) < plain.Sum(t => t.Order?.Lines.Count));
    }

    private static string Describe(Ticket t)
        => $"{t.Id:00} {t.Channel} {t.Source} {t.IsOpen} {t.Priority} {t.Score} {t.Title}"
            + $" | {t.Order?.Id} {t.Order?.Status} {t.Order?.Total} {t.Order?.Discount} {t.Order?.Region?.Name}"
            + $" {string.Join(",", (t.Order?.Lines ?? []).Select(l => $"{l.Id}:{l.Quantity}").Order())}"
            + $" | {t.Agent.Name} {t.Agent.Level} {string.Join(",", t.Agent.Skills.Select(s => $"{s.Id}:{s.Rank}").Order())}"
            + $" | {string.Join(",", t.Comments.Select(c => $"{c.Id}:{c.Length}:{c.Author?.Name}").Order())}";
}
