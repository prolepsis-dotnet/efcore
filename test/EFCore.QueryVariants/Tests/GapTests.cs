// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public class GapTests
{
    [Theory,
     InlineData("ManyToMany", @"\.Labels\.(Any|Count|All)\("), InlineData("ManyToMany", @"\.Tickets\b"),
     InlineData("IncludeManyToMany", @"Include\(\w+ => \w+\.Labels"), InlineData("AllOverList", @"p\d\.(Any|All)\("),
     InlineData("SharedList", @"(p0\.Contains.*){2}"), InlineData("MaxOverInlineArray", @"new (int\??)?\[\] \{[^}]*\}\.(Max|Min|Sum)\("),
     InlineData("MaxOverInlineArray", @"new (int\??)?\[\] \{[^}]*\}\.(Any|All|Count)\("),
     InlineData("WhereContainsVariable", @"\.ToHashSet\(\)"), InlineData("WhereContainsVariable", @"\.ToImmutableList\(\)")]
    public void The_smaller_ingredients_are_generated(string seed, string pattern)
    {
        var count = Generator.Generate(seed, 3000).Count(v => Regex.IsMatch(CSharpPrinter.Print(v.Body), pattern, RegexOptions.Singleline));

        Assert.True(count >= 2, $"{seed} {pattern}: {count}");
    }
}
