// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.ChangeTracking;

/// <summary>
///     Every sequence of up to three steps on an entity with an owned reference and an owned collection, and then a save. What is stored
///     must be what the entity has. AggregateOrderUpdatesTestBase puts a part back that was taken away, which has known bugs.
/// </summary>
public class OwnedStepSequenceTest
{
    // With "detect", the changes are detected after each step, and otherwise only by the save or by a step that does so itself.
    [Theory, InlineData(true, true, 3), InlineData(true, false, 3), InlineData(false, true, 2), InlineData(false, false, 2)]
    public void Stored_values_are_those_of_the_entity_after_every_sequence_of_steps(bool startsWithPart, bool detect, int maxSteps)
    {
        var databaseName = EntryTestContext.NewDatabaseName();
        var failures = new List<string>();
        var count = 0;
        var sequences = new List<Step[]> { Array.Empty<Step>() };
        for (var length = 0; length <= maxSteps; length++)
        {
            var next = new List<Step[]>();
            foreach (var sequence in sequences)
            {
                count++;
                var (failure, applies) = RunSteps(databaseName, startsWithPart, detect, sequence);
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

        Assert.True(count > 200, $"Only {count} sequences");
        Assert.True(
            failures.Count == 0,
            $"{failures.Count} of {count} failed:" + Environment.NewLine + string.Join(Environment.NewLine, failures.Take(60)));
    }

    private static (string? Failure, bool Applies) RunSteps(string databaseName, bool startsWithPart, bool detect, Step[] sequence)
    {
        using (var resetContext = EntryTestContext.Create(OwnerModel, databaseName))
        {
            resetContext.RemoveRange(resetContext.Set<Owner>().AsEnumerable());
            resetContext.SaveChanges();
            resetContext.Add(NewOwner(startsWithPart));
            resetContext.SaveChanges();
        }

        using var context = EntryTestContext.Create(OwnerModel, databaseName);
        var run = new Run(context, context.Set<Owner>().Single());
        var step = "";
        var expected = "";
        try
        {
            foreach (var (name, act) in sequence)
            {
                step = name;
                if (!act(run))
                {
                    return (null, false);
                }

                expected = Text(run.Owner);
                if (detect)
                {
                    context.ChangeTracker.DetectChanges();
                }

                if (Text(run.Owner) != expected)
                {
                    return ($"the owner became {Text(run.Owner)} instead of {expected}", false);
                }
            }

            step = "the save";
            expected = run.IsRemoved ? "none" : Text(run.Owner);
            context.SaveChanges();
        }
        catch (Exception exception)
        {
            return ($"{step} threw {exception.GetType().Name}: {exception.Message.ReplaceLineEndings(" ")}", false);
        }

        using var newContext = EntryTestContext.Create(OwnerModel, databaseName);
        var stored = Text(newContext.Set<Owner>().SingleOrDefault());
        if (stored != expected)
        {
            return ($"stored {stored} instead of {expected}", false);
        }

        if (context.ChangeTracker.HasChanges())
        {
            return ("changes after the save", false);
        }

        if (!run.IsRemoved
            && Text(run.Owner) != expected)
        {
            return ($"after the save, the owner is {Text(run.Owner)} instead of {expected}", false);
        }

        var tracked = context.ChangeTracker.Entries().Select(e => e.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
        var entities = new List<object>();
        if (!run.IsRemoved)
        {
            entities.Add(run.Owner);
            entities.AddRange(run.Owner.Lines);
            if (run.Owner.Part != null)
            {
                entities.Add(run.Owner.Part);
            }
        }

        if (!tracked.SetEquals(entities))
        {
            return ($"{tracked.Count} entities are tracked, and the owner has {entities.Count}", false);
        }

        var written = context.SaveChanges();
        return written == 0 ? (null, true) : ($"the second save wrote {written}", false);

        static string Text(Owner? owner)
            => owner == null
                ? "none"
                : $"[{owner.Name} part {owner.Part?.Number.ToString() ?? "null"}/{owner.Part?.Text ?? "null"} lines "
                + string.Join(" ", owner.Lines.OrderBy(l => l.Id).Select(l => $"{l.Id}:{l.Number}")) + "]";
    }

    private static readonly Step[] Steps =
    [
        new("part to null", r => r.If(r.Owner.Part != null, () => r.Owner.Part = null)),
        new("new part", r => r.If(true, () => r.Owner.Part = new Part { Number = r.Next(), Text = "new" })),
        new("equal new part", r => r.If(
            r.Owner.Part != null, () => r.Owner.Part = new Part { Number = r.Owner.Part!.Number, Text = r.Owner.Part.Text })),
        new("change part", r => r.If(r.Owner.Part != null, () => r.Owner.Part!.Number = r.Next())),
        new("part Modified", r => r.If(
            r.Owner.Part != null && r.IsUsable(r.Owner.Part), () => r.Context.Entry(r.Owner.Part!).State = EntityState.Modified)),
        new("remove line", r => r.If(r.Owner.Lines.Count > 0, () => r.Owner.Lines.RemoveAt(0))),
        new("add line", r => r.If(true, () => r.Owner.Lines.Add(new Line { Id = r.Next(), Number = 7 }))),
        new("replace line by one with the same key", r => r.If(
            r.Owner.Lines.Count > 0, () => r.Owner.Lines[0] = new Line { Id = r.Owner.Lines[0].Id, Number = r.Next() })),
        new("first line back", r => r.If(
            r.Owner.Lines.All(l => l.Id != r.FirstLine.Id), () => r.Owner.Lines.Add(r.FirstLine))),
        new("change line", r => r.If(r.Owner.Lines.Count > 0, () => r.Owner.Lines[0].Number = r.Next())),
        new("change owner", r => r.If(true, () => r.Owner.Name = "name" + r.Next())),
        new("owner Modified", r => r.If(!r.IsRemoved, () => r.Context.Entry(r.Owner).State = EntityState.Modified)),
        new("update owner", r => r.If(!r.IsRemoved, () => r.Context.Update(r.Owner))),
        new("detect", r => r.If(true, () => r.Context.ChangeTracker.DetectChanges())),
        new("read entries", r => r.If(true, () => _ = r.Context.ChangeTracker.Entries().ToList())),
        new("save", r => r.If(true, () => r.Context.SaveChanges())),
        new("save, accept", r => r.If(
            true, () =>
            {
                r.Context.SaveChanges(acceptAllChangesOnSuccess: false);
                r.Context.ChangeTracker.AcceptAllChanges();
            })),
        new("remove owner", r => r.If(
            !r.IsRemoved, () =>
            {
                r.Context.Remove(r.Owner);
                r.IsRemoved = true;
            }))
    ];

    private sealed record Step(string Name, Func<Run, bool> Act);

    private sealed record Run(DbContext Context, Owner Owner)
    {
        private int _next = 100;

        public Line FirstLine { get; } = Owner.Lines[0];
        public bool IsRemoved { get; set; }

        public int Next()
            => _next++;

        public bool IsUsable(object entity)
            => Context.ChangeTracker.GetEntriesForState(modified: true, unchanged: true).Any(e => e.Entity == entity);

        public bool If(bool condition, Action action)
        {
            // Changes of a removed entity mean nothing
            if (condition
                && !IsRemoved)
            {
                action();
                return true;
            }

            return false;
        }
    }

    private static Owner NewOwner(bool withPart)
        => new()
        {
            Id = 1,
            Name = "owner",
            Part = withPart ? new Part { Number = 1, Text = "part" } : null,
            Lines = [new Line { Id = 1, Number = 1 }, new Line { Id = 2, Number = 2 }]
        };

    private static readonly IModel OwnerModel = EntryTestContext.BuildModel(
        b => b.Entity<Owner>(
            b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                b.OwnsOne(e => e.Part);
                b.OwnsMany(
                    e => e.Lines, b =>
                    {
                        b.HasKey(e => e.Id);
                        b.Property(e => e.Id).ValueGeneratedNever();
                    });
            }));

    private class Owner
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public Part? Part { get; set; }
        public List<Line> Lines { get; set; } = [];
    }

    private class Part
    {
        public int Number { get; set; }
        public string? Text { get; set; }
    }

    private class Line
    {
        public int Id { get; set; }
        public int Number { get; set; }
    }
}
