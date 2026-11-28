# Code rules (analyzers)

`src/Acme.Notes.Analyzers` holds this project's own Roslyn analyzers. `Directory.Build.props` adds
them to every project, and warnings are errors in CI, so a broken rule fails the build.

| Id | Rule | Why |
| --- | --- | --- |
| EK0001 | Read the time from `TimeProvider`, not `DateTime.Now`, `UtcNow`, `Today` or `DateTimeOffset.Now`/`UtcNow` | tests control `TimeProvider` (`FakeTimeProvider`); the static clock cannot be faked |
| EK0002 | Do not block on a task with `.Result`, `.Wait()` or `.GetAwaiter().GetResult()` | blocking a thread-pool thread can starve the server and deadlock |
| EK0003 | No `async void` methods, except event handlers | an exception in `async void` crashes the process and cannot be awaited; a code fix changes it to `async Task` |

Test projects turn EK0001 off in `.editorconfig`, because tests build their fixed times from
`DateTimeOffset.UtcNow` and the like.

## Turning a rule off for one line

Prefer fixing the code. Where a rule is wrong for one place, say why next to the suppression:

```csharp
#pragma warning disable EK0002 // Main cannot be async in this host; nothing else runs yet.
host.StartAsync().GetAwaiter().GetResult();
#pragma warning restore EK0002
```

## Adding a rule

1. Add a `DiagnosticDescriptor` to `Rules.cs` with the next id, and a row to
   `AnalyzerReleases.Unshipped.md` (the Roslyn release tracking check needs it).
2. Write the analyzer next to the others: register for the smallest syntax or operation that
   shows the problem.
3. A code fix goes in `Acme.Notes.Analyzers.CodeFixes`; analyzers may not reference the Workspaces
   package, so the two live apart.
4. Add tests to `tests/Acme.Notes.Analyzers.Tests`: code that must report the rule, and code that must not.
