// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

/// <summary>
///     Graphs whose result depends on the order in which entities are tracked and saved.
/// </summary>
public abstract class GraphOrderRelationshipUpdatesTestBase(NonSharedFixture fixture) : RelationshipUpdatesTestBase(fixture)
{
    protected override string NonSharedStoreName
        => "GraphOrderRelationshipUpdates";

    [Theory,
     InlineData(false, false),
     InlineData(true, false),
     InlineData(false, true),
     InlineData(true, true)]
    public virtual Task Add_graph_with_several_equal_instances_of_one_principal(bool async, bool updating)
    {
        Func<Task> test = () => Add_graph_with_several_equal_instances_of_one_principalTest(async, updating);

        return async
            ? KnownFailure.Run("prolepsis-dotnet/efcore#478", "Line 12 refers to the duplicate 'c' that isn't tracked.", test)
            : test();
    }

    private async Task Add_graph_with_several_equal_instances_of_one_principalTest(bool async, bool updating)
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Order>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<OrderLine>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Product>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<OrderLine>().HasOne(e => e.Product).WithMany().HasForeignKey(e => e.ProductId);
            },
            onConfiguring: o => o.AddInterceptors(
                updating ? new UpdatingIdentityResolutionInterceptor() : new IgnoringIdentityResolutionInterceptor()));

        var products = new[] { "a", "b", "c" }.Select(n => new Product { Id = 1, Name = n }).ToList();
        var order = new Order { Id = 1 };
        order.Lines.AddRange(products.Select((p, i) => new OrderLine { Id = 10 + i, Product = p }));

        using (var context = factory.CreateDbContext())
        {
            if (async)
            {
                await context.AddAsync(order);
            }
            else
            {
                context.Add(order);
            }

            // Every line ends up with the one instance that is tracked
            Assert.All(
                order.Lines,
                e => Assert.True(
                    ReferenceEquals(products[0], e.Product),
                    $"Line {e.Id} refers to the duplicate '{e.Product?.Name}' that isn't tracked."));
            Assert.All(order.Lines, e => Assert.Equal(1, e.ProductId));
            Assert.Equal(updating ? "c" : "a", products[0].Name);

            await SaveAndVerifyAsync(context, async);
            AssertRows(["10|1", "11|1", "12|1"], await ReadRowsAsync(context, "OrderLine", "Id", "ProductId"));
            AssertRows([$"1|{(updating ? "c" : "a")}"], await ReadRowsAsync(context, "Product", "Id", "Name"));
        }
    }

    public enum ReplaceOrder
    {
        RemoveThenAdd,
        AddThenRemove
    }

    public enum TrackPrincipal
    {
        Attach,
        Query,
        BeforeReplacing
    }

    // Person 1 has passport 10, which is replaced by passport 20 while the person isn't tracked
    [Theory,
     InlineData(ReplaceOrder.RemoveThenAdd, TrackPrincipal.Attach, true),
     InlineData(ReplaceOrder.AddThenRemove, TrackPrincipal.Attach, true),
     InlineData(ReplaceOrder.RemoveThenAdd, TrackPrincipal.Query, true),
     InlineData(ReplaceOrder.AddThenRemove, TrackPrincipal.Query, true),
     InlineData(ReplaceOrder.RemoveThenAdd, TrackPrincipal.Attach, false),
     InlineData(ReplaceOrder.AddThenRemove, TrackPrincipal.Query, false),
     InlineData(ReplaceOrder.RemoveThenAdd, TrackPrincipal.BeforeReplacing, true),
     InlineData(ReplaceOrder.AddThenRemove, TrackPrincipal.BeforeReplacing, true)]
    public virtual Task Principal_tracked_after_its_one_to_one_dependent_was_replaced(
        ReplaceOrder replace,
        TrackPrincipal track,
        bool required)
    {
        Func<Task> test = () => Principal_tracked_after_its_one_to_one_dependent_was_replacedTest(replace, track, required);

        // With the principal tracked first, the same replacement works
        return track == TrackPrincipal.BeforeReplacing
            ? test()
            : KnownFailure.Run("prolepsis-dotnet/efcore#497", "The person has passport null instead of the new one.", test);
    }

    private async Task Principal_tracked_after_its_one_to_one_dependent_was_replacedTest(
        ReplaceOrder replace,
        TrackPrincipal track,
        bool required)
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Person>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Passport>().Property(e => e.Id).ValueGeneratedNever();
                b.Entity<Passport>().HasOne(e => e.Person).WithOne(e => e.Passport).HasForeignKey<Passport>(e => e.PersonId)
                    .IsRequired(required);
            },
            async c =>
            {
                c.Add(new Person { Id = 1, Passport = new Passport { Id = 10 } });
                await c.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            var old = await context.Set<Passport>().SingleAsync();
            var replacement = new Passport { Id = 20, PersonId = 1 };
            var tracked = track == TrackPrincipal.BeforeReplacing ? await context.Set<Person>().SingleAsync() : null;
            if (replace == ReplaceOrder.RemoveThenAdd)
            {
                context.Remove(old);
                context.Add(replacement);
            }
            else
            {
                context.Add(replacement);
                context.Remove(old);
            }

            Person person;
            if (tracked != null)
            {
                context.ChangeTracker.DetectChanges();
                person = tracked;
            }
            else if (track == TrackPrincipal.Attach)
            {
                person = new Person { Id = 1 };
                context.Attach(person);
            }
            else
            {
                person = await context.Set<Person>().SingleAsync();
            }

            Assert.True(
                ReferenceEquals(replacement, person.Passport),
                $"The person has passport {person.Passport?.Id.ToString() ?? "null"} instead of the new one.");
            Assert.Same(person, replacement.Person);

            await SaveAndVerifyAsync(context);
            AssertRows(["20|1"], await ReadRowsAsync(context, "Passport", "Id", "PersonId"));
        }
    }

    [Fact]
    public virtual async Task Insert_and_delete_types_that_refer_to_each_other_in_two_steps()
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Employee>().HasOne(e => e.Department).WithMany(e => e.Staff).HasForeignKey(e => e.DepartmentId)
                    .OnDelete(DeleteBehavior.Restrict);
                b.Entity<Department>().HasOne(e => e.Head).WithOne().HasForeignKey<Department>(e => e.HeadId)
                    .OnDelete(DeleteBehavior.ClientSetNull);
            });

        using (var context = factory.CreateDbContext())
        {
            var department = new Department();
            var employee = new Employee { Department = department };
            department.Head = employee;
            context.Add(department);

            // Neither can be inserted first
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () => await context.SaveChangesAsync());
            Assert.Contains("circular dependency", exception.Message);
            Assert.Equal(EntityState.Added, context.Entry(department).State);
            Assert.Equal(EntityState.Added, context.Entry(employee).State);
            Assert.True(context.Entry(department).Property(e => e.Id).IsTemporary);
            Assert.True(context.Entry(employee).Property(e => e.Id).IsTemporary);
            Assert.Same(employee, department.Head);
            Assert.Same(department, employee.Department);

            department.Head = null;
            await SaveAndVerifyAsync(context);
            department.Head = employee;
            await SaveAndVerifyAsync(context);
            AssertRows(
                [$"{department.Id}|{employee.Id}"], await ReadRowsAsync(context, "Department", "Id", "HeadId"));
            AssertRows(
                [$"{employee.Id}|{department.Id}"], await ReadRowsAsync(context, "Employee", "Id", "DepartmentId"));

            // Deleting works the same way: first take the reference back, then delete both
            department.Head = null;
            await SaveAndVerifyAsync(context);
            context.Remove(employee);
            context.Remove(department);
            await SaveAndVerifyAsync(context);
            AssertRows([], await ReadRowsAsync(context, "Department", "Id", "HeadId"));
            AssertRows([], await ReadRowsAsync(context, "Employee", "Id", "DepartmentId"));
        }
    }

    public enum MoveBranch
    {
        Reference,
        Collection,
        ForeignKey
    }

    [Theory,
     InlineData(MoveBranch.Reference, CascadeTiming.Immediate),
     InlineData(MoveBranch.Collection, CascadeTiming.Immediate),
     InlineData(MoveBranch.ForeignKey, CascadeTiming.Immediate),
     InlineData(MoveBranch.Reference, CascadeTiming.OnSaveChanges),
     InlineData(MoveBranch.Collection, CascadeTiming.OnSaveChanges)]
    public virtual async Task Move_subtree_to_new_parent_and_delete_the_old_one(MoveBranch move, CascadeTiming timing)
    {
        var factory = await InitializeAsync(
            b =>
            {
                b.Entity<Region>();
                b.Entity<Branch>();
                b.Entity<Desk>();
            },
            async c =>
            {
                c.Add(
                    new Region
                    {
                        Name = "old",
                        Branches =
                        {
                            new Branch { Name = "kept", Desks = { new Desk { Name = "k1" }, new Desk { Name = "k2" } } },
                            new Branch { Name = "dropped", Desks = { new Desk { Name = "d1" }, new Desk { Name = "saved" } } }
                        }
                    });
                await c.SaveChangesAsync();
            });

        using (var context = factory.CreateDbContext())
        {
            context.ChangeTracker.CascadeDeleteTiming = timing;
            var old = await context.Set<Region>().Include(e => e.Branches).ThenInclude(e => e.Desks).SingleAsync();
            var kept = old.Branches.Single(e => e.Name == "kept");
            var dropped = old.Branches.Single(e => e.Name == "dropped");
            var saved = dropped.Desks.Single(e => e.Name == "saved");
            var region = new Region { Name = "new" };
            context.Add(region);

            switch (move)
            {
                case MoveBranch.Reference:
                    kept.Region = region;
                    saved.Branch = kept;
                    break;
                case MoveBranch.Collection:
                    region.Branches.Add(kept);
                    kept.Desks.Add(saved);
                    break;
                default:
                    kept.RegionId = context.Entry(region).Property(e => e.Id).CurrentValue;
                    saved.BranchId = kept.Id;
                    break;
            }

            context.ChangeTracker.DetectChanges();
            context.Remove(old);

            await SaveAndVerifyAsync(context);
            Assert.Equal([kept], region.Branches);
            Assert.Equal(["k1", "k2", "saved"], kept.Desks.Select(e => e.Name).Order(StringComparer.Ordinal));
        }

        using (var context = factory.CreateDbContext())
        {
            var region = await context.Set<Region>().Include(e => e.Branches).ThenInclude(e => e.Desks).SingleAsync();
            Assert.Equal("new", region.Name);
            var branch = Assert.Single(region.Branches);
            Assert.Equal("kept", branch.Name);
            Assert.Equal(["k1", "k2", "saved"], branch.Desks.Select(e => e.Name).Order(StringComparer.Ordinal));
            Assert.Equal(3, await context.Set<Desk>().CountAsync());
        }
    }

    protected class Order
    {
        public int Id { get; set; }
        public List<OrderLine> Lines { get; set; } = [];
    }

    protected class OrderLine
    {
        public int Id { get; set; }
        public int ProductId { get; set; }
        public Product? Product { get; set; }
    }

    // Equal to any other product with the same key, as some applications define their entities
    protected class Product
    {
        public int Id { get; set; }
        public string? Name { get; set; }

        public override bool Equals(object? obj)
            => obj is Product other && other.Id == Id;

        public override int GetHashCode()
            => Id;
    }

    protected class Person
    {
        public int Id { get; set; }
        public Passport? Passport { get; set; }
    }

    protected class Passport
    {
        public int Id { get; set; }
        public int? PersonId { get; set; }
        public Person? Person { get; set; }
    }

    protected class Department
    {
        public int Id { get; set; }
        public int? HeadId { get; set; }
        public Employee? Head { get; set; }
        public List<Employee> Staff { get; set; } = [];
    }

    protected class Employee
    {
        public int Id { get; set; }
        public int DepartmentId { get; set; }
        public Department? Department { get; set; }
    }

    protected class Region
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public List<Branch> Branches { get; set; } = [];
    }

    protected class Branch
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int RegionId { get; set; }
        public Region? Region { get; set; }
        public List<Desk> Desks { get; set; } = [];
    }

    protected class Desk
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int BranchId { get; set; }
        public Branch? Branch { get; set; }
    }
}
