// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Saves changes to entities that are split into several tables, and to entities that share a table.
/// </summary>
public abstract class SharedTableShapesUpdatesTestBase(NonSharedFixture fixture) : ShapesUpdatesTestBase(fixture)
{
    public static readonly IEnumerable<object[]> FromQueryData = [[false], [true]];

    // Description, Stock and Codes are in the second table.
    private static void ConfigureProduct(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Product>(b =>
        {
            b.ToTable("Products");
            b.Property(e => e.Id).ValueGeneratedNever();
            b.ComplexProperty(e => e.Details);
            b.SplitToTable(
                "Extras", t =>
                {
                    t.Property(e => e.Description);
                    t.Property(e => e.Stock);
                    t.Property(e => e.Codes);
                });
        });

    private static Product CreateProduct(Action<Product>? change = null)
    {
        var product = new Product
        {
            Id = 1,
            Name = "p",
            Description = "d",
            Stock = 5,
            Codes = [1],
            Details = new Details { Text = "t", Number = 2 }
        };
        change?.Invoke(product);
        return product;
    }

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual async Task Change_values_in_each_table_of_a_split_entity(bool fromQuery)
    {
        var changes = new Action<Product>[]
        {
            p => p.Name = "n",
            p => p.Stock = 6,
            p => p.Codes.Add(2),
            p => (p.Name, p.Description) = ("m", "e"),
            p => (p.Description, p.Stock, p.Codes) = (null, null, []),
            p => p.Details = null,
            p => p.Details = new Details(),
            p => (p.Description, p.Stock) = ("", 0),
            p => (p.Name, p.Details) = (null, null)
        };

        await SaveAndCheck(
            ConfigureProduct,
            fromQuery,
            () => [CreateProduct()],
            changes.Select(
                (change, i) => new Step<Product>(
                    (_, l) => change(l[0]),
                    () => [CreateProduct(p => Array.ForEach(changes[..(i + 1)], c => c(p)))])).ToArray());
    }

    [Theory, InlineData("name", "stock"), InlineData("name", "name"), InlineData("stock", "name"), InlineData("stock", "stock")]
    public virtual async Task Concurrency_token_in_one_table_of_a_split_entity(string token, string changed)
    {
        var factory = await InitializeShapes(
            mb =>
            {
                ConfigureProduct(mb);
                if (token == "name")
                {
                    mb.Entity<Product>().Property(e => e.Name).IsConcurrencyToken();
                }
                else
                {
                    mb.Entity<Product>().Property(e => e.Stock).IsConcurrencyToken();
                }
            });
        await Insert(factory, CreateProduct());

        await using var context = factory.CreateDbContext();
        var product = await context.Set<Product>().SingleAsync();

        await using (var other = factory.CreateDbContext())
        {
            var theirs = await other.Set<Product>().SingleAsync();
            (theirs.Name, theirs.Stock) = token == "name" ? ("theirs", theirs.Stock) : (theirs.Name, 100);
            await other.SaveChangesAsync();
        }

        if (changed == "name")
        {
            product.Name = "mine";
        }
        else
        {
            product.Stock = 7;
        }

        Func<Task> test = async () =>
        {
            var thrown = false;
            try
            {
                await context.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                thrown = true;
            }

            Assert.True(thrown, "Saved although the token in the other table has changed.");
        };

        // A token is only checked when its table is written.
        await (token == changed
            ? test()
            : KnownFailure.Run("prolepsis-dotnet/efcore#628", "Saved although the token in the other table has changed.", test));
    }

    [Theory, InlineData("values"), InlineData("nulls"), InlineData("same")]
    public virtual async Task Replace_split_entity_with_the_same_key(string content)
    {
        Product CreateReplacement()
            => content switch
            {
                "values" => new Product { Id = 1, Name = "new", Description = "new d", Stock = 50, Codes = [5, 6] },
                "nulls" => new Product { Id = 1 },
                _ => CreateProduct()
            };

        var factory = await InitializeShapes(ConfigureProduct);
        await Insert(factory, CreateProduct());

        await using var context = factory.CreateDbContext();
        context.Remove(await context.Set<Product>().SingleAsync());
        context.Add(CreateReplacement());
        await context.SaveChangesAsync();

        await Check(factory, context, () => new[] { CreateReplacement() });
        Assert.Equal(1, await CountRows(factory, "Products"));
        Assert.Equal(1, await CountRows(factory, "Extras"));
    }

    [Theory, InlineData("change second table"), InlineData("change first table"), InlineData("delete")]
    public virtual async Task Save_split_entity_whose_second_row_is_missing(string operation)
    {
        var factory = await InitializeShapes(ConfigureProduct);
        await Insert(factory, CreateProduct());

        await using var context = factory.CreateDbContext();
        var product = await context.Set<Product>().SingleAsync();

        await using (var other = factory.CreateDbContext())
        {
            await other.Database.ExecuteSqlRawAsync("DELETE FROM \"Extras\"");
        }

        switch (operation)
        {
            case "change second table":
                product.Stock = 6;
                break;
            case "change first table":
                product.Name = "n";
                break;
            default:
                context.Remove(product);
                break;
        }

        if (operation == "change first table")
        {
            await context.SaveChangesAsync();
            Assert.Equal(["n"], await ReadColumn(factory, "Products", "Name"));
        }
        else
        {
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => context.SaveChangesAsync());
            Assert.Equal(1, await CountRows(factory, "Products"));
        }
    }

    // Header and Body share a table, and Body is split into a second one.
    private static void ConfigureSharedAndSplit(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Header>(b =>
        {
            b.ToTable("Documents");
            b.Property(e => e.Id).ValueGeneratedNever();
            b.Property(e => e.Title).HasColumnName("Title");
            b.HasOne(e => e.Body).WithOne().HasForeignKey<Body>(e => e.Id);
        });
        modelBuilder.Entity<Body>(b =>
        {
            b.ToTable("Documents");
            b.Property(e => e.Title).HasColumnName("Title");
            b.ComplexProperty(e => e.Details);
            b.SplitToTable("Pages", t => t.Property(e => e.Pages));
        });
    }

    private static Header CreateHeader(Action<Header>? change = null)
    {
        var header = new Header
        {
            Id = 1,
            Title = "t",
            Owner = "o",
            Body = new Body { Id = 1, Title = "t", Text = "x", Pages = 2, Kind = 1 }
        };
        change?.Invoke(header);
        return header;
    }

    [Theory, MemberData(nameof(FromQueryData))]
    public virtual Task Change_entities_that_share_a_table_and_are_split(bool fromQuery)
    {
        var changes = new Action<Header>[]
        {
            h => h.Body!.Text = null,
            h => h.Body!.Pages = 3,
            h => (h.Title, h.Body!.Title) = ("u", "u"),
            h => (h.Owner, h.Body!.Pages) = ("p", 4),
            h => h.Body!.Details = new Details { Number = 1 },
            h => h.Body!.Details = null,
            h => (h.Owner, h.Body!.Text, h.Body.Pages) = ("q", "", 0)
        };

        return SaveAndCheck(
            ConfigureSharedAndSplit,
            fromQuery,
            () => [CreateHeader()],
            q => q.Include(e => e.Body),
            changes.Select(
                (change, i) => new Step<Header>(
                    (_, l) => change(l[0]),
                    () => [CreateHeader(h => Array.ForEach(changes[..(i + 1)], c => c(h)))])).ToArray());
    }

    // The column is shared with the principal, which stays.
    [Theory, MemberData(nameof(FromQueryData))]
    public virtual async Task Remove_optional_dependent_that_shares_a_column_with_the_principal(bool fromQuery)
    {
        var factory = await InitializeShapes(ConfigureSharedAndSplit);
        await using var context = factory.CreateDbContext();
        Header header;
        if (fromQuery)
        {
            await Insert(factory, CreateHeader());
            header = await context.Set<Header>().Include(e => e.Body).SingleAsync();
        }
        else
        {
            header = CreateHeader();
            context.Add(header);
            await context.SaveChangesAsync();
        }

        header.Body = null;

        await KnownFailure.Run(
            "prolepsis-dotnet/efcore#143", "The value of the shared column is gone.", async () =>
            {
                await context.SaveChangesAsync();

                var title = Assert.Single(await ReadColumn(factory, "Documents", "Title"));
                Assert.True(title == "t", "The value of the shared column is gone.");
                await Check(factory, context, () => new[] { CreateHeader(h => h.Body = null) }, q => q.Include(e => e.Body));
            });
    }

    [Theory, InlineData("same", "same"), InlineData("one", "two"), InlineData("one", null), InlineData(null, "two")]
    public virtual async Task Change_shared_column_through_both_entities(string? header, string? body)
    {
        var factory = await InitializeShapes(ConfigureSharedAndSplit);
        await Insert(factory, CreateHeader());

        await using var context = factory.CreateDbContext();
        var document = await context.Set<Header>().Include(e => e.Body).SingleAsync();

        if (header != null)
        {
            document.Title = header;
        }

        if (body != null)
        {
            document.Body!.Title = body;
        }

        if (header != null && body != null && header != body)
        {
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync());
            Assert.Contains("Title", exception.Message);
            await CheckDatabase(factory, () => new[] { CreateHeader() }, q => q.Include(e => e.Body));
        }
        else
        {
            await context.SaveChangesAsync();
            Assert.Equal([header ?? body], await ReadColumn(factory, "Documents", "Title"));
            Assert.Equal(0, await context.SaveChangesAsync());
        }
    }

    // Only the dependent is tracked. The row is also the row of the principal, which must be kept, with the shared column.
    [Theory, InlineData("change"), InlineData("delete"), InlineData("delete stub"), InlineData("change stub")]
    public virtual async Task Save_dependent_in_shared_row_without_the_principal(string operation)
    {
        var factory = await InitializeShapes(ConfigureSharedAndSplit);
        await Insert(factory, CreateHeader());

        await using var context = factory.CreateDbContext();
        var stub = operation.EndsWith("stub", StringComparison.Ordinal);
        var body = stub ? new Body { Id = 1 } : await context.Set<Body>().SingleAsync();
        if (stub)
        {
            context.Attach(body);
        }

        if (operation.StartsWith("delete", StringComparison.Ordinal))
        {
            context.Remove(body);
        }
        else
        {
            body.Text = "new";
        }

        Func<Task> test = async () =>
        {
            await context.SaveChangesAsync();

            var rows = await CountRows(factory, "Documents");
            Assert.True(rows == 1, $"The row of the principal is gone: {rows} rows.");
            Assert.Equal(["o"], await ReadColumn(factory, "Documents", "Owner"));
            Assert.Equal(
                [operation.StartsWith("delete", StringComparison.Ordinal) ? null : "new"],
                await ReadColumn(factory, "Documents", "Text"));

            var title = Assert.Single(await ReadColumn(factory, "Documents", "Title"));
            Assert.True(title == "t", $"The principal's title was lost: {title ?? "NULL"}.");
        };

        // Deleting the dependent writes NULL to the shared column.
        await (operation.StartsWith("delete", StringComparison.Ordinal)
            ? KnownFailure.Run("prolepsis-dotnet/efcore#143", "The principal's title was lost: NULL.", test)
            : test());
    }

    // All values of the optional dependent are in its complex property.
    [Theory, MemberData(nameof(FromQueryData))]
    public virtual async Task Optional_dependent_with_values_only_in_its_complex_property(bool fromQuery)
    {
        var factory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: mb =>
            {
                mb.Entity<Header>(b =>
                {
                    b.ToTable("Documents");
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.HasOne(e => e.Body).WithOne().HasForeignKey<Body>(e => e.Id);
                });
                mb.Entity<Body>(b =>
                {
                    b.ToTable("Documents");
                    b.Ignore(e => e.Title);
                    b.Ignore(e => e.Text);
                    b.Ignore(e => e.Pages);
                    b.Ignore(e => e.Kind);
                    b.ComplexProperty(e => e.Details);
                });
            },
            onConfiguring: b => b.ConfigureWarnings(
                w => w.Throw(RelationalEventId.OptionalDependentWithAllNullPropertiesWarning)
                    .Ignore(RelationalEventId.OptionalDependentWithoutIdentifyingPropertyWarning)));

        Header CreateHeaderWithDetails(int number)
            => CreateHeader(h => h.Body = new Body { Id = 1, Details = new Details { Number = number } });

        await using var context = factory.CreateDbContext();
        Header header;
        if (fromQuery)
        {
            await Insert(factory, CreateHeaderWithDetails(0));
            header = await context.Set<Header>().Include(e => e.Body).SingleAsync();
        }
        else
        {
            header = CreateHeaderWithDetails(0);
            context.Add(header);
            await context.SaveChangesAsync();
        }

        // The dependent isn't all null, although its only value that isn't null is 0. There's no warning, and it's read back.
        await CheckNumber(0);
        header.Body!.Details!.Number = 7;
        await context.SaveChangesAsync();
        await CheckNumber(7);
        header.Body!.Details!.Number = 0;
        await context.SaveChangesAsync();
        await CheckNumber(0);

        async Task CheckNumber(int number)
        {
            await using var freshContext = factory.CreateDbContext();
            var stored = await freshContext.Set<Header>().Include(e => e.Body).SingleAsync();
            Assert.NotNull(stored.Body?.Details);
            Assert.Equal(number, stored.Body.Details.Number);
            Assert.Null(stored.Body.Details.Text);
            Assert.Equal(0, await context.SaveChangesAsync());
        }
    }

    public class Product
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? Description { get; set; }
        public int? Stock { get; set; }
        public List<int> Codes { get; set; } = [];
        public Details? Details { get; set; }
    }

    public class Details
    {
        public string? Text { get; set; }
        public int Number { get; set; }
    }

    public class Header
    {
        public int Id { get; set; }
        public string? Title { get; set; }
        public string? Owner { get; set; }
        public Body? Body { get; set; }
    }

    public class Body
    {
        public int Id { get; set; }
        public string? Title { get; set; }
        public string? Text { get; set; }
        public int Pages { get; set; }
        public int Kind { get; set; }
        public Details? Details { get; set; }
    }
}
