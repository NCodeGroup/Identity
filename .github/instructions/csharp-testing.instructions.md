---
description: "NCode.Identity test-project conventions — true unit tests, xUnit, Moq .Verifiable() with MockBehavior.Strict, Method_State_Expected naming, #region organization, hermetic."
applyTo: "tests/**/*.cs"
---

# NCode.Identity test conventions

NCode.Identity's own rules for test projects. The project template's
[`csharp-tests.instructions.md`](csharp-tests.instructions.md) holds the general test conventions and applies to every
`*.Tests` project; this file keeps what the family adds to them or decides differently, and a bullet that names a
template rule links its section there. Where the two differ, this file wins. Production code's testability rules — the
seams, facades, and `InternalsVisibleTo` wiring that make code mockable — live in
[`csharp-production.instructions.md`](csharp-production.instructions.md) §7.

## Topic files

This file holds the rules that govern every test file. A rule that governs one kind of code is in a topic file, which
loads by itself when a file its `applyTo` names is touched. A path doesn't show all that a change does, so before a
change that a line below describes, read that file, whichever file the change is in:

- [`csharp-testing-end-to-end.instructions.md`](csharp-testing-end-to-end.instructions.md), when the change adds or
  edits an end-to-end suite.
- [`csharp-testing-host.instructions.md`](csharp-testing-host.instructions.md), when the change composes or starts a
  host, seeds a served tenant, checks a page's headers, changes configuration at runtime through the host's
  `IConfigurationRoot`, or tests a contract with an artifact the .NET gate doesn't build, such as a frontend bundle.
- [`csharp-testing-persistence.instructions.md`](csharp-testing-persistence.instructions.md), when the change reads or
  writes a database or through a store, seeds a settings document, or sets or verifies a password.
- [`csharp-testing-protocol.instructions.md`](csharp-testing-protocol.instructions.md), when the change drives a
  protocol flow, posts an interactive form, calls the management API, seeds a client that authenticates or a redirect
  URI, or serves revocation data.

Put a new rule in the topic file whose code it governs, and here only when it governs every test file. Give a topic that
fits none of them a file of its own, with a `.claude/rules/` file of the same name and paths and a line above, which
`./build/instruction-topics.ps1` checks. A topic file's `applyTo` names every test project that holds a test its rules
govern, whichever capability the project tests: when a change gives a project its first such test, the same change adds
the project to the `applyTo` and to the `.claude/rules/` file's paths. The script fails when a topic file names, in a
code span, a test type, such as a helper or an example test, that its `applyTo` doesn't cover.

## Nested calls

Test code may nest a call in an assertion or an argument list: `.editorconfig` turns `NCID0006` off under `tests/` and
`benchmarks/`
([ADR-1522](../../docs/decisions/1522-an-analyzer-fails-the-build-on-a-call-await-or-object-creation-nested-in-another-calls-arguments.md)
decision 3), so the named-local rule of [`csharp.instructions.md`](csharp.instructions.md) binds production code only.
This overrides that rule, which names no exception for tests. `./.template/Test-NestedCalls.ps1` still names the nested
calls of any C# file, and a call it names in test code needs no fix.

## Structure & naming

- 👁 **Test files mirror the folder structure and namespace of the code under test** — template
  [File Location and Namespace](csharp-tests.instructions.md#file-location-and-namespace)
  (`NCode.Identity.Json/DefaultPersistedPayloadSerializer.cs` →
  `NCode.Identity.Json.Tests/DefaultPersistedPayloadSerializerTests.cs`).
- 👁 **Test method names use the `Method_State_Expected` idiom** — template
  [Test Style](csharp-tests.instructions.md#test-style).
- ⏳ **Warnings are errors in test projects too** — template
  [Warnings and Analyzers](csharp-tests.instructions.md#warnings-and-analyzers) and
  [ADR-1127](../../docs/decisions/1127-every-project-builds-with-zero-warnings-and-the-familys-own-banned-apis-bind-shipping-code.md);
  relax a rule that is noise in tests in the `[tests/**/*.cs]` block of [`.editorconfig`](../../.editorconfig) with a
  one-line justification, never with a project-level `NoWarn`.
- ✅ **Prefer a real fix over a suppression for nullable warnings** — template
  [Warnings and Analyzers](csharp-tests.instructions.md#warnings-and-analyzers); `build/ProjectTemplate.props`
  references `Nullable.Extended.Analyzer` only in projects whose name does not end in `.Tests`.
- 👁 **Organize tests with `#region` directives** by the member under test — template
  [Regions](csharp-tests.instructions.md#regions).
- 👁 **Build a persisted fixture with its builder.** `PersistedClientBuilder`, `PersistedTenantBuilder`,
  `PersistedTeamBuilder`, `PersistedResourceServerBuilder` and `PersistedConnectionBuilder` live in
  `NCode.Identity.OpenId.Persistence.TestSupport` and `PersistedSecretBuilder` in
  `NCode.Identity.Secrets.Persistence.TestSupport`, each in the namespace of the type it builds. `Build()` copies the
  identifiers into the settings and secrets documents; their concurrency tokens come from `SettingsConcurrencyToken` and
  `SecretsConcurrencyToken`. `BuildSettings()` and `BuildSecrets()` build one document for a store that returns it
  alone, and a test that needs the document a built fixture carries reads it from the fixture (`team.Settings` in
  `TeamApiEndpointHandlerTests`). Set only the members that differ from the builder's defaults, and keep a private
  factory in a test file only for the values its tests vary (`CreateClient(bool isDisabled)` in
  `DefaultPrincipalResolverTests`). A concurrency token or identifier a test reads stays.
- 👁 **A fixture that more than one test project builds lives in a shared support project**, such as
  `NCode.Identity.OpenId.Persistence.TestSupport` or `NCode.Identity.Secrets.Persistence.TestSupport`, never as a copy
  per test file.

## Style

- 👁 **No `// Arrange`, `// Act`, `// Assert` comments; one behavior per test** — template
  [Test Style](csharp-tests.instructions.md#test-style).
- 👁 **The production code-style rules apply in tests** — template
  [Test Style](csharp-tests.instructions.md#test-style).
- 👁 **Name an `IServiceCollection` `serviceCollection`** —
  [`csharp-production.instructions.md`](csharp-production.instructions.md) §4: every local, parameter and lambda
  parameter, as in `var serviceCollection = new ServiceCollection();` and
  `builder.ConfigureTestServices(serviceCollection => …)`; an `IServiceProvider` keeps its own name.
- 👁 **Prefer the size-specific xUnit assertions** — template [Assertions](csharp-tests.instructions.md#assertions).
- 👁 **Compare an `ImmutableArray<T>` by its elements** — template
  [Assertions](csharp-tests.instructions.md#assertions).
- 👁 **Compare a record that holds a `JsonElement` member by member.** A record's generated equality compares a
  `JsonElement` by reference, so `Assert.Equal` of two records with equal settings fails unless both hold the same
  element. Assert `JsonElement.DeepEquals(expected.Settings, actual.Settings)` for the element and `Assert.Equal` for
  each other member (`RemotePlatformDirectoryTests`); a compact expected text compares with `GetRawText()`.
- 👁 **Assert on the exception type the contract guarantees** — template
  [Assertions](csharp-tests.instructions.md#assertions). Signing with a public-only RSA key raises
  `CryptographicException` on Windows and a derived `Interop+Crypto+OpenSslCryptographicException` on OpenSSL-backed
  platforms, so only `Assert.ThrowsAny<CryptographicException>` holds on both; keep `Assert.Throws<T>` for the family's
  own `JoseException` and `OpenIdException`.
- 👁 **A test that a rule refuses an alternative makes the alternative viable** — template
  [What a Test Proves](csharp-tests.instructions.md#what-a-test-proves): to prove a token is encrypted to a resource
  server's key or not at all, give the tenant a key the policy permits, and pair the test with a control.
- 👁 **Test a curve binding with a key whose size the algorithm accepts.** An algorithm checks a key's size before its
  curve, so a key on a curve of another size is refused by the size check, and the test passes with the curve rule
  removed. Use a same-size named curve where one exists (`brainpoolP256r1` for `ES256`, `brainpoolP384r1` for `ES384`,
  P-256 for `ES256K` and secp256k1 for `ES256`); otherwise use a stub key that declares the algorithm's size on another
  curve, because no other named curve has 521 bits and Ed25519 and Ed448 differ in size (`StubEccSecretKey` in
  `EccSignatureAlgorithmTests`, `StubOkpSecretKey` in `EdDsaSignatureAlgorithmTests`). An `OKP` key's use is tested the
  same way: an X25519 key has an Ed25519 key's size, so it proves that the curve's use, not the size check, refuses it
  for `EdDSA` and an Ed25519 key for `ECDH-ES`
  ([NCodeGroup/Jose ADR-1390](https://github.com/NCodeGroup/Jose/blob/v0.1.0/docs/decisions/1390-the-opt-in-eddsa-package-implements-ed25519-ed448-x25519-and-x448-clean-room-over-okp-keys.md)).
- 👁 **A test of a curve the platform may lack skips through a fact attribute, and Linux proves the gate.** .NET serves
  secp256k1 only where the platform's cryptography does (not on macOS), so a test that needs the curve is a
  `[Secp256k1Fact]`, which sets `Skip` from the package's own probe, rather than one that returns early and reports a
  pass. One unconditional test asserts that the probe answers `true` on Linux, where CI runs, so a gate that wrongly
  answers `false` cannot skip every test silently (`Secp256k1CurveTests`)
  ([NCodeGroup/Jose ADR-1392](https://github.com/NCodeGroup/Jose/blob/v0.1.0/docs/decisions/1392-ecdsa-and-eddsa-algorithms-are-fully-specified-and-bound-to-their-curve-and-es256k-is-opt-in.md)).
- 👁 **Test a contributed key type's private members with a member no standard key type uses.** A JWK counts a member as
  private when it is a standard private name (`d`, `k`, `priv` and the RSA factors) or one of its key type's
  `JsonWebKeyTypeDescriptor.PrivateMembers`, so a contributed type that keeps its private half in `d` is refused by the
  standard names, and the test passes with the type's own rule removed. Give the type a private member of its own (`sk`
  on a made-up `XKP` type), assert that the key read without its descriptor (`new JsonWebKey(element)`) reports no
  private material, and assert the refusal's error text, because a later check, the projection's JWK import
  (`IJsonWebKeyProjection.ReadPublicKey`), refuses the same key with another message
  (`ContributedKeyTypeDPoPProofTests`).
- 👁 **A fix that moves a refusal earlier is proven by a request the old code deferred** — template
  [What a Test Proves](csharp-tests.instructions.md#what-a-test-proves), such as an authorization request without
  `prompt=none`, which the old code answers with the login challenge (`302`).
- 👁 **Every branch a change adds has a test of its own, the failure and timeout branches included** — template
  [What a Test Proves](csharp-tests.instructions.md#what-a-test-proves): a caught exception, a partial failure and a
  timeout that the caller's token did not cause each get one, such as `PruneAsync_WhenThePruneTimesOut_LogsTheFailure`
  in `TenantMoveOfferPruneServiceTests`.
- ✅ **Tests encode text through a strict encoding too.** Use `SecureEncoding.UTF8` / `SecureEncoding.ASCII`; the build
  enforces it with `RS0030`. A test that needs UTF-16 or a byte-order mark builds a strict encoding, such as
  `new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true)`. See
  [ADR-1266](../../docs/decisions/1266-binary-data-uses-bufferfactory-rentals-with-explicit-sensitivity-and-text-only-strict-encodings.md).
- ✅ **Tests build binary text through `BinaryTextEncoding` too.** A test encodes and decodes its Base64, base64url and
  hexadecimal fixtures only through `BinaryTextEncoding` (`NCode.Buffers`), and base64url only in
  `BinaryTextFormat.Base64UrlStrict`, so it never builds or accepts text the product refuses; the build enforces it with
  `RS0030`. A test that checks that non-canonical text is refused, such as padding, whitespace or non-zero trailing
  bits, writes that text as a literal. See
  [ADR-1266](../../docs/decisions/1266-binary-data-uses-bufferfactory-rentals-with-explicit-sensitivity-and-text-only-strict-encodings.md).
- ✅ **No decision-record citations in `///` doc comments in tests either.** Put the citation on a `//` line after the
  doc comment (`// See ADR-1201.`), as production code does
  ([`csharp-production.instructions.md`](csharp-production.instructions.md) §10); the `doc comment citations` stage of
  [`build/dod.ps1`](../../build/dod.ps1) scans `tests/` as well as `src/`, `hosts/` and `analyzers/`.
- ✅ **A `///` or `//` paragraph in tests fits and fills as production code does.** Each line stays within 120 columns
  and holds as many whole words as fit ([`csharp-production.instructions.md`](csharp-production.instructions.md) §10);
  the `doc comment fill` stage of [`build/dod.ps1`](../../build/dod.ps1) checks `tests/` as well as `src/`, `hosts/` and
  `analyzers/`.
- ✅ **A documentation-site sample's markers are `//` lines of their own.** A sample is the region between
  `// begin-snippet: <Key>` and `// end-snippet` in `tests/NCode.Identity.Site.Tests`
  ([ADR-1550](../../docs/decisions/1550-the-documentation-sites-samples-are-regions-of-a-site-test-project-that-compiles-them-against-the-packages-public-api.md)),
  and a `//` comment line may sit right above or below either marker: the `doc comment fill` stage keeps each marker on
  its line and ends the comment paragraph beside it, so `-Fix` never joins a marker into a comment.

## Isolation & mocking

- 👁 Tests are **true unit tests** that isolate the code under test with Moq, and use the real engine where the engine
  is the unit — template [Real Collaborators](csharp-tests.instructions.md#real-collaborators).
- 👁 **Every Moq setup ends with `.Verifiable()`, names its lambda parameter `x`, and is verified by a `UnitTestBase`
  that owns a `MockRepository(MockBehavior.Strict)`** — template
  [Strict Mocks, Verified Automatically](csharp-tests.instructions.md#strict-mocks-verified-automatically).
- 👁 **`MockBehavior.Loose` only in the template's two cases** — template
  [Strict Mocks, Verified Automatically](csharp-tests.instructions.md#strict-mocks-verified-automatically): a partial
  mock of an abstract base (`CreatePartialMock<KeyManagementAlgorithm>()`) and a value-provider stub (an
  `IReadOnlySettingCollection` or `IOpenIdError` shim).
- 👁 **Hermetic: no network, no ambient host** — template [Isolation](csharp-tests.instructions.md#isolation); a stub a
  single test needs is a small local `private sealed` type in the test file.
- 👁 **A test that listens to a framework meter sees the whole process** — template
  [Isolation](csharp-tests.instructions.md#isolation). A test collects a family meter's measurements with a
  `MetricCollector` scoped to the `IMeterFactory` of its own `new ServiceCollection().AddMetrics()` provider, the
  factory the test also builds the metrics type under test from, so both share one meter scope, never with a
  `MeterListener` that matches an instrument by name (`DirectoryMetricsTests`, `DirectoryOutboxPublisherTests`).
- 👁 **Dispose a test's real service provider asynchronously** — template
  [Real Collaborators](csharp-tests.instructions.md#real-collaborators): a test that resolves the real algorithms or key
  types (`AddSecretsLibrary().AddJoseLibrary()`) implements `IAsyncLifetime` and awaits its `DisposeAsync()`.
- 👁 **Keep test-only reach through `InternalsVisibleTo`** — template
  [InternalsVisibleTo](csharp-tests.instructions.md#internalsvisibleto).
- 👁 **A strict `.Verifiable()` setup is consumed on every path that uses the shared scaffold** — template
  [Strict Mocks, Verified Automatically](csharp-tests.instructions.md#strict-mocks-verified-automatically).
- 👁 **A source-generated `ILogger<T>` needs only a loose mock.** `[LoggerMessage]` methods check `IsEnabled` first, and
  a loose mock returns `false`, so `Log` is never called and no setup is needed — a sanctioned value-provider loose mock
  (`CreateLooseMock<ILogger<T>>()`). When the log entry **is** the behavior under test (an error logged instead of
  thrown), use a strict mock with `IsEnabled(level)` returning `true` and a `.Verifiable()`
  `Log(level, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), …, It.IsAny<Func<It.IsAnyType, Exception?, string>>())`
  setup; `It.IsAnyType` matches the generated state struct.
- 👁 **Mock the enumerator the code actually calls** — template
  [Setup Techniques](csharp-tests.instructions.md#setup-techniques).
- 👁 **Moq cannot match a `ReadOnlySpan<T>` / `Span<T>` argument** — template
  [Setup Techniques](csharp-tests.instructions.md#setup-techniques) (`ISecretGenerator.ImportSharedSecretVerifier`).
- 👁 **A contract its callers' tests mock takes a `string` or a `Secret<char>`, not a span.** Moq cannot set up an
  interface member whose parameter is a `ReadOnlySpan<T>`, so a caller of a span-taking member is testable only against
  the real implementation. Plan the overload with the contract: `IPersistedGrantService.CreateGrantId` takes the grant
  key as a `string` for a key a caller presented and as a `Secret<char>` for one the server generated, and hashes it
  inside the implementation.
- 👁 **Compute a setup's expected value outside the Moq expression** — template
  [Setup Techniques](csharp-tests.instructions.md#setup-techniques) (`CS8640`, `CS9226`):
  `var expectedKey = CoordinationKeys.Create(…);`.
- 👁 **Stop the unit at the mediator to inspect a command it builds midway** — template
  [Setup Techniques](csharp-tests.instructions.md#setup-techniques) (`DefaultTokenExchangeGrantHandlerTests`).
- 👁 **Run a function argument through a strict setup.** When the unit passes a function that the collaborator calls
  midway (the `isRefusedAsync` of `ILocalAccountStore.VerifyCredentialAsync`, which receives the account key: the found
  account's id, or the submitted identifier), set up `.Returns((T1 _, T2 _, Func<…> callback, CancellationToken
  cancellationToken) => HelperAsync(callback, …,
  cancellationToken))` with a static `async` helper rather than an `async` lambda, so the delegate returns the member's
  own `ValueTask<T>` (`LocalAccountStoreSetup.SetupVerification`).
- 👁 **Match a `JsonElement` argument by content** — template
  [Setup Techniques](csharp-tests.instructions.md#setup-techniques).
- 👁 **Make one call of a strict setup fail by adding a narrower setup after the general one** — template
  [Setup Techniques](csharp-tests.instructions.md#setup-techniques) (`PlatformApiEndpointHandlerTests`,
  `DefaultTenantClientCoherenceCheckerTests`).
- 👁 **Answer a call differently each time from one counted setup, not `SetupSequence`.** Moq 4.21 has no
  `.Verifiable()` on `SetupSequence`, so a sequence escapes the repository's verification and an answer it lists but
  never gives passes unnoticed. Count the calls in a local, answer from the count, and end the setup with
  `.Verifiable(Times.Exactly(n))`:
  `.Returns(() => ++saves == 1 ? ValueTask.FromException(exception) : ValueTask.CompletedTask)`
  (`StoreManagerMockExtensions.SetupSaveChangesFailingOnce`), or `.ReturnsAsync(() => ++batches == 1 ? BatchSize : 5)`
  for a value. When the call that answers differently has arguments of its own, give it its own setup, or the narrower
  setup above. `SetupSequence` stays only in the read-and-retry case under [Other practices](#other-practices).
- ⏳ **Read time from a `FakeTimeProvider`** — template
  [Time and Concurrency](csharp-tests.instructions.md#time-and-concurrency). A test project that reads time references
  `Microsoft.Extensions.TimeProvider.Testing` in its own `.csproj`, as it references `Moq`. Start the clock at a fixed
  instant and move it with `Advance`, or with `SetUtcNow` to an exact later instant; it never moves back, so a test that
  needs an earlier time starts there; `DefaultOpenIdClientResolverTests` and `CoordinationReplayCacheTests` show it.
  Never write a `TimeProvider` subclass, or mock `GetUtcNow` to answer a time of its own. A strict `TimeProvider` mock
  stays only where a test drives a timer loop through the captured `CreateTimer` callback, below, whose setup pins the
  period, or lets armed delays elapse, as the next bullet says. The mock for armed delays forwards `GetUtcNow` to the
  `FakeTimeProvider` where the code under test reads the time. Any other test that moves the clock under a running
  service moves it from a collaborator call that the service's loop makes: moved from the test thread, the clock can
  move between the service's read of it and the arming of the timer the service computed from that read, which then
  wakes too late (`ExecuteAsync_WhenTriggersKeepComing_RetriesAnUnsettledTeamAtItsDeadline`). Such a test moves it from
  the test thread only in the loop of `Advance` that the next bullet allows. Rolling out: the strict `GetUtcNow` mocks
  that answer a time of their own, still in other test classes, move to a `FakeTimeProvider`
  ([#509](https://github.com/NCodeGroup/Identity/issues/509)).
- 👁 **Let a delay elapse only once its timer is armed, and by exactly that delay.** A loop of `Advance` that runs until
  the awaited work happens stays only where neither the code nor the test depends on how far the clock ran, as when
  `CellRegistrationServiceTests` waits for a retry to succeed. Any other test of code that polls with
  `Task.Delay(delay, TimeProvider, …)` never calls `Advance` over and over until the call completes: the clock runs on
  while the code works, so on a busy machine a token or a lease that the test means to be valid has expired by the time
  the code reads the clock. Give that code a strict `TimeProvider` mock that arms each timer on the `FakeTimeProvider`
  and records its delay, and advance by the recorded delay, as `ArmedDelays` in `NCode.Identity.Bff.Tests` does for
  `DefaultBffUserTokenServiceTests` and `DefaultBffConnectionRevalidatorTests`.
- 👁 **Drive a `BackgroundService`'s timer loop through the captured timer callback.** A `PeriodicTimer` on a
  `TimeProvider` asks it for `CreateTimer(callback, state, period, period)`: set that up on the strict `TimeProvider`
  mock, capture the callback and state in a `TaskCompletionSource`, return a strict `ITimer` whose `Dispose()` is set
  up, and start the service. Invoke the callback once per tick and await a `TaskCompletionSource` that the tick's work
  completes (`WaitAsync` with a timeout) before the next tick. Tick twice with the first tick's work failing, then
  `StopAsync` and assert `ExecuteTask.IsCompletedSuccessfully`, so a loop that ends after one tick or on a failed tick
  fails the test (`ExecuteAsync_WhenAPruneFails_PrunesAgainAtTheNextTick` in `AuditRecordPruneServiceTests`,
  `GrantPruneServiceTests` and `TenantUsagePruneServiceTests`).
- 👁 **A test of a time-windowed limit reads a `FakeTimeProvider`, never the real clock.** A real clock can cross a
  window's edge between two requests of the test, which resets the window's count and fails the test under load, as
  fixed-window tests failed the pre-push gate ([#1301](https://github.com/NCodeGroup/Identity/issues/1301),
  [#1308](https://github.com/NCodeGroup/Identity/issues/1308)). Start the clock inside a window, and move it across the
  window's edge only where the test means to.
- 👁 **An integration test that stands the host's clock still uses the suite's `ShiftedTimeProvider`, not a
  `FakeTimeProvider`,** and registers it in a `HostApplicationFactory` subclass, never only through
  `WithWebHostBuilder(…)`, as [`csharp-testing-host.instructions.md`](csharp-testing-host.instructions.md) says.
- 👁 **Capture an event handler a strict mock receives and invoke it directly** — template
  [Setup Techniques](csharp-tests.instructions.md#setup-techniques).
- 👁 **A change-token producer in a test returns a fresh token after each change** — template
  [Setup Techniques](csharp-tests.instructions.md#setup-techniques): swap in a new `CancellationTokenSource` before
  cancelling the old one (`TeamSettingsReconciliationServiceTests`).
- 👁 **Test the rate limiter with descriptors of the test's own.** `DefaultRequestRateLimiterTests`, in
  `NCode.Identity.RateLimiting.Tests`, judges through `DefaultRequestRateLimiter` with a mocked
  `IRateLimitDescriptorCatalog` and a recording `RateLimitScope` of its own that gives each descriptor its allowance.
  `DefaultTenantRateLimiterTests`, in `NCode.Identity.OpenId.Core.Tests`, judges through `DefaultTenantRateLimiter` over
  the request rate limiter that `AddRateLimitingServices()` registers, with sliding and fixed descriptors and tenant
  limits of its own. The built-in table is tested only in `DefaultRateLimitDescriptorDataSourceTests` and
  `DefaultTenantRateLimitDataSourceTests`; match the batch with
  `It.Is<IReadOnlyList<CounterIncrement>>(actual => IsSameBatch(actual, expected))`.
- 👁 **Prove a shared retrieval with a gated stub handler.** The handler awaits a `TaskCompletionSource`: start two
  calls, release the gate, and assert one request; cancel the first caller and dispose the input it passed to prove that
  the retrieval runs on its own token and its own copy (`DefaultClientCertificateRevocationCheckerTests`).
- 👁 **Test a migration rule with synthetic migrations.** Private sealed `Migration` subclasses in the test file,
  carrying the markers under test, exercise `ExpandOnlyRule.Check` without a database (`ExpandOnlyRuleTests`, in
  `NCode.Identity.Persistence.TestSupport.Tests`); a theory over each host's real migrations proves that each one is
  classified (`HostMigrationExpandOnlyTests` for the cell's, `DirectoryInitialCreateTests` for the directory's), and
  `InitialCreateTests` reads the cell's migrations through `HostMigrationCatalog`.

## Other practices

- 👁 **A strict-mock test of a read-and-retry loop returns a new object for each read** — template
  [Setup Techniques](csharp-tests.instructions.md#setup-techniques).
- 👁 **Test a read-modify-write through the update function it passes** — template
  [Setup Techniques](csharp-tests.instructions.md#setup-techniques) (`DefaultSessionServiceTests`,
  [ADR-1222](../../docs/decisions/1222-a-grant-is-changed-by-a-read-modify-write-and-a-revocation-that-retry-a-lost-race.md)).
- 👁 **A mocked `OpenIdContext`, `OpenIdTenant` or `OpenIdTeam` that the code under test disposes sets up its protected
  `DisposeAsyncCore`** — template [Setup Techniques](csharp-tests.instructions.md#setup-techniques)
  (`EndedSessionTerminationServiceTests`). A cache that evicts on a background thread ends the last reference of a
  shared mock on its own schedule, so a test whose mock it evicts releases its own references first, sets up the
  disposal and awaits it (`DefaultOpenIdTeamCacheTests`).
- ✅ **A test project's async methods are async methods of ours** — template
  [Language and Async](csharp.instructions.md#language-and-async). Every method of a test project (`tests/**`) that does
  asynchronous work — in the integration project, an `Infrastructure` helper, `BffTestHost`, and each test class's own
  helpers — returns `ValueTask` or `ValueTask<T>`, ends in `Async` and takes a `CancellationToken` last, which it passes
  to every awaited call that accepts one. `NCID0002` and `NCID0003` enforce this in every test project, as in production
  ([ADR-1496](../../docs/decisions/1496-an-analyzer-reports-an-own-async-method-that-returns-task-or-lacks-a-trailing-cancellation-token.md)).
  A test method passes `CancellationToken.None` to each of these methods and leaves the optional token of a framework
  call, such as `HttpClient.SendAsync` or `HttpContent.ReadAsStringAsync`, at its default, which is
  `CancellationToken.None` too. A list it takes, such as a client's redirect URIs, grant types or scopes, is an
  `IReadOnlyList<T>` before the token, never a `params` array, so a test passes a collection expression and
  `CancellationToken.None` (`factory.SeedPublicClientAsync(ClientId, [RedirectUri], CancellationToken.None)`). Nothing
  optional precedes the token: every caller passes each input, and a set of optional inputs is a type with `init`
  properties (`BffTestHostOptions`). A caller that hands a helper's result to an API that takes a `Task`, such as
  `Task.WhenAll`, passes `.AsTask()`. A member a framework contract declares keeps that contract's shape: xUnit test
  methods, `WebApplicationFactory`, `HttpMessageHandler` and `AuthenticationHandler` overrides,
  `IAsyncDisposable.DisposeAsync`, `IHost` and `IHostedLifecycleService` members, and the async lambdas a framework API
  takes, such as a minimal-API handler.
- ✅ **A test disposes an asynchronously disposable value asynchronously.** A value whose type implements
  `IAsyncDisposable`, such as a service provider, a scope, a `WebApplicationFactory`, a `DbContext`, a connection or a
  stream, is disposed with `await using` or `await value.DisposeAsync()`, and a test class that holds one implements
  `IAsyncLifetime` and disposes it in `DisposeAsync()`. `NCID0007` fails the build on a `using` without `await` or a
  `Dispose()` call on such a value in `tests/`; a test of a type's own synchronous `Dispose()`, a mock's
  `Setup(x => x.Dispose())` and the synchronous `ConfigureWebHost` override disable it at that line with a
  `#pragma warning disable NCID0007` and `restore` pair and a comment that gives the reason
  ([ADR-1555](../../docs/decisions/1555-a-test-disposes-an-asynchronously-disposable-value-with-await-using-which-ncid0007-enforces.md)).
- 👁 **Build a certificate subject with `X500DistinguishedNameBuilder` to choose each value's string type.** A subject
  DN is matched by RFC 4517 rules, not by bytes.
- 👁 **Pin a protocol encoder or parser to bytes another implementation wrote** — template
  [What a Test Proves](csharp-tests.instructions.md#what-a-test-proves) (`OcspOpenSslFixtures`, written by OpenSSL with
  RSA keys where the builder signs with ECDSA).
- 👁 **Validate new tests in Release before running `dod.ps1`** — template
  [Integration Tests](csharp-tests.instructions.md#integration-tests).
- 👁 **Build a JWT with exact time claims through `IJoseSerializer`, not `IJwtIssuer`.** The JWT issuer
  (`JwtIssuanceParameters.EnsureTokenLifetime`, on by default) injects a default `iat` / `nbf` / `exp` and overwrites a
  non-integer `iat`, so a test of lifetime validation (an absent, malformed, or far-off time claim) must encode its
  payload with
  `IJoseSerializer.CreateEncoder(new JoseSigningParameters(credentials)).EncodeAsync(payload, cancellationToken)`.
- 👁 **Assert a background job's effect by polling with a deadline** — template
  [Time and Concurrency](csharp-tests.instructions.md#time-and-concurrency)
  (`TenantKeyProvisioningTests.WaitForSecretIdsAsync`).
- 👁 **A test waits for a background loop's first pass before it stops the loop or changes what the loop reads.** A
  watch, a drainer or any other loop a service starts runs beside the test, so the test awaits a signal that the loop
  handled its first pass, such as a `TaskCompletionSource` that a collaborator the pass calls completes, never a fixed
  delay: under load the loop can start later than any delay (`ExecuteAsync_WhenTheWakeWatchFails_LogsItAndKeepsPolling`
  in `OutboxJobDrainerTests`).
- 👁 **Prove a worker's concurrency with a job that waits for a release** — template
  [Time and Concurrency](csharp-tests.instructions.md#time-and-concurrency) (`InProcessJobDispatchTests`); the worker
  invokes handlers through reflection, so a dispatched test job fails with `ValueTask.FromException`.

