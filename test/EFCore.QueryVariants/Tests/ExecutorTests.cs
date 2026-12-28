// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;
using Microsoft.Data.Sqlite;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public sealed class ExecutorTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public ExecutorTests()
        => _connection.Open();

    public void Dispose()
        => _connection.Dispose();

    [Fact]
    public void Query_that_needs_apply_is_not_translated_on_sqlite()
    {
        var line = Run(
            ModelKind.Plain,
            tickets => tickets.SelectMany(t => t.Comments.OrderBy(c => c.Id).Take(1).Select(c => c.Length + t.Id), (t, i) => new Row<int, int>(t.Id, i)));

        Assert.Contains("SQL APPLY", line.Error);
        Assert.Equal(Outcome.NotTranslated, line.Outcome);
    }

    [Fact]
    public void Seeds_are_ok_on_11_0_1_except_the_known_bugs()
    {
        var executor = CreateExecutor(ModelKind.Plain);

        Assert.All(
            Seeds.All,
            seed => Assert.Equal(
                seed.Key switch
                {
                    "Issue40074" => Outcome.NotTranslated,
                    // Its issue is only partly fixed. There is still an error when the collection is empty.
                    "DefaultIfEmptyValues" => Outcome.Throws,
                    // Fixed after 11.0.1.
                    "GroupByDistinctJoinedEntity" or "SumOverOuterColumn" or "GroupBySumOverOuterColumn" => Outcome.Wrong,
                    "SumOverOuterGroup" => Outcome.SqlError,
                    "JsonComplexCollection" => Outcome.NotTranslated,
                    _ => Outcome.Ok
                },
                executor.Run(new Variant(seed.Key, [], seed.Value.Body, seed.Value.Parameters[0])).Outcome));
    }

    [Fact]
    public void Wrong_rows_are_wrong()
    {
        // Our issue 73.
        var line = Run(ModelKind.Plain, tickets => tickets.Where(t => t.Channel == Channel.Web && t.Channel.Equals(Channel.Web)));

        Assert.Equal(Outcome.Wrong, line.Outcome);
        Assert.Equal("", line.Result);
        Assert.StartsWith("Ticket#1 Ticket#11", line.Expected);
        Assert.Contains("WHERE 0", line.Sql);
        Assert.Null(line.Error);
    }

    [Fact]
    public void Filters_are_expected()
        => Assert.Equal(
            Outcome.Ok, Run(ModelKind.Filtered, tickets => tickets.Where(t => t.Order == null && t.Comments.Any())).Outcome);

    [Fact]
    public void Database_error_is_an_sql_error()
    {
        var line = Run(ModelKind.Plain, tickets => tickets.Select(t => new Row<int>(t.Id)), dropTables: true);

        Assert.Equal(Outcome.SqlError, line.Outcome);
        Assert.Contains("no such table", line.Error);
    }

    [Fact]
    public void Query_that_fails_in_memory_runs_unchecked()
    {
        // Title can be null.
        var line = Run(ModelKind.Plain, tickets => tickets.Where(t => t.Title!.Length > 0));

        Assert.Equal(Outcome.Unchecked, line.Outcome);
        Assert.Contains("Ticket#", line.Result);
    }

    [Fact]
    public void Query_that_fails_in_memory_and_in_ef_core_shows_the_failure()
    {
        var line = Run(ModelKind.Plain, tickets => tickets.Where(t => t.Title!.Length > 0), dropTables: true);

        Assert.Equal(Outcome.SqlError, line.Outcome);
        Assert.Contains("no such table", line.Error);
    }

    [Fact]
    public void Required_filtered_navigation_is_unchecked()
    {
        var line = Run(ModelKind.RequiredFiltered, tickets => tickets.Where(t => t.Agent.Level < 3));

        Assert.Equal(Outcome.Unchecked, line.Outcome);
        Assert.Contains("Ticket#", line.Result);
    }

    [Fact]
    public void Required_filtered_model_is_checked_when_the_navigation_is_not_used()
        => Assert.Equal(Outcome.Ok, Run(ModelKind.RequiredFiltered, tickets => tickets.Where(t => t.Priority > 1)).Outcome);

    [Fact]
    public void Groups_can_be_the_result()
    {
        var line = Run(ModelKind.Plain, tickets => tickets.Where(t => t.Id < 4).GroupBy(t => t.IsOpen));

        Assert.Equal((Outcome.Ok, null), (line.Outcome, line.Error));
        Assert.Matches(@"^(\w+: \[(Ticket#\d ?)+\] ?)+$", line.Result);
    }

    [Fact]
    public void Ordering_by_a_navigation_is_checked()
        => Assert.Equal(Outcome.Ok, Run(ModelKind.Plain, tickets => tickets.OrderBy(t => t.Order!.Total).ThenByDescending(t => t.Id)).Outcome);

    [Theory, InlineData("LeftJoinOrders"), InlineData("GroupJoinComments"), InlineData("SelectManyDefaultIfEmpty")]
    public void Optional_side_without_a_match(string seed)
    {
        // The seed's join, followed by values of the side that can be missing.
        var chain = QueryChain.Parse(Seeds.All[seed].Body);
        var row = Expression.Parameter(chain.ElementTypes[1], "r");
        var side = Expression.Property(row, "B");
        var id = Expression.Property(side, "Id");
        var selector = Seeds.NewRow(
        [
            Expression.Property(Expression.Property(row, "A"), "Id"), Expression.Convert(id, typeof(int?)),
            Expression.Equal(side, Expression.Constant(null, side.Type)), Expression.NotEqual(id, Expression.Constant(3))
        ]);
        chain = chain.Without(1)!.Add(new Step("Select", [Expression.Lambda(selector, row)]))!;

        var line = CreateExecutor(ModelKind.Plain).Run(new Variant("id", [], chain.ToExpression(), chain.Root));

        Assert.Equal((Outcome.Ok, null), (line.Outcome, line.Error));
        Assert.Contains("{4, null, True, True}", line.Result);
    }

    [Fact]
    public void Default_of_a_value_is_zero_and_of_a_nullable_value_null()
    {
        using var database = new TestDatabase();
        var values = database.Run(
            tickets => tickets.SelectMany(t => t.Comments.Select(c => c.Length).DefaultIfEmpty(), (t, i) => new Row<Ticket, int>(t, i)));
        var nullable = database.Run(
            tickets => tickets.SelectMany(t => t.Comments.Select(c => c.AuthorId).DefaultIfEmpty(), (t, i) => new Row<Ticket, int?>(t, i)));

        Assert.Equal((Outcome.Ok, null), (values.Outcome, values.Error));
        Assert.Contains("{Ticket#4, 0}", values.Result);
        Assert.Equal((Outcome.Ok, null), (nullable.Outcome, nullable.Error));
        Assert.Contains("{Ticket#4, null}", nullable.Result);
    }

    [Fact]
    public void Rows_with_entities_are_ordered_by_their_navigations()
    {
        var line = Run(
            ModelKind.Plain,
            tickets => tickets.SelectMany(t => t.Comments, (t, c) => new Row<Ticket, Comment>(t, c)).OrderBy(r => r.B.Author!.Level)
                .ThenBy(r => r.A.Agent.Name));

        Assert.Equal((Outcome.Ok, null), (line.Outcome, line.Error));
    }

    [Fact]
    public void Older_versions_get_the_long_form_of_a_left_join()
    {
        var seed = Seeds.All["LeftJoinOrders"];
        var graph = Data.Graph(ModelKind.Plain);

        var replaced = Executor.ReplaceLeftJoins(seed.Body);

        Assert.Matches(@"^db\.Tickets\.GroupJoin\(.*\)\.SelectMany\(.*DefaultIfEmpty\(\)", CSharpPrinter.Print(replaced));
        Assert.Equal(InMemory.Run(seed.Body, seed.Parameters[0], graph), InMemory.Run(replaced, seed.Parameters[0], graph));
    }

    [Fact]
    public void Joined_agents_are_checked_when_the_model_hides_some()
        => Assert.Equal(
            Outcome.Ok,
            Run(
                ModelKind.RequiredFiltered,
                tickets => tickets.Join(Tables.All<Agent>(), t => t.Priority, a => a.Level, (t, a) => new Row<Ticket, Agent>(t, a))
                    .Where(r => r.B.Name != "ann")).Outcome);

    // Nothing in memory says whether the exception is right, but it must stay one: compared with another build, it can be new.
    [Fact]
    public void Missing_value_behind_a_hidden_row_is_an_exception()
    {
        Expression<Func<IQueryable<Ticket>, IQueryable>> query = tickets
            => tickets.SelectMany(
                    t => t.Comments.Where(c => c.TicketId > 500).OrderBy(c => c.Id).Take(1).Select(c => c.Length).DefaultIfEmpty(),
                    (t, i) => new Row<Ticket, int>(t, i))
                .Select(r => new Row<int, Agent>(r.B, r.A.Agent));

        using var filtered = new TestDatabase(ModelKind.RequiredFiltered);
        using var plain = new TestDatabase();

        var line = filtered.Run(query);
        Assert.Equal((Outcome.Throws, true), (line.Outcome, line.ReadsHiddenRows));
        Assert.True(ErrorText.IsMissingValue(line.Error));
        Assert.False(SingleBuild.IsFailure(line));

        // Without the filter, nothing excuses it.
        line = plain.Run(query);
        Assert.Equal((Outcome.Throws, false), (line.Outcome, line.ReadsHiddenRows));
        Assert.True(SingleBuild.IsFailure(line));
    }

    [Theory]
    // https://github.com/prolepsis-dotnet/efcore/issues/257
    [InlineData(typeof(Device), false)]
    // https://github.com/prolepsis-dotnet/efcore/issues/401
    [InlineData(typeof(Party), true)]
    public void Wrong_test_for_a_type_is_right_with_is(Type type, bool useGetType)
    {
        using var database = new TestDatabase();

        var line = database.RunWhere(
            t => useGetType
                ? Expression.Equal(
                    Expression.Call(Expression.Property(t, "Customer"), typeof(object).GetMethod(nameof(GetType))!), Expression.Constant(type, typeof(Type)))
                : Expression.NotEqual(Expression.TypeAs(Expression.Property(t, "Asset"), type), Expression.Constant(null, type)));

        Assert.Equal((Outcome.Wrong, useGetType ? "GetType" : "as"), (line.Outcome, line.RightWithIs));
    }

    [Fact]
    public void Other_wrong_result_next_to_a_test_for_a_type_is_not_right_with_is()
    {
        using var database = new TestDatabase();

        // The first condition is our issue 73.
        var line = database.Run(
            tickets => tickets.Where(t => t.Channel == Channel.Web && t.Channel.Equals(Channel.Web) || (t.Asset as Device) != null && t.Id < 5));

        Assert.Equal((Outcome.Wrong, null), (line.Outcome, line.RightWithIs));
    }

    // A bug in one kind of test must not be excused by a test of the other kind.
    [Fact]
    public void Kind_of_test_that_makes_a_result_wrong_is_known()
    {
        using var database = new TestDatabase();

        // One condition is wrong, because of 257 or 401, and the other one makes no difference.
        var cast = database.Run(tickets => tickets.Where(t => (t.Asset as Device) != null && t.Customer.GetType() == typeof(Company)));
        var getType = database.Run(tickets => tickets.Where(t => t.Customer.GetType() == typeof(Party) && ((t.Asset as Device) != null || t.Id > 0)));
        // Both are wrong.
        var both = database.Run(tickets => tickets.Where(t => (t.Asset as Device) != null || t.Customer.GetType() == typeof(Party)));

        Assert.Equal((Outcome.Wrong, "as"), (cast.Outcome, cast.RightWithIs));
        Assert.Equal((Outcome.Wrong, "GetType"), (getType.Outcome, getType.RightWithIs));
        Assert.Equal((Outcome.Wrong, "as, GetType"), (both.Outcome, both.RightWithIs));
    }

    private RunLine Run(ModelKind kind, Expression<Func<IQueryable<Ticket>, IQueryable>> query, bool dropTables = false)
    {
        var executor = CreateExecutor(kind);
        if (dropTables)
        {
            using var db = new HelpDesk(kind, b => b.UseSqlite(_connection));
            db.Database.ExecuteSqlRaw("""PRAGMA foreign_keys = 0; DROP TABLE "Tickets";""");
        }

        return executor.Run(new Variant("id", ["where"], Seeds.NameRowMembers(query.Body), query.Parameters[0]));
    }

    private Executor CreateExecutor(ModelKind kind)
    {
        using var db = new HelpDesk(kind, b => b.UseSqlite(_connection));
        Data.Seed(db);
        return new Executor(kind, b => b.UseSqlite(_connection));
    }
}
