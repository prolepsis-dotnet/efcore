// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class CSharpPrinterTests
{
    [Fact]
    public void Prints_the_bug_query()
        => Assert.Equal(
            "db.Tickets.GroupBy(t => t.Channel).Select(g => new { A = g.Key, B = g.Count(t => t.Comments.Any()), "
            + "C = g.Count(t => t.Order.Status == Status.Shipped) })",
            CSharpPrinter.Print(Seeds.All["Issue40074"].Body));

    [Fact]
    public void Variables_are_declared_first()
    {
        var channel = Expressions.Variable(Channel.Web, typeof(Channel));

        Assert.Equal(
            "var p0 = Channel.Web;\ndb.Tickets.Where(t => t.Channel == p0)",
            Print(t => Expression.Equal(
                Expression.Convert(Expression.Property(t, "Channel"), typeof(int)), Expression.Convert(channel, typeof(int)))));
    }

    [Fact]
    public void Lists_keep_their_type_and_nulls()
    {
        var titles = Expressions.Variable(new string?[] { "a\"b", null }, typeof(string[]));

        Assert.Equal(
            "var p0 = new string[] { \"a\\\"b\", null };\ndb.Tickets.Where(t => p0.Contains(t.Title))",
            Print(t => Expression.Call(typeof(Enumerable), "Contains", [typeof(string)], titles, Expression.Property(t, "Title"))));
    }

    [Fact]
    public void Enum_constants_use_their_names()
        => Assert.Equal("db.Tickets.Where(t => t.Channel == Channel.Web)", CSharpPrinter.Print(Seeds.All["WhereEnum"].Body));

    [Fact]
    public void Parentheses_keep_the_meaning()
        => Assert.Equal(
            "db.Tickets.Where(t => (t.IsOpen || t.Priority > 1) && !(t.IsOpen && t.Id == 2))",
            Print(tickets => tickets.Where(t => (t.IsOpen || t.Priority > 1) && !(t.IsOpen && t.Id == 2))));

    [Fact]
    public void Unknown_expression_is_refused()
        => Assert.Contains(
            "TypeIs", Assert.Throws<NotSupportedException>(() => Print(tickets => tickets.Where(t => (object)t is Order))).Message);

    [Fact]
    public void Enum_constant_becomes_an_enum_variable()
        => Assert.Contains(
            Generator.Generate("WhereEnum", 100),
            v => CSharpPrinter.Print(v.Body) == "var p0 = Channel.Web;\ndb.Tickets.Where(t => t.Channel == p0)");

    [Fact]
    public void Everything_compiles()
    {
        var source = new StringBuilder("using System;\nusing System.Collections.Generic;\nusing System.Collections.Immutable;\nusing System.Linq;\nusing Microsoft.EntityFrameworkCore;\nusing Microsoft.EntityFrameworkCore.QueryVariants;\nclass Queries\n{\n");
        foreach (var name in Seeds.All.Keys)
        {
            foreach (var variant in Generator.Generate(name, 300))
            {
                var lines = CSharpPrinter.Print(variant.Body).Split('\n');
                source.Append($"void {name}_{variant.Id}(HelpDesk db) {{ {string.Join(" ", lines[..^1])} var query = {lines[^1]}; }}\n");
            }
        }

        var compilation = CSharpCompilation.Create(
            "Queries",
            [CSharpSyntaxTree.ParseText(source.Append('}').ToString(), new CSharpParseOptions(LanguageVersion.CSharp14))],
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(f => MetadataReference.CreateFromFile(f)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var errors = string.Join(
            '\n', compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.GetMessage()}: {d.Location.SourceTree!.GetText().Lines[d.Location.GetLineSpan().StartLinePosition.Line]}")
                .Take(5));
        Assert.True(errors.Length == 0, errors);
    }

    private static string Print(Expression<Func<IQueryable<Ticket>, IQueryable>> query)
        => CSharpPrinter.Print(query.Body);

    private static string Print(Func<ParameterExpression, Expression> predicate)
    {
        var ticket = Expression.Parameter(typeof(Ticket), "t");
        return CSharpPrinter.Print(
            Expression.Call(
                typeof(Queryable), "Where", [typeof(Ticket)], Expression.Parameter(typeof(IQueryable<Ticket>), "tickets"),
                Expression.Lambda(predicate(ticket), ticket)));
    }
}
