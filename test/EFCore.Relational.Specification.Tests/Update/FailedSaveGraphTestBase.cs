// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// ReSharper disable MethodHasAsyncOverload

using System.Data.Common;

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     A save fails after the database generated keys for a part of the graph, and is tried again in different ways.
///     The graph is always an order with a generated key, one more part that depends on the shape, and a gate that fails.
///     Where the commit fails instead, there is no gate, so that only the keys of the graph itself can go wrong.
/// </summary>
public abstract class FailedSaveGraphTestBase(NonSharedFixture fixture) : SavingTestBase(fixture)
{
    public enum Shape
    {
        Alone,
        Owned,
        NestedOwned,
        OwnedCollectionTable,
        OwnedJson,
        OwnedJsonCollection,
        SharedTable,
        Complex,
        ComplexJson,
        Split,
        Tpt,
        Tpc,
        Tph,
        ManyToMany,
        Children,
        SelfReference
    }

    public enum Retry
    {
        // Nothing fails
        None,
        Strategy,
        SaveAgain,
        SaveAgainWithoutDetectingChanges,
        SaveAgainInTransaction,
        DetachFailedEntity,
        ClearAndAddAgain
    }

    public static IEnumerable<object[]> AllShapes
        => Enum.GetValues<Shape>().Select(s => new object[] { s });

    public static IEnumerable<object[]> AllShapesAndRetries
        => from shape in Enum.GetValues<Shape>()
           from retry in Enum.GetValues<Retry>()
           from async in new[] { false, true }
           select new object[] { shape, retry, async };

    [Theory, MemberData(nameof(AllShapesAndRetries))]
    public virtual Task Insert_graph_after_failed_save(Shape shape, Retry retry, bool async)
        => RunAsync(nameof(Insert_graph_after_failed_save), shape, retry, () => InsertGraphAfterFailedSaveAsync(shape, retry, async));

    private async Task InsertGraphAfterFailedSaveAsync(Shape shape, Retry retry, bool async)
    {
        var interceptor = new FailingCommandInterceptor { FailWhen = s => s.Contains("INSERT") && s.Contains("Gates") };
        var factory = await CreateFactoryAsync(shape, retry == Retry.Strategy ? interceptor : null);

        using var context = factory.CreateDbContext();
        var order = CreateOrder(shape, "A");
        var gate = new Gate { Id = 2, Code = "taken", Order = order };
        context.Add(gate);

        var expected = $"A {CreatedPart(shape)}";
        if (retry is Retry.Strategy or Retry.None)
        {
            gate.Code = "free";
            interceptor.FailuresLeft = retry == Retry.Strategy ? 1 : 0;
            await SaveStepAsync(context, async, "The save");
            Assert.Equal(0, interceptor.FailuresLeft);
        }
        else
        {
            using var transaction = retry == Retry.SaveAgainInTransaction ? BeginTransactionWithSavepoints(context) : null;
            if (retry == Retry.SaveAgainWithoutDetectingChanges)
            {
                context.ChangeTracker.AutoDetectChangesEnabled = false;
            }

            await SaveFailsAsync<DbUpdateException>(context, async);

            switch (retry)
            {
                case Retry.DetachFailedEntity:
                    context.Entry(gate).State = EntityState.Detached;
                    break;
                case Retry.ClearAndAddAgain:
                    context.ChangeTracker.Clear();
                    gate.Code = "free";
                    context.Add(gate);
                    break;
                default:
                    gate.Code = "free";
                    break;
            }

            await SaveStepAsync(context, async, "The second save");
            transaction?.Commit();
        }

        if (retry != Retry.DetachFailedEntity)
        {
            Assert.Equal(order.Id, gate.OrderId);
        }

        await AssertOrdersAsync(factory, shape, expected);
        await AssertGatesAsync(
            factory, retry == Retry.DetachFailedEntity ? ["1 taken -"] : ["1 taken -", "2 free A"]);
        Assert.Equal(CreatedPart(shape), DescribePart(shape, order));

        context.ChangeTracker.AutoDetectChangesEnabled = true;
        await AssertTrackedAsStoredAsync(context);
    }

    [Theory, MemberData(nameof(AllShapesAndRetries))]
    public virtual Task Update_graph_after_failed_save(Shape shape, Retry retry, bool async)
        => RunAsync(nameof(Update_graph_after_failed_save), shape, retry, () => UpdateGraphAfterFailedSaveAsync(shape, retry, async));

    private async Task UpdateGraphAfterFailedSaveAsync(Shape shape, Retry retry, bool async)
    {
        if (retry == Retry.ClearAndAddAgain)
        {
            Assert.Skip("The order exists already, so it isn't added again");
        }

        var interceptor = new FailingCommandInterceptor { FailWhen = s => s.Contains("INSERT") && s.Contains("Gates") };
        var factory = await CreateFactoryAsync(shape, retry == Retry.Strategy ? interceptor : null);

        using (var context = factory.CreateDbContext())
        {
            context.Add(CreateOrder(shape, "A"));
            context.SaveChanges();
        }

        using (var context = factory.CreateDbContext())
        {
            var order = await LoadOrders(context, shape).SingleAsync();
            order.Name = "B";
            ChangePart(shape, order);

            // The new customer has a generated key, so the gate is saved after the changes of the order
            var gate = new Gate
            {
                Id = 2,
                Code = "taken",
                Order = order,
                Customer = new Customer { Name = "C" }
            };
            context.Add(gate);
            context.ChangeTracker.DetectChanges();

            if (retry is Retry.Strategy or Retry.None)
            {
                gate.Code = "free";
                interceptor.FailuresLeft = retry == Retry.Strategy ? 1 : 0;
                await SaveStepAsync(context, async, "The save");
                Assert.Equal(0, interceptor.FailuresLeft);
            }
            else
            {
                using var transaction = retry == Retry.SaveAgainInTransaction ? BeginTransactionWithSavepoints(context) : null;
                if (retry == Retry.SaveAgainWithoutDetectingChanges)
                {
                    context.ChangeTracker.AutoDetectChangesEnabled = false;
                }

                await SaveFailsAsync<DbUpdateException>(context, async);

                if (retry == Retry.DetachFailedEntity)
                {
                    context.Entry(gate).State = EntityState.Detached;
                }
                else
                {
                    gate.Code = "free";
                }

                await SaveStepAsync(context, async, "The second save");
                transaction?.Commit();
            }

            await AssertOrdersAsync(factory, shape, $"B {ChangedPart(shape)}");
            await AssertGatesAsync(
                factory, retry == Retry.DetachFailedEntity ? ["1 taken -"] : ["1 taken -", "2 free B C"]);
            Assert.Equal(ChangedPart(shape), DescribePart(shape, order));

            context.ChangeTracker.AutoDetectChangesEnabled = true;
            await AssertTrackedAsStoredAsync(context);
        }
    }

    public static IEnumerable<object[]> CommitFailureOfAnInsertData
        => AllShapesAndRetries.Where(
            d => (Retry)d[1] is Retry.Strategy or Retry.SaveAgain or Retry.SaveAgainWithoutDetectingChanges or Retry.ClearAndAddAgain);

    public static IEnumerable<object[]> CommitFailureOfAnUpdateData
        => CommitFailureOfAnInsertData.Where(d => (Retry)d[1] != Retry.ClearAndAddAgain);

    // Every row of the graph has been written when the save fails, and nothing outside of the graph is saved with it
    [Theory, MemberData(nameof(CommitFailureOfAnInsertData))]
    public virtual Task Insert_graph_after_failed_commit(Shape shape, Retry retry, bool async)
        => RunAsync(
            nameof(Insert_graph_after_failed_commit), shape, retry, async () =>
            {
                var interceptor = new FailingCommitInterceptor();
                var factory = await CreateFactoryAsync(shape, commitInterceptor: interceptor, strategy: retry == Retry.Strategy);

                using var context = factory.CreateDbContext();

                // Without this, a single command is saved without a transaction, and then there is no commit
                context.Database.AutoTransactionBehavior = AutoTransactionBehavior.Always;
                var order = CreateOrder(shape, "A");
                context.Add(order);
                await SaveWithFailedCommitAsync(context, interceptor, retry, async, () => context.Add(order));

                await AssertOrdersAsync(factory, shape, $"A {CreatedPart(shape)}");
                Assert.Equal(CreatedPart(shape), DescribePart(shape, order));
                context.ChangeTracker.AutoDetectChangesEnabled = true;
                await AssertTrackedAsStoredAsync(context);
            });

    [Theory, MemberData(nameof(CommitFailureOfAnUpdateData))]
    public virtual Task Update_graph_after_failed_commit(Shape shape, Retry retry, bool async)
        => RunAsync(
            nameof(Update_graph_after_failed_commit), shape, retry, async () =>
            {
                var interceptor = new FailingCommitInterceptor();
                var factory = await CreateFactoryAsync(shape, commitInterceptor: interceptor, strategy: retry == Retry.Strategy);

                using (var context = factory.CreateDbContext())
                {
                    context.Add(CreateOrder(shape, "A"));
                    context.SaveChanges();
                }

                using (var context = factory.CreateDbContext())
                {
                    context.Database.AutoTransactionBehavior = AutoTransactionBehavior.Always;
                    var order = await LoadOrders(context, shape).SingleAsync();
                    order.Name = "B";
                    ChangePart(shape, order);
                    context.ChangeTracker.DetectChanges();
                    await SaveWithFailedCommitAsync(context, interceptor, retry, async, addAgain: null);

                    await AssertOrdersAsync(factory, shape, $"B {ChangedPart(shape)}");
                    Assert.Equal(ChangedPart(shape), DescribePart(shape, order));
                    context.ChangeTracker.AutoDetectChangesEnabled = true;
                    await AssertTrackedAsStoredAsync(context);
                }
            });

    private static async Task SaveWithFailedCommitAsync(
        DbContext context,
        FailingCommitInterceptor interceptor,
        Retry retry,
        bool async,
        Action? addAgain)
    {
        interceptor.FailuresLeft = 1;
        if (retry != Retry.Strategy)
        {
            if (retry == Retry.SaveAgainWithoutDetectingChanges)
            {
                context.ChangeTracker.AutoDetectChangesEnabled = false;
            }

            await SaveFailsAsync<TransientTestException>(context, async);

            if (retry == Retry.ClearAndAddAgain)
            {
                context.ChangeTracker.Clear();
                addAgain!();
            }
        }

        await SaveStepAsync(context, async, retry == Retry.Strategy ? "The save" : "The second save");
        Assert.Equal(0, interceptor.FailuresLeft);
    }

    [Theory, MemberData(nameof(AllShapes))]
    public virtual Task Tracked_added_graph_is_as_before_after_failed_save(Shape shape)
        => RunAsync(
            nameof(Tracked_added_graph_is_as_before_after_failed_save), shape, null, () => TrackedAddedGraphAfterFailedSaveAsync(shape));

    private async Task TrackedAddedGraphAfterFailedSaveAsync(Shape shape)
    {
        var factory = await CreateFactoryAsync(shape);

        using var context = factory.CreateDbContext();
        var order = CreateOrder(shape, "A");
        context.Add(new Gate { Id = 2, Code = "taken", Order = order });
        var before = DescribeTracker(context);

        await SaveFailsAsync<DbUpdateException>(context, async: true);

        Assert.Equal(before, DescribeTracker(context));
        Assert.Equal(CreatedPart(shape), DescribePart(shape, order));
        Assert.Equal(0, order.Id);
        await AssertOrdersAsync(factory, shape);
    }

    [Theory, MemberData(nameof(AllShapes))]
    public virtual Task Tracked_changed_graph_is_as_before_after_failed_save(Shape shape)
        => RunAsync(
            nameof(Tracked_changed_graph_is_as_before_after_failed_save), shape, null,
            () => TrackedChangedGraphAfterFailedSaveAsync(shape));

    private async Task TrackedChangedGraphAfterFailedSaveAsync(Shape shape)
    {
        var factory = await CreateFactoryAsync(shape);

        using (var context = factory.CreateDbContext())
        {
            context.Add(CreateOrder(shape, "A"));
            context.SaveChanges();
        }

        using (var context = factory.CreateDbContext())
        {
            var order = await LoadOrders(context, shape).SingleAsync();

            // Only the order itself changes, so the other parts stay unchanged
            order.Name = "B";
            context.Add(
                new Gate
                {
                    Id = 2,
                    Code = "taken",
                    Order = order,
                    Customer = new Customer { Name = "C" }
                });
            var before = DescribeTracker(context);

            await SaveFailsAsync<DbUpdateException>(context, async: false);

            Assert.Equal(before, DescribeTracker(context));
            await AssertOrdersAsync(factory, shape, $"A {CreatedPart(shape)}");
        }
    }

    [Theory, MemberData(nameof(AllShapes))]
    public virtual Task Remove_graph_after_failed_save(Shape shape)
        => RunAsync(nameof(Remove_graph_after_failed_save), shape, null, () => RemoveGraphAfterFailedSaveAsync(shape));

    private async Task RemoveGraphAfterFailedSaveAsync(Shape shape)
    {
        var factory = await CreateFactoryAsync(shape);

        using (var context = factory.CreateDbContext())
        {
            context.Add(CreateOrder(shape, "A"));
            context.SaveChanges();
        }

        using (var context = factory.CreateDbContext())
        {
            var order = await LoadOrders(context, shape).SingleAsync();
            context.Remove(order);
            var gate = new Gate { Id = 2, Code = "taken", Customer = new Customer { Name = "C" } };
            context.Add(gate);

            await SaveFailsAsync<DbUpdateException>(context, async: true);
            await AssertOrdersAsync(factory, shape, $"A {CreatedPart(shape)}");

            gate.Code = "free";
            context.SaveChanges();

            await AssertOrdersAsync(factory, shape);
            await AssertGatesAsync(factory, "1 taken -", "2 free - C");
            await AssertTrackedAsStoredAsync(context);
        }
    }

    // Not the shapes with a part in the row of the order, or in JSON
    public static IEnumerable<object[]> ShapesWithoutSharedRow
        => Enum.GetValues<Shape>()
            .Except([Shape.Owned, Shape.NestedOwned, Shape.SharedTable, Shape.OwnedJson, Shape.OwnedJsonCollection])
            .Select(s => new object[] { s });

    [Theory, MemberData(nameof(ShapesWithoutSharedRow))]
    public virtual Task Save_twice_without_accepting_changes_after_rollback(Shape shape)
        => RunAsync(nameof(Save_twice_without_accepting_changes_after_rollback), shape, null, () => SaveTwiceWithoutAcceptingAsync(shape));

    private async Task SaveTwiceWithoutAcceptingAsync(Shape shape)
    {
        var factory = await CreateFactoryAsync(shape);

        using var context = factory.CreateDbContext();
        var order = CreateOrder(shape, "A");
        context.Add(new Gate { Id = 2, Code = "free", Order = order });

        using (context.Database.BeginTransaction())
        {
            context.SaveChanges(acceptAllChangesOnSuccess: false);
        }

        await AssertOrdersAsync(factory, shape);

        // Another row, so that the second save can't get the same generated key
        using (var otherContext = factory.CreateDbContext())
        {
            otherContext.Add(CreateOrder(shape, "Other"));
            otherContext.SaveChanges();
        }

        await SaveStepAsync(
            "The second save without accepting", () => Task.FromResult(context.SaveChanges(acceptAllChangesOnSuccess: false)));
        context.ChangeTracker.AcceptAllChanges();

        await AssertOrdersAsync(factory, shape, $"A {CreatedPart(shape)}", $"Other {CreatedPart(shape)}");
        await AssertGatesAsync(factory, "1 taken -", "2 free A");
        await AssertTrackedAsStoredAsync(context);
    }

    private Task RunAsync(string test, Shape shape, Retry? retry, Func<Task> body)
        => GetKnownError(test, shape, retry) is { } error
            ? KnownFailure.Run(
                test == nameof(Tracked_changed_graph_is_as_before_after_failed_save)
                    ? "prolepsis-dotnet/efcore#448"
                    : "prolepsis-dotnet/efcore#439",
                error, body)
            : body();

    /// <summary>
    ///     The error of a test that is known to fail. The value is only for the errors that are the same for all databases.
    /// </summary>
    protected virtual string? GetKnownError(string test, Shape shape, Retry? retry)
        => (test, shape) switch
        {
            // The dependent doesn't find its principal, so it is saved as a row of its own
            (nameof(Insert_graph_after_failed_save) or nameof(Insert_graph_after_failed_commit), Shape.Owned or Shape.NestedOwned)
                when WithoutDetectingChanges(retry) => NoRowUpdated(SaveStepName(retry), "Address"),
            (nameof(Insert_graph_after_failed_save) or nameof(Insert_graph_after_failed_commit), Shape.SharedTable)
                when WithoutDetectingChanges(retry) => NoRowUpdated(SaveStepName(retry), "Detail"),

            // The JSON document isn't written
            (nameof(Insert_graph_after_failed_commit), Shape.OwnedJson or Shape.OwnedJsonCollection)
                when WithoutDetectingChanges(retry) => "Actual:   \"A -\"",

            // The change inside of the element is lost
            (nameof(Update_graph_after_failed_save) or nameof(Update_graph_after_failed_commit), Shape.OwnedJsonCollection)
                when retry is Retry.SaveAgain or Retry.SaveAgainInTransaction or Retry.DetachFailedEntity
                => "Actual:   \"B Oslo, Bern\"",
            (nameof(Update_graph_after_failed_commit), Shape.OwnedJsonCollection)
                when WithoutDetectingChanges(retry) => "State of 'Address': Deleted",

            // An unchanged entity in the same row stays modified
            (nameof(Tracked_changed_graph_is_as_before_after_failed_save), Shape.Owned or Shape.NestedOwned)
                => "Address.City: Modified, current",
            (nameof(Tracked_changed_graph_is_as_before_after_failed_save), Shape.SharedTable)
                => "Detail.Id: Modified, current 1, original 1",
            _ => null
        };

    protected static string SaveStepName(Retry? retry)
        => retry == Retry.Strategy ? "The save" : "The second save";

    protected static string NoRowUpdated(string step, string entity)
        => $"{step} threw DbUpdateConcurrencyException for {entity}: The database operation was expected to affect 1 row(s), "
            + "but actually affected 0 row(s)";

    protected static bool WithoutDetectingChanges(Retry? retry)
        => retry is Retry.Strategy or Retry.SaveAgainWithoutDetectingChanges;

    // Without savepoints, the rows of the failed save stay in the transaction
    private static IDbContextTransaction BeginTransactionWithSavepoints(DbContext context)
    {
        var transaction = context.Database.BeginTransaction();
        if (!transaction.SupportsSavepoints)
        {
            transaction.Dispose();
            Assert.Skip("The connection doesn't support savepoints");
        }

        return transaction;
    }

    private async Task<ContextFactory<DbContext>> CreateFactoryAsync(
        Shape shape,
        FailingCommandInterceptor? interceptor = null,
        FailingCommitInterceptor? commitInterceptor = null,
        bool strategy = false)
        => await InitializeNonSharedTest<DbContext>(
            onModelCreating: b => ConfigureModel(b, shape),
            onConfiguring: b =>
            {
                if (interceptor != null)
                {
                    b.AddInterceptors(interceptor);
                }

                if (commitInterceptor != null)
                {
                    b.AddInterceptors(commitInterceptor);
                }

                if (interceptor != null
                    || strategy)
                {
                    ConfigureRelational(b, o => o.WithExecutionStrategyFactory(d => new RetryTransientTestExceptionStrategy(d)));
                }
            },
            seed: async context =>
            {
                context.Add(new Gate { Id = 1, Code = "taken" });
                await context.SaveChangesAsync();
            });

    private static void ConfigureModel(ModelBuilder modelBuilder, Shape shape)
    {
        modelBuilder.Entity<Customer>().ToTable("Customers");

        modelBuilder.Entity<Gate>(b =>
        {
            b.ToTable("Gates");
            b.Property(e => e.Id).ValueGeneratedNever();
            b.Property(e => e.Code).HasMaxLength(20);
            b.HasIndex(e => e.Code).IsUnique();
            b.HasOne(e => e.Order).WithMany().HasForeignKey(e => e.OrderId).OnDelete(DeleteBehavior.ClientSetNull);
        });

        modelBuilder.Entity<Order>(b =>
        {
            b.ToTable("Orders");

            switch (shape)
            {
                case Shape.Owned:
                    b.OwnsOne(e => e.Address, a => a.Ignore(e => e.Country));
                    break;
                case Shape.NestedOwned:
                    b.OwnsOne(e => e.Address, a => a.OwnsOne(e => e.Country));
                    break;
                case Shape.OwnedCollectionTable:
                    b.OwnsMany(
                        e => e.Addresses, a =>
                        {
                            a.ToTable("Addresses");
                            a.Property<int>("Id");
                            a.HasKey("Id");
                            a.Ignore(e => e.Country);
                        });
                    break;
                case Shape.OwnedJson:
                    b.OwnsOne(
                        e => e.Address, a =>
                        {
                            a.ToJson();
                            a.OwnsOne(e => e.Country);
                        });
                    break;
                case Shape.OwnedJsonCollection:
                    b.OwnsMany(
                        e => e.Addresses, a =>
                        {
                            a.ToJson();
                            a.OwnsOne(e => e.Country);
                        });
                    break;
                case Shape.SharedTable:
                    b.HasOne(e => e.Detail).WithOne().HasForeignKey<Detail>(e => e.Id);
                    b.Navigation(e => e.Detail).IsRequired();
                    break;
                case Shape.Complex:
                    b.ComplexProperty(e => e.Place);
                    break;
                case Shape.ComplexJson:
                    b.ComplexProperty(e => e.Place, p => p.ToJson());
                    break;
                case Shape.Split:
                    b.SplitToTable("OrderNotes", t => t.Property(e => e.Note));
                    break;
                case Shape.ManyToMany:
                    b.HasMany(e => e.Tags).WithMany();
                    break;
                case Shape.Children:
                    b.HasMany(e => e.Lines).WithOne().IsRequired();
                    break;
                case Shape.SelfReference:
                    b.HasMany(e => e.Parts).WithOne(e => e.Whole).OnDelete(DeleteBehavior.ClientCascade);
                    break;
            }

            if (shape is not (Shape.Owned or Shape.NestedOwned or Shape.OwnedJson))
            {
                b.Ignore(e => e.Address);
            }

            if (shape is not (Shape.OwnedCollectionTable or Shape.OwnedJsonCollection))
            {
                b.Ignore(e => e.Addresses);
            }

            if (shape is not (Shape.Complex or Shape.ComplexJson))
            {
                b.Ignore(e => e.Place);
            }

            if (shape != Shape.SharedTable)
            {
                b.Ignore(e => e.Detail);
            }

            if (shape != Shape.ManyToMany)
            {
                b.Ignore(e => e.Tags);
            }

            if (shape != Shape.Children)
            {
                b.Ignore(e => e.Lines);
            }

            if (shape != Shape.SelfReference)
            {
                b.Ignore(e => e.Parts);
                b.Ignore(e => e.Whole);
            }
        });

        switch (shape)
        {
            case Shape.SharedTable:
                modelBuilder.Entity<Detail>().ToTable("Orders");
                break;
            case Shape.Tpt:
                modelBuilder.Entity<RushOrder>().ToTable("RushOrders");
                break;
            case Shape.Tpc:
                modelBuilder.Entity<Order>().UseTpcMappingStrategy().Property(e => e.Id).ValueGeneratedOnAdd();
                modelBuilder.Entity<RushOrder>().ToTable("RushOrders");
                modelBuilder.Entity<Gate>().Ignore(e => e.Order);
                modelBuilder.Entity<Gate>().HasOne(e => e.RushOrder).WithMany().HasForeignKey(e => e.OrderId)
                    .OnDelete(DeleteBehavior.ClientSetNull);
                break;
            case Shape.Tph:
                modelBuilder.Entity<RushOrder>();
                break;
        }

        if (shape != Shape.Tpc)
        {
            modelBuilder.Entity<Gate>().Ignore(e => e.RushOrder);
        }
    }

    private static Order CreateOrder(Shape shape, string name)
        => shape switch
        {
            Shape.Alone => new Order { Name = name },
            Shape.Owned => new Order { Name = name, Address = new Address { City = "Rome" } },
            Shape.NestedOwned or Shape.OwnedJson
                => new Order { Name = name, Address = new Address { City = "Rome", Country = new Country { Code = 39 } } },
            Shape.OwnedCollectionTable
                => new Order { Name = name, Addresses = [new Address { City = "Rome" }, new Address { City = "Oslo" }] },
            Shape.OwnedJsonCollection => new Order
            {
                Name = name,
                Addresses =
                [
                    new Address { City = "Rome", Country = new Country { Code = 39 } }, new Address { City = "Oslo" }
                ]
            },
            Shape.SharedTable => new Order { Name = name, Detail = new Detail { Weight = 1.5 } },
            Shape.Complex or Shape.ComplexJson => new Order { Name = name, Place = new Place { Row = 1, Seat = "x" } },
            Shape.Split => new Order { Name = name, Note = "n1" },
            Shape.Tpt or Shape.Tpc or Shape.Tph => new RushOrder { Name = name, Priority = 7 },
            Shape.ManyToMany => new Order { Name = name, Tags = [new Tag { Text = "t1" }, new Tag { Text = "t2" }] },
            Shape.Children => new Order { Name = name, Lines = [new Line { Text = "l1" }, new Line { Text = "l2" }] },
            Shape.SelfReference
                => new Order { Name = name, Parts = [new Order { Name = "P1", Parts = [new Order { Name = "P2" }] }] },
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };

    private static string CreatedPart(Shape shape)
        => shape switch
        {
            Shape.Alone => "",
            Shape.Owned => "Rome",
            Shape.NestedOwned or Shape.OwnedJson => "Rome 39",
            Shape.OwnedCollectionTable => "Rome, Oslo",
            Shape.OwnedJsonCollection => "Rome 39, Oslo",
            Shape.SharedTable => "1.5",
            Shape.Complex or Shape.ComplexJson => "1x",
            Shape.Split => "n1",
            Shape.Tpt or Shape.Tpc or Shape.Tph => "7",
            Shape.ManyToMany => "t1, t2",
            Shape.Children => "l1, l2",
            Shape.SelfReference => "P1(P2)",
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };

    private static void ChangePart(Shape shape, Order order)
    {
        switch (shape)
        {
            case Shape.Owned:
                order.Address!.City = "Bern";
                break;
            case Shape.NestedOwned:
            case Shape.OwnedJson:
                order.Address = new Address { City = "Bern", Country = new Country { Code = 41 } };
                break;
            case Shape.OwnedCollectionTable:
                order.Addresses!.RemoveAt(0);
                order.Addresses.Add(new Address { City = "Bern" });
                break;
            case Shape.OwnedJsonCollection:
                order.Addresses!.RemoveAt(0);
                order.Addresses[0].Country = new Country { Code = 47 };
                order.Addresses.Add(new Address { City = "Bern" });
                break;
            case Shape.SharedTable:
                order.Detail!.Weight = 2.5;
                break;
            case Shape.Complex:
            case Shape.ComplexJson:
                order.Place = new Place { Row = 2, Seat = "y" };
                break;
            case Shape.Split:
                order.Note = "n2";
                break;
            case Shape.Tpt:
            case Shape.Tpc:
            case Shape.Tph:
                ((RushOrder)order).Priority = 8;
                break;
            case Shape.ManyToMany:
                order.Tags!.RemoveAt(0);
                order.Tags.Add(new Tag { Text = "t3" });
                break;
            case Shape.Children:
                order.Lines!.RemoveAt(0);
                order.Lines.Add(new Line { Text = "l3" });
                break;
            case Shape.SelfReference:
                order.Parts!.Add(new Order { Name = "P3" });
                break;
        }
    }

    private static string ChangedPart(Shape shape)
        => shape switch
        {
            Shape.Alone => "",
            Shape.Owned => "Bern",
            Shape.NestedOwned or Shape.OwnedJson => "Bern 41",
            Shape.OwnedCollectionTable => "Oslo, Bern",
            Shape.OwnedJsonCollection => "Oslo 47, Bern",
            Shape.SharedTable => "2.5",
            Shape.Complex or Shape.ComplexJson => "2y",
            Shape.Split => "n2",
            Shape.Tpt or Shape.Tpc or Shape.Tph => "8",
            Shape.ManyToMany => "t2, t3",
            Shape.Children => "l2, l3",
            Shape.SelfReference => "P1(P2), P3",
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };

    private static string DescribePart(Shape shape, Order order)
        => shape switch
        {
            Shape.Alone => "",
            Shape.Owned or Shape.NestedOwned or Shape.OwnedJson => DescribeAddress(order.Address),
            Shape.OwnedCollectionTable or Shape.OwnedJsonCollection => order.Addresses == null
                ? "-"
                : string.Join(", ", order.Addresses.Select(DescribeAddress)),
            Shape.SharedTable => Format(order.Detail?.Weight),
            Shape.Complex or Shape.ComplexJson => order.Place?.Row + order.Place?.Seat,
            Shape.Split => Format(order.Note).Trim('"'),
            Shape.Tpt or Shape.Tpc or Shape.Tph => Format(((RushOrder)order).Priority),
            Shape.ManyToMany => string.Join(", ", order.Tags!.Select(t => t.Text)),
            Shape.Children => string.Join(", ", order.Lines!.Select(t => t.Text)),
            Shape.SelfReference => string.Join(
                ", ", order.Parts!.Select(p => p.Parts is { Count: > 0 } ? $"{p.Name}({DescribePart(shape, p)})" : p.Name)),
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };

    private static string DescribeAddress(Address? address)
        => address == null
            ? "-"
            : address.Country == null
                ? address.City
                : $"{address.City} {address.Country.Code}";

    private static IQueryable<Order> LoadOrders(DbContext context, Shape shape)
        => shape switch
        {
            Shape.SharedTable => context.Set<Order>().Include(e => e.Detail),
            Shape.ManyToMany => context.Set<Order>().Include(e => e.Tags!.OrderBy(t => t.Text)),
            Shape.Children => context.Set<Order>().Include(e => e.Lines!.OrderBy(l => l.Text)),
            Shape.SelfReference => context.Set<Order>()
                .Include(e => e.Parts!.OrderBy(p => p.Name)).ThenInclude(e => e.Parts).Where(e => e.Whole == null),
            _ => context.Set<Order>()
        };

    private static async Task AssertOrdersAsync(ContextFactory<DbContext> factory, Shape shape, params string[] expected)
    {
        using var context = factory.CreateDbContext();
        var orders = await LoadOrders(context, shape).AsNoTracking().OrderBy(e => e.Name).ToListAsync();
        Assert.Equal(expected, orders.Select(o => $"{o.Name} {DescribePart(shape, o)}"));

        // The parts must not leave rows of their own behind
        switch (shape)
        {
            case Shape.Split:
                Assert.Equal(expected.Length, await CountRowsAsync(context, "OrderNotes"));
                goto default;
            case Shape.Tpt:
                Assert.Equal(expected.Length, await CountRowsAsync(context, "RushOrders"));
                goto default;
            case Shape.Tpc:
                Assert.Equal(expected.Length, await CountRowsAsync(context, "RushOrders"));
                Assert.Equal(0, await CountRowsAsync(context, "Orders"));
                break;
            case Shape.OwnedCollectionTable:
                Assert.Equal(expected.Length * 2, await CountRowsAsync(context, "Addresses"));
                goto default;
            case Shape.SelfReference:
                break;
            default:
                Assert.Equal(expected.Length, await CountRowsAsync(context, "Orders"));
                break;
        }
    }

    private static Task<int> CountRowsAsync(DbContext context, string table)
        => context.Database.SqlQueryRaw<int>($"SELECT COUNT(*) AS \"Value\" FROM \"{table}\"").SingleAsync();

    private static async Task AssertGatesAsync(ContextFactory<DbContext> factory, params string[] expected)
    {
        using var context = factory.CreateDbContext();
        var gates = await context.Set<Gate>().AsNoTracking().Include(e => e.Customer).OrderBy(e => e.Id).ToListAsync();
        var names = await context.Set<Order>().AsNoTracking().IgnoreAutoIncludes().Select(e => new { e.Id, e.Name }).ToListAsync();
        Assert.Equal(
            expected,
            gates.Select(g => $"{g.Id} {g.Code} {names.SingleOrDefault(n => n.Id == g.OrderId)?.Name ?? "-"}"
                + (g.Customer == null ? "" : $" {g.Customer.Name}")));
    }

    protected class Order
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? Note { get; set; }
        public Address? Address { get; set; }
        public List<Address>? Addresses { get; set; }
        public Detail? Detail { get; set; }
        public Place? Place { get; set; }
        public List<Tag>? Tags { get; set; }
        public List<Line>? Lines { get; set; }
        public Order? Whole { get; set; }
        public List<Order>? Parts { get; set; }
    }

    protected class RushOrder : Order
    {
        public int Priority { get; set; }
    }

    protected class Address
    {
        public string City { get; set; } = null!;
        public Country? Country { get; set; }
    }

    protected class Country
    {
        public int Code { get; set; }
    }

    protected class Detail
    {
        public int Id { get; set; }
        public double Weight { get; set; }
    }

    protected class Place
    {
        public int Row { get; set; }
        public string? Seat { get; set; }
    }

    protected class Tag
    {
        public int Id { get; set; }
        public string? Text { get; set; }
    }

    protected class Line
    {
        public int Id { get; set; }
        public string? Text { get; set; }
    }

    protected class Customer
    {
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    protected class Gate
    {
        private Order? _order;

        public int Id { get; set; }
        public string? Code { get; set; }
        public int? OrderId { get; set; }

        public Order? Order
        {
            get => _order;
            set => _order = value;
        }

        // The same reference, for a mapping that has no table for all orders
        public RushOrder? RushOrder
        {
            get => _order as RushOrder;
            set => _order = value;
        }

        public Customer? Customer { get; set; }
    }

    protected sealed class FailingCommitInterceptor : DbTransactionInterceptor
    {
        public int FailuresLeft { get; set; }

        public override InterceptionResult TransactionCommitting(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result)
        {
            FailIfLeft();
            return result;
        }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            FailIfLeft();
            return new ValueTask<InterceptionResult>(result);
        }

        private void FailIfLeft()
        {
            if (FailuresLeft > 0)
            {
                FailuresLeft--;
                throw new TransientTestException();
            }
        }
    }
}
