// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

#nullable disable

/// <summary>
///     Changes of a one-to-one reference on the principal, where the same dependent is set again, moved or removed.
/// </summary>
public abstract class PrincipalReferenceUpdatesTestBase(NonSharedFixture fixture)
    : NonSharedModelTestBase(fixture), IClassFixture<NonSharedFixture>
{
    protected override string NonSharedStoreName
        => "PrincipalReferenceUpdatesTest";

    // The deleted dependent can't be told from one that is removed after the assignment.
    private const string NotRestored = "prolepsis-dotnet/efcore#125";
    private const string Restored = "prolepsis-dotnet/efcore#488";

    // Principal 1 has dependent 1, and principal 2 has none. The results are the ids of the principals, and the id and foreign key of
    // each dependent.
    private static readonly Dictionary<string, Scenario> Scenarios = new()
    {
        ["null, detect, back"] = new("1,2|1:1", "1,2|1:1", (c, p, q, d) =>
        {
            p.Dependent = null;
            c.ChangeTracker.DetectChanges();
            p.Dependent = d;
        }, RequiredFailure: (NotRestored, "1,2|")),
        ["null, detect, back, orphans on save"] = new("1,2|1:1", "1,2|1:1", (c, p, q, d) =>
        {
            c.ChangeTracker.DeleteOrphansTiming = CascadeTiming.OnSaveChanges;
            p.Dependent = null;
            c.ChangeTracker.DetectChanges();
            p.Dependent = d;
        }),
        ["null, save, back"] = new("1,2|1:1", "1,2|1:1", (c, p, q, d) =>
        {
            p.Dependent = null;
            c.SaveChanges();
            p.Dependent = d;
        }),
        ["null, save, back from the dependent"] = new("1,2|1:1", null, (c, p, q, d) =>
        {
            p.Dependent = null;
            c.SaveChanges();
            d.Principal = p;
        }),
        ["null, save, back by foreign key"] = new("1,2|1:1", null, (c, p, q, d) =>
        {
            p.Dependent = null;
            c.SaveChanges();
            c.Entry(d).Property("PrincipalId").CurrentValue = 1;
        }),
        ["null, detect, back by foreign key"] = new("1,2|1:1", "1,2|1:1", (c, p, q, d) =>
        {
            p.Dependent = null;
            c.ChangeTracker.DetectChanges();
            c.Entry(d).Property("PrincipalId").CurrentValue = 1;
            c.Entry(d).State = EntityState.Modified;
        }),
        ["null, detect, back through the entry"] = new("1,2|1:1", "1,2|1:1", (c, p, q, d) =>
        {
            c.Entry(p).Reference(e => e.Dependent).CurrentValue = null;
            c.ChangeTracker.DetectChanges();
            c.Entry(p).Reference(e => e.Dependent).CurrentValue = d;
        }, RequiredFailure: (NotRestored, "1,2|")),
        ["another, detect, back"] = new("1,2|1:1", "1,2|1:1", (c, p, q, d) =>
        {
            var another = new Dependent { Id = 2 };
            p.Dependent = another;
            c.ChangeTracker.DetectChanges();
            p.Dependent = d;
            c.ChangeTracker.DetectChanges();
            c.Entry(another).State = EntityState.Detached;
        }, RequiredFailure: (NotRestored, "1,2|")),
        ["another, detect, back, detect, another"] = new("1,2|1:,2:1", "1,2|2:1", (c, p, q, d) =>
        {
            var another = new Dependent { Id = 2 };
            p.Dependent = another;
            c.ChangeTracker.DetectChanges();
            p.Dependent = d;
            c.ChangeTracker.DetectChanges();
            p.Dependent = another;
        }),
        ["null, detect, remove principal, back"] = new("2|1:", "2|", (c, p, q, d) =>
        {
            p.Dependent = null;
            c.ChangeTracker.DetectChanges();
            c.Remove(p);
            p.Dependent = d;
        }),
        ["null, detect, back, remove principal"] = new("2|1:", "2|", (c, p, q, d) =>
        {
            p.Dependent = null;
            c.ChangeTracker.DetectChanges();
            p.Dependent = d;
            c.Remove(p);
        }),
        ["remove principal, null, detect, back"] = new("2|1:", "2|", (c, p, q, d) =>
        {
            c.Remove(p);
            p.Dependent = null;
            c.ChangeTracker.DetectChanges();
            p.Dependent = d;
        }),
        ["null, detect, back, remove dependent"] = new("1,2|", "1,2|", (c, p, q, d) =>
        {
            p.Dependent = null;
            c.ChangeTracker.DetectChanges();
            p.Dependent = d;
            c.Remove(d);
        }),
        ["null, detect, remove dependent, back"] = new("1,2|1:1", "1,2|1:1", (c, p, q, d) =>
        {
            p.Dependent = null;
            c.ChangeTracker.DetectChanges();
            c.Remove(d);
            p.Dependent = d;
        }, OptionalFailure: (NotRestored, "1,2|"), RequiredFailure: (NotRestored, "1,2|")),
        ["null, other principal"] = new("1,2|1:2", "1,2|1:2", (c, p, q, d) =>
        {
            p.Dependent = null;
            q.Dependent = d;
        }, RequiredFailure: (NotRestored, "1,2|")),
        ["null, detect, other principal"] = new("1,2|1:2", "1,2|1:2", (c, p, q, d) =>
        {
            p.Dependent = null;
            c.ChangeTracker.DetectChanges();
            q.Dependent = d;
        }, RequiredFailure: (NotRestored, "1,2|")),
        ["null, detect, other principal by foreign key"] = new("1,2|1:2", "1,2|1:2", (c, p, q, d) =>
        {
            p.Dependent = null;
            c.ChangeTracker.DetectChanges();
            c.Entry(d).Property("PrincipalId").CurrentValue = 2;
            c.Entry(d).State = EntityState.Modified;
        }),
        ["other principal, detect, back"] = new("1,2|1:1", "1,2|1:1", (c, p, q, d) =>
        {
            p.Dependent = null;
            q.Dependent = d;
            c.ChangeTracker.DetectChanges();
            q.Dependent = null;
            p.Dependent = d;
        }, RequiredFailure: (NotRestored, "1,2|")),
        ["null, detect, other principal and back from the dependent"] = new("1,2|1:1", "1,2|1:1", (c, p, q, d) =>
        {
            p.Dependent = null;
            c.ChangeTracker.DetectChanges();
            d.Principal = q;
            c.ChangeTracker.DetectChanges();
            d.Principal = p;
        }),
        ["other principal, remove dependent"] = new("1,2|", "1,2|", (c, p, q, d) =>
        {
            q.Dependent = d;
            c.Remove(d);
        }),
        ["remove dependent, other principal"] = new("1,2|1:2", "1,2|1:2", (c, p, q, d) =>
        {
            c.Remove(d);
            q.Dependent = d;
        }, OptionalFailure: (NotRestored, "1,2|"), RequiredFailure: (NotRestored, "1,2|")),
        ["other principal from the dependent, remove dependent"] = new("1,2|", "1,2|", (c, p, q, d) =>
        {
            d.Principal = q;
            c.Remove(d);
        }, OptionalFailure: (Restored, "1,2|1:2"), RequiredFailure: (Restored, "1,2|1:2")),
        ["remove dependent, other principal from the dependent"] = new("1,2|1:2", "1,2|1:2", (c, p, q, d) =>
        {
            c.Remove(d);
            d.Principal = q;
        }),
        ["remove other principal, set its reference"] = new("1|1:", "1|", (c, p, q, d) =>
        {
            c.Remove(q);
            q.Dependent = d;
        }),
        ["remove other principal, set the dependent's reference"] = new("1|1:", "1|", (c, p, q, d) =>
        {
            c.Remove(q);
            d.Principal = q;
        }),
        ["remove other principal, set its reference, keep it"] = new("1,2|1:2", "1,2|1:2", (c, p, q, d) =>
        {
            c.Remove(q);
            q.Dependent = d;
            c.Entry(q).State = EntityState.Unchanged;
        }),
        ["remove principal, new dependent"] = new("2|1:,5:", "2|", (c, p, q, d) =>
        {
            c.Remove(p);
            p.Dependent = new Dependent { Id = 5 };
        }),
        ["remove other principal, new dependent"] = new("1|1:1,5:", "1|1:1", (c, p, q, d) =>
        {
            c.Remove(q);
            q.Dependent = new Dependent { Id = 5 };
        }),
        ["new dependent, remove other principal"] = new("1|1:1,5:", "1|1:1", (c, p, q, d) =>
        {
            q.Dependent = new Dependent { Id = 5 };
            c.Remove(q);
        })
    };

    public static IEnumerable<object[]> ScenarioData
        => from s in Scenarios
           from required in new[] { false, true }
           where !required || s.Value.Required != null
           select new object[] { s.Key, required };

    [Theory, MemberData(nameof(ScenarioData))]
    public virtual async Task Changes_of_the_reference_are_saved(string scenario, bool required)
    {
        var (optionalResult, requiredResult, change, optionalFailure, requiredFailure) = Scenarios[scenario];
        var contextFactory = await InitializeAsync(required);

        using (var context = contextFactory.CreateDbContext())
        {
            var (principal1, principal2, dependent) = await LoadAsync(context);
            change(context, principal1, principal2, dependent);
            await context.SaveChangesAsync();
        }

        var failure = required ? requiredFailure : optionalFailure;
        var expected = required ? requiredResult : optionalResult;

        if (failure is var (issue, actual))
        {
            await KnownFailure.Run(issue, $"Actual:   \"{actual}\"", async () => Assert.Equal(expected, await ReadAsync(contextFactory)));
        }
        else
        {
            Assert.Equal(expected, await ReadAsync(contextFactory));
        }
    }

    // An accepted limit, prolepsis-dotnet/efcore#602: the dependent is a new entity to the context, and its key isn't generated. A
    // collection does the same.
    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task Detached_dependent_with_an_assigned_key_is_inserted_when_it_is_set_again(bool required)
    {
        var contextFactory = await InitializeAsync(required);

        using (var context = contextFactory.CreateDbContext())
        {
            var (principal, _, dependent) = await LoadAsync(context);
            principal.Dependent = null;
            context.ChangeTracker.DetectChanges();
            context.Entry(dependent).State = EntityState.Detached;
            principal.Dependent = dependent;
            context.ChangeTracker.DetectChanges();

            Assert.Equal(EntityState.Added, context.Entry(dependent).State);
            await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        }

        Assert.Equal("1,2|1:1", await ReadAsync(contextFactory));
    }

    // An entity with a value for its generated key is taken as an existing one. A collection does the same.
    [Theory, InlineData(false), InlineData(true)]
    public virtual async Task Deleted_dependent_with_a_generated_key_is_inserted_only_without_its_key(bool resetKey)
    {
        var contextFactory = await InitializeNonSharedTest<GeneratedKeyContext>(
            seed: c =>
            {
                c.Add(new GeneratedPrincipal { Dependent = new GeneratedDependent() });
                return c.SaveChangesAsync();
            });

        using (var context = contextFactory.CreateDbContext())
        {
            var principal = await context.Set<GeneratedPrincipal>().Include(e => e.Dependent).SingleAsync();
            var dependent = principal.Dependent;
            principal.Dependent = null;
            await context.SaveChangesAsync();
            Assert.Equal(EntityState.Detached, context.Entry(dependent).State);

            if (resetKey)
            {
                dependent.Id = 0;
            }

            principal.Dependent = dependent;

            if (resetKey)
            {
                await context.SaveChangesAsync();
            }
            else
            {
                await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => context.SaveChangesAsync());
            }
        }

        using (var context = contextFactory.CreateDbContext())
        {
            Assert.Equal(resetKey ? 1 : 0, await context.Set<GeneratedDependent>().CountAsync());
        }
    }

    private async Task<ContextFactory<ReferenceContext>> InitializeAsync(bool required)
    {
        static Task Seed(ReferenceContext context)
        {
            context.AddRange(new Principal { Id = 1, Dependent = new Dependent { Id = 1 } }, new Principal { Id = 2 });
            return context.SaveChangesAsync();
        }

        return await InitializeNonSharedTest<ReferenceContext>(
            b => b.Entity<Principal>().HasOne(e => e.Dependent).WithOne(e => e.Principal)
                .HasForeignKey<Dependent>("PrincipalId").IsRequired(required),
            seed: Seed);
    }

    private static async Task<(Principal, Principal, Dependent)> LoadAsync(ReferenceContext context)
    {
        var principals = await context.Set<Principal>().Include(e => e.Dependent).OrderBy(e => e.Id).ToListAsync();
        return (principals[0], principals[1], principals[0].Dependent);
    }

    private static async Task<string> ReadAsync(ContextFactory<ReferenceContext> contextFactory)
    {
        using var context = contextFactory.CreateDbContext();
        var principals = await context.Set<Principal>().AsNoTracking().Select(e => e.Id).OrderBy(i => i).ToListAsync();
        var dependents = await context.Set<Dependent>().AsNoTracking().OrderBy(e => e.Id)
            .Select(e => new { e.Id, PrincipalId = EF.Property<int?>(e, "PrincipalId") }).ToListAsync();
        return string.Join(",", principals) + "|" + string.Join(",", dependents.Select(e => $"{e.Id}:{e.PrincipalId}"));
    }

    private sealed record Scenario(
        string Optional,
        string Required,
        Action<ReferenceContext, Principal, Principal, Dependent> Change,
        (string Issue, string Actual)? OptionalFailure = null,
        (string Issue, string Actual)? RequiredFailure = null);

    protected class ReferenceContext(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Principal>().Property(e => e.Id).ValueGeneratedNever();
            modelBuilder.Entity<Dependent>().Property(e => e.Id).ValueGeneratedNever();
        }
    }

    protected class Principal
    {
        public int Id { get; set; }
        public Dependent Dependent { get; set; }
    }

    protected class Dependent
    {
        public int Id { get; set; }
        public Principal Principal { get; set; }
    }

    protected class GeneratedKeyContext(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<GeneratedPrincipal>().HasOne(e => e.Dependent).WithOne()
                .HasForeignKey<GeneratedDependent>(e => e.PrincipalId);
    }

    protected class GeneratedPrincipal
    {
        public int Id { get; set; }
        public GeneratedDependent Dependent { get; set; }
    }

    protected class GeneratedDependent
    {
        public int Id { get; set; }
        public int PrincipalId { get; set; }
    }
}
