// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;
using System.Text.RegularExpressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class OperatorTests
{
    [Theory,
     InlineData("Union", @"\)\.(Union|Concat|Except|Intersect)\(db\.Tickets"), InlineData("Include", @"\.ThenInclude\("),
     InlineData("Include", @"\.Include\(\w+ => [\w.]+\.(Where|OrderBy|OrderByDescending)\("),
     InlineData("Include", @"\.AsSplitQuery\(\)"), InlineData("IncludeHierarchy", @"\.ThenInclude\(\(\w+ \w+\) => \(\(\w+\)\w+\)\.\w+\)"),
     InlineData("SplitProjection", @"\.ToList\(\)"), InlineData("ConcatRows", @"\.(Skip|Take)\("),
     InlineData("Include", @"\.(Join|SelectMany|GroupBy|Distinct)\(.*|\.Include\(.*\.(Join|SelectMany|GroupBy|Distinct)\("),
     InlineData("WhereEnum", @"\)\.(Union|Concat|Except|Intersect)\([^)]*\)\)*\.Count\(\)")]
    public void Operators_are_generated(string seed, string pattern)
    {
        var count = Generator.Generate(seed, 3000).Count(v => Regex.IsMatch(CSharpPrinter.Print(v.Body), pattern));

        Assert.True(count >= 2, $"{seed} {pattern}: {count}");
    }

    [Fact]
    public void Included_navigations_are_part_of_the_result()
    {
        using var database = new TestDatabase();

        var line = database.Run(
            tickets => tickets.Include(t => t.Comments.Where(c => c.Length > 2).OrderByDescending(c => c.Id))
                .ThenInclude(c => c.Author).Where(t => t.Id == 7));

        Assert.Equal((Outcome.Ok, null), (line.Outcome, line.Error));
        Assert.Equal("Ticket#7<Comments=[Comment#12<Author=Agent#1> Comment#11<Author=Agent#3>]>", line.Expected);
    }

    // The included entity is judged wherever it ends up in a row.
    [Fact]
    public void Includes_follow_the_entity()
    {
        Expression<Func<IQueryable<Ticket>, IQueryable>> query
            = tickets => tickets.Include(t => t.Order).Join(Tables.All<Agent>(), t => t.AgentId, a => a.Id, (t, a) => new Row<Ticket, Agent>(t, a))
                .Select(r => new Row<int, Ticket>(r.A.Id, r.A));

        var includes = Includes.Find(Seeds.NameRowMembers(query.Body));

        Assert.Equal(["B"], includes.Keys);
    }
}
