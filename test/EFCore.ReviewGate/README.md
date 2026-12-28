# Review gate

A review of a change finds problems. Some come from the change, and some were there before. This tool tells them apart: it runs a program on the
builds of EF Core before and after the change, and gives a verdict for each case in the program.

It is a tool for reviewing. It isn't part of the solution, the packages, or CI. For queries, `test/EFCore.QueryVariants` finds problems by
itself; this tool judges the ones that a reviewer has found, in any area.

## Write a program

A program is one C# file, or a folder with several. Each case has a name, the right value, and code that returns the actual value.

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ReviewGate;

Case.Run("count-after-join", 2, () => db.Orders.Join(db.Customers, ...).Count());
Case.Run("names", new[] { "Ann", "Bob" }, () => db.Customers.OrderBy(c => c.Id).Select(c => c.Name).ToList());
Case.Look("generated-sql", () => db.Orders.Where(...).ToQueryString());
```

- `Case.Run` compares the two values as JSON, so 5 equals 5.0. The order of rows counts: sort them if the query doesn't.
- `Case.Look` is for a case whose right value you don't know. If it changes, a person has to judge it.
- An exception is a result. So is a crash or a hang: the program starts again and goes on with the next case. Its setup runs again too, so
  setup must work twice.
- Each case must work on its own, because a difference counts only if the case does the same again when it runs without the others.
- What fails outside a case stops the tool. If the change can break the setup, move the setup into the case.
- `Case.SqlServer` is a connection string for a database that the tool drops afterwards, or null. Add to its end for more databases.
- Every case writes one line of JSON with `case`, `outcome` (`right`, `wrong`, `throws` or `unjudged`), `expected`, and `value` or `error`. The
  tool adds the outcome `crashes`.

## Run it

```console
dotnet run --project test/EFCore.ReviewGate/Tool -- program.cs --before 11.0.1 --after .
```

`--before` and `--after` are each a published version, the path of a checkout, which gets built, or a folder with the assemblies of EF Core. To
turn on an AppContext switch, add it: `".;Microsoft.EntityFrameworkCore.Issue12345"`. Repeat `--after` to compare several builds with the one
before. Run it without arguments for the other options.

To compare the same builds many times, prepare each of them once:

```console
dotnet run --project test/EFCore.ReviewGate/Tool -- prepare ../checkout ../builds/after
```

Set `QUERY_VARIANTS_SQLSERVER` to a connection string to give the program a SQL Server. It is the variable of the query variant tool.

## Read the verdicts

| Before | After | Verdict | Blocks the merge |
|---|---|---|---|
| right | anything else | `CausedByChange` | Yes |
| throws | crashes, or wrong | `MadeWorse` | Yes |
| crashes | wrong | `MadeWorse` | Yes |
| wrong | wrong in another way, or crashes | `NeedsJudgment` | Judge it |
| unknown | something else | `NeedsJudgment` | Judge it |
| anything | not the same in a second run | `Unstable` | Judge it |
| wrong, throws or crashes | the same | `AlreadyThere` | No |
| wrong, or crashes | throws | `Better` | No |
| wrong, throws or crashes | right | `Fixed` | No |
| right | right | `Unchanged` | No |

A wrong result without an error is the worst outcome, because nobody notices it. When both builds throw, the verdict is `AlreadyThere` even if the
errors differ, so read both.

The exit code is 0 if nothing blocks the merge, 1 if something does, 2 if the tool or the program failed, and 3 if nothing blocks but something
needs judgment. The tool prints the path of `results.jsonl`, in `artifacts/review-gate/results`, which has the full values.

## What it can't tell

- Whether the expected value is right. A mistake there turns every verdict around.
- Whether the SQL got slower or the result is right by luck.
- What a program that was compiled against the change's new API does. All programs are compiled against the published packages.

## Test the tool

```console
dotnet test --project test/EFCore.ReviewGate/Tests/Tests.csproj
```
