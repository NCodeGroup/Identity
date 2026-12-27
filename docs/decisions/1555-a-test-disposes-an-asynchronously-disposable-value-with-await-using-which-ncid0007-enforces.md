# 1555. A test disposes an asynchronously disposable value with await using, which NCID0007 enforces

- **Status:** Accepted
- **Date:** 2026-12-26
- **Deciders:** NCode Group

## Context

The project template's [`csharp-tests.instructions.md`](../../.github/instructions/csharp-tests.instructions.md) says to
dispose a real service provider with `await using`: a synchronous `Dispose()` of a `ServiceProvider` throws
`InvalidOperationException` for a service it holds that implements only `IAsyncDisposable`, and calls `Dispose()`, never
`DisposeAsync()`, on one that implements both. The forces:

- **Review alone does not hold the rule.** A `using` without `await` reads as ordinary code and passes review, and
  before this rule the test projects held more than a thousand synchronous disposals of asynchronously disposable
  values: service providers, `WebApplicationFactory` hosts, database contexts and connections, streams and writers.
- **A banned API reaches only an explicit call.** A banned-API entry for `ServiceProvider.Dispose`
  ([project-template ADR-0102](project-template/0102-disallowed-apis-are-banned-at-build-time.md)) reports a call to it,
  never the disposal that a `using` declaration or statement makes.
- **The hazard is every asynchronously disposable type.** `AsyncServiceScope`, a host, a `DbContext` and a `Stream` each
  give asynchronous code a `DisposeAsync()` to call, and a list of types would need upkeep as the tests take packages.
- **A test is free to be asynchronous.** xUnit runs a test method that returns `Task`, and xUnit v2 calls a test class's
  `IAsyncLifetime.DisposeAsync()`, never its `IAsyncDisposable.DisposeAsync()`.
- **The packages dispose synchronously where they must.** The code under `src/` and `hosts/` disposes streams and JSON
  writers in synchronous members, which have no `await` to give.
- **NCodeGroup/Jose holds the same rule.** Its analyzer reports the same disposals as `NCJ0007`
  ([NCodeGroup/Jose ADR-1678](https://github.com/NCodeGroup/Jose/blob/main/docs/decisions/1678-a-test-disposes-an-asynchronously-disposable-value-with-await-using-which-an-analyzer-rule-enforces.md)),
  so both repositories keep one rule under one number.

## Decision

**A test disposes a value whose type implements `IAsyncDisposable` with `await using` or `DisposeAsync()`, and
`NCode.Identity.Analyzers` fails the build with `NCID0007` on a synchronous disposal of one.**

1. **Rule.** `NCID0007`, `SynchronousDisposalAnalyzer` (Reliability category), an error, reports a `using` declaration
   or `using` statement without `await` whose variable or expression has a type that is or implements
   `IAsyncDisposable`, and a call to such a value's parameterless `Dispose()`, through a cast to `IDisposable` too. It
   reads the value's static type, so a value held as `IDisposable` alone escapes it. Generated code is not analyzed.
2. **Scope.** The rule binds the code under `tests/` only: `.editorconfig` turns it off for every C# file and raises it
   to an error in its `tests/**/*.cs` section.
3. **A test class disposes in `IAsyncLifetime.DisposeAsync()`.** A test class that holds such a value implements
   `IAsyncLifetime` and awaits the value's `DisposeAsync()` there; its synchronous `Dispose()` disposes only what is
   synchronously disposable.
4. **Exceptions.** Three disposals stay synchronous, and each disables `NCID0007` at that line with a
   `#pragma warning disable NCID0007` and `restore` pair and a comment that gives the reason: a test that checks a
   type's synchronous `Dispose()` itself, a mock setup or verification of `Dispose()`, whose expression tree the
   analyzer reads as a call, and a disposal inside a synchronous framework override such as
   `WebApplicationFactory<T>.ConfigureWebHost`, which has no `await` to give.
5. **One rule, one number.** The rule carries the number that NCodeGroup/Jose's copy carries after its prefix, as
   `NCJ0007` does, and its analyzer is the same code under this repository's namespace and identifier.

## Options considered

- **A banned-API entry for `ServiceProvider.Dispose`.** Rejected: it reports an explicit call, never the disposal a
  `using` makes.
- **A rule for `ServiceProvider` alone.** Rejected: a host, a scope, a database context and a stream carry the same
  hazard, and a list of types needs upkeep.
- **The rule in production code too.** Rejected: the packages dispose streams and JSON writers in synchronous members.
- **The template's prose only.** Rejected: more than a thousand synchronous disposals passed review.
- **Every asynchronously disposable type, in tests (chosen).**

## Consequences

- A test that disposes a stream, a writer, a host or a service provider awaits its disposal, and a synchronous test that
  holds one becomes asynchronous.
- A value held as `IDisposable` alone escapes the rule.
- Smell: a `#pragma warning disable NCID0007` without its reason, or a test helper that returns an asynchronously
  disposable value as `IDisposable`.

## References

- [`analyzers/NCode.Identity.Analyzers/SynchronousDisposalAnalyzer.cs`](../../analyzers/NCode.Identity.Analyzers/SynchronousDisposalAnalyzer.cs)
  — the rule
- [ADR-1486](1486-the-repositorys-own-analyzer-project-fails-the-build-on-a-field-an-auto-property-could-replace.md):
  The repository's own analyzer project fails the build on a field an auto-property could replace — the analyzer project
- [project-template ADR-0102](project-template/0102-disallowed-apis-are-banned-at-build-time.md): Disallowed APIs are
  banned at build time — banned APIs
