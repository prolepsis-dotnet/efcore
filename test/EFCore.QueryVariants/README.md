# Query variants

A fix in the query pipeline often breaks queries that look a little different, or doesn't fix them. This tool takes a query, changes it in
many small ways, and runs the variants on two builds of EF Core. It reports what the change broke, and what is still broken.

It is a tool for working on a fix. It isn't part of the solution, the packages, or CI, and it generates no tests: when it finds something
worth keeping, add a normal test for it.

## Run it

```console
dotnet run --project test/EFCore.QueryVariants/Tool -- --seed WhereEnum --before 11.0.1 --after .
```

- `--seed` is the name of a starting query in `Runner/Seeds.cs`.
- `--before` and `--after` are each a published version, or the path of a checkout, which gets built. To turn on an AppContext switch, add
  it: `"11.0.1;Microsoft.EntityFrameworkCore.Issue12345"`. That shows what a fix changes, if it can be switched off.
- `--count` is the number of variants for each model and database. The default is 1000, which takes one to two minutes after building. Half of the
  variants only change what is in the starting query, and the others also add operators.
- `--fixing 77` turns off the known issue with that number. Always use it when the change fixes a known issue: without it, a fix that does
  nothing gives a clean report.
- `--sqlite-only` skips SQL Server, and `--list-unsupported` lists the queries that no build can translate.

SQL Server is used only if `QUERY_VARIANTS_SQLSERVER` is set to a connection string. The tool creates databases named `QueryVariants_...` and
drops them. It never uses the connection string of the other tests.

The exit code is 0 if nothing is newly or still broken, 1 if something is, and 2 if the tool failed.

## Run one build alone

```console
dotnet run --project test/EFCore.QueryVariants/Tool -- --seed all --only . --count 300
```

To look for bugs that a build already has, `--only` runs that build against the query on objects in memory, with no second build. `--seed` can
then be a list with commas, or `all`. Every wrong result and every exception is a failure, grouped and shrunk, unless it matches a known issue.
Errors are in one group when their text and the operators of their queries are the same. The report shows one query of each group, so look in
`failures.jsonl`, which has every failing query, before you call a group one bug. Queries that can't be translated are listed by their error,
apart from the failures, and so are the ones that were too slow. A query that fails in memory isn't judged. All files are in
`artifacts/query-variants`.

`--parallel N`, or the variable `QUERY_VARIANTS_PARALLEL`, limits how many runner processes run at a time. The default is a third of the
processors.

Without a second build, `WorksOnEF10` in a known issue is ignored, so an entry can also hide a failure that only looks like its bug. A query
that uses a required reference to rows that a filter hides isn't judged ("NotJudged") when it returns a result or finds a value missing, since
nothing says what is right. With `--before` and `--after`, EF Core 10 says it, and a new exception is newly broken.

## Read the report

The tool prints the path of `report.md`, in `artifacts/query-variants`. The JSON Lines files next to it have every query, with its result and SQL.

| Section | Meaning |
|---|---|
| Newly broken | It worked better before the change. Fix it. |
| Still broken | It failed before the change too. If it has the same cause, the fix is incomplete. If not, it is another bug. |
| SQL changed | The result is the same, but the SQL isn't. Check that the new SQL isn't worse. |
| Known issues | Failures that match an entry in `known-issues.json`. If the change fixes some queries of an issue, the others are still broken instead. |
| Too slow to judge | They took too long after the change, even alone. Nothing is said about them. |

"Works on EF Core 10" means that a failure is a regression in 11. Every query runs on EF Core 10.0.16 too.

Failures with the same cause are in one group, which shows one query. "Shrunk" means that everything that isn't needed for the failure was
removed from it. Different groups can still have one cause.

A query that takes longer than 10 seconds on SQL Server runs again on its own, with a limit of 60 seconds. For each model and build, that happens
for at most 5 queries, after everything else is done. What is still too slow isn't judged, and it never counts as broken.

What is a correct result? The tool runs the same query on objects in memory, where reading through a null reference gives null, as in SQL. The
order of the rows is checked when the query orders them, also when `Where`, `Select`, `OfType`, paging, `Include` or `AsSplitQuery` follows, and
so is the order of a list in a row that has an `OrderBy`. Rows with equal keys can come in any order. The
exceptions are judged by EF Core 10 instead, and the summary says how many there are:

- Queries on the `RequiredFiltered` model that use `Agent`. There, a filter hides some of the agents that tickets require.
- Queries that fail in memory, such as `t.Title.Length` when `Title` is null.

If EF Core 10 fails on such a query too, a result that differs from the one before the change is reported as newly broken. Decide yourself which
one is right.

## Add a starting query

Add it to `Runner/Seeds.cs`, with a link to its issue. Take the query from the issue, and write it for the model in `Runner/Model.cs`. If the
model lacks something that the bug needs, extend the model and its rows in `Runner/Data.cs`. That changes the variants of all starting queries.

Cast values that are read through an optional reference: `(int?)t.Order!.Total` in a projection or a key. Without the cast, EF Core fails by
design when there is no order.

A query starts with `tickets`, or with another table: `Tables.All<Asset>()`.

These operators can be used: `Where`, `Select`, `GroupBy`, `OrderBy`, `ThenBy`, `Skip`, `Take`, `Distinct`, `SelectMany`, `Join`, `LeftJoin`,
`GroupJoin`, `OfType`, `Union`, `Concat`, `Except`, `Intersect`, `Include`, `ThenInclude` and `AsSplitQuery`. Inside them, there can be more. A projection must create a `Row`, which the report shows as an anonymous type.

- Write `Tables.All<Order>()` for `db.Orders`.
- The result of a join is always a row with the outer and the inner element, such as `(t, a) => new Row<Ticket, Agent>(t, a)`. For a left join, use
  `OptionalRow`. Its `B` can be null, so cast the values that are read through it. Another projection can follow in a `Select`.
- `GroupJoin` must be followed by `SelectMany(x => x.B.DefaultIfEmpty(), (x, i) => new OptionalRow<...>(x.A, i))`.
- Local variables and lists become variables in the query, so EF Core sends them as parameters.

`LeftJoin` runs as `GroupJoin` with `SelectMany` on versions before EF Core 10, which don't have it.

New ways to change a query go in `Runner/Mutators.cs`. Three rules keep false alarms out:

- Never compare a value that can be null with `<` or `>`, and never order-compare strings. C# and SQL disagree about those.
- `Skip`, `Take` and `FirstOrDefault` need an ordering on a unique value. After a join, that is the ids of both sides together.
- Expression trees must be the ones that the C# compiler creates. Some bugs depend on it.

## The model

`Runner/Model.cs` has tickets with orders, lines, regions, agents and comments, and `Runner/Hierarchies.cs` has one hierarchy for each way to
map them, with references and collections to and from derived types:

| Mapping | Types |
|---|---|
| TPH | `Asset`, `Device : Asset`, `Laptop : Device`, `Licence : Asset` |
| TPT | `Party`, `Person : Party`, `Company : Party` |
| TPC | `Payment` (abstract), `Card : Payment`, `Transfer : Payment` |

`Runner/ValueObjects.cs` has the complex and owned types, required and optional, in the columns of their owner and, for owned collections,
in tables of their own. The hierarchies have some too.

In memory, two complex values are equal when their content is. A value that is missing is null, as is anything that is read through it. A query
that returns an owned value can't track it, so it runs without tracking, and is printed with `AsNoTracking()`.

`Runner/JsonTypes.cs` has the complex and owned types in JSON columns, with complex and owned collections, and there are primitive collections.
Values are read by position too (`t.Codes[1]`): where there is no item, that is null. The items of a JSON collection have an order, which the
results keep.

An `Include` is judged by what is loaded, which the report writes in angle brackets after the entity, such as
`Ticket#7<Comments=[Comment#12<Author=Agent#1>]>`. In memory, everything is there, and the filters, orderings and paging of the include are
applied to it. Only an ordered include has to keep its order. A query with an include runs without tracking, so that nothing is filled from
entities that are tracked for another reason.

Tickets and labels are many-to-many. A list in a variable has one of many types (array, `List`, `HashSet`, immutable and read-only ones, and
interfaces), and one variable can be used in two places. `All`, `Any`, `Count`, `Max`, `Min` and `Sum` are used on lists and on arrays that
are written in the query.

## What isn't generated

Some things differ between C# and EF Core by design:

- A cast `(T)x` of an entity of another type throws in C#. In memory, the tool reads it like `x as T`, and no query projects a cast.
- Columns are never shared between sibling types.
- Owned values are never compared with each other: EF Core compares the keys of their owners.
- An item is read by position only from `Profile.Marks`, which always has two or more. Past the end of a list C# throws, and SQL gives null,
  also inside `!` and `??`, where EF Core takes the item to be there.
- A JSON collection of something that is missing isn't counted or searched. SQL has no number of items for it, while EF Core gives 0 for a
  collection of rows.
- `Max` and `Min` of a list of numbers that can't be null: of an empty list, C# throws.
- Collation, column sizes and other mapping details where C# and the database disagree by design.
- Set operations on rows that hold a collection, and two includes of one navigation with different filters. EF Core refuses both.

A cast to a derived type is followed only by members that the cast type itself declares. EF Core reads the others without looking at the
type, which is documented for columns that types share.

Shapes that hit a bug are generated anyway, and `known-issues.json` covers them. Don't leave a shape out because it fails: add an entry, so
that the queries of that shape that work are still checked. One shape is left out in part: tickets have no owned types in JSON columns (agents
do), because no set operation on tickets would work then (https://redirect.github.com/dotnet/efcore/issues/33378).

## Add a known issue

When a failure is a bug that is tracked somewhere, add it to `known-issues.json`. The error, C# and SQL are regular expressions, and all of them must
match. Make them narrow: a wide one hides other bugs. A known issue never hides a query that is newly broken.

- A null matches anything.
- For a bug that gives a wrong result, use the error `^$`, so that the entry doesn't match queries that throw. Every other wrong result of a
  query with that shape is hidden too, so say how the result is wrong if you can, with one of these:
  - `Difference` has a regular expression for a part of a row (`Expected`) and one for what the bug makes of it (`Actual`). Everything else must
    be right, except for the order of the rows.
  - `MergedRows` names an entity. It is for a bug that gives fewer rows when that entity is there more than once, or mixes the lists of those
    rows. No entity may be missing altogether, and the rows of the others must be right.
  - `RightWithIs` is for bugs in tests for a type: `as` for `x as T != null`, and `GetType` for `x.GetType() == typeof(T)`. The tool runs a wrong
    query again with `is` instead, and the entry matches only if that is right. `as, GetType` is for a query that needs both.
  - `Results` is for the rest: a regular expression for the expected result, a line break, and the actual result.
- `Model` and `WorksOnEF10` make an entry narrower. Use `WorksOnEF10` whenever all queries of the bug agree on it.
- An issue can have several entries, for example one for wrong results and one for errors.
- Ask what the bug needs, and require that. For a wrong result, the SQL often says more than the C#.
- Add an example to `Shipped_known_issues_match_their_bugs`, and a similar query with another bug that must not match. If the bug shows on SQLite
  with the version that the tests use, add the query to `ShippedIssueTests` too, which runs it.
- A query with two known bugs can match neither of their entries, because each one says that the rest of the result is right. It is reported then.
  If that happens often, add an entry for both, such as the one for 257 that needs a `Concat`.
- When the bug is fixed in every build that you compare, remove its entries.

## What it can't find

- Bugs in operators that it doesn't generate, such as `Reverse`, `Last`, `ElementAt`, `Zip`, the operators with a key selector
  (`DistinctBy`, `UnionBy`, `MaxBy`) and everything that writes (`ExecuteUpdate`, `ExecuteDelete`).
- A wrong order of the rows when a join, `GroupBy`, `Distinct` or a set operation follows the ordering, which EF Core doesn't promise to keep.
- What an `Include` loads when the entity is the inner side of a join, or is projected through a navigation of the entity with the include.
- Bugs that need split queries to run while the data changes, or more rows than the few that there are.
- Bugs in what "What isn't generated" lists.
- A wrong order of the rows when EF Core 10 judges the result. The rows are sorted before they are compared then.
- Another bug in a query that a known issue matches. Some entries only say what the query looks like, so any wrong result matches: 77, 30915,
  39690, 39759, 40032, 40117, and 408 when its aggregate is in a subquery after `FROM` or in a set operation. An entry for an error can't always
  say what the error is about either: 409 matches whatever column is missing in a query with such an array, because its name isn't always in the
  array.
- Bugs in both EF Core and LINQ to Objects, and slow SQL.
- Bugs that need data that `Runner/Data.cs` doesn't have.

## Free disk space

The runners of all builds stay in `artifacts/query-variants/runners`, about 85 MB each. The folder can be deleted at any time when the tool isn't
running.

## Test the tool

```console
dotnet test --project test/EFCore.QueryVariants/Tests/Tests.csproj
```
