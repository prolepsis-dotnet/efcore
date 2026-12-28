// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>Runs queries that show the bugs, so that the entries of known-issues.json are checked against what EF Core really does.</summary>
public class ShippedIssueTests
{
    private static readonly IReadOnlyList<(int Issue, Expression<Func<IQueryable<Ticket>, IQueryable>> Query)> Bugs =
    [
        (180, tickets => tickets.Union(Tables.All<Ticket>()).Select(t => new OptionalRow<int, Address>(t.Id, t.Billing!))),
        (203, tickets => tickets.Select(t => new Row<Ticket, int>(t, 1)).Distinct().Select(r => new Row<int, int>(r.A.Id, r.A.Labels.Count()))),
        (203, tickets => tickets.Select(t => new Row<Ticket, int>(t, 1)).Distinct().Select(r => r.A).Select(t => new Row<int?>((int?)t.Order!.Total))),
        (203, tickets => tickets.Select(t => new Row<Ticket, int>(t, 1)).Concat(Tables.All<Ticket>().Select(t => new Row<Ticket, int>(t, 1)))
            .Select(r => new Row<int?>((int?)r.A.Order!.Total))),
        (203, tickets => tickets.Select(t => new Row<Ticket, int>(t, 1)).Except(Tables.All<Ticket>().Select(t => new Row<Ticket, int>(t, 2)))
            .Select(r => new Row<int?>((int?)r.A.Order!.Total))),
        (203, tickets => tickets.Select(t => new Row<Ticket, int>(t, 1)).Intersect(Tables.All<Ticket>().Select(t => new Row<Ticket, int>(t, 1)))
            .Select(r => new Row<int?>((int?)r.A.Order!.Total))),
        (203, tickets => tickets.Select(t => new OptionalRow<int, Caller>(t.Id, t.Caller!)).Distinct()
            .Select(r => new OptionalRow<string?, Visit>(r.B!.Phone, r.B.Visit!))),
        (255, tickets => tickets.Concat(Tables.All<Ticket>())),
        (257, tickets => tickets.Where(t => (t.Asset as Device) != null)),
        (401, tickets => tickets.Where(t => t.Customer.GetType() == typeof(Party))),
        (401, tickets => tickets.Where(t => (t.Asset as Device) != null || t.Customer.GetType() == typeof(Party))),
        (406, tickets => tickets.Select(t => new Row<int, int?>(t.Id, (int?)t.Draft!.Marks[1])).Distinct().Select(r => new Row<int?, int>(r.B, r.A))),
        (407, tickets => Tables.All<Agent>().Concat(Tables.All<Agent>())),
        (408, tickets => tickets.Select(t => new Row<int, int>(t.Id, new[] { t.Priority }.Max()))),
        (409, tickets => tickets.Where(t => new[] { (int?)t.Contact!.Employer!.Employees ?? -1 }.Any(i => i > 0))),
        (411, tickets => tickets.Union(Tables.All<Ticket>()).Union(Tables.All<Ticket>())),
        (412, tickets => tickets.Select(t => new Row<Party, Ticket>(t.Customer, t))
            .Union(Tables.All<Ticket>().Select(t => new Row<Party, Ticket>(t.Customer, t)))),
        (412, tickets => tickets.Join(Tables.All<Licence>(), t => t.AssetId, l => (int?)l.Id, (t, l) => new Row<Ticket, Licence>(t, l))
            .Intersect(Tables.All<Ticket>().Join(Tables.All<Licence>(), t => t.AssetId, l => (int?)l.Id, (t, l) => new Row<Ticket, Licence>(t, l)))),
        (33539, tickets => tickets.Select(t => new OptionalRow<int, Caller>(t.Id, t.Caller!)).OrderBy(r => r.A).Take(2)
            .Union(Tables.All<Ticket>().Select(t => new OptionalRow<int, Caller>(t.Id, t.Caller!))))
    ];

    [Fact]
    public void Entries_match_what_ef_core_does()
    {
        using var database = new TestDatabase();
        var issues = KnownIssues.Load();

        Assert.Equal(
            Bugs.Select(b => $"{b.Issue}"),
            Bugs.Select(
                b =>
                {
                    var line = database.Run(b.Query);
                    return SingleBuild.IsFailure(line) && issues.FirstOrDefault(i => i.Matches(line, "sqlite", "Plain", worksOnEF10: null)) is { } issue
                        ? issue.Issue.Split('/')[^1]
                        : $"{b.Issue} isn't found: {line}";
                }));
    }
}
