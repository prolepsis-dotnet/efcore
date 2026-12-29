# Check after save

A switch that checks the context and the database after every successful `SaveChanges`, in any program or test run, without a change to EF Core or
to the tests. It finds what a passing test ran past: a save that wrote the wrong thing, or left the context in a state that breaks a later save.

After each save that accepts the changes:

1. **Database.** The rows, owned and JSON parts of every tracked entity hold what is tracked, and deleted keys are gone.
2. **Second save.** Another `SaveChanges` would write nothing: no pending state, no difference from the original values or the relationship snapshot.
3. **Consistency.** Navigations, foreign keys and join entities of tracked entities agree.

It never throws and never changes a result. It writes files, and a tool reads them.

## Turn it on

Build it once:

```console
dotnet build test/EFCore.SaveCheck/Tests/Tests.csproj
```

Then set two variables for the run, the first to the hook in `artifacts/save-check/build/Hook/bin/Debug/net11.0`, the second to a new directory:

```console
DOTNET_STARTUP_HOOKS=<full path>/EFCore.SaveCheck.Hook.dll
EF_SAVE_CHECK=<directory>
```

That is all, for a test project and for any other program. When a program has several cases, it can write the name of the running one as
`{"case":"name"}` to the file `<REVIEW_GATE_OUTPUT>.current`, and the findings carry it. It works with a build of EF Core 11 and with the published packages
from 11.0.0. EF Core 10 and older aren't supported.

## Read what it found

```console
dotnet artifacts/save-check/build/Tool/bin/Debug/net11.0/EFCore.SaveCheck.Tool.dll <after> --before <before>
```

`<before>` is the directory of the same run on the build without the change. Without `--before`, it prints everything. Always compare: EF Core has
known bugs, and many tests do things on purpose that look wrong here, such as changing the database behind the context.

- **New** is what to look at. The same test or case was checked before, without this finding.
- **In a test or case that wasn't checked before** has no "before". Read it as a finding of a new test.
- **Gone** is what the change repaired, or what isn't reached any more.
- **New errors in the check itself** can be the change's fault, for example when the query that reads the rows back throws.

The exit code is 0 when nothing (new) was found, 1 when something was, and 2 when nothing was checked or the check didn't work. A run in which nothing
was checked is not a good result.

When one directory has the reports of two builds, as after one program that ran on both, name both, each as a published version or as the folder with its
assemblies: `<directory> --builds 11.0.1 ../builds/after`.

## What it doesn't see

- Saves with `acceptAllChangesOnSuccess: false`, failed and canceled saves, and saves that an interceptor suppresses. The next save that succeeds is checked.
- Providers other than SQLite, SQL Server and InMemory. On InMemory, entities with complex properties.
- Rows that the context doesn't track, such as one that a save should have deleted without knowing about it.
- The database, under an ambient transaction, and for entity types that are mapped to a view. Parts 2 and 3 still run.
- Properties that aren't loaded automatically, and shadow properties of the elements of a complex collection.
- A context whose services have a diagnostic listener with another name than EF Core's own.
- Whether what is tracked is what the application meant. When both the context and the database are wrong in the same way, it is silent.

## How it works

`DOTNET_STARTUP_HOOKS` makes .NET load `Hook` before `Main`. It subscribes to the diagnostic listener of EF Core, which announces each save with its
context, and to the events of that context until the save is over. The rows are read by a second context with its own services, on the same
connection and transaction, so its queries don't show in the log of the test. It uses internal types of EF Core, so a change to those can break it: the
tool says so.
