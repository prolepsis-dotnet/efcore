// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;

using var connection = new SqliteConnection("Data Source=:memory:");
connection.Open();
var commands = new List<string>();
var builder = new DbContextOptionsBuilder<Ctx>().LogTo(commands.Add, [RelationalEventId.CommandExecuted]);
if (args[0] == "in-memory")
{
    builder.UseInMemoryDatabase("sample");
}
else
{
    builder.UseSqlite(connection);
}

if (args.Contains("all-events"))
{
    DiagnosticListener.AllListeners.Subscribe(new Everything());
}

switch (args[0])
{
    case "replaced-service":
        builder.ReplaceService<IModelCacheKeyFactory, ModelCacheKeyFactory>();
        break;
    case "suppressed":
        builder.AddInterceptors(new Suppress());
        break;
}

using (var setup = new Ctx(builder.Options))
{
    setup.Database.EnsureCreated();
}

commands.Clear();
using var context = new Ctx(builder.Options);
switch (args[0])
{
    case "correct":
    case "replaced-service":
    {
        var blog = NewBlog(1);
        context.Add(blog);
        context.Add(new Special { Id = 5, Name = "s", Extra = "x" });
        context.SaveChanges();

        using (var transaction = context.Database.BeginTransaction())
        {
            blog.Name = "Changed";
            blog.OwnedMany.RemoveAt(0);
            blog.ComplexJson[0].Text = "changed";
            blog.Posts.RemoveAt(0);
            await context.SaveChangesAsync();
            transaction.Commit();
        }

        context.Remove(blog);
        context.SaveChanges();
        break;
    }

    case "database-differs":
    {
        context.Database.ExecuteSqlRaw(
            """
            CREATE TRIGGER t1 AFTER INSERT ON "Blogs" BEGIN
              UPDATE "Blogs" SET "Name" = 'other', "Primitive" = '[9]', "Complex_Text" = 'zz', "Owned_Text" = 'zz',
                "Json" = '{{"Number":0,"Text":"zz"}}', "ComplexJson" = '[{{"Number":0,"Text":"e1"}},{{"Number":0,"Text":"zz"}}]';
            END
            """);
        context.Database.ExecuteSqlRaw(
            """CREATE TRIGGER t2 AFTER INSERT ON "Part" BEGIN UPDATE "Part" SET "Text" = 'zz' WHERE "Text" = 'm2'; END""");
        context.Database.ExecuteSqlRaw(
            """CREATE TRIGGER t3 AFTER INSERT ON "Posts" BEGIN DELETE FROM "Posts" WHERE "Id" = 11; END""");
        var blog = NewBlog(1);
        context.Add(blog);
        context.SaveChanges();

        context.Database.ExecuteSqlRaw(
            """CREATE TRIGGER t4 AFTER DELETE ON "Posts" BEGIN INSERT INTO "Posts" ("Id", "BlogId") VALUES (old."Id", old."BlogId"); END""");
        context.Remove(blog.Posts.First(p => p.Id == 10));
        context.SaveChanges();
        break;
    }

    case "second-save-would-write":
    {
        var blog = NewBlog(1);
        context.ChangeTracker.StateChanged += (_, e) =>
        {
            if (e.NewState == EntityState.Unchanged && e.Entry.Entity is Blog b)
            {
                b.Name = "late";
                b.Complex.Text = "late";
                b.Posts.Add(new Post { Id = 99 });
            }
        };
        context.Add(blog);
        context.SaveChanges();
        break;
    }

    case "navigations-disagree":
    {
        var blog = NewBlog(1);
        var other = NewBlog(2);
        context.ChangeTracker.AutoDetectChangesEnabled = true;
        context.AddRange(blog, other);
        context.SaveChanges();

        context.ChangeTracker.StateChanged += (_, e) =>
        {
            if (e.NewState == EntityState.Unchanged)
            {
                blog.Posts.First().Blog = other;
                blog.Posts.Remove(blog.Posts.Last());
                blog.Tags.Clear();
            }
        };
        blog.Name = "x";
        context.SaveChanges();
        break;
    }

    case "nothing-saved":
    {
        // A bug in 11.0.1: after a change to a complex collection is discarded, the next change to any entity isn't saved.
        var blog = NewBlog(1);
        var other = new Tag { Id = 1 };
        context.AddRange(blog, other);
        context.SaveChanges();
        blog.ComplexJson.RemoveAt(0);
        context.ChangeTracker.DetectChanges();
        context.Entry(blog).State = EntityState.Unchanged;
        blog.Name = "Changed";
        context.SaveChanges();
        break;
    }

    case "not-accepted":
        context.Add(new Tag { Id = 1 });
        context.SaveChanges(acceptAllChangesOnSuccess: false);
        break;

    case "suppressed":
        context.Add(new Tag { Id = 1 });
        context.SaveChanges();
        break;

    case "failed-then-saved":
        context.Database.ExecuteSqlRaw("""INSERT INTO "Tag" ("Id") VALUES (1)""");
        var tag = context.Add(new Tag { Id = 1 });
        try
        {
            context.SaveChanges();
        }
        catch (DbUpdateException)
        {
        }

        tag.State = EntityState.Detached;
        context.Add(new Tag { Id = 2 });
        context.SaveChanges();
        break;

    case "in-memory":
        context.Add(new Tag { Id = 1 });
        context.SaveChanges();
        break;

    case "no-save":
        break;
}

Console.WriteLine(commands.Count(c => c.Contains("SELECT")));

static Blog NewBlog(int id)
    => new()
    {
        Id = id,
        Name = "Blog",
        Primitive = [1, 2],
        Complex = new Info { Text = "c" },
        ComplexJson = [new Info { Text = "e1" }, new Info { Text = "e2" }],
        Owned = new Part { Text = "o" },
        OwnedMany = [new Part { Text = "m1", Number = 1 }, new Part { Text = "m2", Number = 2 }],
        Json = new Part { Text = "j" },
        JsonMany = [new Part { Text = "jm1" }],
        Posts = [new Post { Id = id * 10 }, new Post { Id = id * 10 + 1 }],
        Tags = [new Tag { Id = id * 100 }]
    };

public class Ctx(DbContextOptions<Ctx> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Blog>(
            b =>
            {
                b.Property(x => x.Id).ValueGeneratedNever();
                b.ComplexProperty(x => x.Complex);
                b.ComplexCollection(x => x.ComplexJson, c => c.ToJson());
                b.OwnsOne(x => x.Owned);
                b.OwnsMany(x => x.OwnedMany, o =>
                {
                    o.ToTable("Part");
                    o.WithOwner().HasForeignKey("BlogId");
                    o.HasKey("BlogId", "Number");
                    o.Property(p => p.Number).ValueGeneratedNever();
                });
                b.OwnsOne(x => x.Json, j => j.ToJson());
                b.OwnsMany(x => x.JsonMany, j => j.ToJson());
            });
        modelBuilder.Entity<Post>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<Tag>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<Animal>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<Special>();
    }

    public DbSet<Blog> Blogs { get; set; }
    public DbSet<Post> Posts { get; set; }
}

public class Blog
{
    public int Id { get; set; }
    public string Name { get; set; }
    public List<int> Primitive { get; set; }
    public Info Complex { get; set; }
    public List<Info> ComplexJson { get; set; }
    public Part Owned { get; set; }
    public List<Part> OwnedMany { get; set; }
    public Part Json { get; set; }
    public List<Part> JsonMany { get; set; }
    public List<Post> Posts { get; set; }
    public List<Tag> Tags { get; set; }
}

public class Info
{
    public string Text { get; set; }
    public int Number { get; set; }
}

public class Part
{
    public string Text { get; set; }
    public int Number { get; set; }
}

public class Post
{
    public int Id { get; set; }
    public int? BlogId { get; set; }
    public Blog Blog { get; set; }
}

public class Tag
{
    public int Id { get; set; }
    public List<Blog> Blogs { get; set; }
}

public class Animal
{
    public int Id { get; set; }
    public string Name { get; set; }
}

public class Special : Animal
{
    public string Extra { get; set; }
}

public class Everything : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object>>
{
    public void OnNext(DiagnosticListener value)
        => value.Subscribe(this);

    public void OnNext(KeyValuePair<string, object> value)
    {
    }

    public void OnError(Exception error)
    {
    }

    public void OnCompleted()
    {
    }
}

public class Suppress : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        => InterceptionResult<int>.SuppressWithResult(1);
}
