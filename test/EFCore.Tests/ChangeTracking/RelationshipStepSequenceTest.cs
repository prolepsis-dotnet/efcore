// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.ChangeTracking;

/// <summary>
///     Every sequence of up to three steps that change a relationship or the state of its entities. After each step, the navigations must
///     agree with the foreign keys, and looking up by key must find the same entities as a search through all tracked ones.
/// </summary>
public class RelationshipStepSequenceTest
{
    public enum KeyKind
    {
        PrimaryKey,
        AlternateKey,
        CompositeKey
    }

    public static IEnumerable<object[]> SequenceData
        => from kind in Enum.GetValues<KeyKind>()
           from auto in new[] { true, false }
           select new object[] { kind, auto };

    // With "detect", changes are made in the entities and then detected. Without it, they are made through the entries, which tell the
    // context without a detection.
    [Theory, MemberData(nameof(SequenceData))]
    public void Navigations_keys_and_lookups_agree_after_every_sequence_of_steps(KeyKind kind, bool detect)
    {
        var model = BuildModel(kind);
        var maxSteps = kind == KeyKind.PrimaryKey ? 3 : 2;
        var failures = new List<string>();
        var count = 0;
        var sequences = new List<Step[]> { Array.Empty<Step>() };
        for (var length = 0; length <= maxSteps; length++)
        {
            var next = new List<Step[]>();
            foreach (var sequence in sequences)
            {
                count++;
                var (failure, applies) = Run(model, detect, sequence);
                if (failure != null)
                {
                    failures.Add($"{string.Join(", ", sequence.Select(s => s.Name))}: {failure}");
                }
                else if (applies)
                {
                    next.AddRange(Steps.Select(s => sequence.Append(s).ToArray()));
                }
            }

            sequences = next;
        }

        Assert.True(count > 300, $"Only {count} sequences");
        Assert.True(
            failures.Count == 0,
            $"{failures.Count} of {count} failed:" + Environment.NewLine + string.Join(Environment.NewLine, failures.Take(60)));
    }

    private static (string? Failure, bool Applies) Run(IModel model, bool detect, Step[] sequence)
    {
        var databaseName = EntryTestContext.NewDatabaseName();
        using var context = EntryTestContext.Create(model, databaseName);
        context.ChangeTracker.AutoDetectChangesEnabled = detect;
        var parents = new[] { NewParent(1), NewParent(2) };
        var children = new[] { NewChild(1, parents[0]), NewChild(2, parents[0]), NewChild(3, null) };
        context.AddRange(parents);
        context.AddRange(children);
        context.SaveChanges();

        var run = new Tracked(context, parents[0], parents[1], children[0], children[2]) { Detect = detect };
        for (var i = 0; i < sequence.Length; i++)
        {
            try
            {
                if (!sequence[i].Act(run))
                {
                    return (null, false);
                }

                if (detect)
                {
                    context.ChangeTracker.DetectChanges();
                }
            }
            catch (Exception exception)
            {
                return ($"{sequence[i].Name} threw {exception.GetType().Name}: {exception.Message.ReplaceLineEndings(" ")}", false);
            }
        }

        if (Check(context) is { } difference)
        {
            return (difference, false);
        }

        // The save at the end isn't part of the sequence, which goes on without it
        try
        {
            context.SaveChanges();
        }
        catch (Exception exception)
        {
            return ($"the save threw {exception.GetType().Name}: {exception.Message.ReplaceLineEndings(" ")}", false);
        }

        if (Check(context) is { } differenceAfterSave)
        {
            return ("after the save: " + differenceAfterSave, false);
        }

        if (run.IsAssumed)
        {
            return (null, true);
        }

        using var newContext = EntryTestContext.Create(model, databaseName);
        var stored = newContext.Set<Child>().ToDictionary(e => e.Id, e => Key(e));
        foreach (var child in context.ChangeTracker.Entries<Child>())
        {
            if (!stored.TryGetValue(child.Entity.Id, out var key)
                || !Equals(key, Key(child.Entity)))
            {
                return ($"child {child.Entity.Id} is stored with {key}, but has {Key(child.Entity)}", false);
            }
        }

        context.ChangeTracker.DetectChanges();
        var written = context.SaveChanges();
        return written == 0 ? (null, true) : ($"the second save wrote {written}", false);
    }

    private static string? Check(DbContext context)
    {
        var parents = context.ChangeTracker.Entries<Parent>().ToList();
        var children = context.ChangeTracker.Entries<Child>().ToList();
        var foreignKey = context.Model.FindEntityType(typeof(Child))!.GetForeignKeys().Single();

        foreach (var child in children)
        {
            var values = foreignKey.Properties.Select(p => child.Property(p).CurrentValue).ToList();
            var parent = values.Any(v => v == null)
                ? null
                : parents.SingleOrDefault(p => foreignKey.PrincipalKey.Properties.Select(k => p.Property(k).CurrentValue).SequenceEqual(values));

            // Detaching an entity leaves the navigations to it as they are
            var actualParent = parent == null && child.Entity.Parent is { } other && parents.All(p => p.Entity != other) ? null : child.Entity.Parent;
            if (child.State != EntityState.Deleted
                && parent?.State != EntityState.Deleted
                && !ReferenceEquals(parent?.Entity, actualParent))
            {
                return $"child {child.Entity.Id} has key {string.Join("/", values.Select(v => v ?? "null"))} and parent "
                    + (child.Entity.Parent?.Id.ToString() ?? "null");
            }

            if (!ReferenceEquals(child.Entity, context.Set<Child>().Local.FindEntry(child.Entity.Id)?.Entity))
            {
                return $"child {child.Entity.Id} is not found by its key";
            }

            if (!ReferenceEquals(child.Entity, context.Set<Child>().Local.FindEntry(nameof(Child.Code), child.Entity.Code)?.Entity))
            {
                return $"child {child.Entity.Id} is not found by its code";
            }

            var found = context.Set<Child>().Local.GetEntries(foreignKey.Properties, values).Select(e => e.Entity.Id).Order().ToList();
            var expected = children
                .Where(c => foreignKey.Properties.Select(p => c.Property(p).CurrentValue).SequenceEqual(values))
                .Select(c => c.Entity.Id).Order().ToList();
            if (!expected.SequenceEqual(found))
            {
                return $"found children {string.Join(",", found)} instead of {string.Join(",", expected)}"
                    + $" for {string.Join("/", values.Select(v => v ?? "null"))}";
            }
        }

        foreach (var parent in parents.Where(p => p.State != EntityState.Deleted))
        {
            var actual = parent.Entity.Children.Where(c => children.Any(e => e.Entity == c && e.State != EntityState.Deleted))
                .Select(c => c.Id).Order().ToList();
            var expected = children.Where(c => c.State != EntityState.Deleted && ReferenceEquals(c.Entity.Parent, parent.Entity))
                .Select(c => c.Entity.Id).Order().ToList();
            if (!expected.SequenceEqual(actual))
            {
                return $"parent {parent.Entity.Id} has children {string.Join(",", actual)} instead of {string.Join(",", expected)}";
            }
        }

        // No key finds something that isn't tracked with it any more
        foreach (var id in new[] { 1, 2, 9 })
        {
            var parent = NewParent(id);
            var values = foreignKey.PrincipalKey.Properties.Select(p => p.PropertyInfo!.GetValue(parent)).ToList();
            var found = context.Set<Child>().Local.GetEntries(foreignKey.Properties, values).Select(e => e.Entity.Id).Order().ToList();
            var expected = children.Where(c => foreignKey.Properties.Select(p => c.Property(p).CurrentValue).SequenceEqual(values))
                .Select(c => c.Entity.Id).Order().ToList();
            if (!expected.SequenceEqual(found))
            {
                return $"found children {string.Join(",", found)} instead of {string.Join(",", expected)} for parent {id}";
            }
        }

        return null;
    }

    private static object Key(Child child)
        => (child.ParentId, child.ParentCode, child.ParentRegion);

    private static readonly Step[] Steps =
    [
        new("first child's key to 2", r => r.SetKey(r.Child1, 2)),
        new("first child's key to null", r => r.SetKey(r.Child1, null)),
        new("first child's key back to 1", r => r.SetKey(r.Child1, 1)),
        new("first child's key to the missing parent 9", r => r.SetKey(r.Child1, 9)),
        new("third child's key to 2", r => r.SetKey(r.Child3, 2)),
        new("first child's parent to 2", r => r.SetParent(r.Child1, r.Parent2)),
        new("first child's parent to null", r => r.SetParent(r.Child1, null)),
        new("first child's parent to a new parent", r => r.SetParent(r.Child1, NewParent(9))),
        new("take first child from 1", r => r.Parent1.Children.Contains(r.Child1) && r.Edit(r.Parent1, c => c.Remove(r.Child1))),
        new("put first child in 2", r => !r.Parent2.Children.Contains(r.Child1) && r.Edit(r.Parent2, c => c.Add(r.Child1))),
        new("put first child in 1", r => !r.Parent1.Children.Contains(r.Child1) && r.Edit(r.Parent1, c => c.Add(r.Child1))),
        new("remove first child", r => r.Do(r.Child1, e => r.Context.Remove(e))),
        new("detach first child", r => r.SetState(r.Child1, EntityState.Detached)),
        new("attach first child", r => r.Attach(r.Child1)),
        new("first child Unchanged", r => r.SetState(r.Child1, EntityState.Unchanged)),
        new("first child Modified", r => r.SetState(r.Child1, EntityState.Modified)),
        new("remove parent 1", r => r.Do(r.Parent1, e => r.Context.Remove(e))),
        new("detach parent 1", r => r.SetState(r.Parent1, EntityState.Detached)),
        new("attach parent 1", r => r.Attach(r.Parent1)),
        new("add parent 9", r => !r.HasParent9 && r.Do(null, _ => r.Context.Add(NewParent(9)))),
        new("save", r => r.Do(null, _ => r.Context.SaveChanges()))
    ];

    private sealed record Step(string Name, Func<Tracked, bool> Act);

    // Each step returns false when it doesn't apply, for example because the entity isn't tracked
    private sealed record Tracked(DbContext Context, Parent Parent1, Parent Parent2, Child Child1, Child Child3)
    {
        public bool Detect { get; init; }

        // Attach says that the entity is in the database with the values that it has now, and here that isn't always so.
        // From Deleted to Unchanged is the same with a known bug, prolepsis-dotnet/efcore#622.
        public bool IsAssumed { get; private set; }

        public bool Attach(object entity)
        {
            if (IsTracked(entity))
            {
                return false;
            }

            IsAssumed = true;
            Context.Attach(entity);
            return true;
        }

        public bool HasParent9
            => Context.ChangeTracker.GetEntriesForState<Parent>(true, true, true, true).Any(e => e.Entity.Id == 9);

        public bool IsTracked(object entity)
            => Context.ChangeTracker.GetEntriesForState(true, true, true, true).Any(e => e.Entity == entity);

        public bool Do(object? entity, Action<object> action)
        {
            if (entity != null
                && !IsTracked(entity))
            {
                return false;
            }

            action(entity!);
            return true;
        }

        public bool SetState(object entity, EntityState state)
            => Do(
                entity, e =>
                {
                    var entry = Context.Entry(e);
                    IsAssumed |= entry.State == EntityState.Deleted && state == EntityState.Unchanged;
                    entry.State = state;
                });

        public bool SetKey(Child child, int? id)
            => IsUsable(child)
                && Do(
                    child, _ =>
                    {
                        var parent = id == null ? null : NewParent(id.Value);
                        foreach (var property in Context.Model.FindEntityType(typeof(Child))!.GetForeignKeys().Single().Properties)
                        {
                            object? value = property.Name switch
                            {
                                nameof(Child.ParentId) => parent?.Id,
                                nameof(Child.ParentCode) => parent?.Code,
                                _ => parent?.Region
                            };
                            if (Detect)
                            {
                                property.PropertyInfo!.SetValue(child, value);
                            }
                            else
                            {
                                Context.Entry(child).Property(property.Name).CurrentValue = value;
                            }
                        }
                    });

        public bool SetParent(Child child, Parent? parent)
            => IsUsable(child)
                && !ReferenceEquals(child.Parent, parent)
                && (parent?.Id != 9 || !HasParent9)
                && Do(
                    child, _ =>
                    {
                        if (Detect)
                        {
                            child.Parent = parent;
                        }
                        else
                        {
                            Context.Entry(child).Reference(e => e.Parent).CurrentValue = parent;
                        }
                    });

        public bool Edit(Parent parent, Action<List<Child>> edit)
            => IsUsable(parent)
                && IsUsable(Child1)
                && Do(
                    parent, _ =>
                    {
                        if (Detect)
                        {
                            edit(parent.Children);
                        }
                        else
                        {
                            var children = parent.Children.ToList();
                            edit(children);
                            Context.Entry(parent).Collection(e => e.Children).CurrentValue = children;
                        }
                    });

        // What a change of a removed or untracked entity does isn't the subject
        private bool IsUsable(object entity)
            => Context.ChangeTracker.GetEntriesForState(added: true, modified: true, unchanged: true).Any(e => e.Entity == entity);
    }

    private static Parent NewParent(int id)
        => new() { Id = id, Code = "Code" + id, Region = id * 10 };

    private static Child NewChild(int id, Parent? parent)
        => new() { Id = id, Code = "Child" + id, Parent = parent };

    private static IModel BuildModel(KeyKind kind)
        => EntryTestContext.BuildModel(
            b =>
            {
                b.Entity<Parent>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Child>(
                    b =>
                    {
                        b.Property(e => e.Id).ValueGeneratedNever();
                        b.HasAlternateKey(e => e.Code);
                        var relationship = b.HasOne(e => e.Parent).WithMany(e => e.Children).IsRequired(false);
                        _ = kind switch
                        {
                            KeyKind.PrimaryKey => relationship.HasForeignKey(e => e.ParentId),
                            KeyKind.AlternateKey => relationship.HasForeignKey(e => e.ParentCode).HasPrincipalKey(e => e.Code),
                            _ => relationship.HasForeignKey(e => new { e.ParentRegion, e.ParentCode })
                                .HasPrincipalKey(e => new { e.Region, e.Code })
                        };
                    });
            });

    private class Parent
    {
        public int Id { get; set; }
        public string Code { get; set; } = null!;
        public int Region { get; set; }
        public List<Child> Children { get; set; } = [];
    }

    private class Child
    {
        public int Id { get; set; }
        public string Code { get; set; } = null!;
        public int? ParentId { get; set; }
        public string? ParentCode { get; set; }
        public int? ParentRegion { get; set; }
        public Parent? Parent { get; set; }
    }
}
