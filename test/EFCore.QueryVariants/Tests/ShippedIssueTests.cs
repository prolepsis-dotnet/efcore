// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Data.Common;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>Runs queries that show the bugs, so that the entries of known-issues.json are checked against what EF Core really does.</summary>
public class ShippedIssueTests
{
    private static readonly IReadOnlyList<(int Issue, Expression<Func<IQueryable<Ticket>, IQueryable>> Query)> Bugs =
    [
        (180, tickets => tickets.Union(Tables.All<Ticket>()).Select(t => new OptionalRow<int, Address>(t.Id, t.Billing!))),
        (180, tickets => tickets.Union(Tables.All<Ticket>()).OrderBy(t => t.Priority).Select(t => new OptionalRow<int, Geo>(t.Id, t.Billing!.Geo!))),
        (180, tickets => Tables.All<Asset>().Union(Tables.All<Asset>()).Select(a => new OptionalRow<int, Geo>(a.Id, a.Place!))),
        (180, tickets => Tables.All<Person>().Union(Tables.All<Person>()).Select(p => new OptionalRow<int, Address>(p.Id, p.Home!))),
        (203, tickets => tickets.Select(t => new Row<Ticket, int>(t, 1)).Distinct().Select(r => new Row<int, int>(r.A.Id, r.A.Labels.Count()))),
        (203, tickets => tickets.Select(t => new Row<Ticket, int>(t, 1)).Distinct().Select(r => r.A).Select(t => new Row<int?>((int?)t.Order!.Total))),
        (203, tickets => tickets.Select(t => new Row<Ticket, int>(t, 1)).Concat(Tables.All<Ticket>().Select(t => new Row<Ticket, int>(t, 1)))
            .Select(r => new Row<int?>((int?)r.A.Order!.Total))),
        (203, tickets => tickets.Select(t => new Row<Ticket, int>(t, 1)).Except(Tables.All<Ticket>().Select(t => new Row<Ticket, int>(t, 2)))
            .Select(r => new Row<int?>((int?)r.A.Order!.Total))),
        (203, tickets => tickets.Select(t => new Row<Ticket, int>(t, 1)).Intersect(Tables.All<Ticket>().Select(t => new Row<Ticket, int>(t, 1)))
            .Select(r => new Row<int?>((int?)r.A.Order!.Total))),
        (203, tickets => tickets.Select(t => new Row<Ticket, int>(t, 1)).Distinct().Select(r => new Row<int, Agent>(r.A.Id, r.A.Agent))),
        (203, tickets => tickets.Select(t => new Row<Ticket, int>(t, 1)).Distinct().Select(r => new Row<int, bool>(r.A.Id, r.A.Order == null))),
        (203, tickets => tickets.Select(t => new Row<Ticket, int>(t, 1)).Distinct().Select(r => new Row<int, List<Comment>>(r.A.Id, r.A.Comments.ToList()))),
        (203, tickets => tickets.Select(t => new Row<Ticket, int>(t, 1)).Distinct()
            .Select(r => new Row<int, int>(r.A.Id, r.A.Labels.Any() ? r.A.Priority : 2))),
        (203, tickets => tickets.Select(t => new OptionalRow<int, Caller>(t.Id, t.Caller!)).Distinct()
            .Select(r => new OptionalRow<string?, Visit>(r.B!.Phone, r.B.Visit!))),
        (255, tickets => tickets.Concat(Tables.All<Ticket>())),
        (255, tickets => tickets.Concat(Tables.All<Ticket>().Where(t => t.Id < 5)).OrderBy(t => t.Id)),
        (255, tickets => tickets.Concat(Tables.All<Ticket>().Where(t => t.Id < 5)).Include(t => t.Comments).AsSplitQuery()),
        // The second example of the issue: no ticket is there twice until the join.
        (255, tickets => tickets.Where(t => t.Id < 3).Concat(Tables.All<Ticket>().Where(t => t.Id > 5))
            .SelectMany(t => t.Labels, (t, l) => new Row<Ticket, Label>(t, l))
            .Select(r => new Row<Label, Ticket, List<Comment>>(r.B, r.A, r.A.Comments.ToList()))),
        (257, tickets => tickets.Where(t => (t.Asset as Device) != null)),
        // With "is", the result is still wrong, because of 255.
        (257, tickets => tickets.Where(t => (t.Customer as Company) == null).Concat(Tables.All<Ticket>().Where(t => (t.Customer as Company) == null))),
        (401, tickets => tickets.Where(t => t.Customer.GetType() == typeof(Party))),
        (401, tickets => tickets.Where(t => (t.Asset as Device) != null || t.Customer.GetType() == typeof(Party))),
        (406, tickets => tickets.Select(t => new Row<int, int?>(t.Id, (int?)t.Draft!.Marks[1])).Distinct().Select(r => new Row<int?, int>(r.B, r.A))),
        (407, tickets => Tables.All<Agent>().Concat(Tables.All<Agent>())),
        (407, tickets => tickets.Select(t => t.Agent).Union(Tables.All<Agent>())),
        (407, tickets => tickets.Select(t => new Row<int, Agent>(t.Id, t.Agent)).Select(r => new Row<Agent>(r.B))
            .Union(Tables.All<Agent>().Select(a => new Row<Agent>(a)))),
        (407, tickets => tickets.Join(Tables.All<Agent>(), t => t.AgentId, a => a.Id, (t, a) => new Row<Ticket, Agent>(t, a))
            .Join(Tables.All<Order>(), r => r.A.Id, o => o.Id, (r, o) => new Row<Row<Ticket, Agent>, Order>(r, o))
            .Except(tickets.Join(Tables.All<Agent>(), t => t.AgentId, a => a.Id, (t, a) => new Row<Ticket, Agent>(t, a))
                .Join(Tables.All<Order>(), r => r.A.Id, o => o.Id, (r, o) => new Row<Row<Ticket, Agent>, Order>(r, o)))),
        (408, tickets => tickets.Select(t => new Row<int, int>(t.Id, new[] { t.Priority }.Max()))),
        (408, tickets => tickets.Select(t => new Row<int, Address>(new[] { t.Priority }.Max(), t.Address))),
        (408, tickets => tickets.Select(t => new Row<int, Profile>(new[] { t.Priority }.Max(), t.Profile))),
        (408, tickets => tickets.Select(t => new Row<int, Ticket>(new[] { t.Priority }.Max(), t))),
        (408, tickets => tickets.Select(t => new Row<int, int>(t.Id, new[] { t.Comments.Count(c => new[] { 1, 2 }.Contains(c.Length)) }.Max()))),
        // It has no rows, so the aggregate gives a null.
        (408, tickets => tickets.Where(t => t.Id > 500).Select(t => new Row<int>(new[] { t.Priority }.Max()))),
        // The aggregate is in a subquery: in the row, after WHERE and after FROM. And there is one in each half of a query.
        (408, tickets => tickets.Select(
            t => new Row<int, int>(t.Id, t.Comments.OrderBy(c => c.Id).Select(c => new[] { c.Length }.Max()).FirstOrDefault()))),
        (408, tickets => tickets.Where(t => t.Comments.Select(c => new[] { c.Length }.Max()).Contains(3))),
        (408, tickets => tickets.Select(t => new Row<int, int>(new[] { t.Priority }.Max(), t.Id)).Distinct()
            .Join(Tables.All<Comment>(), r => r.B, c => c.TicketId, (r, c) => new Row<Row<int, int>, Comment>(r, c))),
        (408, tickets => tickets.Select(t => new Row<int, int>(new[] { t.Priority }.Max(), t.Id))
            .Concat(Tables.All<Ticket>().Select(t => new Row<int, int>(new[] { t.Priority }.Max(), t.Id)))),
        (408, tickets => tickets.OrderBy(t => new[] { t.Id }.Max()).Select(t => new Row<int, Address>(t.Id, t.Address))),
        (408, tickets => tickets.Select(t => new Row<int, int>(t.Id, t.Comments.Count(c => new[] { c.Length }.Max() > 1)))),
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

    // A build that has the bug, and another one that loses rows.
    [Theory, InlineData(0), InlineData(3)]
    public void Entries_dont_match_when_rows_are_lost_too(int rows)
    {
        using var database = new TestDatabase();
        using var other = new TestDatabase(interceptor: new RowLoser(rows));
        // An entry can't always say how the result is wrong.
        var issues = KnownIssues.Load().Where(i => (i.Results, i.Difference, i.MergedRows, i.RightWithIs) != (null, null, null, null)).ToList();

        Assert.All(
            Bugs,
            b =>
            {
                var line = other.Run(b.Query);
                if (line.Outcome == Outcome.Wrong && line.Result != database.Run(b.Query).Result)
                {
                    Assert.Null(issues.FirstOrDefault(i => i.Matches(line, "sqlite", "Plain", worksOnEF10: null))?.Issue);
                }
            });
    }

    /// <summary>Stands for a build of EF Core that returns only the first rows.</summary>
    private sealed class RowLoser(int rows) : DbCommandInterceptor
    {
        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            command.CommandText = $"SELECT * FROM ({command.CommandText.TrimEnd(';')}) LIMIT {rows}";
            return result;
        }
    }
}
