// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;
using System.Text.RegularExpressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class JsonTests
{
    [Theory,
     InlineData("JsonComplex", @"\.Profile\.(Theme|Size|Level)\b"), InlineData("JsonComplex", @"\.(Marks|Entries|Words)\b"),
     InlineData("JsonOwned", @"\.Meta\.(Tags|Numbers|Version|Source|Main)\b"), InlineData("JsonOwned", @"\.Alerts\b"),
     InlineData("PrimitiveCollection", @"\.Codes\.(Contains|Any|All|Count|Sum|Max|Min)\b"),
     InlineData("PrimitiveIndex", @"\.(Codes|Gaps|Marks)\[\d\]"), InlineData("PrimitiveCollection", @"SelectMany\([^,]*\.(Codes|Gaps|Words)\b"),
     InlineData("JsonComplexProjection", @"\.Draft\b")]
    public void Json_is_generated(string seed, string pattern)
    {
        var count = Generator.Generate(seed, 3000).Count(v => Regex.IsMatch(CSharpPrinter.Print(v.Body), pattern));

        Assert.True(count >= 2, $"{seed} {pattern}: {count}");
    }

    // Where there is no item at a position, SQL has no value, and C# must not fail.
    [Fact]
    public void An_item_that_is_missing_is_null_in_memory()
    {
        Expression<Func<IQueryable<Ticket>, IQueryable>> query
            = tickets => tickets.Select(t => new Row<int?, int?>((int?)t.Codes[2], (int?)t.Draft!.Marks[0]));

        var rows = InMemory.Run(Seeds.NameRowMembers(query.Body), query.Parameters[0], Data.Graph(ModelKind.Plain));

        Assert.Equal(14, rows.Count);
    }
}
