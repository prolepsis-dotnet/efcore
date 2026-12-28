// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>Runs queries on the seeded model on SQLite.</summary>
public sealed class TestDatabase : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly Executor _executor;

    /// <param name="kind">The model.</param>
    /// <param name="interceptor">Changes what the queries do, to stand for a bug.</param>
    public TestDatabase(ModelKind kind = ModelKind.Plain, IInterceptor? interceptor = null)
    {
        _connection.Open();
        using var db = new HelpDesk(kind, b => b.UseSqlite(_connection));
        Data.Seed(db);
        _executor = new Executor(
            kind, b =>
            {
                b.UseSqlite(_connection);
                if (interceptor != null)
                {
                    b.AddInterceptors(interceptor);
                }
            });
    }

    public void Dispose()
        => _connection.Dispose();

    public RunLine Run(Expression<Func<IQueryable<Ticket>, IQueryable>> query)
        => Run(Seeds.NameRowMembers(query.Body), query.Parameters[0]);

    public RunLine Run(Expression body, ParameterExpression root)
        => _executor.Run(new Variant("id", [], body, root));

    /// <summary>Runs a query with one Where. Trees made by hand can have parts that C# has no syntax for.</summary>
    public RunLine RunWhere(Func<ParameterExpression, Expression> predicate)
    {
        var (body, root) = Where(predicate);
        return Run(body, root);
    }

    public static (Expression Body, ParameterExpression Root) Where(Func<ParameterExpression, Expression> predicate)
    {
        var root = Expression.Parameter(typeof(IQueryable<Ticket>), "tickets");
        var ticket = Expression.Parameter(typeof(Ticket), "t");
        return (Expression.Call(typeof(Queryable), "Where", [typeof(Ticket)], root, Expression.Lambda(predicate(ticket), ticket)), root);
    }
}
