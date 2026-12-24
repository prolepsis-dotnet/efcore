// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>The visible rows of each table, as objects that refer to each other.</summary>
public class Graph(IReadOnlyDictionary<Type, IList> tables)
{
    public List<Ticket> Tickets
        => All<Ticket>();

    public List<T> All<T>()
        => (List<T>)tables[typeof(T)];

    public IList All(Type type)
        => tables[type];

    /// <summary>
    ///     Returns the same entity from the graph, or a row with the same entities from the graph. Those that come from a database don't have
    ///     their navigations loaded.
    /// </summary>
    public object? Find(object? item)
        => item switch
        {
            IRow row => Activator.CreateInstance(row.GetType(), row.Values.Select(Find).ToArray()),
            not null when HelpDesk.IsEntity(item.GetType()) => All(item.GetType()).Cast<object>().Single(e => GetId(e) == GetId(item)),
            _ => item
        };

    private static int GetId(object entity)
        => (int)entity.GetType().GetProperty("Id")!.GetValue(entity)!;
}

/// <summary>
///     The rows, as an object graph. They are chosen so that a wrong query gives a wrong answer: nulls, empty collections, duplicate values,
///     a group with one row, and references with and without children.
/// </summary>
public static class Data
{
    public const int HiddenQuantity = 9;

    /// <summary>
    ///     What a query should see. For <see cref="ModelKind.Filtered" />, a reference to a hidden row is null and hidden children are missing.
    /// </summary>
    public static Graph Graph(ModelKind kind)
    {
        var regions = new[] { new Region { Id = 1, Name = "north" }, new Region { Id = 2, Name = "south" } };
        var agents = new[]
        {
            new Agent { Id = 1, Name = "ann", Level = 1, Skills = [Skill(1, 1, 3), Skill(2, 1, 1)] },
            new Agent { Id = 2, Name = "bob", Level = 3 },
            new Agent { Id = 3, Name = "cat", Level = 2, Skills = [Skill(3, 3, 2)] }
        };

        var lineId = 1;
        var orders = Enumerable.Range(1, 7).Select(
            i => new Order
            {
                Id = i,
                Status = (Status)(i % 2),
                Total = 10 * (i % 4),
                Discount = i % 3 == 0 ? null : i,
                Hidden = i is 4 or 5,
                RegionId = (i % 3) switch { 0 => 1, 1 => null, _ => 2 },
                Region = regions.SingleOrDefault(r => r.Id == (i % 3) switch { 0 => 1, 1 => null, _ => 2 }),
                Lines = Enumerable.Range(0, i % 3)
                    .Select(n => new Line { Id = lineId++, OrderId = i, Quantity = n == 1 ? HiddenQuantity : i }).ToList()
            }).ToArray();

        var commentId = 1;
        var tickets = Enumerable.Range(1, 14).Select(
            i =>
            {
                int? orderId = i % 2 == 1 ? 1 + i / 2 : i == 8 ? 2 : null;
                return new Ticket
                {
                    Id = i,
                    Channel = i == 14 ? Channel.Phone : i % 2 == 0 ? Channel.Email : Channel.Web,
                    Source = (Channel)(i % 3),
                    IsOpen = i % 3 != 0,
                    Priority = i % 4,
                    Score = i % 5 == 0 ? null : i % 3,
                    Title = i % 4 == 0 ? null : i % 3 == 0 ? "a" : "b",
                    OrderId = orderId,
                    Order = orders.SingleOrDefault(o => o.Id == orderId),
                    AgentId = 1 + i % 3,
                    Agent = agents[i % 3],
                    Comments = Enumerable.Range(0, i % 4).Select(
                        n =>
                        {
                            int? authorId = n == 0 ? null : 1 + (i + n) % 3;
                            return new Comment
                            {
                                Id = commentId++,
                                TicketId = i,
                                Length = 3 * n + i % 5,
                                Hidden = n == 2 || i == 6,
                                AuthorId = authorId,
                                Author = agents.SingleOrDefault(a => a.Id == authorId)
                            };
                        }).ToList()
                };
            }).ToList();

        // The tables, before a filter changes a navigation: a row can be visible when the row that refers to it is hidden.
        var tables = new Dictionary<Type, IList>
        {
            [typeof(Ticket)] = tickets,
            [typeof(Order)] = orders.Where(o => kind != ModelKind.Filtered || !o.Hidden).ToList(),
            [typeof(Region)] = regions.ToList(),
            [typeof(Line)] = orders.SelectMany(o => o.Lines).Where(l => kind != ModelKind.Filtered || l.Quantity != HiddenQuantity).ToList(),
            [typeof(Agent)] = agents.Where(a => kind != ModelKind.RequiredFiltered || a.Level != 3).ToList(),
            [typeof(Skill)] = agents.SelectMany(a => a.Skills).ToList(),
            [typeof(Comment)] = tickets.SelectMany(t => t.Comments).Where(c => kind != ModelKind.Filtered || !c.Hidden).ToList()
        };

        if (kind == ModelKind.Filtered)
        {
            foreach (var ticket in tickets)
            {
                ticket.Comments.RemoveAll(c => c.Hidden);
                if (ticket.Order is { Hidden: true })
                {
                    ticket.Order = null;
                }

            }

            foreach (var order in orders)
            {
                order.Lines.RemoveAll(l => l.Quantity == HiddenQuantity);
            }
        }

        return new Graph(tables);

        static Skill Skill(int id, int agentId, int rank)
            => new() { Id = id, AgentId = agentId, Rank = rank };
    }

    /// <summary>Creates the database and inserts all rows, including those that a filter hides.</summary>
    public static void Seed(HelpDesk db)
    {
        db.Database.EnsureCreated();
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        db.AddRange(Graph(ModelKind.Plain).Tickets);
        db.SaveChanges();
    }
}
