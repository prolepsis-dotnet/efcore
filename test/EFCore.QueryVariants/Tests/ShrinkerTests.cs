// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;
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
            Assert.All(Shrinker.Candidates(variant.Body), c => Assert.InRange(Size(c), 1, size - 1));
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

    private sealed class NodeCounter : ExpressionVisitor
    {
        public int Count { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            Count += node == null ? 0 : 1;
            return base.Visit(node);
        }
    }
}
