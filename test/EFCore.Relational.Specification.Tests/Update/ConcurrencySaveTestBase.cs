// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// ReSharper disable MethodHasAsyncOverload

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Concurrency tokens: conflicts in a batch, converted tokens, and rows that are replaced.
/// </summary>
public abstract class ConcurrencySaveTestBase(NonSharedFixture fixture) : SavingTestBase(fixture)
{
    public static IEnumerable<object[]> SuppressedConflictData
        => from computed in new[] { false, true }
           from stale in new[] { 0, 2, 4 }
           from async in new[] { false, true }
           select new object[] { computed, stale, async };

    [Theory, MemberData(nameof(SuppressedConflictData))]
    public virtual async Task Suppressed_conflict_of_one_row_keeps_the_others(bool computed, int stale, bool async)
    {
        var interceptor = new SuppressConcurrencyInterceptor();
        var factory = await CreateFactoryAsync(
            b => b.Entity<Counter>(
                e =>
                {
                    e.ToTable("Counters");
                    e.Property(c => c.Id).ValueGeneratedNever();
                    e.Property(c => c.Token).IsConcurrencyToken();
                    if (computed)
                    {
                        e.Property(c => c.Doubled).HasComputedColumnSql("Amount * 2", stored: true);
                    }
                    else
                    {
                        e.Ignore(c => c.Doubled);
                    }
                }),
            seed: async context =>
            {
                context.AddRange(Enumerable.Range(0, 5).Select(i => new Counter { Id = i, Amount = i }));
                await context.SaveChangesAsync();
            },
            interceptor);

        // A command that reads values back moves past one command too many when its conflict is suppressed. A debug build of EF
        // stops at an assert. Without it, the results that follow are read for the wrong rows on SQL Server, where the commands of
        // a batch share a reader. SQLite has one command in a batch, and nothing follows the last one, so nothing is seen there.
#if DEBUG
        var error = computed ? "Check.DebugAssert failed: Bad handling of ResultSetMapping and command indexing" : null;
#else
        var error = computed && !IsSqliteStore
            ? stale switch
            {
                0 => "Computed values of the saved rows: 2, 22, 24, 26",
                2 => "Computed values of the saved rows: 20, 22, 6, 26",
                _ => null
            }
            : null;
#endif

        await (error == null ? Body() : KnownFailure.Run("dotnet/efcore#33243", error, Body));

        async Task Body()
        {
            using var context = factory.CreateDbContext();
            var counters = await context.Set<Counter>().OrderBy(c => c.Id).ToListAsync();

            using (var other = factory.CreateDbContext())
            {
                (await other.Set<Counter>().SingleAsync(c => c.Id == stale)).Token = 1;
                await other.SaveChangesAsync();
            }

            foreach (var counter in counters)
            {
                counter.Amount = 10 + counter.Id;
            }

            await SaveAsync(context, async);

            Assert.Equal(1, interceptor.Suppressed);
            var expected = Enumerable.Range(0, 5).Select(i => i == stale ? i : 10 + i).ToArray();
            await AssertStoreAsync(factory, c => c.Set<Counter>().OrderBy(e => e.Id).Select(e => e.Amount), expected);

            var saved = counters.Where(c => c.Id != stale).ToList();
            Assert.All(saved, c => Assert.Equal(EntityState.Unchanged, context.Entry(c).State));
            var doubled = string.Join(", ", saved.Select(c => c.Doubled));
            Assert.True(
                doubled == string.Join(", ", saved.Select(c => computed ? 2 * (10 + c.Id) : 0)),
                $"Computed values of the saved rows: {doubled}");

            // The rows that were saved can be saved again
            var next = counters[stale == 4 ? 3 : 4];
            next.Amount = 100;
            Assert.Equal(1, await SaveAsync(context, async));
            expected[next.Id] = 100;
            await AssertStoreAsync(factory, c => c.Set<Counter>().OrderBy(e => e.Id).Select(e => e.Amount), expected);
        }
    }

    public static IEnumerable<object[]> ConvertedTokenData
        => from kind in Enum.GetValues<TokenKind>()
           from special in new[] { false, true }
           from remove in new[] { false, true }
           select new object[] { kind, special, remove };

    [Theory, MemberData(nameof(ConvertedTokenData))]
    public virtual async Task Save_again_with_a_token_that_is_converted_to_or_from_null(TokenKind kind, bool special, bool remove)
    {
        var factory = await CreateFactoryAsync(
            b => b.Entity<Ticket>(
                e =>
                {
                    e.ToTable("Tickets");
                    e.Property(t => t.Id).ValueGeneratedNever();
                    switch (kind)
                    {
                        case TokenKind.EmptyTextAsNull:
                            e.Ignore(t => t.Number);
                            e.Property(t => t.Text).HasConversion(v => v == "" ? null : v, v => v).IsConcurrencyToken();
                            break;
                        case TokenKind.ZeroAsNull:
                            e.Ignore(t => t.Text);
                            e.Property(t => t.Number).HasConversion(v => v == 0 ? null : v, v => v).IsConcurrencyToken();
                            break;
                        default:
                            e.Ignore(t => t.Number);
#pragma warning disable EF1001 // Internal EF Core API usage.
                            e.Property(t => t.Text).HasConversion(
                                    new ValueConverter<string?, string>(
                                        v => v ?? "<none>", v => v == "<none>" ? null : v, convertsNulls: true))
                                .IsConcurrencyToken();
#pragma warning restore EF1001 // Internal EF Core API usage.
                            break;
                    }
                }));

        var ticket = new Ticket { Id = 1, Name = "a" };
        switch (kind)
        {
            case TokenKind.EmptyTextAsNull:
                ticket.Text = special ? "" : "x";
                break;
            case TokenKind.ZeroAsNull:
                ticket.Number = special ? 0 : 5;
                break;
            default:
                ticket.Text = special ? null : "x";
                break;
        }

        // The condition is chosen from the value of the model, but the parameter has the value of the store
        var step = remove ? "The delete" : "The update";
        await (special
            ? KnownFailure.Run(
                "prolepsis-dotnet/efcore#444",
                $"{step} threw DbUpdateConcurrencyException for Ticket: The database operation was expected to affect 1 row(s), "
                + "but actually affected 0 row(s)",
                Body)
            : Body());

        async Task Body()
        {
            using var context = factory.CreateDbContext();
            context.Add(ticket);
            context.SaveChanges();

            if (remove)
            {
                context.Remove(ticket);
            }
            else
            {
                ticket.Name = "b";
            }

            // Nobody else has changed the row
            Assert.Equal(1, await SaveStepAsync(context, async: false, step));

            await AssertStoreAsync(factory, c => c.Set<Ticket>().Select(t => t.Name), remove ? [] : ["b"]);

            if (special && !remove && kind != TokenKind.NullAsText)
            {
                // These converters can't give "" or 0 back from null, so the tracked token differs from the one that a query reads
                Assert.Equal(EntityState.Unchanged, context.Entry(ticket).State);
                Assert.False(context.ChangeTracker.HasChanges());
                Assert.Equal(0, context.SaveChanges());
            }
            else
            {
                await AssertTrackedAsStoredAsync(context, expectedEntries: remove ? 0 : 1);
            }
        }
    }

    [Theory]
    [InlineData(TicketKind.Plain, TicketKind.Plain, false)]
    [InlineData(TicketKind.Stamped, TicketKind.Stamped, false)]
    [InlineData(TicketKind.Stamped, TicketKind.Stamped, true)]
    [InlineData(TicketKind.Stamped, TicketKind.Plain, false)]
    [InlineData(TicketKind.Stamped, TicketKind.Plain, true)]
    [InlineData(TicketKind.Plain, TicketKind.Stamped, false)]
    [InlineData(TicketKind.Stamped, TicketKind.Sealed, false)]
    [InlineData(TicketKind.Stamped, TicketKind.Sealed, true)]
    public virtual async Task Replace_row_with_another_type_of_the_hierarchy(TicketKind oldKind, TicketKind newKind, bool stale)
    {
        var factory = await CreateFactoryAsync(
            b =>
            {
                b.Entity<Voucher>(
                    e =>
                    {
                        e.ToTable("Vouchers");
                        e.Property(t => t.Id).ValueGeneratedNever();
                    });
                b.Entity<PlainVoucher>();
                b.Entity<StampedVoucher>().Property(t => t.Stamp).IsConcurrencyToken();
                b.Entity<SealedVoucher>().Property(t => t.Seal).IsConcurrencyToken();
            },
            seed: async context =>
            {
                context.Add(CreateVoucher(oldKind, "old", 5));
                await context.SaveChangesAsync();
            });

        var error = (oldKind, newKind, stale) switch
        {
            // The original value of the token is asked from the replaced entry, which doesn't have the property
            (TicketKind.Plain, TicketKind.Stamped, _)
                => "The property 'Stamp' belongs to the type 'StampedVoucher', but is being used with an instance of type 'PlainVoucher'",
            (TicketKind.Stamped, TicketKind.Sealed, _)
                => "The property 'Seal' belongs to the type 'SealedVoucher', but is being used with an instance of type 'StampedVoucher'",

            // The token of the replaced entity isn't checked
            (TicketKind.Stamped, TicketKind.Plain, true) => "Assert.Throws() Failure: No exception was thrown"
                + Environment.NewLine
                + "Expected: typeof(Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException)",
            _ => null
        };

        var issue = (newKind, stale) switch
        {
            (TicketKind.Plain, _) => "prolepsis-dotnet/efcore#511",
            (TicketKind.Sealed, true) => "prolepsis-dotnet/efcore#510, prolepsis-dotnet/efcore#511",
            _ => "prolepsis-dotnet/efcore#510"
        };

        await (error == null ? Body() : KnownFailure.Run(issue, error, Body));

        async Task Body()
        {
            using var context = factory.CreateDbContext();
            var old = await context.Set<Voucher>().SingleAsync();

            if (stale)
            {
                using var other = factory.CreateDbContext();
                await other.Database.ExecuteSqlRawAsync("UPDATE \"Vouchers\" SET \"Stamp\" = 6");
            }

            context.Remove(old);
            var replacement = CreateVoucher(newKind, "new", 9);
            context.Add(replacement);

            if (stale)
            {
                Assert.Throws<DbUpdateConcurrencyException>(() => context.SaveChanges());
                await AssertStoreAsync(factory, c => c.Set<Voucher>().Select(t => t.Name), "old");
                return;
            }

            context.SaveChanges();

            using (var other = factory.CreateDbContext())
            {
                var stored = await other.Set<Voucher>().SingleAsync();
                Assert.Equal(replacement.GetType(), stored.GetType());
                Assert.Equal("new", stored.Name);
                var stamp = await other.Database.SqlQueryRaw<int?>("SELECT \"Stamp\" AS \"Value\" FROM \"Vouchers\"").SingleAsync();
                var extra = await other.Database.SqlQueryRaw<string?>("SELECT \"Extra\" AS \"Value\" FROM \"Vouchers\"")
                    .SingleAsync();
                if (newKind == TicketKind.Stamped)
                {
                    Assert.Equal((9, "x"), (stamp, extra));
                }
                else if (oldKind == TicketKind.Stamped)
                {
                    // The row keeps the values of the columns that only the old type has
                    KnownFailure.Run(
                        "prolepsis-dotnet/efcore#633", "Columns of the replaced row: Stamp 5, Extra x",
                        () => Assert.True(
                            stamp == null && extra == null, $"Columns of the replaced row: Stamp {stamp}, Extra {extra}"));
                }
                else
                {
                    Assert.Equal((null, null), (stamp, extra));
                }

                Assert.Equal(
                    newKind == TicketKind.Sealed ? 9 : (int?)null,
                    await other.Database.SqlQueryRaw<int?>("SELECT \"Seal\" AS \"Value\" FROM \"Vouchers\"").SingleAsync());
            }

            await AssertTrackedAsStoredAsync(context);
        }
    }

    private static Voucher CreateVoucher(TicketKind kind, string name, int token)
        => kind switch
        {
            TicketKind.Plain => new PlainVoucher { Id = 1, Name = name },
            TicketKind.Stamped => new StampedVoucher { Id = 1, Name = name, Stamp = token, Extra = "x" },
            _ => new SealedVoucher { Id = 1, Name = name, Seal = token }
        };

    public enum TokenKind
    {
        EmptyTextAsNull,
        ZeroAsNull,
        NullAsText
    }

    public enum TicketKind
    {
        Plain,
        Stamped,
        Sealed
    }

    private Task<ContextFactory<DbContext>> CreateFactoryAsync(
        Action<ModelBuilder> onModelCreating,
        Func<DbContext, Task>? seed = null,
        IInterceptor? interceptor = null)
        => InitializeNonSharedTest<DbContext>(
            onModelCreating,
            onConfiguring: interceptor == null
                ? null
                // As for an application, where a result set that is left over is only logged
                : b => b.AddInterceptors(interceptor)
                    .ConfigureWarnings(w => w.Log(RelationalEventId.UnexpectedTrailingResultSetWhenSaving)),
            seed: seed);

    protected sealed class SuppressConcurrencyInterceptor : SaveChangesInterceptor
    {
        public int Suppressed { get; private set; }

        public override InterceptionResult ThrowingConcurrencyException(
            ConcurrencyExceptionEventData eventData,
            InterceptionResult result)
        {
            Suppressed++;
            return InterceptionResult.Suppress();
        }

        public override ValueTask<InterceptionResult> ThrowingConcurrencyExceptionAsync(
            ConcurrencyExceptionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            Suppressed++;
            return new ValueTask<InterceptionResult>(InterceptionResult.Suppress());
        }
    }

    protected class Counter
    {
        public int Id { get; set; }
        public int Amount { get; set; }
        public int Doubled { get; set; }
        public int Token { get; set; }
    }

    protected class Ticket
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? Text { get; set; }
        public int? Number { get; set; }
    }

    protected abstract class Voucher
    {
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    protected class PlainVoucher : Voucher;

    protected class StampedVoucher : Voucher
    {
        public int Stamp { get; set; }
        public string? Extra { get; set; }
    }

    protected class SealedVoucher : Voucher
    {
        public int Seal { get; set; }
    }
}
