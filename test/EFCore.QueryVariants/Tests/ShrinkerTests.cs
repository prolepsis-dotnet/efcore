// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class ShrinkerTests
{
    public static TheoryData<string> SeedNames
        => new(Seeds.All.Keys);

    // The enum is compared twice, which is our issue 73. The rest doesn't matter.
    private static readonly Variant Bug = Create(
        tickets => tickets.Where(t => t.Priority > 0)
            .Where(t => (t.Channel == Channel.Web && t.Channel.Equals(Channel.Web)) && t.Score != null)
            .OrderBy(t => t.Id));

    [Fact]
    public void Shrinks_to_the_essential_query()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var db = new HelpDesk(ModelKind.Plain, b => b.UseSqlite(connection));
        Data.Seed(db);
        var executor = new Executor(ModelKind.Plain, b => b.UseSqlite(connection));

        var lines = Shrinker.Shrink(Bug, executor.Run, _ => false, []).ToList();

        Assert.Equal("db.Tickets.Where(t => t.Channel == Channel.Web && t.Channel.Equals(Channel.Web))", lines[^1].CSharp);
        Assert.Equal(lines[^1].CSharp, CSharpPrinter.Print(Shrinker.Find([Bug], lines[^1].Id).Body));
    }

    [Theory, MemberData(nameof(SeedNames))]
    public void Candidates_are_always_smaller(string seed)
    {
        foreach (var variant in Generator.Generate(seed, 200))
        {
            var size = Size(variant.Body);
            Assert.All(
                Shrinker.Candidates(variant.Body),
                c => Assert.True(Size(c) >= 1 && Size(c) < size, $"{size}: {variant.Body}\n{Size(c)}: {c}"));
        }
    }

    [Theory]
    [InlineData("t.Id == 1 && t.IsOpen", "t.Id == 1", "t.IsOpen")]
    [InlineData("t.Id == 1 || t.IsOpen", "t.Id == 1", "t.IsOpen")]
    [InlineData("!t.IsOpen", "t.IsOpen")]
    [InlineData("(t.IsOpen ? t.Id : t.Priority) == 1", "t.Id == 1", "t.Priority == 1")]
    [InlineData("t.Id == p0", "t.Id == 1")]
    [InlineData("t.Comments.Where(c => c.Length > 1).Any()", "t.Comments.Any()")]
    [InlineData("t.Comments.Count(c => c.Length > 1) == 1", "t.Comments.Count() == 1")]
    public void Candidates_of_a_predicate(string predicate, params string[] expected)
    {
        var variable = 1;
        var queries = new[]
        {
            Create(q => q.Where(t => t.Id == 1 && t.IsOpen)), Create(q => q.Where(t => t.Id == 1 || t.IsOpen)),
            Create(q => q.Where(t => !t.IsOpen)), Create(q => q.Where(t => (t.IsOpen ? t.Id : t.Priority) == 1)),
            Create(q => q.Where(t => t.Id == variable)), Create(q => q.Where(t => t.Comments.Where(c => c.Length > 1).Any())),
            Create(q => q.Where(t => t.Comments.Count(c => c.Length > 1) == 1))
        };
        var query = queries.Single(q => CSharpPrinter.Print(q.Body).EndsWith($"(t => {predicate})"));

        Assert.Equal(
            ["db.Tickets", .. expected.Select(e => $"db.Tickets.Where(t => {e})")],
            Shrinker.Candidates(query.Body).Select(CSharpPrinter.Print));
    }

    [Fact]
    public void Candidates_of_a_projection_and_a_key()
    {
        var query = Create(
            tickets => tickets.GroupBy(t => new Row<int, bool>(t.Priority, t.IsOpen)).Select(g => new Row<int, int>(g.Key.A, g.Count())));

        var candidates = Shrinker.Candidates(query.Body).Select(CSharpPrinter.Print).ToList();

        Assert.Contains("db.Tickets.GroupBy(t => new { A = t.Priority, B = t.IsOpen }).Select(g => new { A = g.Count() })", candidates);
        Assert.Contains("db.Tickets.GroupBy(t => t.Priority).Select(g => new { A = g.Key, B = g.Count() })", candidates);
    }

    [Fact]
    public void Candidates_of_joins()
    {
        Assert.Contains(
            "db.Tickets.Select(r => new { A = r.Id })",
            After(
                q => q.Join(Tables.All<Order>(), t => t.OrderId, o => (int?)o.Id, (t, o) => new Row<Ticket, Order>(t, o))
                    .Select(r => new Row<int>(r.A.Id))));
        Assert.Contains(
            "db.Tickets.Join(db.Orders, t => t.OrderId, o => (int?)o.Id, (t, o) => new { A = t, B = o })", Candidates(Seeds.All["LeftJoinOrders"]));
        Assert.Contains(
            "db.Tickets.LeftJoin(db.Comments, t => t.Id, c => c.TicketId, (t, c) => new { A = t, B = c })", Candidates(Seeds.All["GroupJoinComments"]));
        Assert.Contains("db.Tickets.SelectMany(t => t.Comments, (t, c) => new { A = t, B = c })", Candidates(Seeds.All["SelectManyDefaultIfEmpty"]));
        Assert.Contains(
            "db.Tickets.Join(db.Agents, t => t.AgentId, a => a.Id, (t, a) => new { A = t, B = a })",
            After(
                q => q.Join(Tables.All<Agent>().Where(a => a.Level > 1), t => t.AgentId, a => a.Id, (t, a) => new Row<Ticket, Agent>(t, a))));

        // Without the projection of the seed.
        static List<string> Candidates(LambdaExpression seed)
            => After(new Variant("id", [], QueryChain.Parse(seed.Body).Without(1)!.ToExpression(), seed.Parameters[0]));
    }

    [Fact]
    public void Candidates_of_a_long_list()
    {
        var candidates = Shrinker.Candidates(Contains(Enumerable.Range(0, 2500).ToArray())).Select(CSharpPrinter.Print).ToList();

        Assert.Equal(3, candidates.Count);
        Assert.StartsWith("var p0 = Enumerable.Range(0, 1250).ToArray();", candidates[1]);
    }

    [Fact]
    public void Candidates_of_a_short_list()
    {
        Assert.Equal(["1", "2, 3", "2, 3", "1, 3", "1, 2"], Lists([1, 2, 3]));
        Assert.Equal(["1", "2"], Lists([1, 2]));
        Assert.Equal([""], Lists([1]));
        Assert.Empty(Lists([]));

        static IEnumerable<string> Lists(int[] values)
            => Shrinker.Candidates(Contains(values)).Skip(1).Select(c => Regex.Match(CSharpPrinter.Print(c), @"\{ (.*?) \}").Groups[1].Value);
    }

    [Fact]
    public void Candidates_of_a_list_in_the_query()
        => Assert.Equal(
            ["db.Tickets", "db.Tickets.Where(t => new int[] { 1 }.Contains(t.Id))", "db.Tickets.Where(t => new int[] { t.Priority }.Contains(t.Id))"],
            Shrinker.Candidates(
                TestDatabase.Where(
                    t => Expressions.Contains(
                        Expression.NewArrayInit(typeof(int), Expression.Constant(1), Expression.Property(t, "Priority")),
                        Expression.Property(t, "Id"))).Body).Select(CSharpPrinter.Print));

    [Fact]
    public void Shared_list_stays_shared()
    {
        var list = Expressions.ListVariable(ListKind.List, new[] { 1, 2 });
        var body = TestDatabase.Where(
            t => Expression.OrElse(
                Expressions.Contains(list, Expression.Property(t, "Id")), Expressions.Contains(list, Expression.Property(t, "Priority")))).Body;

        var candidates = Shrinker.Candidates(body).Select(CSharpPrinter.Print).ToList();

        Assert.Contains("var p0 = new int[] { 1 }.ToList();\ndb.Tickets.Where(t => p0.Contains(t.Id) || p0.Contains(t.Priority))", candidates);
        Assert.Equal(candidates.Count, candidates.Distinct().Count());
    }

    [Fact]
    public void Mark_is_dropped()
    {
        var body = TestDatabase.Where(
            t => Expression.Equal(
                Expression.Property(t, "Id"),
                Expression.Call(typeof(Values), nameof(Values.AsConstant), [typeof(int)], Expressions.Variable(1, typeof(int))))).Body;

        Assert.Contains("var p0 = 1;\ndb.Tickets.Where(t => t.Id == p0)", Shrinker.Candidates(body).Select(CSharpPrinter.Print));
    }

    private static Expression Contains(int[] values)
        => TestDatabase.Where(t => Expressions.Contains(Expressions.ListVariable(ListKind.Array, values), Expression.Property(t, "Id"))).Body;

    private static List<string> After(Expression<Func<IQueryable<Ticket>, IQueryable>> query)
        => After(Create(query));

    private static List<string> After(Variant variant)
        => Shrinker.Candidates(variant.Body).Select(CSharpPrinter.Print).ToList();

    [Fact]
    public void Shrinking_keeps_the_same_failure()
    {
        // Without the ordering it still fails, but in another way.
        RunLine Run(Variant variant)
            => new(
                variant.Id, [], CSharpPrinter.Print(variant.Body), Outcome.Throws,
                Error: variant.Body.ToString().Contains("OrderBy") ? $"No column 'c' in {variant.Id.Length}" : "Something else");

        Assert.EndsWith("db.Tickets.OrderBy(t => t.Id)", Shrinker.Shrink(Bug, Run, _ => false, []).Last().CSharp);
    }

    [Fact]
    public void Shrinking_does_not_turn_one_bug_into_a_known_one()
    {
        RunLine Run(Variant variant)
            => new(variant.Id, [], CSharpPrinter.Print(variant.Body), Outcome.Wrong);

        Assert.All(Shrinker.Shrink(Bug, Run, l => !l.CSharp.Contains("Priority"), []), l => Assert.Contains("Priority", l.CSharp));
    }

    [Fact]
    public void Excluded_queries_are_not_used()
    {
        RunLine Run(Variant variant)
            => new(variant.Id, [], "", Outcome.Wrong);

        Assert.Equal("id/0", Shrinker.Shrink(Bug, Run, _ => false, []).First().Id);
        Assert.Equal("id/2", Shrinker.Shrink(Bug, Run, _ => false, ["id/0", "id/1"]).First().Id);
    }

    [Fact]
    public void Shrinking_stops_after_the_limit()
    {
        var runs = 0;

        Assert.Empty(
            Shrinker.Shrink(
                Bug, v => new RunLine(v.Id, [], "", runs++ == 0 ? Outcome.Wrong : Outcome.Ok), _ => false, [], limit: 3));
        Assert.Equal(4, runs);
    }

    [Fact]
    public async Task Runner_shrinks_and_replays()
    {
        var folder = Directory.CreateTempSubdirectory("QueryVariants-");
        try
        {
            var build = await Builds.PrepareAsync("11.0.1");
            // Our issue 73, in a query with something else to remove.
            using var database = new TestDatabase();
            var variant = Generator.Generate("WhereEnum", 500).First(
                v => IsWrong(v.Body, v.Root) && Shrinker.Candidates(v.Body).Any(c => IsWrong(c, v.Root)));
            var noKnownIssues = Path.Combine(folder.FullName, "none.json");
            await File.WriteAllTextAsync(noKnownIssues, "[]", TestContext.Current.CancellationToken);
            var request = new RunRequest("WhereEnum", "Plain", "sqlite", 500, Path.Combine(folder.FullName, "shrink.jsonl"));

            var lines = await new RunnerProcess().ShrinkAsync(
                build, request with { ExtraOptions = ["--known-issues", noKnownIssues] }, variant.Id, []);
            var last = lines[^1];
            Assert.Equal(Outcome.Wrong, last.Outcome);
            Assert.StartsWith(variant.Id + "/", last.Id);
            Assert.True(last.CSharp.Length < CSharpPrinter.Print(variant.Body).Length);

            var replayed = await new RunnerProcess().RunAsync(
                build, request with { OutputFile = Path.Combine(folder.FullName, "replay.jsonl"), Paths = [lines[0].Id, last.Id] });
            Assert.Equal([lines[0].CSharp, last.CSharp], replayed.Select(l => l.CSharp));
            Assert.Equal([lines[0].Id, last.Id], replayed.Select(l => l.Id));

            var others = await new RunnerProcess().ShrinkAsync(
                build, request with { ExtraOptions = ["--known-issues", noKnownIssues] }, variant.Id, [lines[0].Id]);
            Assert.DoesNotContain(others, l => l.Id == lines[0].Id || l.Id.StartsWith(lines[0].Id + "/"));

            bool IsWrong(Expression body, ParameterExpression root)
                => database.Run(body, root).Outcome == Outcome.Wrong;
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static Variant Create(Expression<Func<IQueryable<Ticket>, IQueryable>> query)
        => new("id", ["where"], Seeds.NameRowMembers(query.Body), query.Parameters[0]);

    private static int Size(Expression expression)
    {
        var counter = new NodeCounter();
        counter.Visit(expression);
        return counter.Count;
    }

    // An outer join counts more than an inner one, and a list more than the same list with fewer values.
    private sealed class NodeCounter : ExpressionVisitor
    {
        public int Count { get; private set; }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            Count += node.Method.Name == "LeftJoin" ? 1 : 0;
            return base.VisitMethodCall(node);
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            Count += Expressions.IsVariable(node) && Expression.Lambda(node).Compile().DynamicInvoke() is IEnumerable list and not string
                ? list.Cast<object?>().Count()
                : 0;
            return base.VisitMember(node);
        }

        public override Expression? Visit(Expression? node)
        {
            Count += node == null ? 0 : 1;
            return base.Visit(node);
        }
    }
}
