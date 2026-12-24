// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Security.Cryptography;
using System.Text;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

public static class Generator
{
    /// <summary>
    ///     The starting query, followed by variants of it. The same arguments always give the same list, on every version of EF Core: that is
    ///     what makes results of different builds comparable. Nothing here depends on what a query returns.
    /// </summary>
    public static IReadOnlyList<Variant> Generate(string seedName, int count)
    {
        if (!Seeds.All.TryGetValue(seedName, out var seed))
        {
            throw new ArgumentException($"There is no starting query '{seedName}'. There are: {string.Join(", ", Seeds.All.Keys)}.");
        }

        var start = QueryChain.Parse(seed.Body);
        var texts = new HashSet<string>();
        var variants = new List<Variant>();
        Add(start, []);

        for (var i = 0; variants.Count < count && i < count * 40; i++)
        {
            var random = new Random(i);
            var expressions = new Expressions(random);
            var chain = start;
            var mutations = new List<string>();
            while (mutations.Count < 1 + i % 3)
            {
                var mutator = expressions.Pick(Mutators.All);
                if (mutator.TryApply(chain, expressions) is { } changed)
                {
                    chain = changed;
                    mutations.Add(mutator.Name);
                }
            }

            Add(chain, mutations);
        }

        return variants;

        void Add(QueryChain chain, List<string> mutations)
        {
            var body = chain.ToExpression();
            var text = body.ToString();
            if (texts.Add(text))
            {
                var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12].ToLowerInvariant();
                variants.Add(new Variant(id, mutations, body, chain.Root));
            }
        }
    }
}
