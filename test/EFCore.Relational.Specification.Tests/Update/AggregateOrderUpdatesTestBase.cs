// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Saves an entity with owned parts after several operations in one context: the parts are taken away and put back, the entity
///     is removed and the removal is taken back, and the same instances are used again. The parts are in tables or in JSON.
/// </summary>
public abstract class AggregateOrderUpdatesTestBase(NonSharedFixture fixture) : ShapesUpdatesTestBase(fixture)
{
    public static IEnumerable<object[]> PutBackData
        => from json in new[] { false, true }
           from scenario in PutBackScenarios
           from mode in new[] { "end", "detect", "save", "query" }
           // Not the new order of the elements of a JSON array
           where !json || scenario != "line removed, added back" || mode == "save"
           select new object[] { json, scenario, mode };

    private static readonly string[] PutBackScenarios =
    [
        "price null, back",
        "price replaced, back",
        "price null, new, back",
        "price null, back and changed",
        "ship null, back",
        "ship replaced, null, back",
        "ship replaced by one with the old spot",
        "line removed, added back",
        "line removed, new with same key",
        "line replaced with same key, back",
        "lines replaced, old list back",
        "lines cleared, filled again",
        "all parts taken away, all back"
    ];

    [Theory, MemberData(nameof(PutBackData))]
    public virtual async Task Part_that_is_taken_away_and_put_back(bool json, string scenario, string mode)
    {
        var factory = await InitializeOrders(json);

        await Marked(PutBackFailure(json, scenario, mode), () => TakeAwayAndPutBack(factory, json, scenario, mode));
    }

    // The expected text of the failure for the arguments that show a known bug
    protected virtual (string Issue, string Error)? PutBackFailure(bool json, string scenario, string mode)
    {
        // With owned types in JSON, the row is right after some steps but the entity has lost the part
        var found = json && mode is "detect" or "query" ? "Tracked is " : "Stored is ";

        // Setting a reference to null and back isn't found as a change, and the part that was deleted isn't restored
        var putBack = mode == "save" ? "prolepsis-dotnet/efcore#396" : "prolepsis-dotnet/efcore#396, prolepsis-dotnet/efcore#125";
        const string replacedBack = "prolepsis-dotnet/efcore#125";

        // The query takes the change away
        const string queried = "prolepsis-dotnet/efcore#258";

        switch (scenario)
        {
            case "price null, back" or "price null, back and changed" when mode != "end":
                return (putBack, Found(found, o => o.Price = null));
            case "price replaced, back" or "price null, new, back" when mode == "detect":
                return (replacedBack, Found(found, o => o.Price = null));
            case "price replaced, back" when mode == "query":
                return (queried, "No change of Price is pending after step 1.");
            case "price null, new, back" when mode == "query":
                return (queried, "No change of Price is pending after step 2.");
            case "ship null, back" when mode != "end":
            case "ship replaced, null, back" when mode == "detect":
                return (putBack, Found(found, o => o.Ship = null));
            case "ship replaced, null, back" when mode == "query":
            case "ship replaced by one with the old spot" when mode == "query":
                return (queried, "No change of Shipping is pending after step 1.");
            case "all parts taken away, all back" when mode != "end":
                return (putBack, Found(found, o => (o.Price, o.Ship) = (null, null)));
            case "line replaced with same key, back" when !json && mode == "query":
                return (queried, "No change of Line is pending after step 1.");
            case "line removed, new with same key" when !json && mode == "query":
                return (queried, "No change of Line is pending after step 2.");
            default:
                return null;
        }
    }

    private async Task TakeAwayAndPutBack(ContextFactory<DbContext> factory, bool json, string scenario, string mode)
    {
        using var context = factory.CreateDbContext();
        var order = await context.Set<Order>().SingleAsync(e => e.Id == 1);
        var price = order.Price!;
        var ship = order.Ship!;
        var spot = ship.Spot!;
        var list = order.Lines;
        var lines = list.ToArray();
        var expected = CreateOrder1();

        var steps = new List<Action>();
        switch (scenario)
        {
            case "price null, back":
                steps.Add(() => order.Price = null);
                steps.Add(() => order.Price = price);
                break;
            case "price replaced, back":
                steps.Add(() => order.Price = new Price { Amount = 99.0001m, Currency = "SEK" });
                steps.Add(() => order.Price = price);
                break;
            case "price null, new, back":
                steps.Add(() => order.Price = null);
                steps.Add(() => order.Price = new Price { Amount = 0m, Currency = null });
                steps.Add(() => order.Price = price);
                break;
            case "price null, back and changed":
                steps.Add(() => order.Price = null);
                steps.Add(
                    () =>
                    {
                        order.Price = price;
                        price.Amount = -0.0001m;
                    });
                expected.Price!.Amount = -0.0001m;
                break;
            case "ship null, back":
                steps.Add(() => order.Ship = null);
                steps.Add(() => order.Ship = ship);
                break;
            case "ship replaced, null, back":
                steps.Add(() => order.Ship = new Shipping { Street = "other", Day = DateOnly.MaxValue });
                steps.Add(() => order.Ship = null);
                steps.Add(() => order.Ship = ship);
                break;
            case "ship replaced by one with the old spot":
                steps.Add(() => order.Ship = new Shipping { Street = "moved", Day = DateOnly.MinValue, Spot = spot });
                expected.Ship = new Shipping { Street = "moved", Day = DateOnly.MinValue, Spot = new Spot { Lat = 59.9 } };
                break;
            case "line removed, added back":
                steps.Add(() => order.Lines.Remove(lines[0]));
                steps.Add(() => order.Lines.Add(lines[0]));
                expected.Lines = [expected.Lines[1], expected.Lines[2], expected.Lines[0]];
                break;
            case "line removed, new with same key":
                steps.Add(() => order.Lines.Remove(lines[1]));
                steps.Add(() => order.Lines.Add(new Line { No = 2, Sku = "new", Quantity = 4m }));
                expected.Lines = [expected.Lines[0], expected.Lines[2], new Line { No = 2, Sku = "new", Quantity = 4m }];
                break;
            case "line replaced with same key, back":
                steps.Add(() => order.Lines[0] = new Line { No = 1, Sku = "other", Quantity = null });
                steps.Add(() => order.Lines[0] = lines[0]);
                break;
            case "lines replaced, old list back":
                steps.Add(() => order.Lines = [new Line { No = 9, Sku = "nine" }]);
                steps.Add(() => order.Lines = list);
                break;
            case "lines cleared, filled again":
                steps.Add(() => order.Lines.Clear());
                steps.Add(() => order.Lines.AddRange(lines));
                break;
            default:
                steps.Add(
                    () =>
                    {
                        order.Price = null;
                        order.Ship = null;
                        order.Lines.Clear();
                    });
                steps.Add(
                    () =>
                    {
                        order.Price = price;
                        order.Ship = ship;
                        order.Lines.AddRange(lines);
                    });
                break;
        }

        for (var i = 0; i < steps.Count; i++)
        {
            steps[i]();
            switch (mode)
            {
                case "detect":
                    context.ChangeTracker.DetectChanges();
                    break;
                case "save":
                    await context.SaveChangesAsync();
                    break;
                case "query":
                    context.ChangeTracker.DetectChanges();
                    await context.Set<Order>().ToListAsync();
                    break;
            }

            // While a part differs from what is stored, something of its type is to be saved. Otherwise a later step can hide that
            // the change was lost.
            if (mode is "detect" or "query")
            {
                AssertPending(context, order, json, i + 1);
            }
        }

        await context.SaveChangesAsync();

        if (!json)
        {
            // The order of rows in a table is not stored
            order.Lines.Sort((a, b) => a.No - b.No);
            expected.Lines = [.. expected.Lines.OrderBy(l => l.No)];
        }

        await CheckOrders(factory, context, expected, CreateOrder2());
    }

    public static IEnumerable<object[]> UndoDeleteData
        => from parts in new[] { "tables", "JSON", "JSON, no lines" }
           from undo in new[]
           {
               "Unchanged", "Modified", "Update", "Reload", "Detached, Attach", "Detached, Update", "Detached, Unchanged"
           }
           from timing in new[] { CascadeTiming.Immediate, CascadeTiming.OnSaveChanges }
           // With OnSaveChanges nothing has happened to the parts when the removal is taken back, unless the entity is detached
           where undo.StartsWith("Detached", StringComparison.Ordinal)
               ? timing == CascadeTiming.Immediate && (parts != "JSON" || undo == "Detached, Unchanged")
               : timing == CascadeTiming.OnSaveChanges
           select new object[] { parts, undo, timing };

    [Theory, MemberData(nameof(UndoDeleteData))]
    public virtual async Task Removal_of_an_entity_with_parts_is_taken_back(string parts, string undo, CascadeTiming timing)
    {
        var factory = await InitializeOrders(parts != "tables", noLines: parts == "JSON, no lines");

        await Marked(UndoDeleteFailure(parts, undo, timing), () => TakeBackRemoval(factory, parts, undo, timing));
    }

    // When the removed entity is detached, its deleted parts stay tracked. The next save deletes them, or the entity loses them.
    protected virtual (string Issue, string Error)? UndoDeleteFailure(string parts, string undo, CascadeTiming timing)
    {
        if (timing == CascadeTiming.OnSaveChanges)
        {
            return null;
        }

        const string issue = "prolepsis-dotnet/efcore#133";
        return parts switch
        {
            "tables" => (issue, Found("Stored is ", RemoveParts)),
            "JSON" => (issue, "'Line.__synthesizedOrdinal' is part of a key and so cannot be modified"),
            // Only the entity itself is expected to be tracked
            _ when undo == "Detached, Unchanged" => null,
            _ => (issue, Found("Tracked is ", RemoveParts))
        };
    }

    // Setting the state of an entity doesn't change the state of others, and that is so for owned parts too: they were deleted with the
    // order and stay deleted. CascadeDeleteTiming.OnSaveChanges keeps them, as above (dotnet/efcore#19786).
    [Theory, InlineData("Unchanged"), InlineData("Modified"), InlineData("Update"), InlineData("Reload")]
    public virtual async Task Parts_in_tables_stay_deleted_when_the_removal_of_their_entity_is_taken_back(string undo)
    {
        var factory = await InitializeOrders(json: false);

        await TakeBackRemoval(factory, "tables", undo, CascadeTiming.Immediate, partsStayDeleted: true);
    }

    private async Task TakeBackRemoval(
        ContextFactory<DbContext> factory,
        string parts,
        string undo,
        CascadeTiming timing,
        bool partsStayDeleted = false)
    {
        using var context = factory.CreateDbContext();
        context.ChangeTracker.CascadeDeleteTiming = timing;
        var order = await context.Set<Order>().SingleAsync(e => e.Id == 1);

        context.Remove(order);
        var entry = context.Entry(order);
        switch (undo)
        {
            case "Unchanged":
                entry.State = EntityState.Unchanged;
                break;
            case "Modified":
                entry.State = EntityState.Modified;
                break;
            case "Update":
                context.Update(order);
                break;
            case "Reload":
                await entry.ReloadAsync();
                break;
            case "Detached, Attach":
                entry.State = EntityState.Detached;
                context.Attach(order);
                break;
            case "Detached, Update":
                entry.State = EntityState.Detached;
                context.Update(order);
                break;
            default:
                entry.State = EntityState.Detached;
                context.Entry(order).State = EntityState.Unchanged;
                break;
        }

        await context.SaveChangesAsync();

        var expected = CreateOrder1();
        if (parts == "JSON, no lines")
        {
            expected.Lines.Clear();
        }

        if (partsStayDeleted)
        {
            RemoveParts(expected);
        }

        if (undo == "Detached, Unchanged" && timing == CascadeTiming.Immediate)
        {
            // The parts were deleted with the entity, and setting State sets only the state of the single entity. So they are not
            // expected to be tracked again, but nothing may be lost.
            await AssertStored(factory, expected, CreateOrder2());
            Assert.Equal(EntityState.Unchanged, context.Entry(order).State);
            Assert.Equal(1, context.Entry(order).Property(e => e.Id).OriginalValue);
            Assert.Equal("first", context.Entry(order).Property(e => e.Name).OriginalValue);
            Assert.Equal(0, await context.SaveChangesAsync());
        }
        else
        {
            await CheckOrders(factory, context, expected, CreateOrder2());
        }
    }

    [Theory, InlineData(false, false), InlineData(false, true), InlineData(true, false), InlineData(true, true)]
    public virtual async Task Removed_entity_with_parts_that_is_detached_leaves_nothing_to_save(bool json, bool changeAnother)
    {
        var factory = await InitializeOrders(json);

        await Marked(DetachRemovedFailure(json, changeAnother), () => DetachRemoved(factory, changeAnother));
    }

    protected virtual (string Issue, string Error)? DetachRemovedFailure(bool json, bool changeAnother)
        => json ? null : ("prolepsis-dotnet/efcore#133", Found("Stored is ", RemoveParts));

    private async Task DetachRemoved(ContextFactory<DbContext> factory, bool changeAnother)
    {
        using var context = factory.CreateDbContext();
        var orders = await context.Set<Order>().OrderBy(e => e.Id).ToListAsync();

        context.Remove(orders[0]);
        context.Entry(orders[0]).State = EntityState.Detached;

        var expected2 = CreateOrder2();
        if (changeAnother)
        {
            orders[1].Price!.Currency = "DKK";
            expected2.Price!.Currency = "DKK";
        }

        await SaveOrFailAsync(context);

        await CheckOrders(factory, context, CreateOrder1(), expected2);
    }

    [Theory, InlineData(false, false), InlineData(false, true), InlineData(true, false), InlineData(true, true)]
    public virtual async Task Reload_of_an_entity_with_parts_whose_rows_are_gone(bool json, bool async)
    {
        var factory = await InitializeOrders(json);

        await Marked(ReloadGoneFailure(json, async), () => ReloadGone(factory, async));
    }

    protected virtual (string Issue, string Error)? ReloadGoneFailure(bool json, bool async)
        => json ? null : ("prolepsis-dotnet/efcore#133", "Saving failed for Line Deleted.");

    private async Task ReloadGone(ContextFactory<DbContext> factory, bool async)
    {
        using var context = factory.CreateDbContext();
        var orders = await context.Set<Order>().OrderBy(e => e.Id).ToListAsync();

        using (var other = factory.CreateDbContext())
        {
            other.Remove(await other.Set<Order>().SingleAsync(e => e.Id == 1));
            await other.SaveChangesAsync();
        }

        if (async)
        {
            await context.Entry(orders[0]).ReloadAsync();
        }
        else
        {
            context.Entry(orders[0]).Reload();
        }

        Assert.Equal(EntityState.Detached, context.Entry(orders[0]).State);

        orders[1].Name = "changed";
        var expected = CreateOrder2();
        expected.Name = "changed";

        await SaveOrFailAsync(context);

        await CheckOrders(factory, context, expected);
    }

    [Theory, InlineData(false, false), InlineData(false, true), InlineData(true, false), InlineData(true, true)]
    public virtual async Task Entity_whose_row_is_gone_is_added_again_after_the_conflict(bool json, bool partsFirst)
    {
        var factory = await InitializeOrders(json);

        await AddAgainAfterConflict(factory, partsFirst);
    }

    private async Task AddAgainAfterConflict(ContextFactory<DbContext> factory, bool partsFirst)
    {
        using var context = factory.CreateDbContext();
        var order = await context.Set<Order>().SingleAsync(e => e.Id == 1);

        using (var other = factory.CreateDbContext())
        {
            other.Remove(await other.Set<Order>().SingleAsync(e => e.Id == 1));
            await other.SaveChangesAsync();
        }

        order.Name = "mine";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => context.SaveChangesAsync());

        // The entity and all its parts are inserted again
        var entries = context.ChangeTracker.Entries().ToList();
        entries = entries.OrderBy(e => (e.Entity == order) == partsFirst).ToList();
        foreach (var entry in entries)
        {
            entry.State = EntityState.Added;
        }

        await context.SaveChangesAsync();

        var expected = CreateOrder1();
        expected.Name = "mine";
        await CheckOrders(factory, context, expected, CreateOrder2());
    }

    public static IEnumerable<object[]> AddAgainData
        => from json in new[] { false, true }
           from way in new[] { "Removed", "Detached", "Cleared" }
           select new object[] { json, way };

    [Theory, MemberData(nameof(AddAgainData))]
    public virtual async Task New_entity_with_parts_is_taken_out_and_added_again(bool json, string way)
    {
        var factory = await InitializeOrders(json);

        await TakeOutAndAddAgain(factory, way);
    }

    private async Task TakeOutAndAddAgain(ContextFactory<DbContext> factory, string way)
    {
        using var context = factory.CreateDbContext();
        var order = CreateOrder1();
        order.Id = 3;
        context.Add(order);

        switch (way)
        {
            case "Removed":
                context.Remove(order);
                break;
            case "Detached":
                context.Entry(order).State = EntityState.Detached;
                break;
            default:
                context.ChangeTracker.Clear();
                break;
        }

        Assert.Empty(context.ChangeTracker.Entries());

        context.Add(order);
        await context.SaveChangesAsync();

        var expected = CreateOrder1();
        expected.Id = 3;
        await CheckOrders(factory, context, CreateOrder1(), CreateOrder2(), expected);
    }

    public static IEnumerable<object[]> SavedAgainData
        => from json in new[] { false, true }
           from way in new[] { "removed and saved", "copy after Detached", "copy after Clear" }
           select new object[] { json, way };

    [Theory, MemberData(nameof(SavedAgainData))]
    public virtual async Task Saved_instances_are_added_again(bool json, string way)
    {
        var factory = await InitializeOrders(json);

        await AddSavedAgain(factory, way);
    }

    private async Task AddSavedAgain(ContextFactory<DbContext> factory, string way)
    {
        using var context = factory.CreateDbContext();
        var order = await context.Set<Order>().SingleAsync(e => e.Id == 1);
        var expected = new List<Order> { CreateOrder2() };

        switch (way)
        {
            case "removed and saved":
                context.Remove(order);
                await context.SaveChangesAsync();
                expected.Add(CreateOrder1());
                break;
            case "copy after Detached":
                context.Entry(order).State = EntityState.Detached;
                order.Id = 3;
                expected.Add(CreateOrder1());
                expected.Add(CreateOrder1());
                expected[2].Id = 3;
                break;
            default:
                context.ChangeTracker.Clear();
                order.Id = 3;
                expected.Add(CreateOrder1());
                expected.Add(CreateOrder1());
                expected[2].Id = 3;
                break;
        }

        context.Add(order);
        await context.SaveChangesAsync();

        await CheckOrders(factory, context, [.. expected]);
    }

    public static IEnumerable<object[]> ReplaceAndQueryData
        => from json in new[] { false, true }
           from part in new[] { "price", "ship", "line", "ship value" }
           from query in new[] { "all", "one", "no tracking" }
           select new object[] { json, part, query };

    [Theory, MemberData(nameof(ReplaceAndQueryData))]
    public virtual async Task Replaced_part_is_saved_when_its_owner_is_queried_first(bool json, string part, string query)
    {
        var factory = await InitializeOrders(json);

        await Marked(ReplaceAndQueryFailure(json, part, query), () => ReplaceAndQuery(factory, part, query));
    }

    protected virtual (string Issue, string Error)? ReplaceAndQueryFailure(bool json, string part, string query)
    {
        const string issue = "prolepsis-dotnet/efcore#258";
        return (part, query) switch
        {
            (_, "no tracking") => null,
            // Nothing is saved
            ("price", _) => (issue, Found("Stored is ", _ => { })),
            // The old part is kept, and what it owns is deleted
            ("ship", _) => (issue, Found("Stored is ", o => o.Ship!.Spot = null)),
            ("line", _) when !json => (issue, Found("Stored is ", _ => { })),
            _ => null
        };
    }

    private async Task ReplaceAndQuery(ContextFactory<DbContext> factory, string part, string query)
    {
        using var context = factory.CreateDbContext();
        var order = await context.Set<Order>().SingleAsync(e => e.Id == 1);
        var expected = CreateOrder1();

        switch (part)
        {
            case "price":
                order.Price = new Price { Amount = 0m, Currency = "" };
                expected.Price = new Price { Amount = 0m, Currency = "" };
                break;
            case "ship":
                order.Ship = new Shipping { Street = "new", Day = DateOnly.MinValue };
                expected.Ship = new Shipping { Street = "new", Day = DateOnly.MinValue };
                break;
            case "line":
                order.Lines[2] = new Line { No = 3, Sku = "new", Quantity = null, Code = Guid.Empty };
                expected.Lines[2] = new Line { No = 3, Sku = "new" };
                break;
            default:
                // Not a replacement: the same instance with another value
                order.Ship!.Street = "new";
                expected.Ship!.Street = "new";
                break;
        }

        context.ChangeTracker.DetectChanges();

        switch (query)
        {
            case "all":
                await context.Set<Order>().ToListAsync();
                break;
            case "one":
                await context.Set<Order>().SingleAsync(e => e.Id == 1);
                break;
            default:
                await context.Set<Order>().AsNoTracking().ToListAsync();
                break;
        }

        await context.SaveChangesAsync();

        await CheckOrders(factory, context, expected, CreateOrder2());
    }

    private static async Task SaveOrFailAsync(DbContext context)
    {
        try
        {
            await context.SaveChangesAsync();
        }
        catch (DbUpdateException e)
        {
            var entries = e.Entries.Select(x => $"{x.Metadata.ShortName()} {x.State}").Order(StringComparer.Ordinal);
            Assert.Fail($"Saving failed for {string.Join(", ", entries)}.");
        }
    }

    protected async Task<ContextFactory<DbContext>> InitializeOrders(bool json, bool noLines = false)
    {
        var factory = await InitializeShapes(
            modelBuilder => modelBuilder.Entity<Order>(b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.OwnsOne(
                    e => e.Price, p =>
                    {
                        p.Property(x => x.Amount).HasPrecision(12, 4);
                        if (json)
                        {
                            p.ToJson();
                        }
                    });
                b.OwnsOne(
                    e => e.Ship, s =>
                    {
                        if (json)
                        {
                            s.ToJson();
                        }
                        else
                        {
                            s.ToTable("Shipping");
                        }

                        s.OwnsOne(x => x.Spot);
                    });
                b.OwnsMany(
                    e => e.Lines, l =>
                    {
                        l.Property(x => x.Quantity).HasPrecision(12, 4);
                        if (json)
                        {
                            l.ToJson();
                        }
                        else
                        {
                            l.ToTable("Lines");
                            l.WithOwner().HasForeignKey("OrderId");
                            l.Property(x => x.No).ValueGeneratedNever();
                            l.HasKey("OrderId", "No");
                        }
                    });
            }));

        var first = CreateOrder1();
        if (noLines)
        {
            first.Lines.Clear();
        }

        await Insert(factory, first, CreateOrder2());

        return factory;
    }

    protected static Order CreateOrder1()
        => new()
        {
            Id = 1,
            Name = "first",
            Price = new Price { Amount = 12.5m, Currency = "EUR" },
            Ship = new Shipping { Street = "Main \"1\"", Day = new DateOnly(2024, 2, 29), Spot = new Spot { Lat = 59.9 } },
            Lines =
            [
                new Line { No = 1, Sku = "a", Quantity = 2m, Code = new Guid("c0a80101-1111-2222-3333-abcdefabcdef") },
                new Line { No = 2, Sku = "\u00e9", Quantity = null },
                new Line { No = 3, Sku = "", Quantity = 0.5m }
            ]
        };

    protected static Order CreateOrder2()
        => new()
        {
            Id = 2,
            Name = null,
            Price = new Price { Amount = 1m, Currency = "NOK" },
            Ship = new Shipping { Street = "Second", Day = new DateOnly(2000, 1, 1) },
            Lines = [new Line { No = 1, Sku = "z", Quantity = 1m }]
        };

    private static string DescribeOrder(Order order)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{order.Id}:{order.Name ?? "-"} price={DescribePrice(order.Price)} ship={DescribeShipping(order.Ship)}"
            + $" lines=[{string.Join(";", order.Lines.Select(DescribeLine))}]");

    private static string DescribePrice(Price? price)
        => price == null ? "-" : FormattableString.Invariant($"{price.Amount:0.####} {price.Currency ?? "-"}");

    private static string DescribeShipping(Shipping? ship)
        => ship == null ? "-" : FormattableString.Invariant($"{ship.Street} {ship.Day:yyyy-MM-dd} {ship.Spot?.Lat}");

    private static string DescribeOrders(IEnumerable<Order> orders)
        => string.Join(" | ", orders.OrderBy(o => o.Id).Select(DescribeOrder));

    private static void AssertPending(DbContext context, Order order, bool json, int step)
    {
        var stored = CreateOrder1();
        AssertPendingFor<Price>(order.Price?.Amount != stored.Price!.Amount || order.Price?.Currency != stored.Price.Currency);
        AssertPendingFor<Shipping>(order.Ship?.Street != stored.Ship!.Street || order.Ship?.Day != stored.Ship.Day);
        AssertPendingFor<Spot>(order.Ship?.Spot?.Lat != stored.Ship!.Spot!.Lat);

        // The order of rows in a table is not stored
        var lines = order.Lines.Select(DescribeLine);
        AssertPendingFor<Line>(!(json ? lines : lines.Order(StringComparer.Ordinal)).SequenceEqual(stored.Lines.Select(DescribeLine)));

        void AssertPendingFor<T>(bool differs)
            where T : class
            => Assert.True(
                !differs || context.ChangeTracker.Entries<T>().Any(e => e.State != EntityState.Unchanged),
                $"No change of {typeof(T).Name} is pending after step {step}.");
    }

    private static string DescribeLine(Line line)
        => FormattableString.Invariant($"{line.No},{line.Sku},{line.Quantity:0.####},{line.Code.ToString()[..4]}");

    // The whole text of the first order with the given damage, for the message of a known failure
    private static string Found(string where, Action<Order> damage)
    {
        var order = CreateOrder1();
        damage(order);

        return where + DescribeOrder(order);
    }

    private static void RemoveParts(Order order)
    {
        order.Price = null;
        order.Ship = null;
        order.Lines.Clear();
    }

    private static Task Marked((string Issue, string Error)? failure, Func<Task> test)
        => failure == null ? test() : KnownFailure.Run(failure.Value.Issue, failure.Value.Error, test);

    private static async Task AssertStored(ContextFactory<DbContext> factory, params Order[] expected)
    {
        using var context = factory.CreateDbContext();
        var stored = await context.Set<Order>().ToListAsync();
        var expectedText = DescribeOrders(expected);
        var storedText = DescribeOrders(stored);

        Assert.True(expectedText == storedText, $"Stored is {storedText}");
    }

    private async Task CheckOrders(ContextFactory<DbContext> factory, DbContext context, params Order[] expected)
    {
        await AssertStored(factory, expected);

        // Entities that this context never saw are not compared with the tracked ones
        var entities = context.ChangeTracker.Entries<Order>().Select(e => e.Entity).ToList();
        var tracked = entities.Select(e => e.Id).ToHashSet();
        var expectedText = DescribeOrders(expected.Where(o => tracked.Contains(o.Id)));
        var trackedText = DescribeOrders(entities);
        Assert.True(expectedText == trackedText, $"Tracked is {trackedText}");
        await Check<Order>(
            factory, context, () => expected.Where(o => tracked.Contains(o.Id)).ToArray(), q => q.Where(o => tracked.Contains(o.Id)));
    }

    public class Order
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public Price? Price { get; set; }
        public Shipping? Ship { get; set; }
        public List<Line> Lines { get; set; } = [];
    }

    public class Price
    {
        public decimal Amount { get; set; }
        public string? Currency { get; set; }
    }

    public class Shipping
    {
        public string? Street { get; set; }
        public DateOnly Day { get; set; }
        public Spot? Spot { get; set; }
    }

    public class Spot
    {
        public double Lat { get; set; }
    }

    public class Line
    {
        public int No { get; set; }
        public string? Sku { get; set; }
        public decimal? Quantity { get; set; }
        public Guid Code { get; set; }
    }
}
