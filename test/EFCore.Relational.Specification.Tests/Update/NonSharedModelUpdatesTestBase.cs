// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// ReSharper disable MethodHasAsyncOverload

namespace Microsoft.EntityFrameworkCore.Update;

public abstract class NonSharedModelUpdatesTestBase(NonSharedFixture fixture)
    : NonSharedModelTestBase(fixture), IClassFixture<NonSharedFixture>
{
    protected override string NonSharedStoreName
        => "NonSharedModelUpdatesTestBase";

    [Theory, MemberData(nameof(IsAsyncData))] // Issue #39596
    public virtual async Task Optional_complex_properties_on_sibling_types_sharing_columns_can_be_set_to_null(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: mb =>
            {
                mb.Entity<SharedComplexBase>().HasDiscriminator<int>("Discriminator")
                    .HasValue<SharedComplexA>(0)
                    .HasValue<SharedComplexB>(1);
                mb.Entity<SharedComplexBase>().Property(e => e.Id).ValueGeneratedNever();
                mb.Entity<SharedComplexA>().ComplexProperty(e => e.Value, ConfigureValue);
                mb.Entity<SharedComplexB>().ComplexProperty(e => e.Value, ConfigureValue);
                mb.Entity<SingleComplexBase>().HasDiscriminator<int>("Discriminator").HasValue<SingleComplex>(0);
                mb.Entity<SingleComplexBase>().Property(e => e.Id).ValueGeneratedNever();
                mb.Entity<SingleComplex>().ComplexProperty(e => e.Value, ConfigureValue);
                mb.Entity<PlainComplex>().Property(e => e.Id).ValueGeneratedNever();
                mb.Entity<PlainComplex>().ComplexProperty(e => e.Value, ConfigureValue);
            });

        await ExecuteWithStrategyInTransactionAsync(
            contextFactory,
            async context =>
            {
                context.AddRange(
                    new SharedComplexA { Id = 1, Value = new ComplexValue(1, 2, 3) },
                    new SharedComplexB { Id = 2, Value = new ComplexValue(4, 5, 6) },
                    new SharedComplexB { Id = 3, Value = new ComplexValue(7, 8, 9) },
                    new SingleComplex { Id = 4, Value = new ComplexValue(1, 2, 3) },
                    new PlainComplex { Id = 5, Value = new ComplexValue(1, 2, 3) });
                await context.SaveChangesAsync();
            },
            async context =>
            {
                (await context.Set<SharedComplexA>().SingleAsync()).Value = null;
                (await context.Set<SharedComplexB>().SingleAsync(e => e.Id == 2)).Value = null;
                (await context.Set<SingleComplex>().SingleAsync()).Value = null;
                (await context.Set<PlainComplex>().SingleAsync()).Value = null;

                if (async)
                {
                    await context.SaveChangesAsync();
                }
                else
                {
                    context.SaveChanges();
                }
            },
            async context =>
            {
                var a = await context.Set<SharedComplexA>().SingleAsync();
                Assert.Null(a.Value);
                Assert.Null((await context.Set<SharedComplexB>().SingleAsync(e => e.Id == 2)).Value);
                Assert.Equal(new ComplexValue(7, 8, 9), (await context.Set<SharedComplexB>().SingleAsync(e => e.Id == 3)).Value);
                Assert.Null((await context.Set<SingleComplex>().SingleAsync()).Value);
                Assert.Null((await context.Set<PlainComplex>().SingleAsync()).Value);

                a.Value = new ComplexValue(10, 11, 12);
                if (async)
                {
                    await context.SaveChangesAsync();
                }
                else
                {
                    context.SaveChanges();
                }
            },
            async context =>
                Assert.Equal(new ComplexValue(10, 11, 12), (await context.Set<SharedComplexA>().SingleAsync()).Value));

        static void ConfigureValue(ComplexPropertyBuilder<ComplexValue> builder)
        {
            builder.Property(e => e.Amount).HasColumnName("Amount").HasPrecision(18, 2);
            builder.Property(e => e.Error).HasColumnName("Error").HasPrecision(18, 2);
            builder.Property(e => e.Precision).HasColumnName("Precision");
        }
    }

    private abstract class SharedComplexBase
    {
        public int Id { get; set; }
    }

    private sealed class SharedComplexA : SharedComplexBase
    {
        public ComplexValue? Value { get; set; }
    }

    private sealed class SharedComplexB : SharedComplexBase
    {
        public ComplexValue? Value { get; set; }
    }

    private abstract class SingleComplexBase
    {
        public int Id { get; set; }
    }

    private sealed class SingleComplex : SingleComplexBase
    {
        public ComplexValue? Value { get; set; }
    }

    private sealed class PlainComplex
    {
        public int Id { get; set; }
        public ComplexValue? Value { get; set; }
    }

    private sealed record ComplexValue(decimal Amount, decimal Error, short Precision);

    [Theory, MemberData(nameof(IsAsyncData))] // Issue #29356
    public virtual async Task Principal_and_dependent_roundtrips_with_cycle_breaking(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: mb =>
            {
                mb.Entity<Author>(b => b.HasOne(a => a.AuthorsClub)
                    .WithMany()
                    .HasForeignKey(a => a.AuthorsClubId));

                mb.Entity<Book>(b => b.HasOne(book => book.Author)
                    .WithMany()
                    .HasForeignKey(book => book.AuthorId));
            });

        await ExecuteWithStrategyInTransactionAsync(
            contextFactory,
            async context =>
            {
                context.Add(
                    new Book { Author = new Author { Name = "Alice", AuthorsClub = new AuthorsClub { Name = "AC South" } } });

                await context.SaveChangesAsync();
            },
            async context =>
            {
                AuthorsClub authorsClubNorth = new() { Name = "AC North" };
                Author authorOfTheYear2023 = new() { Name = "Author of the year 2023", AuthorsClub = authorsClubNorth };
                context.Add(authorsClubNorth);
                context.Add(authorOfTheYear2023);

                var book = await context
                    .Set<Book>()
                    .Include(b => b.Author)
                    .SingleAsync();
                var authorOfTheYear2022 = book.Author!;
                book.Author = authorOfTheYear2023;

                context.Remove(authorOfTheYear2022);

                if (async)
                {
                    await context.SaveChangesAsync();
                }
                else
                {
                    context.SaveChanges();
                }
            });
    }

    private class AuthorsClub
    {
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    private class Author
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int AuthorsClubId { get; set; }
        public AuthorsClub? AuthorsClub { get; set; }
    }

    private class Book
    {
        public int Id { get; set; }
        public string? Title { get; set; }
        public int AuthorId { get; set; }
        public Author? Author { get; set; }
    }

    [Theory, MemberData(nameof(IsAsyncData))] // Issue #29379
    public virtual async Task DbUpdateException_Entries_is_correct_with_multiple_inserts(bool async)
    {
        var contextFactory =
            await InitializeNonSharedTest<DbContext>(onModelCreating: mb => mb.Entity<Blog>().HasIndex(b => b.Name).IsUnique());

        await ExecuteWithStrategyInTransactionAsync(
            contextFactory,
            async context =>
            {
                context.Add(new Blog { Name = "Blog2" });
                await context.SaveChangesAsync();
            },
            async context =>
            {
                context.Add(new Blog { Name = "Blog1" });
                context.Add(new Blog { Name = "Blog2" });
                context.Add(new Blog { Name = "Blog3" });

                var exception = async
                    ? await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync())
                    : Assert.Throws<DbUpdateException>(() => context.SaveChanges());

                var entry = Assert.Single(exception.Entries);

                Assert.Equal("Blog2", ((Blog)entry.Entity).Name);
            });
    }

    public class Blog
    {
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    [Theory, MemberData(nameof(IsAsyncData))] // Issue #38917
    public virtual async Task Reassigning_dependent_with_unique_FK_to_attached_entity_orders_updates_correctly(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: mb => mb.Entity<WorkItemGroup38917>()
                .HasOne(g => g.Color)
                .WithOne(c => c.Group)
                .HasForeignKey<RgbColor38917>("GroupId"),
            seed: async context =>
            {
                var group0 = new WorkItemGroup38917 { Name = "G0" };
                var group1 = new WorkItemGroup38917 { Name = "G1" };
                var color0 = new RgbColor38917 { Id = "0x9a79e4", DisplayName = "red" };
                var color1 = new RgbColor38917 { Id = "0xb4e6b9", DisplayName = "turquoise" };

                group0.Color = color0;
                group1.Color = color1;
                context.AddRange(group0, group1);

                await context.SaveChangesAsync();
            });

        await ExecuteWithStrategyInTransactionAsync(
            contextFactory,
            async context =>
            {
                var g1 = await context.Set<WorkItemGroup38917>()
                    .Include(g => g.Color)
                    .SingleAsync(g => g.Name == "G1");

                var c0 = new RgbColor38917 { Id = "0x9a79e4" };
                context.Attach(c0);
                g1.Color = c0;

                if (async)
                {
                    await context.SaveChangesAsync();
                }
                else
                {
                    context.SaveChanges();
                }
            },
            async context =>
            {
                var g1 = await context.Set<WorkItemGroup38917>()
                    .Include(g => g.Color)
                    .SingleAsync(g => g.Name == "G1");
                Assert.Equal("0x9a79e4", g1.Color!.Id);

                var g0 = await context.Set<WorkItemGroup38917>()
                    .Include(g => g.Color)
                    .SingleAsync(g => g.Name == "G0");
                Assert.Null(g0.Color);
            });
    }

    public class WorkItemGroup38917
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = "";
        public RgbColor38917? Color { get; set; }
    }

    public class RgbColor38917
    {
        public string Id { get; set; } = "";
        public string? DisplayName { get; set; }
        public WorkItemGroup38917? Group { get; set; }
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Update_entity_with_not_loaded_property_excludes_column_from_SQL(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: mb => mb.Entity<BlogWithDescription>(b => b.Property(e => e.Description).Metadata.IsAutoLoaded = false),
            seed: async context =>
            {
                context.Add(new BlogWithDescription { Name = "EF Blog", Description = "Original description" });
                await context.SaveChangesAsync();
            });

        await ExecuteWithStrategyInTransactionAsync(
            contextFactory,
            async context =>
            {
                var blog = new BlogWithDescription { Id = 1, Name = "Updated Blog" };
                context.Update(blog);

                var entry = context.Entry(blog);
                // Description starts as not-loaded (IsAutoLoaded = false)
                Assert.False(entry.Property(e => e.Description).IsLoaded);
                Assert.False(entry.Property(e => e.Description).IsModified);
                if (async)
                {
                    await context.SaveChangesAsync();
                }
                else
                {
                    context.SaveChanges();
                }
            },
            async context =>
            {
                var blog = await context.Set<BlogWithDescription>().SingleAsync();
                Assert.Equal("Updated Blog", blog.Name);

                // Description is not auto-loaded, so it should be null (sentinel) in the materialized entity
                Assert.Null(blog.Description);

                // Verify the data is correct in the database by explicitly projecting the non-auto-loaded property
                var description = await context.Set<BlogWithDescription>()
                    .Where(b => b.Description == "Original description")
                    .Select(b => b.Description)
                    .SingleAsync();
                Assert.Equal("Original description", description);
            });
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Save_and_query_with_partially_loaded_primitive_collection(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: mb => mb.Entity<BlogWithTags>(b =>
            {
                b.Property(e => e.Tags).Metadata.IsAutoLoaded = false;
                b.Property(e => e.Tags).Metadata.Sentinel = new List<string>();
            }),
            seed: async context =>
            {
                context.Add(new BlogWithTags { Name = "EF Blog", Tags = ["efcore", "dotnet"] });
                await context.SaveChangesAsync();
            });

        await ExecuteWithStrategyInTransactionAsync(
            contextFactory,
            async context =>
            {
                var blog = new BlogWithTags { Id = 1, Name = "Updated Blog" };
                context.Update(blog);

                var entry = context.Entry(blog);
                Assert.False(entry.Property(e => e.Tags).IsLoaded);
                Assert.False(entry.Property(e => e.Tags).IsModified);

                if (async)
                {
                    await context.SaveChangesAsync();
                }
                else
                {
                    context.SaveChanges();
                }
            },
            async context =>
            {
                var blog = await context.Set<BlogWithTags>().SingleAsync();
                Assert.Equal("Updated Blog", blog.Name);
                // Tags is not auto-loaded, so it should be the empty sentinel in the materialized entity
                Assert.Empty(blog.Tags);
            });
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Query_with_not_auto_loaded_property_tracked(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: mb => mb.Entity<BlogWithDescription>(b => b.Property(e => e.Description).Metadata.IsAutoLoaded = false),
            seed: async context =>
            {
                context.Add(new BlogWithDescription { Name = "EF Blog", Description = "Some description" });
                await context.SaveChangesAsync();
            });

        await ExecuteWithStrategyInTransactionAsync(
            contextFactory,
            async context =>
            {
                var blog = async
                    ? await context.Set<BlogWithDescription>().SingleAsync()
                    : context.Set<BlogWithDescription>().Single();

                // The non-auto-loaded property should not have been fetched
                Assert.Null(blog.Description);

                // The change tracker should know the property is not loaded
                var entry = context.Entry(blog);
                Assert.False(entry.Property(e => e.Description).IsLoaded);
            });
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Query_with_not_auto_loaded_property_no_tracking(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: mb => mb.Entity<BlogWithDescription>(b => b.Property(e => e.Description).Metadata.IsAutoLoaded = false),
            seed: async context =>
            {
                context.Add(new BlogWithDescription { Name = "EF Blog", Description = "Some description" });
                await context.SaveChangesAsync();
            });

        await ExecuteWithStrategyInTransactionAsync(
            contextFactory,
            async context =>
            {
                var blog = async
                    ? await context.Set<BlogWithDescription>().AsNoTracking().SingleAsync()
                    : context.Set<BlogWithDescription>().AsNoTracking().Single();

                // The non-auto-loaded property should not have been fetched, and retains its default/sentinel value
                Assert.Null(blog.Description);
            });
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Explicit_select_of_not_auto_loaded_property(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: mb => mb.Entity<BlogWithDescription>(b => b.Property(e => e.Description).Metadata.IsAutoLoaded = false),
            seed: async context =>
            {
                context.Add(new BlogWithDescription { Name = "EF Blog", Description = "Some description" });
                await context.SaveChangesAsync();
            });

        await ExecuteWithStrategyInTransactionAsync(
            contextFactory,
            async context =>
            {
                // Explicitly projecting the non-auto-loaded property should still work
                var description = async
                    ? await context.Set<BlogWithDescription>().Select(b => b.Description).SingleAsync()
                    : context.Set<BlogWithDescription>().Select(b => b.Description).Single();

                Assert.Equal("Some description", description);
            });
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Where_on_not_auto_loaded_property(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: mb => mb.Entity<BlogWithDescription>(b => b.Property(e => e.Description).Metadata.IsAutoLoaded = false),
            seed: async context =>
            {
                context.Add(new BlogWithDescription { Name = "EF Blog", Description = "Some description" });
                await context.SaveChangesAsync();
            });

        await ExecuteWithStrategyInTransactionAsync(
            contextFactory,
            async context =>
            {
                // Filtering on a non-auto-loaded property should work; the property must be available in the subquery
                var blog = async
                    ? await context.Set<BlogWithDescription>().Where(b => b.Description == "Some description").SingleAsync()
                    : context.Set<BlogWithDescription>().Where(b => b.Description == "Some description").Single();

                Assert.Equal("EF Blog", blog.Name);

                // The non-auto-loaded property should still not be in the entity projection
                Assert.Null(blog.Description);
            });
    }

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual async Task Query_with_not_auto_loaded_primitive_collection(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: mb => mb.Entity<BlogWithTags>(b =>
            {
                b.Property(e => e.Tags).Metadata.IsAutoLoaded = false;
                b.Property(e => e.Tags).Metadata.Sentinel = new List<string>();
            }),
            seed: async context =>
            {
                context.Add(new BlogWithTags { Name = "EF Blog", Tags = ["efcore", "dotnet"] });
                await context.SaveChangesAsync();
            });

        await ExecuteWithStrategyInTransactionAsync(
            contextFactory,
            async context =>
            {
                var blog = async
                    ? await context.Set<BlogWithTags>().SingleAsync()
                    : context.Set<BlogWithTags>().Single();

                // The non-auto-loaded primitive collection should not have been fetched
                Assert.Empty(blog.Tags);
            });
    }

    private class BlogWithDescription
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? Description { get; set; }
    }

    private class BlogWithTags
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public List<string> Tags { get; set; } = [];
    }

    [Theory, MemberData(nameof(IsAsyncData))] // Issue #36059
    public virtual async Task Replacing_owned_entity_with_FK_to_another_entity(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: mb =>
            {
                mb.Entity<Document36059>(b => b.OwnsOne(
                    d => d.File, fb =>
                    {
                        fb.Property(f => f.Id).ValueGeneratedNever();
                        fb.HasOne(f => f.Content)
                            .WithMany()
                            .HasForeignKey(f => f.ContentId)
                            .IsRequired()
                            .OnDelete(DeleteBehavior.Restrict);
                    }));

                mb.Entity<Content36059>(b => b.Property(c => c.Id).ValueGeneratedNever());
            });

        var oldContentId = Guid.NewGuid();
        var newContentId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var oldFileId = Guid.NewGuid();
        var newFileId = Guid.NewGuid();

        await ExecuteWithStrategyInTransactionAsync(
            contextFactory,
            async context =>
            {
                context.Add(
                    new Document36059
                    {
                        Id = documentId,
                        File = new File36059
                        {
                            Id = oldFileId,
                            Name = "old.jpg",
                            ContentId = oldContentId,
                            Content = new Content36059 { Id = oldContentId, Data = "initial" }
                        }
                    });

                await context.SaveChangesAsync();
            },
            async context =>
            {
                var document = await context.Set<Document36059>()
                    .Include(d => d.File)
                    .SingleAsync(d => d.Id == documentId);

                document.File = new File36059
                {
                    Id = newFileId,
                    Name = "new.png",
                    ContentId = newContentId,
                    Content = new Content36059 { Id = newContentId, Data = "updated" }
                };

                context.Set<Content36059>().Remove(new Content36059 { Id = oldContentId });

                if (async)
                {
                    await context.SaveChangesAsync();
                }
                else
                {
                    context.SaveChanges();
                }
            },
            async context =>
            {
                var document = await context.Set<Document36059>()
                    .Include(d => d.File)
                    .SingleAsync(d => d.Id == documentId);

                Assert.NotNull(document.File);
                Assert.Equal(newFileId, document.File.Id);
                Assert.Equal("new.png", document.File.Name);
                Assert.Equal(newContentId, document.File.ContentId);

                Assert.Null(await context.Set<Content36059>().SingleOrDefaultAsync(c => c.Id == oldContentId));
                Assert.NotNull(await context.Set<Content36059>().SingleOrDefaultAsync(c => c.Id == newContentId));
            });
    }

    private class Document36059
    {
        public Guid Id { get; set; }
        public File36059? File { get; set; }
    }

    private class File36059
    {
        public Guid Id { get; set; }
        public required string Name { get; set; }
        public Guid ContentId { get; set; }
        public required Content36059 Content { get; set; }
    }

    private class Content36059
    {
        public Guid Id { get; set; }
        public string? Data { get; set; }
    }

    [Theory, MemberData(nameof(IsAsyncData))] // Issue #38300
    public virtual async Task Replacing_TPH_entity_in_collection_with_different_type_updates_discriminator(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: mb =>
            {
                mb.Entity<Plan38300>().HasMany(p => p.Commands).WithOne().HasForeignKey(c => c.OwnerId);
                mb.Entity<CommandA38300>();
                mb.Entity<CommandB38300>();
            });

        await ExecuteWithStrategyInTransactionAsync(
            contextFactory,
            async context =>
            {
                context.Add(new Plan38300 { Commands = { new CommandA38300 { Label = "Old", OnlyA = "A" } } });
                await context.SaveChangesAsync();
            },
            async context =>
            {
                var plan = await context.Set<Plan38300>().Include(p => p.Commands).SingleAsync();
                var oldCommand = plan.Commands.Single();
                plan.Commands.Remove(oldCommand);
                plan.Commands.Add(new CommandB38300 { Id = oldCommand.Id, Label = "New", OnlyB = "B" });

                if (async)
                {
                    await context.SaveChangesAsync();
                }
                else
                {
                    context.SaveChanges();
                }
            },
            async context =>
            {
                var plan = await context.Set<Plan38300>().Include(p => p.Commands).SingleAsync();
                var command = Assert.IsType<CommandB38300>(Assert.Single(plan.Commands));
                Assert.Equal("New", command.Label);
                Assert.Equal("B", command.OnlyB);
            });
    }

    [Theory, MemberData(nameof(IsAsyncData))] // Issue #38300
    public virtual async Task Replacing_TPH_entity_in_reference_with_different_type_updates_converted_discriminator(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: mb =>
            {
                mb.Entity<Step38300>().HasOne(s => s.Command).WithOne().HasForeignKey<Command38300>(c => c.OwnerId);
                mb.Entity<Command38300>().HasDiscriminator<CommandKind38300>("Kind")
                    .HasValue<CommandA38300>(CommandKind38300.A)
                    .HasValue<CommandB38300>(CommandKind38300.B);
                mb.Entity<Command38300>().Property<CommandKind38300>("Kind").HasConversion<string>();
            });

        await ExecuteWithStrategyInTransactionAsync(
            contextFactory,
            async context =>
            {
                context.Add(new Step38300 { Command = new CommandA38300 { Label = "Old", OnlyA = "A" } });
                await context.SaveChangesAsync();
            },
            async context =>
            {
                var step = await context.Set<Step38300>().Include(s => s.Command).SingleAsync();
                step.Command = new CommandB38300 { Id = step.Command!.Id, Label = "New", OnlyB = "B" };

                if (async)
                {
                    await context.SaveChangesAsync();
                }
                else
                {
                    context.SaveChanges();
                }
            },
            async context =>
            {
                var step = await context.Set<Step38300>().Include(s => s.Command).SingleAsync();
                var command = Assert.IsType<CommandB38300>(step.Command);
                Assert.Equal("New", command.Label);
                Assert.Equal("B", command.OnlyB);
            });
    }

    [Theory, MemberData(nameof(IsAsyncData))] // Issue #38300
    public virtual async Task Replacing_TPH_entity_in_collection_with_same_type_does_not_update_discriminator(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: mb =>
            {
                mb.Entity<Plan38300>().HasMany(p => p.Commands).WithOne().HasForeignKey(c => c.OwnerId);
                mb.Entity<Command38300>().HasDiscriminator(c => c.CommandType)
                    .HasValue<CommandA38300>("A")
                    .HasValue<CommandB38300>("B");
            });

        await ExecuteWithStrategyInTransactionAsync(
            contextFactory,
            async context =>
            {
                context.Add(new Plan38300 { Commands = { new CommandA38300 { Label = "Old", OnlyA = "A" } } });
                await context.SaveChangesAsync();
            },
            async context =>
            {
                var plan = await context.Set<Plan38300>().Include(p => p.Commands).SingleAsync();
                var oldCommand = plan.Commands.Single();
                plan.Commands.Remove(oldCommand);

                // The discriminator value doesn't match the type, and must not be written.
                plan.Commands.Add(new CommandA38300 { Id = oldCommand.Id, CommandType = "B", Label = "New", OnlyA = "A2" });

                if (async)
                {
                    await context.SaveChangesAsync();
                }
                else
                {
                    context.SaveChanges();
                }
            },
            async context =>
            {
                var plan = await context.Set<Plan38300>().Include(p => p.Commands).SingleAsync();
                var command = Assert.IsType<CommandA38300>(Assert.Single(plan.Commands));
                Assert.Equal("A", command.CommandType);
                Assert.Equal("New", command.Label);
                Assert.Equal("A2", command.OnlyA);
            });
    }

    [Theory, MemberData(nameof(IsAsyncData))] // Issue #38300
    public virtual Task Replacing_TPH_entity_with_different_type_updates_discriminator_to_default_value(bool async)
        => Replace_TPH_entity(
            mb => mb.Entity<Command38300>().HasDiscriminator<CommandKind38300>("Kind")
                .HasValue<CommandA38300>(CommandKind38300.B)
                .HasValue<CommandB38300>(CommandKind38300.A),
            (context, oldCommand) => context.Update(new CommandB38300 { Id = oldCommand.Id, Label = "New", OnlyB = "B" }),
            command =>
            {
                Assert.Equal("New", command.Label);
                Assert.Equal("B", Assert.IsType<CommandB38300>(command).OnlyB);
            },
            async);

    [Theory, MemberData(nameof(IsAsyncData))] // Issue #38300
    public virtual Task Replacing_TPH_entity_except_for_a_shared_property_updates_discriminator_to_default_value(bool async)
        => Replace_TPH_entity(
            mb => mb.Entity<Command38300>().HasDiscriminator<CommandKind38300>("Kind")
                .HasValue<CommandA38300>(CommandKind38300.B)
                .HasValue<CommandB38300>(CommandKind38300.A),
            (context, oldCommand) => context.Update(new CommandB38300 { Id = oldCommand.Id, Label = "New", OnlyB = "B" })
                .Property(c => c.Label).IsModified = false,
            command =>
            {
                Assert.Equal("Old", command.Label);
                Assert.Equal("B", Assert.IsType<CommandB38300>(command).OnlyB);
            },
            async);

    [Theory, MemberData(nameof(IsAsyncData))] // Issue #38300
    public virtual async Task Replacing_TPH_entity_in_collection_with_different_type_updates_discriminator_to_default_value(bool async)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: mb =>
            {
                mb.Entity<Plan38300>().HasMany(p => p.Commands).WithOne().HasForeignKey(c => c.OwnerId);
                mb.Entity<Command38300>().HasDiscriminator<int>("Kind")
                    .HasValue<CommandA38300>(1)
                    .HasValue<CommandB38300>(0);
            });

        await ExecuteWithStrategyInTransactionAsync(
            contextFactory,
            async context =>
            {
                context.Add(new Plan38300 { Commands = { new CommandA38300 { Label = "Old", OnlyA = "A" } } });
                await context.SaveChangesAsync();
            },
            async context =>
            {
                var plan = await context.Set<Plan38300>().Include(p => p.Commands).SingleAsync();
                var oldCommand = plan.Commands.Single();
                plan.Commands.Remove(oldCommand);
                plan.Commands.Add(new CommandB38300 { Id = oldCommand.Id, Label = "New", OnlyB = "B" });

                if (async)
                {
                    await context.SaveChangesAsync();
                }
                else
                {
                    context.SaveChanges();
                }
            },
            async context =>
            {
                var plan = await context.Set<Plan38300>().Include(p => p.Commands).SingleAsync();
                var command = Assert.IsType<CommandB38300>(Assert.Single(plan.Commands));
                Assert.Equal("New", command.Label);
                Assert.Equal("B", command.OnlyB);
            });
    }

    [Theory, MemberData(nameof(IsAsyncData))] // Issue #38300
    public virtual Task Replacing_TPH_entity_with_different_type_updates_discriminator_normalized_by_converter(bool async)
        => Replace_TPH_entity(
            mb =>
            {
                mb.Entity<Command38300>().HasDiscriminator(c => c.CommandType)
                    .HasValue<CommandA38300>("A")
                    .HasValue<CommandB38300>("B");
                mb.Entity<Command38300>().Property(c => c.CommandType).HasConversion(v => v!.ToUpperInvariant(), v => v);
            },
            (context, oldCommand)
                => context.Update(new CommandB38300 { Id = oldCommand.Id, CommandType = "b", Label = "New", OnlyB = "B" }),
            command =>
            {
                Assert.Equal("New", command.Label);
                Assert.Equal("B", Assert.IsType<CommandB38300>(command).OnlyB);
            },
            async);

    [Theory, MemberData(nameof(IsAsyncData))] // Issue #38300
    public virtual Task Replacing_TPH_entity_with_partly_modified_different_type_keeps_discriminator(bool async)
        => Replace_TPH_entity_with_partly_modified_different_type(
            mb => mb.Entity<Command38300>().HasDiscriminator<string>("Kind")
                .HasValue<CommandA38300>("A")
                .HasValue<CommandB38300>("B"),
            _ => { },
            async);

    [Theory, MemberData(nameof(IsAsyncData))] // Issue #38300
    public virtual Task Replacing_TPH_entity_with_partly_modified_different_type_keeps_value_type_discriminator(bool async)
        => Replace_TPH_entity_with_partly_modified_different_type(
            mb => mb.Entity<Command38300>().HasDiscriminator<int>("Kind")
                .HasValue<CommandA38300>(1)
                .HasValue<CommandB38300>(2),
            _ => { },
            async);

    [Theory, MemberData(nameof(IsAsyncData))] // Issue #38300
    public virtual Task Replacing_TPH_entity_with_partly_modified_different_type_does_not_write_wrong_discriminator(bool async)
        => Replace_TPH_entity_with_partly_modified_different_type(
            mb => mb.Entity<Command38300>().HasDiscriminator(c => c.CommandType)
                .HasValue<CommandA38300>("A")
                .HasValue<CommandB38300>("B"),
            c => c.CommandType = "C",
            async);

    [Theory, MemberData(nameof(IsAsyncData))] // Issue #38300
    public virtual Task Replacing_TPH_entity_with_partly_modified_different_type_does_not_write_default_discriminator(bool async)
        => Replace_TPH_entity_with_partly_modified_different_type(
            mb => mb.Entity<Command38300>().HasDiscriminator<int>("Kind")
                .HasValue<CommandA38300>(1)
                .HasValue<CommandB38300>(0),
            _ => { },
            async);

    // The row keeps its old type, because the discriminator is only set when no property was marked before.
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Replacing_TPH_entity_marked_as_modified_after_one_of_its_properties_updates_discriminator(bool async)
        => KnownFailure.Run(
            "prolepsis-dotnet/efcore#558",
            nameof(CommandA38300),
            () => Replace_TPH_entity(
                mb => mb.Entity<Command38300>().HasDiscriminator<int>("Kind")
                    .HasValue<CommandA38300>(1)
                    .HasValue<CommandB38300>(2),
                (context, oldCommand) =>
                {
                    var entry = context.Entry(new CommandB38300 { Id = oldCommand.Id, Label = "New", OnlyB = "B" });
                    entry.Property(c => c.Label).IsModified = true;
                    entry.State = EntityState.Modified;
                },
                command =>
                {
                    Assert.Equal("New", command.Label);
                    Assert.Equal("B", Assert.IsType<CommandB38300>(command).OnlyB);
                },
                async));

    private Task Replace_TPH_entity_with_partly_modified_different_type(
        Action<ModelBuilder> configureDiscriminator,
        Action<Command38300> configureReplacement,
        bool async)
        => Replace_TPH_entity(
            configureDiscriminator,
            (context, oldCommand) =>
            {
                // Only the label is modified, so the discriminator is never set for the new type.
                var newCommand = new CommandB38300 { Id = oldCommand.Id, Label = "New" };
                configureReplacement(newCommand);
                context.Entry(newCommand).Property(c => c.Label).IsModified = true;
            },
            command =>
            {
                Assert.Equal("New", command.Label);
                Assert.Equal("A", Assert.IsType<CommandA38300>(command).OnlyA);
            },
            async);

    private async Task Replace_TPH_entity(
        Action<ModelBuilder> configureDiscriminator,
        Action<DbContext, Command38300> replace,
        Action<Command38300> assert,
        bool async)
    {
        var contextFactory = await InitializeNonSharedTest<DbContext>(
            onModelCreating: mb =>
            {
                mb.Entity<Command38300>();
                mb.Entity<CommandA38300>();
                mb.Entity<CommandB38300>();
                configureDiscriminator(mb);
            });

        await ExecuteWithStrategyInTransactionAsync(
            contextFactory,
            async context =>
            {
                context.Add(new CommandA38300 { Label = "Old", OnlyA = "A" });
                await context.SaveChangesAsync();
            },
            async context =>
            {
                var oldCommand = await context.Set<Command38300>().SingleAsync();
                context.Remove(oldCommand);
                replace(context, oldCommand);

                if (async)
                {
                    await context.SaveChangesAsync();
                }
                else
                {
                    context.SaveChanges();
                }
            },
            async context => assert(await context.Set<Command38300>().SingleAsync()));
    }

    private class Plan38300
    {
        public int Id { get; set; }
        public List<Command38300> Commands { get; } = [];
    }

    private class Step38300
    {
        public int Id { get; set; }
        public Command38300? Command { get; set; }
    }

    private abstract class Command38300
    {
        public int Id { get; set; }
        public int OwnerId { get; set; }
        public string? CommandType { get; set; }
        public string? Label { get; set; }
    }

    private class CommandA38300 : Command38300
    {
        public string? OnlyA { get; set; }
    }

    private class CommandB38300 : Command38300
    {
        public string? OnlyB { get; set; }
    }

    private enum CommandKind38300
    {
        A,
        B
    }

    protected virtual Task ExecuteWithStrategyInTransactionAsync(
        ContextFactory<DbContext> contextFactory,
        Func<DbContext, Task> testOperation,
        Func<DbContext, Task>? nestedTestOperation1 = null,
        Func<DbContext, Task>? nestedTestOperation2 = null,
        Func<DbContext, Task>? nestedTestOperation3 = null)
        => TestHelpers.ExecuteWithStrategyInTransactionAsync(
            contextFactory.CreateDbContext, UseTransaction, testOperation, nestedTestOperation1, nestedTestOperation2,
            nestedTestOperation3);

    public void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction)
        => facade.UseTransaction(transaction.GetDbTransaction());

    protected TestSqlLoggerFactory TestSqlLoggerFactory
        => (TestSqlLoggerFactory)ListLoggerFactory;
}
