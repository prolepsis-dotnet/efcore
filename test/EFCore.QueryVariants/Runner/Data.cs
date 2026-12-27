// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections;
using System.Collections.Concurrent;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>The visible rows of each table, as objects that refer to each other.</summary>
public class Graph(IReadOnlyDictionary<Type, IList> tables)
{
    private readonly ConcurrentDictionary<Type, IList> _derived = new();

    public List<Ticket> Tickets
        => All<Ticket>();

    public List<T> All<T>()
        => (List<T>)All(typeof(T));

    /// <summary>The rows of a table. For a derived type, those of its hierarchy that have that type.</summary>
    public IList All(Type type)
        => tables.TryGetValue(type, out var rows)
            ? rows
            : _derived.GetOrAdd(
                type, t =>
                {
                    var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(t))!;
                    foreach (var row in All(t.BaseType!))
                    {
                        if (t.IsInstanceOfType(row))
                        {
                            list.Add(row);
                        }
                    }

                    return list;
                });

    /// <summary>The tables of all entity types, without those of derived types, which are a part of them.</summary>
    public IEnumerable<IList> RootTables
        => tables.Values;

    /// <summary>The entity of this type with this id, or null.</summary>
    public object? Get(Type type, int id)
        => All(type).Cast<object>().SingleOrDefault(e => GetId(e) == id);

    /// <summary>
    ///     Returns the same entity from the graph, or a row with the same entities from the graph. Those that come from a database don't have
    ///     their navigations loaded.
    /// </summary>
    public object? Find(object? item)
        => item switch
        {
            IRow row => Activator.CreateInstance(row.GetType(), row.Values.Select(Find).ToArray()),
            not null when HelpDesk.IsEntity(item.GetType()) => Get(item.GetType(), GetId(item)) ?? item,
            _ => item
        };

    public static int GetId(object entity)
        => (int)entity.GetType().GetProperty("Id")!.GetValue(entity)!;
}

/// <summary>
///     The rows, as an object graph. They are chosen so that a wrong query gives a wrong answer: nulls, empty collections, duplicate values,
///     a group with one row, and references with and without children.
/// </summary>
public static class Data
{
    public const int HiddenQuantity = 9;
    public const int HiddenAmount = 15;
    public const int HiddenWeight = 3;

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

        foreach (var agent in agents)
        {
            var i = agent.Id;
            agent.Meta = i == 2
                ? null
                : new Meta
                {
                    Version = i % 3, Source = i % 2 == 0 ? null : "a",
                    Main = i % 3 == 0 ? null : new Tag { Name = "a", Weight = i % 4 },
                    Tags = Enumerable.Range(0, i % 3).Select(n => new Tag { Name = n == 0 ? "a" : "b", Weight = (i + n) % 4 }).ToList(),
                    Numbers = Enumerable.Range(i % 2, i).ToList()
                };
            agent.Alerts = Enumerable.Range(0, i - 1).Select(
                n => new Alert { Severity = (i + n) % 3, Text = n == 0 ? null : "b", Codes = Enumerable.Range(0, n + i % 2).ToList() }).ToList();
        }

        var (parties, people, companies) = CreateParties();
        var assets = CreateAssets(agents, companies);
        var laptops = assets.OfType<Laptop>().ToList();
        var paymentId = 1;

        // The last one has no tickets.
        var labels = Enumerable.Range(1, 5)
            .Select(i => new Label { Id = i, Name = i % 2 == 0 ? "a" : "b", Weight = i % 4 })
            .ToList();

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
                int? assetId = i % 5 == 0 ? null : 1 + i % 10;
                int? loanerId = i % 3 == 0 ? laptops[i / 3 % laptops.Count].Id : null;
                var customerId = 1 + i % parties.Length;
                int? contactId = i % 4 == 0 ? null : people[i % people.Count].Id;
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
                    AssetId = assetId,
                    Asset = assets.SingleOrDefault(a => a.Id == assetId),
                    LoanerId = loanerId,
                    Loaner = laptops.SingleOrDefault(a => a.Id == loanerId),
                    CustomerId = customerId,
                    Customer = parties.Single(p => p.Id == customerId),
                    ContactId = contactId,
                    Contact = people.SingleOrDefault(p => p.Id == contactId),
                    Labels = labels.Where(l => l.Id < 5 && (i + l.Id) % 3 == 0 || l.Id == 1 && i % 5 == 1).ToList(),
                    Payments = Enumerable.Range(0, i % 3 == 2 ? 3 : i % 3).Select(n => Payment(i, n)).ToList(),
                    Address = CreateAddress(i),
                    Billing = (i % 3) switch { 0 => null, 1 => CreateAddress(i), _ => CreateAddress(i + 5) },
                    Caller = i % 4 == 0
                        ? null
                        : new Caller
                        {
                            Name = i % 2 == 0 ? "ann" : "bob", Phone = i % 3 == 0 ? null : "a", Rank = i % 3,
                            Visit = i % 2 == 0 ? null : new Visit { Day = i % 3, Purpose = i % 5 == 0 ? null : "b" }
                        },
                    Stamp = new Stamp { By = 1 + i % 3, Reason = i % 4 == 0 ? null : "a" },
                    Notes = CreateNotes(i * 10, i % 4 == 3 ? 2 : i % 3),
                    Profile = CreateProfile(i),
                    Draft = (i % 3) switch { 0 => null, 1 => CreateProfile(i), _ => CreateProfile(i + 4) },
                    Codes = Enumerable.Range(0, i % 4).Select(n => (i + n) % 4).ToList(),
                    Words = new[] { "a", "b", "a" }.Take(i % 4).ToArray(),
                    Gaps = new int?[] { i % 2 == 0 ? null : i % 3, 1, null }.Take(i % 4).ToList(),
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

        foreach (var agent in agents)
        {
            agent.Assets = assets.Where(a => a.OwnerId == agent.Id).ToList();
        }

        foreach (var label in labels)
        {
            label.Tickets = tickets.Where(t => t.Labels.Contains(label)).ToList();
        }

        // The tables, before a filter changes a navigation: a row can be visible when the row that refers to it is hidden.
        var tables = new Dictionary<Type, IList>
        {
            [typeof(Ticket)] = tickets,
            [typeof(Order)] = orders.Where(o => kind != ModelKind.Filtered || !o.Hidden).ToList(),
            [typeof(Region)] = regions.ToList(),
            [typeof(Line)] = orders.SelectMany(o => o.Lines).Where(l => kind != ModelKind.Filtered || l.Quantity != HiddenQuantity).ToList(),
            [typeof(Agent)] = agents.Where(a => kind != ModelKind.RequiredFiltered || a.Level != 3).ToList(),
            [typeof(Skill)] = agents.SelectMany(a => a.Skills).ToList(),
            [typeof(Comment)] = tickets.SelectMany(t => t.Comments).Where(c => kind != ModelKind.Filtered || !c.Hidden).ToList(),
            [typeof(Asset)] = assets.Where(a => kind != ModelKind.Filtered || !a.Retired).ToList(),
            [typeof(Party)] = parties.ToList(),
            [typeof(Label)] = labels.Where(l => kind != ModelKind.Filtered || l.Weight != HiddenWeight).ToList(),
            [typeof(Payment)] = tickets.SelectMany(t => t.Payments).Where(p => kind != ModelKind.Filtered || p.Amount != HiddenAmount).ToList()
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

                ticket.Payments.RemoveAll(p => p.Amount == HiddenAmount);
                ticket.Labels.RemoveAll(l => l.Weight == HiddenWeight);
                if (ticket.Asset is { Retired: true })
                {
                    ticket.Asset = null;
                }

                if (ticket.Loaner is { Retired: true })
                {
                    ticket.Loaner = null;
                }
            }

            foreach (var agent in agents)
            {
                agent.Assets.RemoveAll(a => a.Retired);
            }

            foreach (var company in companies)
            {
                company.Licences.RemoveAll(l => l.Retired);
            }

            foreach (var order in orders)
            {
                order.Lines.RemoveAll(l => l.Quantity == HiddenQuantity);
            }
        }

        return new Graph(tables);

        static Skill Skill(int id, int agentId, int rank)
            => new() { Id = id, AgentId = agentId, Rank = rank };

        Payment Payment(int ticketId, int n)
        {
            var id = paymentId++;
            var amount = (ticketId + n) % 4 * 5;
            var note = n == 0 ? null : "a";
            int? payerId = ticketId % 4 == 0 ? null : 1 + (ticketId + n) % parties.Length;
            return (ticketId + n) % 2 == 0
                ? new Card
                {
                    Id = id, TicketId = ticketId, Amount = amount, Note = note, Last = n,
                    Fee = (ticketId + n) % 3 == 0 ? null : ticketId % 3,
                    Limit = ticketId % 3 == 0 ? null : CreateGeo(ticketId + n)
                }
                : new Transfer
                {
                    Id = id, TicketId = ticketId, Amount = amount, Note = note, Reference = ticketId % 3 == 0 ? null : "b",
                    PayerId = payerId, Payer = parties.SingleOrDefault(p => p.Id == payerId)
                };
        }
    }

    public static Profile CreateProfile(int i)
        => new()
        {
            Theme = i % 2 == 0 ? "a" : "b",
            Size = i % 4,
            Level = i % 3 == 0 ? null : i % 2,
            // At least two, so that the first two can be read by position.
            Marks = Enumerable.Range(0, 2 + i % 2).Select(n => (i + n) % 4).ToList(),
            Words = i % 4 == 0 ? [] : new[] { "a", "b" }.Take(1 + i % 2).ToArray(),
            Origin = i % 5 == 0 ? null : new Spot { X = i % 3, Y = i % 2 == 0 ? null : 1 },
            Entries = Enumerable.Range(0, i % 3 == 2 ? 3 : i % 3)
                .Select(n => new Entry { Key = n == 0 ? "a" : "b", Value = (i + n) % 4, Extra = (i + n) % 3 == 0 ? null : n })
                .ToList()
        };

    private static Address CreateAddress(int i)
        => new()
        {
            City = i % 3 == 0 ? "a" : i % 3 == 1 ? "b" : "bob",
            Zip = i % 4,
            Street = i % 5 == 0 ? null : "a",
            Geo = i % 2 == 0 ? null : CreateGeo(i)
        };

    private static Geo CreateGeo(int i)
        => new() { Lat = i % 3, Lon = i % 4 == 0 ? null : i % 2 };

    // Ids are unique across all owners, so that they can order a query.
    private static List<Note> CreateNotes(int firstId, int count)
        => Enumerable.Range(0, count)
            .Select(
                n => new Note
                {
                    Id = firstId + n, Size = (firstId / 10 + n) % 4, Text = n == 0 ? null : "a", IsPinned = (firstId / 10 + n) % 2 == 0
                })
            .ToList();

    private static (Party[] All, List<Person> People, List<Company> Companies) CreateParties()
    {
        var parties = new Party[]
        {
            new() { Id = 1 },
            new Person { Id = 2, Age = 1, Nickname = "a", EmployerId = 3 },
            new Company { Id = 3, Employees = 2 },
            new Person { Id = 4, Age = 2, EmployerId = 3 },
            new Company { Id = 5, Employees = 1 },
            new Person { Id = 6, Age = 3, Nickname = "b" },
            new Company { Id = 7, Employees = 0 },
            new() { Id = 8 },
            new Person { Id = 9, Age = 1, EmployerId = 5 }
        };

        foreach (var party in parties)
        {
            party.Name = party.Id % 3 == 0 ? "a" : party.Id % 3 == 1 ? "b" : "bob";
            party.Rating = party.Id % 4;
            if (party is Person resident)
            {
                resident.Home = party.Id % 4 == 0 ? null : CreateAddress(party.Id);
                resident.Hobbies = new[] { "a", "b" }.Take(party.Id % 3).ToList();
            }
            else if (party is Company firm)
            {
                firm.Offices = CreateNotes(party.Id * 1000, party.Id % 3);
            }
        }

        var people = parties.OfType<Person>().ToList();
        var companies = parties.OfType<Company>().ToList();
        foreach (var person in people)
        {
            person.Employer = companies.SingleOrDefault(c => c.Id == person.EmployerId);
            person.Employer?.Staff.Add(person);
        }

        return (parties, people, companies);
    }

    private static List<Asset> CreateAssets(Agent[] agents, List<Company> companies)
    {
        var assets = new List<Asset>
        {
            new Device { Id = 1, Memory = 1, Serial = "a" },
            new Laptop { Id = 2, Memory = 2, Battery = 1, IsDocked = true },
            new Licence { Id = 3, Seats = 1, VendorId = 3 },
            new Laptop { Id = 4, Memory = 0, Serial = "a", Battery = 2 },
            new() { Id = 5 },
            new Licence { Id = 6, Seats = 2, Expires = 1 },
            new Device { Id = 7, Memory = 1, Serial = "b" },
            new Laptop { Id = 8, Memory = 1, Battery = 0, IsDocked = true },
            new Licence { Id = 9, Seats = 3, Expires = 2, VendorId = 3 },
            new Licence { Id = 10, Seats = 1, Expires = 3, VendorId = 5 }
        };

        foreach (var asset in assets)
        {
            asset.Cost = 10 * (asset.Id % 4);
            asset.Label = asset.Id % 3 == 0 ? null : asset.Id % 2 == 0 ? "a" : "b";
            asset.Retired = asset.Id is 4 or 9;
            asset.OwnerId = asset.Id % 4 == 0 ? null : 1 + asset.Id % 3;
            asset.Owner = agents.SingleOrDefault(a => a.Id == asset.OwnerId);
            asset.Place = asset.Id % 3 == 0 ? null : CreateGeo(asset.Id);
            if (asset is Device device)
            {
                device.Ports = Enumerable.Range(asset.Id % 2, asset.Id % 3).ToList();
            }
            if (asset is Licence licence)
            {
                licence.Vendor = companies.SingleOrDefault(c => c.Id == licence.VendorId);
                licence.Vendor?.Licences.Add(licence);
                licence.Terms = licence.Id % 2 == 0 ? null : new Stamp { By = licence.Id % 3, Reason = licence.Id == 3 ? null : "a" };
            }
        }

        return assets;
    }

    /// <summary>Creates the database and inserts all rows, including those that a filter hides.</summary>
    public static void Seed(HelpDesk db)
    {
        db.Database.EnsureCreated();
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        // Not all of them can be reached from the tickets.
        db.AddRange(Graph(ModelKind.Plain).RootTables.SelectMany(t => t.Cast<object>()));
        db.SaveChanges();
    }
}
