// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Data.Common;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class OrderingTests
{
    // Every query here asks for an order, so a build that sorts the other way must be found.
    private static readonly Dictionary<string, Expression<Func<IQueryable<Ticket>, IQueryable>>> Ordered = new()
    {
        ["last"] = tickets => tickets.OrderBy(t => t.Id),
        ["split"] = tickets => tickets.OrderBy(t => t.Id).AsSplitQuery(),
        ["include"] = tickets => tickets.OrderBy(t => t.Id).Include(t => t.Order),
        ["then include"] = tickets => tickets.OrderBy(t => t.Id).Include(t => t.Order).ThenInclude(o => o!.Region).AsSplitQuery(),
        ["page"] = tickets => tickets.OrderBy(t => t.Id).Include(t => t.Order).Skip(0),
        ["select"] = tickets => tickets.OrderBy(t => t.Id).Select(t => new Row<string?>(t.Title)),
        ["where"] = tickets => tickets.OrderBy(t => t.Id).Where(t => t.Id > 3).Select(t => new Row<int>(t.Id)).Where(r => r.A < 9),
        ["derived"] = tickets => Tables.All<Asset>().OrderBy(a => a.Id).OfType<Device>(),
        ["then by"] = tickets => tickets.OrderBy(t => t.IsOpen).ThenBy(t => t.Id).Select(t => new Row<int>(t.Priority)),
        ["group"] = tickets => tickets.GroupBy(t => t.Priority).OrderBy(g => g.Key).Select(g => new Row<int?>(g.Max(t => (int?)t.Id))),
        ["list"] = tickets => tickets.Select(t => new Row<int, List<Comment>>(t.Id, t.Comments.OrderBy(c => c.Id).ToList())),
        ["list without a row"] = tickets => tickets.Select(t => t.Comments.OrderBy(c => c.Id).ToList()),
        ["list that is projected again"] = tickets => tickets
            .Select(t => new Row<int, List<Comment>>(t.Id, t.Comments.OrderBy(c => c.Id).Where(c => c.Length > 0).ToList()))
            .Select(r => new Row<List<Comment>, int>(r.B, r.A)),
        ["array"] = tickets => tickets.Select(t => new Row<int, Comment[]>(t.Id, t.Comments.OrderBy(c => c.Id).ToArray())),
        ["list in a row in a row"] = tickets => tickets.Select(
            t => new Row<int, Row<int, List<Comment>>>(t.Id, new Row<int, List<Comment>>(t.Priority, t.Comments.OrderBy(c => c.Id).ToList()))),
        ["list that is taken out of a row in a row"] = tickets => tickets
            .Select(t => new Row<int, Row<int, List<Comment>>>(t.Id, new Row<int, List<Comment>>(t.Priority, t.Comments.OrderBy(c => c.Id).ToList())))
            .Select(r => new Row<List<Comment>, int>(r.B.B, r.A)),
        ["list of values"] = tickets => tickets.Select(t => new Row<int, List<int>>(t.Id, t.Comments.OrderBy(c => c.Id).Select(c => c.Id).ToList()))
    };

    public static TheoryData<string> Names
        => [.. Ordered.Keys];

    [Theory, MemberData(nameof(Names))]
    public void Wrong_order_is_found(string name)
    {
        using var right = new TestDatabase();
        using var wrong = new TestDatabase(interceptor: new OrderReverser());

        var line = right.Run(Ordered[name]);
        Assert.Equal((Outcome.Ok, null), (line.Outcome, line.Error));
        line = wrong.Run(Ordered[name]);
        Assert.Equal((Outcome.Wrong, null), (line.Outcome, line.Error));
    }

    // Ticket 4 has no title, so its length can't be read in memory. These queries don't read it.
    private static readonly Dictionary<string, Expression<Func<IQueryable<Ticket>, IQueryable>>> NotReached = new()
    {
        ["select"] = tickets => tickets.OrderBy(t => t.Id).Select(t => new Row<int, int>(t.Id, t.Title!.Length)).Take(3),
        ["where"] = tickets => tickets.OrderBy(t => t.Id).Where(t => t.Title!.Length > 0).Take(3),
        ["where after select"] = tickets => tickets.OrderBy(t => t.Id).Select(t => new Row<int, int>(t.Id, t.Title!.Length)).Where(r => r.B > 0)
            .Take(3),
        ["skip"] = tickets => tickets.OrderByDescending(t => t.Id == 4).ThenBy(t => t.Id).Select(t => new Row<int, int>(t.Id, t.Title!.Length))
            .Skip(1).Take(3),
        ["two pages"] = tickets => tickets.OrderBy(t => t.Id).Where(t => t.Title!.Length > 0).Select(t => new Row<int>(t.Id)).Take(3).Skip(1)
    };

    public static TheoryData<string> NotReachedNames
        => [.. NotReached.Keys];

    [Theory, MemberData(nameof(NotReachedNames))]
    public void Row_that_the_result_doesnt_need_can_fail_in_memory(string name)
    {
        using var right = new TestDatabase();
        using var wrong = new TestDatabase(interceptor: new OrderReverser());

        var line = right.Run(NotReached[name]);
        Assert.Equal((Outcome.Ok, null), (line.Outcome, line.Error));
        // The other rows come first, and one of them can have no title.
        Assert.True(SingleBuild.IsFailure(wrong.Run(NotReached[name])));
    }

    // Nothing says which of these rows comes first.
    [Fact]
    public void Order_that_the_query_doesnt_ask_for_is_not_judged()
    {
        using var database = new TestDatabase(interceptor: new OrderReverser());

        Assert.All(
            (Expression<Func<IQueryable<Ticket>, IQueryable>>[])
            [
                tickets => tickets.OrderBy(t => t.Id).Distinct(),
                tickets => tickets.Select(t => new Row<int, List<Comment>>(t.Id, t.Comments.ToList())),
                tickets => tickets.Include(t => t.Comments),
                tickets => tickets.OrderBy(t => t.Id).Select(t => new Row<int, List<Comment>>(t.Id, t.Comments.OrderBy(c => c.Id).ToList()))
                    .Select(r => new Row<int>(r.A)).Distinct()
            ],
            query => Assert.Equal(Outcome.Ok, database.Run(query).Outcome));
    }

    [Fact]
    public void Wrong_order_is_wrong()
        => Assert.Equal(Outcome.Wrong, Executor.Compare(["b", "a"], ["a", "b"], ["1", "2"]));

    [Fact]
    public void Ties_may_come_in_any_order()
        => Assert.Equal(Outcome.Ok, Executor.Compare(["b", "a", "c"], ["a", "b", "c"], ["1", "1", "2"]));

    [Fact]
    public void Row_of_another_tie_is_wrong()
        => Assert.Equal(Outcome.Wrong, Executor.Compare(["a", "c", "b"], ["a", "b", "c"], ["1", "1", "2"]));

    [Fact]
    public void Without_an_ordering_any_order_is_ok()
        => Assert.Equal(Outcome.Ok, Executor.Compare(["b", "a"], ["a", "b"], null));

    [Fact]
    public void Duplicates_count()
        => Assert.Equal(Outcome.Wrong, Executor.Compare(["a", "a", "b"], ["a", "b", "b"], null));

    [Fact]
    public void Missing_row_is_wrong()
        => Assert.Equal(Outcome.Wrong, Executor.Compare(["a"], ["a", "b"], ["1", "2"]));

    /// <summary>Stands for a build of EF Core that sorts in the wrong direction.</summary>
    private sealed class OrderReverser : DbCommandInterceptor
    {
        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            command.CommandText = Regex.Replace(
                command.CommandText, "(?<=ORDER BY )[^\\r\\n]+",
                m => string.Join(", ", m.Value.Split(", ").Select(k => k.EndsWith(" DESC", StringComparison.Ordinal) ? k[..^5] : k + " DESC")));
            return result;
        }
    }
}
