// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.ObjectModel;

namespace Microsoft.EntityFrameworkCore.ChangeTracking;

/// <summary>
///     Variants of the tracking API that are rarely used, each followed by more steps and a save.
/// </summary>
public class TrackingVariantsTest
{
    private readonly string _databaseName = EntryTestContext.NewDatabaseName();

    public enum Loaded
    {
        Collection,
        ReferenceToPrincipal,
        ReferenceToDependent,
        ReferenceToUniquePrincipal
    }

    public static IEnumerable<object[]> LoadData
        => from navigation in Enum.GetValues<Loaded>()
           from options in new[] { LoadOptions.None, LoadOptions.ForceIdentityResolution }
           from tracked in new[] { false, true }
           from existing in new[] { false, true }
           from async in new[] { false, true }
           select new object[] { navigation, options, tracked, existing, async };

    // The navigation can already have an instance for one of the rows that are loaded. That one must stay, except when nothing is
    // tracked and there's no option: then the documentation says that there are duplicates.
    [Theory, MemberData(nameof(LoadData))]
    public async Task Load_with_options_and_then_track_and_save(
        Loaded navigation,
        LoadOptions options,
        bool tracked,
        bool existing,
        bool async)
    {
        EntryTestContext.Seed(
            BlogModel, _databaseName,
            new Blog
            {
                Id = 1,
                Name = "blog",
                Posts = [new Post { Id = 1, Title = "one" }, new Post { Id = 2, Title = "two" }],
                Detail = new Detail { Id = 5, Text = "detail" }
            });

        using (var context = EntryTestContext.Create(BlogModel, _databaseName))
        {
            object root = navigation switch
            {
                Loaded.ReferenceToPrincipal => context.Set<Post>().AsNoTracking().Single(e => e.Id == 1),
                Loaded.ReferenceToUniquePrincipal => context.Set<Detail>().AsNoTracking().Single(),
                _ => context.Set<Blog>().AsNoTracking().Single()
            };

            // Both ends are set, as they are after a query
            object? instance = null;
            if (existing)
            {
                switch (root)
                {
                    case Post post:
                        post.Blog = new Blog { Id = 1, Name = "mine", Posts = [post] };
                        instance = post.Blog;
                        break;
                    case Detail detail:
                        detail.Blog = new Blog { Id = 1, Name = "mine", Detail = detail };
                        instance = detail.Blog;
                        break;
                    case Blog blog when navigation == Loaded.Collection:
                        instance = new Post { Id = 1, Title = "mine", BlogId = 1, Blog = blog };
                        blog.Posts.Add((Post)instance);
                        break;
                    case Blog blog:
                        blog.Detail = new Detail { Id = 5, Text = "mine", BlogId = 1, Blog = blog };
                        instance = blog.Detail;
                        break;
                }
            }

            if (tracked)
            {
                context.Attach(root);
            }

            var entry = context.Entry(root).Navigation(
                navigation switch
                {
                    Loaded.Collection => nameof(Blog.Posts),
                    Loaded.ReferenceToDependent => nameof(Blog.Detail),
                    _ => nameof(Post.Blog)
                });
            entry.IsLoaded = existing && !entry.Metadata.IsCollection;
            var wasLoaded = entry.IsLoaded;
            if (async)
            {
                await entry.LoadAsync(options);
            }
            else
            {
                entry.Load(options);
            }

            Assert.True(entry.IsLoaded);
            Assert.Equal(tracked, context.ChangeTracker.Entries().Any());

            var hasDuplicate = navigation == Loaded.Collection && existing && !tracked && options == LoadOptions.None;
            switch (root)
            {
                case Post post:
                    Assert.Equal([1], post.Blog!.Posts.Select(p => p.Id));
                    Assert.Same(post, post.Blog.Posts[0]);
                    Assert.Equal(existing ? "mine" : "blog", post.Blog.Name);
                    break;
                case Detail detail:
                    Assert.Same(detail, detail.Blog!.Detail);
                    Assert.Equal(existing ? "mine" : "blog", detail.Blog.Name);
                    break;
                case Blog blog when navigation == Loaded.Collection:
                    Assert.Equal(hasDuplicate ? [1, 1, 2] : [1, 2], blog.Posts.Select(p => p.Id).Order());
                    Assert.All(blog.Posts, p => Assert.Same(blog, p.Blog));
                    if (existing)
                    {
                        Assert.Contains(blog.Posts, p => ReferenceEquals(p, instance));
                        Assert.Equal(hasDuplicate ? ["mine", "one", "two"] : ["mine", "two"], blog.Posts.Select(p => p.Title).Order());
                    }

                    break;
                case Blog blog:
                    Assert.Same(blog, blog.Detail!.Blog);
                    Assert.Equal(existing ? "mine" : "detail", blog.Detail.Text);
                    break;
            }

            Assert.Equal(existing && entry.Metadata.IsCollection == false, wasLoaded);
            if (hasDuplicate)
            {
                return;
            }

            // The loaded graph can be tracked as it is, and then a change of any part is saved
            context.Attach(root);
            Assert.Equal(navigation == Loaded.Collection ? 3 : 2, context.ChangeTracker.Entries().Count());
            Assert.Equal(0, context.SaveChanges());
            foreach (var part in context.ChangeTracker.Entries().Select(e => e.Entity).ToList())
            {
                switch (part)
                {
                    case Blog blog:
                        blog.Name = "changed";
                        break;
                    case Post post:
                        post.Title = "changed";
                        break;
                    case Detail detail:
                        detail.Text = "changed";
                        break;
                }
            }

            Assert.Equal(navigation == Loaded.Collection ? 3 : 2, context.SaveChanges());
            Assert.Equal(0, context.SaveChanges());
        }

        using var newContext = EntryTestContext.Create(BlogModel, _databaseName);
        var stored = newContext.Set<Blog>().Include(e => e.Posts).Include(e => e.Detail).Single();
        Assert.Equal("changed", stored.Name);
        Assert.Equal(
            navigation switch
            {
                Loaded.Collection => ["changed", "changed"],
                Loaded.ReferenceToPrincipal => ["changed", "two"],
                _ => new[] { "one", "two" }
            }, stored.Posts.OrderBy(e => e.Id).Select(e => e.Title));
        Assert.Equal(navigation is Loaded.Collection or Loaded.ReferenceToPrincipal ? "detail" : "changed", stored.Detail!.Text);
    }

    public static IEnumerable<object[]> GraphData
        => from how in new[] { "Add", "AddAsync", "AddRange", "AddRangeAsync", "set AddAsync", "set AddRangeAsync", "Attach", "Update" }
           from equalByValue in new[] { false, true }
           from interceptor in new[] { "none", "ignore", "update" }
           select new object[] { how, equalByValue, interceptor };

    // The graph has two more instances for a node that is tracked, each with a child of its own
    [Theory, MemberData(nameof(GraphData))]
    public async Task Track_a_graph_with_duplicates_of_a_tracked_entity(string how, bool equalByValue, string interceptor)
    {
        var model = EntryTestContext.BuildModel(b => b.Entity<Node>().Property(e => e.Id).ValueGeneratedNever());
        EntryTestContext.Seed(model, _databaseName, NewNode(1, "stored"));

        IInterceptor[] interceptors = interceptor switch
        {
            "none" => [],
            "ignore" => [new IgnoringIdentityResolutionInterceptor()],
            _ => [new UpdatingIdentityResolutionInterceptor()]
        };
        using (var context = EntryTestContext.Create(model, _databaseName, interceptors))
        {
            var existing = context.Set<Node>().Single();
            var root = NewNode(10, "root");
            foreach (var childId in new[] { 21, 22 })
            {
                var duplicate = NewNode(1, "duplicate");
                duplicate.ParentId = 10;
                duplicate.Children.Add(NewNode(childId, "child"));
                root.Children.Add(duplicate);
            }

            if (interceptor == "none")
            {
                await Assert.ThrowsAsync<InvalidOperationException>(Track);
                return;
            }

            await Track();

            var state = how switch
            {
                "Attach" => EntityState.Unchanged,
                "Update" => EntityState.Modified,
                _ => EntityState.Added
            };
            var entries = context.ChangeTracker.Entries<Node>().ToDictionary(e => e.Entity.Id);
            var tracked = string.Join(", ", entries.Keys.Order());
            if (equalByValue && how.Contains("Async"))
            {
                // The asynchronous methods compare the instances that they have seen by value, so the second duplicate isn't visited
                KnownFailure.Run(
                    "prolepsis-dotnet/efcore#478", "Tracked: 1, 10, 21.",
                    () => Assert.True(tracked == "1, 10, 21, 22", $"Tracked: {tracked}."));
                return;
            }

            Assert.Equal("1, 10, 21, 22", tracked);
            Assert.Same(existing, entries[1].Entity);
            Assert.Equal([state, state, state], new[] { entries[10].State, entries[21].State, entries[22].State });

            // Only the interceptor takes the relationship to the parent over from the duplicates, by copying the key
            Assert.Equal(interceptor == "update" ? 10 : null, existing.ParentId);
            Assert.Same(interceptor == "update" ? root : null, existing.Parent);
            Assert.Equal(interceptor == "update" ? [existing] : [], root.Children);
            var children = string.Join(", ", existing.Children.Select(e => e.Id).Order());
            if (state != EntityState.Added)
            {
                // Add finds the parent of the new children, and the others leave them without one
                KnownFailure.Run(
                    "prolepsis-dotnet/efcore#572", "Children: .", () => Assert.True(children == "21, 22", $"Children: {children}."));
                return;
            }

            Assert.Equal("21, 22", children);
            Assert.All(existing.Children, e => Assert.Same(existing, e.Parent));

            context.SaveChanges();
            Assert.Equal(0, context.SaveChanges());

            async Task Track()
            {
                switch (how)
                {
                    case "Add":
                        context.Add(root);
                        break;
                    case "AddAsync":
                        await context.AddAsync(root);
                        break;
                    case "AddRange":
                        context.AddRange(root);
                        break;
                    case "AddRangeAsync":
                        await context.AddRangeAsync(root);
                        break;
                    case "set AddAsync":
                        await context.Set<Node>().AddAsync(root);
                        break;
                    case "set AddRangeAsync":
                        await context.Set<Node>().AddRangeAsync(new List<Node> { root });
                        break;
                    case "Attach":
                        context.Attach(root);
                        break;
                    default:
                        context.Update(root);
                        break;
                }
            }
        }

        using var newContext = EntryTestContext.Create(model, _databaseName);
        Assert.Equal(
            interceptor == "ignore"
                ? ["1  stored", "10  root", "21 1 child", "22 1 child"]
                : ["1 10 duplicate", "10  root", "21 1 child", "22 1 child"],
            newContext.Set<Node>().AsEnumerable().OrderBy(e => e.Id).Select(e => $"{e.Id} {e.ParentId} {e.Name}"));

        Node NewNode(int id, string name)
            => new(equalByValue) { Id = id, Name = name };
    }

    public static IEnumerable<object[]> RouteData
        => from member in new[] { nameof(Post.Title), nameof(Post.BlogId), nameof(Post.Blog) }
           from route in Enumerable.Range(0, 6)
           from detect in new[] { false, true }
           select new object[] { member, route, detect };

    // The same member through its name, its metadata, and the metadata of the base type, and then back through another route
    [Theory, MemberData(nameof(RouteData))]
    public void Set_a_member_through_one_route_and_back_through_another(string member, int route, bool detect)
    {
        EntryTestContext.Seed(
            BlogModel, _databaseName, new Blog { Id = 1, Posts = [new SpecialPost { Id = 1, Title = "one" }] }, new Blog { Id = 2 });

        using (var context = EntryTestContext.Create(BlogModel, _databaseName))
        {
            context.ChangeTracker.AutoDetectChangesEnabled = detect;
            var blogs = context.Set<Blog>().OrderBy(e => e.Id).ToList();
            var post = context.Set<Post>().Single();
            var newValue = member switch
            {
                nameof(Post.Title) => "changed",
                nameof(Post.BlogId) => 2,
                _ => (object)blogs[1]
            };
            var oldValue = GetEntry(route).CurrentValue;

            GetEntry(route).CurrentValue = newValue;
            AssertPost(true);
            Assert.Equal(EntityState.Modified, context.Entry(post).State);
            Assert.True(GetEntry(route + 1).IsModified);
            Assert.Equal(1, context.SaveChanges());
            AssertPost(true);
            AssertStored(true);

            GetEntry(route + 1).CurrentValue = oldValue;
            AssertPost(false);
            Assert.Equal(1, context.SaveChanges());
            Assert.Equal(0, context.SaveChanges());
            AssertPost(false);
            AssertStored(false);

            GetEntry(route + 2).CurrentValue = newValue;
            Assert.True(GetEntry(route + 3).IsModified);
            GetEntry(route + 3).IsModified = false;
            Assert.False(GetEntry(route + 4).IsModified);
            Assert.Equal(EntityState.Unchanged, context.Entry(post).State);
            Assert.Equal(1, post.BlogId);
            Assert.Equal("one", post.Title);
            Assert.Equal(0, context.SaveChanges());
            AssertStored(false);

            MemberEntry GetEntry(int number)
            {
                var entry = context.Entry((object)post);
                var derived = context.Model.FindEntityType(typeof(SpecialPost))!;
                var declaring = context.Model.FindEntityType(typeof(Post))!;
                return (number % 6) switch
                {
                    0 => entry.Member(member),
                    1 => entry.Member(derived.FindMember(member)!),
                    2 => entry.Members.Single(m => m.Metadata.Name == member),
                    3 when member == nameof(Post.Blog) => entry.Reference(declaring.FindNavigation(member)!),
                    3 => entry.Property(declaring.FindProperty(member)!),
                    4 when member == nameof(Post.Blog) => entry.Navigation(derived.FindNavigation(member)!),
                    4 => entry.Properties.Single(p => p.Metadata.Name == member),
                    _ when member == nameof(Post.Blog) => entry.References.Single(p => p.Metadata.Name == member),
                    _ => context.Entry(post).Property(member)
                };
            }

            void AssertPost(bool changed)
            {
                var isMoved = changed && member != nameof(Post.Title);
                Assert.Equal(changed && member == nameof(Post.Title) ? "changed" : "one", post.Title);
                Assert.Equal(isMoved ? 2 : 1, post.BlogId);
                Assert.Same(blogs[isMoved ? 1 : 0], post.Blog);
                Assert.Equal(isMoved ? [] : [post], blogs[0].Posts);
                Assert.Equal(isMoved ? [post] : [], blogs[1].Posts);
            }
        }

        void AssertStored(bool changed)
        {
            using var newContext = EntryTestContext.Create(BlogModel, _databaseName);
            var stored = newContext.Set<Post>().Single();
            Assert.Equal(changed && member == nameof(Post.Title) ? "changed" : "one", stored.Title);
            Assert.Equal(changed && member != nameof(Post.Title) ? 2 : 1, stored.BlogId);
        }
    }

    // Every sequence of steps on the local view, its observable collection and its binding list. All three, the count and the tracked
    // entities must agree after each step.
    [Theory, InlineData(false), InlineData(true)]
    public void Local_view_and_its_collections_agree_after_every_sequence_of_steps(bool early)
    {
        var steps = new (string Name, Func<LocalRun, bool> Act)[]
        {
            ("add to view", r => r.Do(() => r.View.Add(r.New()))),
            ("add to context", r => r.Do(() => r.Context.Add(r.New()))),
            ("add to observable", r => r.Do(() => r.Observable.Add(r.New()))),
            ("add to list", r => r.Do(() => r.List.Add(r.New()))),
            ("insert in observable", r => r.Do(() => r.Observable.Insert(0, r.New()))),
            ("add tracked entity to view", r => r.Tracked is { } blog && r.Do(() => r.View.Add(blog))),
            ("remove from view", r => r.Tracked is { } blog && r.Do(() => Assert.True(r.View.Remove(blog)))),
            ("remove from context", r => r.Tracked is { } blog && r.Do(() => r.Context.Remove(blog))),
            ("remove from observable", r => r.Tracked is { } blog && r.Do(() => Assert.True(r.Observable.Remove(blog)))),
            ("remove from list", r => r.Tracked is { } blog && r.Do(() => Assert.True(r.List.Remove(blog)))),
            ("replace in observable", r => r.Observable.Count > 0 && r.Do(() => r.Observable[0] = r.New())),
            ("move in observable", r => r.Observable.Count > 1 && r.Do(() => r.Observable.Move(0, 1))),
            ("clear view", r => r.Do(r.View.Clear)),
            ("clear observable", r => r.Do(r.Observable.Clear)),
            ("add deleted entity to view", r => r.Deleted is { } blog && r.Do(() => r.View.Add(blog))),
            ("add deleted entity to observable", r => r.Deleted is { } blog && r.Do(() => r.Observable.Add(blog))),
            ("keep deleted entity", r => r.Deleted is { } blog && r.Do(() => r.Context.Entry(blog).State = EntityState.Unchanged)),
            ("detach", r => r.Tracked is { } blog && r.Do(() => r.Context.Entry(blog).State = EntityState.Detached)),
            ("change", r => r.Tracked is { } blog && r.Do(() => blog.Name += "x")),
            ("query", r => r.Do(() => r.Context.Set<Blog>().Load())),
            ("accept", r => r.Do(r.Context.ChangeTracker.AcceptAllChanges))
        };

        EntryTestContext.Seed(BlogModel, _databaseName, new Blog { Id = 1 }, new Blog { Id = 2 }, new Blog { Id = 3 });
        var failures = new List<string>();
        var sequences = new List<int[]> { Array.Empty<int>() };
        for (var length = 0; length <= 3; length++)
        {
            var next = new List<int[]>();
            foreach (var sequence in sequences)
            {
                var (failure, applies) = Run(sequence);
                if (failure != null)
                {
                    failures.Add($"{string.Join(", ", sequence.Select(s => steps[s].Name))}: {failure}");
                }
                else if (applies)
                {
                    next.AddRange(Enumerable.Range(0, steps.Length).Select(s => sequence.Append(s).ToArray()));
                }
            }

            sequences = next;
        }

        Assert.True(
            failures.Count == 0,
            $"{failures.Count} failed:" + Environment.NewLine + string.Join(Environment.NewLine, failures.Take(60)));

        (string? Failure, bool Applies) Run(int[] sequence)
        {
            using var context = EntryTestContext.Create(BlogModel, _databaseName);
            context.Set<Blog>().Where(e => e.Id < 3).Load();
            var run = new LocalRun(context);
            if (early)
            {
                // The collections exist before the steps, so they are kept up to date by events
                _ = (run.Observable, run.List, run.View.Count);
            }

            foreach (var step in sequence)
            {
                try
                {
                    if (!steps[step].Act(run))
                    {
                        return (null, false);
                    }
                }
                catch (Exception exception)
                {
                    return ($"threw {exception.GetType().Name}: {exception.Message.ReplaceLineEndings(" ")}", false);
                }
            }

            var expected = Text(context.ChangeTracker.Entries<Blog>().Where(e => e.State != EntityState.Deleted).Select(e => e.Entity));
            var actual = new[]
            {
                ("view", Text(run.View)), ("observable", Text(run.Observable)), ("list", Text(run.List)),
                ("set", Text(context.Set<Blog>().Local))
            };
            var difference = string.Join(", ", actual.Where(a => a.Item2 != expected).Select(a => $"{a.Item1} has {a.Item2}"));
            var expectedCount = context.ChangeTracker.Entries<Blog>().Count(e => e.State != EntityState.Deleted);
            if (run.View.Count != expectedCount)
            {
                difference += $" count is {run.View.Count}";
            }

            return difference == "" ? (null, true) : ($"{difference} instead of {expected}", false);

            static string Text(IEnumerable<Blog> blogs)
                => "[" + string.Join(" ", blogs.Select(b => b.Id).Order()) + "]";
        }
    }

    private sealed class LocalRun(DbContext context)
    {
        private int _nextId = 100;

        public DbContext Context
            => context;

        public LocalView<Blog> View { get; } = context.Set<Blog>().Local;

        public ObservableCollection<Blog> Observable
            => View.ToObservableCollection();

        public System.ComponentModel.BindingList<Blog> List
            => View.ToBindingList();

        public Blog? Tracked
            => context.ChangeTracker.Entries<Blog>().Where(e => e.State != EntityState.Deleted).MinBy(e => e.Entity.Id)?.Entity;

        public Blog? Deleted
            => context.ChangeTracker.Entries<Blog>().Where(e => e.State == EntityState.Deleted).MinBy(e => e.Entity.Id)?.Entity;

        public Blog New()
            => new() { Id = _nextId++ };

        public bool Do(Action action)
        {
            action();
            return true;
        }
    }

    // After Reset, the view starts again with what is tracked
    [Fact]
    public void Local_view_that_was_reset_counts_the_tracked_entities()
    {
        using var context = EntryTestContext.Create(BlogModel, _databaseName);
        context.AttachRange(new Blog { Id = 1 }, new Blog { Id = 2 });
        var view = context.Set<Blog>().Local;
        var observable = view.ToObservableCollection();
        Assert.Equal(2, view.Count);

        view.Reset();

        Assert.Equal([1, 2], view.Select(e => e.Id).Order());

        // The new observable collection is empty, too, because it's created from a collection that says that it has nothing
        KnownFailure.Run(
            "prolepsis-dotnet/efcore#668", "Count is 0 after Reset, and the observable collection has 0 entities.", () =>
            {
                var newObservable = view.ToObservableCollection();
                Assert.NotSame(observable, newObservable);
                Assert.True(
                    view.Count == 2 && newObservable.Count == 2,
                    $"Count is {view.Count} after Reset, and the observable collection has {newObservable.Count} entities.");

                context.Add(new Blog { Id = 3 });
                Assert.Equal(3, view.Count);
                Assert.Equal(3, newObservable.Count);
            });
    }

    // The names of the properties of a complex type aren't names of properties of the entity
    [Theory, InlineData("current"), InlineData("original"), InlineData("clone")]
    public void TryGetValue_returns_false_for_the_name_of_a_nested_property(string which)
    {
        var model = EntryTestContext.BuildModel(
            b => b.Entity<WithPart>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.ComplexProperty(e => e.Part);
                }));
        using var context = EntryTestContext.Create(model, _databaseName);
        var entry = context.Attach(new WithPart { Id = 1, Name = "name", Part = new Part { Number = 7, Name = "part" } });
        var values = which switch
        {
            "current" => entry.CurrentValues,
            "original" => entry.OriginalValues,
            _ => entry.CurrentValues.Clone()
        };

        // Both have a "Name", and the one of the entity is meant
        Assert.True(values.TryGetValue<string>(nameof(WithPart.Name), out var name));
        Assert.Equal("name", name);

        var found = true;
        var exception = Record.Exception(() => found = values.TryGetValue<int>(nameof(Part.Number), out _));
        KnownFailure.Run(
            "prolepsis-dotnet/efcore#526", "TryGetValue threw InvalidOperationException.",
            () =>
            {
                Assert.True(exception == null, $"TryGetValue threw {exception?.GetType().Name}.");
                Assert.False(found);
            });
    }

    // As for other values, Unchanged says that the entity is in the database with the values that it has now
    [Theory, InlineData("to null"), InlineData("from null"), InlineData("struct to null"), InlineData("struct from null")]
    public void Added_entity_whose_optional_value_changed_to_or_from_null_has_no_changes_when_it_is_Unchanged(string change)
    {
        var model = EntryTestContext.BuildModel(
            b => b.Entity<WithOptional>(
                b =>
                {
                    b.Property(e => e.Id).ValueGeneratedNever();
                    b.ComplexProperty(e => e.Part);
                    b.ComplexProperty(e => e.Struct);
                }));
        using var context = EntryTestContext.Create(model, _databaseName);
        var entity = new WithOptional
        {
            Id = 1,
            Part = change == "to null" ? new Part { Number = 7 } : null,
            Struct = change == "struct to null" ? new PartStruct { Number = 7 } : null
        };
        var entry = context.Add(entity);
        switch (change)
        {
            case "to null":
                entity.Part = null;
                break;
            case "from null":
                entity.Part = new Part { Number = 8 };
                break;
            case "struct to null":
                entity.Struct = null;
                break;
            default:
                entity.Struct = new PartStruct { Number = 8 };
                break;
        }

        context.ChangeTracker.DetectChanges();
        entry.State = EntityState.Unchanged;

        // The original value of the complex property itself is still the one from before the change
        KnownFailure.Run(
            "prolepsis-dotnet/efcore#541", "The optional value is modified after the added entity was set to Unchanged.", () =>
            {
                AssertUnchanged();

                // Taking back a change of something else doesn't bring the old value back
                entity.Name = "changed";
                context.ChangeTracker.DetectChanges();
                entry.State = EntityState.Unchanged;
                Assert.Null(entity.Name);
                AssertUnchanged();
            });

        void AssertUnchanged()
        {
            Assert.False(
                context.ChangeTracker.HasChanges(), "The optional value is modified after the added entity was set to Unchanged.");
            Assert.Equal(change == "from null" ? 8 : null, entity.Part?.Number);
            Assert.Equal(change == "struct from null" ? 8 : null, entity.Struct?.Number);
        }
    }

    private static readonly IModel BlogModel = EntryTestContext.BuildModel(
        b =>
        {
            b.Entity<Blog>().Property(e => e.Id).ValueGeneratedNever();
            b.Entity<Post>().Property(e => e.Id).ValueGeneratedNever();
            b.Entity<SpecialPost>();
            b.Entity<Detail>().Property(e => e.Id).ValueGeneratedNever();
        });

    private class Blog
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public List<Post> Posts { get; set; } = [];
        public Detail? Detail { get; set; }
    }

    private class Post
    {
        public int Id { get; set; }
        public string? Title { get; set; }
        public int? BlogId { get; set; }
        public Blog? Blog { get; set; }
    }

    private class SpecialPost : Post
    {
        public string? Extra { get; set; }
    }

    private class Detail
    {
        public int Id { get; set; }
        public string? Text { get; set; }
        public int? BlogId { get; set; }
        public Blog? Blog { get; set; }
    }

    private class Node
    {
        private readonly bool _equalByValue;

        private Node()
        {
        }

        public Node(bool equalByValue)
            => _equalByValue = equalByValue;

        public int Id { get; set; }
        public string? Name { get; set; }
        public int? ParentId { get; set; }
        public Node? Parent { get; set; }
        public List<Node> Children { get; set; } = [];

        public override bool Equals(object? obj)
            => _equalByValue ? obj is Node node && node.Id == Id : ReferenceEquals(this, obj);

        public override int GetHashCode()
            => _equalByValue ? Id : base.GetHashCode();
    }

    private class WithPart
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public Part Part { get; set; } = null!;
    }

    private class WithOptional
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public Part? Part { get; set; }
        public PartStruct? Struct { get; set; }
    }

    private struct PartStruct
    {
        public int Number { get; set; }
    }

    private class Part
    {
        public int Number { get; set; }
        public string? Name { get; set; }
    }
}
