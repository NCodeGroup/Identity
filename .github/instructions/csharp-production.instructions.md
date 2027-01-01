---
description: "NCode.Identity production C# conventions — async, public-API discipline, file/code organization, extension methods, build gates, clean code, testability, and provenance."
applyTo: "src/**/*.cs,hosts/**/*.cs,analyzers/**/*.cs"
---

# NCode.Identity coding conventions (production)

NCode.Identity's own production coding rules. The project template's [`csharp.instructions.md`](csharp.instructions.md)
holds the general C# rules and applies to every `.cs` file; this file keeps what the family adds to them or decides
differently, and a bullet that names a template rule links its section there. Where the two differ, this file wins.
Test-project rules live in [`csharp-testing.instructions.md`](csharp-testing.instructions.md). The `.editorconfig`,
CSharpier, and analyzers enforce the machine-checkable subset. When a family convention changes, change it **here**
first. The _reasoning_ behind a non-obvious rule or seam lives in an ADR under
[`docs/decisions/`](../../docs/decisions/) — link to it rather than inlining the rationale.

**Legend** — how each rule is enforced:

- ✅ **Tool-enforced** — the build / [`build/dod.ps1`](../../build/dod.ps1) fails if broken (analyzer, CSharpier, or
  compiler).
- 👁 **Review-only** — not yet machine-checkable; confirmed in code review.
- ⏳ **Rolling out** — the tooling is wired but the existing surface is still being brought into compliance; treat as 👁
  today.

---

## Topic files

This file holds the rules that govern every production file. A rule that governs one kind of code is in a topic file,
which loads by itself when a file its `applyTo` names is touched. A path doesn't show all that a change does, so before
a change that a line below describes, read that file, whichever file the change is in:

- [`csharp-accounts.instructions.md`](csharp-accounts.instructions.md), when the change sets, judges, hashes or verifies
  a password or a one-time code, writes or serves the claims of a local account, ends sessions after such a change, or
  does work under a won lease or a logout, as the BFF does.
- [`csharp-background.instructions.md`](csharp-background.instructions.md), when the change adds a hosted service, a
  background pass, a cache another replica must hear about, a coordination record or counter, a property bag, or a fetch
  of a URL someone else supplies.
- [`csharp-browser.instructions.md`](csharp-browser.instructions.md), when the change authenticates a cookie, writes an
  HTML page or serves a frontend bundle's files.
- [`csharp-endpoints.instructions.md`](csharp-endpoints.instructions.md), when the change maps a route, binds a request,
  answers a problem, limits a caller or contributes to an OpenAPI document.
- [`csharp-grants.instructions.md`](csharp-grants.instructions.md), when the change authenticates a client, issues,
  spends, rotates or revokes a grant, or ends a session.
- [`csharp-hosts.instructions.md`](csharp-hosts.instructions.md), when the change edits a host's `Program.cs`, a host
  command, a health probe, HTTP logging or the local-development posture.
- [`csharp-jose.instructions.md`](csharp-jose.instructions.md), when the change reads, validates or issues a JWT, reads
  or writes a JSON Web Key or a client certificate, or reads or stamps a protocol time.
- [`csharp-packages.instructions.md`](csharp-packages.instructions.md), when the change adds a package or a project
  reference, adds, renames or removes a public member, or registers a service.
- [`csharp-persistence.instructions.md`](csharp-persistence.instructions.md), when the change edits an entity, a store,
  a migration, a query that crosses tenants or a document stored at rest.
- [`csharp-secrets.instructions.md`](csharp-secrets.instructions.md), when the change handles a key, a secret, a
  password or a token as bytes or text, encodes binary text, or rents or allocates a buffer.
- [`csharp-settings.instructions.md`](csharp-settings.instructions.md), when the change adds or reads a setting,
  resolves effective settings, or stores a settings document.
- [`csharp-telemetry.instructions.md`](csharp-telemetry.instructions.md), when the change adds a log message, an event
  ID, an instrument, a metric attribute or a span.

Put a new rule in the topic file whose code it governs, and here only when it governs every production file. Give a
topic that fits none of them a file of its own, with a `.claude/rules/` file of the same name and paths and a line
above, which `./build/instruction-topics.ps1` checks.

## 1. Language & async

- ✅ **Async methods return `ValueTask`, end in `Async` and take the `CancellationToken` last** — template
  [Language and Async](csharp.instructions.md#language-and-async); `NCID0002` reports a method that returns `Task` or
  `Task<T>`
  ([ADR-1496](../../docs/decisions/1496-an-analyzer-reports-an-own-async-method-that-returns-task-or-lacks-a-trailing-cancellation-token.md)).
  A mediator handler whose contract returns `Task` is a framework boundary too.
- ✅ **Every async method of ours takes a `CancellationToken`, even when none of its awaited calls takes one** — such as
  one whose only asynchronous call is `IAuthorizationService.AuthorizeAsync`. The token is part of the method's
  contract, so a call added later honors it; a root call site with no token in hand passes `CancellationToken.None`.
  `NCID0003` reports an async method whose last parameter is not a `CancellationToken`
  ([ADR-1496](../../docs/decisions/1496-an-analyzer-reports-an-own-async-method-that-returns-task-or-lacks-a-trailing-cancellation-token.md)).
  The first exception is a method whose whole work follows a committed change and runs on its own bounded token through
  `PostCommitWork`, such as every `IManagementAuditRecorder` and `IPostCommitSecurityEffects` method: it takes no
  `CancellationToken`, so no caller can pass one that drops the effect
  ([ADR-1351](../../docs/decisions/1351-work-that-follows-a-committed-change-runs-on-its-own-bounded-token.md)). The
  second is a method an ADR makes uncancellable: its whole awaited work runs on `CancellationToken.None` because a
  caller's abort must not drop it
  ([ADR-1291](../../docs/decisions/1291-the-bff-refreshes-a-sessions-token-single-flight-under-a-lease-its-winner-releases-by-owner-token.md),
  [ADR-1293](../../docs/decisions/1293-the-bff-ends-sessions-by-a-guarded-logout-form-post-and-by-back-channel-logout-through-indexes.md)).
  It takes no token either, since a parameter it ignores would misstate its cancellation. Each such type or wrapper
  carries a `[SuppressMessage("Design", "NCID0003", Justification = "...")]` whose justification cites the ADR. The
  analyzer skips, without a suppression, a method group handed to an ASP.NET Core API, an xUnit test method, a
  middleware `Invoke`/`InvokeAsync`, an entry point, `DisposeAsyncCore` and an override or implementation of a foreign
  member.
- ✅ **No sync-over-async** — template [Language and Async](csharp.instructions.md#language-and-async);
  [`build/BannedSymbols.txt`](../../build/BannedSymbols.txt) bans it in every project, tests included (`RS0030`).
- 👁 **Fire-and-forget offloads use `Task.Run`, never `Task.Factory.StartNew` with an `async` delegate** — template
  [Language and Async](csharp.instructions.md#language-and-async).
- ✅ **No `ConfigureAwait(false)`.** The family's libraries are ASP.NET-Core-oriented, so the template's
  [Language and Async](csharp.instructions.md#language-and-async) rule for code that runs only under ASP.NET Core
  applies to all of them; `CA2007` is disabled, not required.
- 👁 **Request-abort cancellation is a disconnect, not an error** — template
  [Language and Async](csharp.instructions.md#language-and-async).
- ✅ **Collection expressions** — template [Collection Expressions](csharp.instructions.md#collection-expressions).
- ✅ **`const` for compile-time literal values** — template
  [Constants for Literals](csharp.instructions.md#constants-for-literals).
- ✅ **UTF-8 string literals (`u8`)** — template [UTF-8 String Literals](csharp.instructions.md#utf-8-string-literals); a
  fixed protocol label, such as an HKDF `info` or a hash prefix, is a `static ReadOnlySpan<byte>` property.
- ✅ **Nullable reference types are on, nullable warnings are errors, and the null-forgiving operator (`!`) is banned** —
  template [Nullability and Invariants](csharp.instructions.md#nullability-and-invariants).
- ⚠️ **`T?` under a `where T : notnull` constraint is not `Nullable<T>` for a value type** — template
  [Nullability and Invariants](csharp.instructions.md#nullability-and-invariants); it bit the settings lattice
  ([ADR-1010](../../docs/decisions/1010-settings-merge-as-ceilings-and-floors-unset-lists-restrict-nothing-and-a-secure-baseline-supplies-defaults.md)).
- ✅ **`Debug.Assert` is for internal invariants only, never for input** — template
  [Nullability and Invariants](csharp.instructions.md#nullability-and-invariants).
- 👁 **Validate untrusted text as written, not only as parsed** — template
  [Nullability and Invariants](csharp.instructions.md#nullability-and-invariants). `TenantAddressRules.TryParseIssuer`
  checks an issuer's raw string, and an identifier compared byte for byte, such as a redirect URI, is never normalized
  through `UriBuilder` or `UriJsonConverter` either
  ([ADR-1203](../../docs/decisions/1203-redirect-uris-are-matched-exactly-as-written-and-their-kinds-are-narrowed-by-settings.md)).
- ✅ **Auto-properties over fields, `private` members and a `Lock` included** — template
  [Members and Constructors](csharp.instructions.md#members-and-constructors). `NCID0001`, from
  `analyzers/NCode.Identity.Analyzers`, fails the build of every project on a field that is not a `const`, a `ref`
  field, a `volatile` or fixed-size buffer field, a field of a `[StructLayout]` or `[InlineArray]` struct, or a field
  the code uses by reference (`ref`, `out` or `in`, `Interlocked`, `Volatile`, `&`, or an in-place call on a mutable
  struct)
  ([ADR-1486](../../docs/decisions/1486-the-repositorys-own-analyzer-project-fails-the-build-on-a-field-an-auto-property-could-replace.md)).
- 👁 **The narrowest accessor shape** — template
  [Members and Constructors](csharp.instructions.md#members-and-constructors).
- 👁 **Primary constructors wherever they can express the type**, converting single-purpose constructors too — template
  [Members and Constructors](csharp.instructions.md#members-and-constructors); buffering a collection with `[.. param]`
  or a guard folded into an initializer still fits a primary constructor.

- 👁 **Constants and statics at the top of the type** — template [Layout](csharp.instructions.md#layout). In a static
  class with C# 14 `extension(...)` blocks, the blocks are its instance members: every const, static field, static
  property and static method, private helpers included, sits before the first `extension(` block, in its own relative
  order.

## 2. Public API discipline

- 👁 **`public` is a deliberate decision, never a default** — template [Public API](csharp.instructions.md#public-api);
  the `DefaultFoo` implementation behind a public interface stays `internal` (§3).
- 👁 **Correct-by-default** — template [Security Defaults](csharp.instructions.md#security-defaults): no public API
  disables issuer, audience, signature, lifetime or algorithm validation.
- 👁 **A policy that a replaceable public service must apply is itself a public seam** — template
  [Public API](csharp.instructions.md#public-api): a replacement of `ITokenService` resolves `IAccessTokenPolicyService`
  and `IClientJwtCredentialSelector`
  ([ADR-1158](../../docs/decisions/1158-the-tenant-signs-an-access-token-and-its-client-and-targeted-resource-servers-bound-it.md),
  [ADR-1155](../../docs/decisions/1155-jwts-exchanged-with-a-client-follow-its-registered-metadata-within-its-effective-ceilings.md)).
- 👁 **Extensibility is the default: a vocabulary is open unless it is provably closed.** The family exists to be
  extended — by consumers and by sibling packages — without editing it, so every set of named values (kinds, types,
  modes, scopes, formats, methods, reasons, statuses, plans) is **open** by default and modeled as:
    - **Names** — `public const string` values in a static class (`OpenIdSettingNames`, `OpenIdSettingScopes`,
      `OpenIdProtocol.GrantTypes`), compared ordinally and documented as the **known** values, never as all of them.
    - **Registered data or strategies**, when a member carries behavior or relationships (a rule, a parent, an
      implementation) — a descriptor contributed through `ICollectionDataSource<T>` or a strategy collection from DI
      ([ADR-1001](../../docs/decisions/1001-behavior-is-a-service-a-strategy-collection-or-a-mediator-seam-chosen-by-one-ladder.md)),
      resolved by name through a catalog that validates the whole set when it is composed (duplicate names, dangling
      references, cycles) — the pattern of `SettingDescriptor`, `SettingScopeDescriptor`, `ISecurityProfile`, and the
      client-authentication handlers. Input naming an unregistered member is **rejected** (the vocabulary of
      _registered_ values is closed,
      [ADR-1139](../../docs/decisions/1139-setting-names-are-a-closed-vocabulary-changed-outright-and-settings-the-server-cannot-honor-fail-loudly.md)),
      never ignored.

    An **`enum` is allowed only when the reviewer can state all three:** (1) the members are fixed by something that
    cannot grow without this library changing — a finite enumeration of an external spec that the library implements in
    full (`RequestObjectSource`), the outcome set of one library-owned operation's contract (`PasswordVerificationResult`,
    `OutboundHttpReadResult`), or a mirror of a framework type (`ObjectJson*Handling`); (2) no consumer, deployment, or
    sibling package could reasonably need another member — ask **"could a package that is not this one ever need to add
    one?"**, never "does this package own today's members?"; and (3) a new member would require a change to this library
    anyway. Whatever the representation:
    - 🚫 **No `[Flags]` for a vocabulary that may grow** — its bit space and the meaning of every combination are
      closed.
    - 🚫 **No relationships among members encoded in code.** A `switch`, a bit mask, or a hard-coded chain describing a
      vocabulary's hierarchy, compatibility, or order is lock-in even when the names are strings; make the relationship
      registered data and let the catalog derive it.
    - 🚫 **No exhaustive `switch` over an open vocabulary to choose behavior** — dispatch to the strategy registered for
      the name.
    - 🚫 **No trait inferred from a member's name.** A suffix or prefix test such as `EndsWith(".jwt")` is a hard-coded
      relationship too. The registered strategy declares the trait
      (`IAuthorizationResponseModeHandler.SecuredResponseMode`), and the catalog validates it when composed
      ([ADR-1201](../../docs/decisions/1201-authorization-responses-are-delivered-by-registered-response-mode-handlers.md)).
    - A persisted or wire value is its string name, never an ordinal, so an older node that meets a newer member fails
      closed by name instead of misreading a number.

    The lesson behind the rule: setting scopes were first a `[Flags]` enum of the deployment root, the tenant, the client
    and the resource server, with their cascade hard-coded in a `switch`, judged closed because the library owned all four entities — which
    shut out every extension that stores settings for an entity of its own. They are registered `SettingScopeDescriptor`
    data. See [ADR-1150](../../docs/decisions/1150-vocabularies-are-open-unless-provably-closed.md).

- 👁 **No secret material on the public surface** — template
  [Types and Collections](csharp.instructions.md#types-and-collections).
- 👁 **Data, options, context and event types are `sealed`**, with `init` or get-only members and concrete collections
  (`List<T>`, never `IList<T>`) — template [Types and Collections](csharp.instructions.md#types-and-collections).
- 👁 **Seal by derivation intent, not by visibility** — template
  [Types and Collections](csharp.instructions.md#types-and-collections). The Abstractions extension points (`SecretKey`,
  `Algorithm`, `OpenIdContext`, `OpenIdClient`, `KnownParameter`) stay unsealed.
- 👁 **A `readonly record struct` for a small, immutable value** — template
  [Types and Collections](csharp.instructions.md#types-and-collections) (`SettingKey<T>`, `UriDescriptor`, the
  `*Command` and `*Disposition` types).
- 👁 **A JSON-deserialized DTO captures unknown fields** with a
  `[JsonExtensionData] public Dictionary<string, JsonElement>? ExtensionData { get; set; }` member, so an unrecognized
  wire member round-trips instead of being silently dropped.
- 👁 **Buffer by default; stream deliberately** — template
  [Types and Collections](csharp.instructions.md#types-and-collections).
- 👁 **Own every stored collection; pick the concrete type by usage** — template
  [Types and Collections](csharp.instructions.md#types-and-collections).
- 👁 **Signatures speak in read-only interfaces; storage stays concrete** — template
  [Types and Collections](csharp.instructions.md#types-and-collections); a local stays concrete through `var` over an
  explicit initializer.
- 👁 **No behavior-selecting flag arguments** — template [Public API](csharp.instructions.md#public-api).
- 👁 **A configuration callback takes one growable type** — template [Public API](csharp.instructions.md#public-api).
- 👁 **Mark infrastructure-public types** — template [Public API](csharp.instructions.md#public-api), with the summary
  _"This API supports the NCode.Identity infrastructure and is not intended to be used directly from your code."_
- ⏳ **At most one overload per method name carries optional parameters (`RS0026`)** — template
  [Public API](csharp.instructions.md#public-api) (`IJoseSerializer.Deserialize<T>` and `VerifyJws<T>`).
- 👁 **Required inputs are constructor parameters; optional inputs are `init` properties** — template
  [Public API](csharp.instructions.md#public-api).
- 👁 **Annotate a reflection-/DI-/serializer-consumed public type with `[PublicAPI]`** (JetBrains.Annotations) — the
  house pattern across the packages. Members of a public type touched only by the JSON serializer, the options binder,
  or the DI container have no in-repo call site, so the unused-member analyzers flag them; `[PublicAPI]` states the
  intent and silences the noise without a null-forgiving or pragma escape hatch. **Do not apply `[PublicAPI]` to an
  internal type or to a member of one**, such as the extension member of a folder's internal `DefaultRegistration` — an
  internal implementation is reached through in-assembly call sites (its interface, its DI registration, the
  registration that composes it), so the analyzers do not flag it and the annotation would misstate it as public
  surface.

## 3. File & code organization

- ✅ **One type per file** — template [File and Code Organization](csharp.instructions.md#file-and-code-organization).
- 👁 **The single canonical implementation of an `IFoo` is `DefaultFoo`** — template
  [File and Code Organization](csharp.instructions.md#file-and-code-organization) and
  [project-template ADR-0105](../../docs/decisions/project-template/0105-the-canonical-implementation-is-named-defaultfoo.md)
  (`IJoseSerializer` → `DefaultJoseSerializer`, `ITokenService` → `DefaultTokenService`).
- 👁 **No nested types**, except the template's two — template
  [File and Code Organization](csharp.instructions.md#file-and-code-organization).
- 👁 **A type's folder is decided by what the type is, organized by purpose** — template
  [File and Code Organization](csharp.instructions.md#file-and-code-organization). A single-purpose package (all
  abstractions) stays flat. Name a group for its purpose (`KeyTypes`, `Algorithms`, `Stores`, `Pkce`, `OutboundHttp`,
  `ResourceServers`, `Cryptography`); a contract, its DTOs and its `Default*` implementation share one purpose namespace
  across the `.Abstractions`/implementation pair, and that folder registers its own services (`AddPkceServices()`). An
  endpoint's own replaceable services live at that endpoint's root namespace (`…Endpoints.Registration`), and a service
  used by a single grant lives with that grant (`…Endpoints.Token.TokenExchange`).
- ✅ **The public namespace is a stable contract and does not have to mirror folders** — template
  [File and Code Organization](csharp.instructions.md#file-and-code-organization). `IDE0130` is opted out in
  [`.editorconfig`](../../.editorconfig) and `RootNamespace` pins a package's base namespace; public options are the
  exception, whose `Options/` folder carries a `.Options` sub-namespace.
- 👁 **Interface names state the role; the namespace supplies the brand** — template
  [File and Code Organization](csharp.instructions.md#file-and-code-organization).

## 4. Extension methods & DI registration

- ✅ **C# 14 `extension` member syntax** — template
  [DI Registration and Extension Methods](csharp.instructions.md#di-registration-and-extension-methods)
  (`extension(IServiceBuilder<OpenIdCoreLibrary> builder) { … }` in `DefaultRegistration.cs`).
- ✅ **One receiver type per static class (`CA1708`)** — template
  [DI Registration and Extension Methods](csharp.instructions.md#di-registration-and-extension-methods).
- 👁 **When two receiver interfaces are unrelated but a concrete type implements both, target their common base** —
  template [DI Registration and Extension Methods](csharp.instructions.md#di-registration-and-extension-methods)
  (`NCode.Jose.Json.ObjectGraphExtensions.TryGetValue<T>`).
- 👁 **Null-guard the receiver** — template
  [DI Registration and Extension Methods](csharp.instructions.md#di-registration-and-extension-methods).
- 👁 **Name the receiver in a receiver-argument exception even though `CA2208` objects** — template
  [DI Registration and Extension Methods](csharp.instructions.md#di-registration-and-extension-methods).
- 👁 **Choose the DI shape deliberately** — template
  [DI Registration and Extension Methods](csharp.instructions.md#di-registration-and-extension-methods) and
  [ADR-1001](../../docs/decisions/1001-behavior-is-a-service-a-strategy-collection-or-a-mediator-seam-chosen-by-one-ladder.md).
  The mediator is `NCode.Mediator`'s `ICommandHandler<T>`, and each built-in strategy of an open vocabulary is its own
  class (the redirect URI kinds).
- 👁 **Mediator handlers run in descending `ISupportMediatorPriority` order** — `DefaultMediatorPriorities.High` (100)
  first, `Low` (-100) last. When one handler depends on another's effect, state it with priorities, never with
  registration order. A handler that observes or repairs state for the rest runs `High` (the default validators, the
  development secret pruner), and a handler that consumes what the others leave runs `Low` (tenant key provisioning,
  [ADR-1169](../../docs/decisions/1169-every-tenant-is-provisioned-with-a-persisted-key-for-each-configured-algorithm-it-uses.md)).
- 👁 **Bind configuration strictly and validate it when the host starts** — template
  [Configuration and Options](csharp.instructions.md#configuration-and-options). Bind through `NCode.Registration`'s
  `BindStrictly`, which names the section in the error. A seeded client's id and redirect URIs have no library default:
  the host's environment overlay declares them beside the configuration that publishes them
  ([ADR-1370](../../docs/decisions/1370-a-host-runs-the-deployment-posture-unless-configured-for-local-development-and-always-names-its-root-key-provider.md)).
  An extension binds its own section rather than adding keys to one the server owns. Parse an absolute URI with
  `NCode.Identity.OpenId.AbsoluteUri.TryParse`, which requires its own `scheme:` and no whitespace, never with
  `Uri.TryCreate` alone. Check a service URL (a directory URL, an issuer, a cell's management URL) with
  `AbsoluteUri.TryParseServiceUrl`, `TryParseHttpsServiceUrl` or `TryParseAnyHttpServiceUrl`, never with a copy of its
  checks. Keep a value compared verbatim, such as a CORS origin, in the form it is compared in. An options validator
  refuses an enum value that `Enum.IsDefined` rejects (`InProcessJobDispatcherOptionsValidator`,
  [ADR-1242](../../docs/decisions/1242-deferred-work-runs-through-a-replaceable-job-dispatch-port-with-a-concurrent-in-process-default.md)).
  See
  [ADR-1137](../../docs/decisions/1137-configuration-binds-strictly-and-every-option-timer-period-and-retention-is-validated-at-startup.md),
  [ADR-1139](../../docs/decisions/1139-setting-names-are-a-closed-vocabulary-changed-outright-and-settings-the-server-cannot-honor-fail-loudly.md),
  and [ADR-1140](../../docs/decisions/1140-setting-values-are-validated-against-their-domain-not-only-their-type.md).
- 👁 **A singleton service is stateless** — template
  [DI Registration and Extension Methods](csharp.instructions.md#di-registration-and-extension-methods); a
  client-authentication result memoized on a singleton let a later request reuse it whatever its credentials. Keep
  per-request state on the request (`HttpContext.Items`, the `OpenIdContext`).
- 👁 **Correctness never depends on process-local state** — template
  [Distributed State and Background Work](csharp.instructions.md#distributed-state-and-background-work): the host runs
  as interchangeable replicas
  ([ADR-1134](../../docs/decisions/1134-the-platform-and-the-host-follow-written-cloud-native-operating-principles.md)),
  and state another replica must see goes to the database or to NCode.Coordination.
- 👁 **An options validator reads no other options** — template ADR-0106 decision 3. An `IValidateOptions<T>` takes no
  `IOptions<…>`, `IOptionsMonitor<…>` or `IOptionsSnapshot<…>`: the local-development switch is the registered
  `LocalDevelopmentMode`, a check across two options types is a start check (`BffRefreshLeaseStartupCheck`), and a key
  wrapper reports its own configuration through `IKeyWrapper.GetConfigurationFailures`, and the adapter over a key
  management service also through the internal `IReferencedKeyWrapper.GetReferenceConfigurationFailures`, which
  `DefaultKeyWrapperCatalog` collects for the selected providers as it is composed on every host start. A
  `SecretProtectionOptions` validator resolves no key wrapper, so the graph stays acyclic
  ([ADR-1414](../../docs/decisions/1414-a-tenant-can-wrap-its-master-keys-under-a-root-key-it-controls.md)).
- 👁 **Name an `IServiceCollection` `serviceCollection`** (parameter, local, or extension receiver) and the builder
  property `ServiceCollection` — never `services` or `service`. The canonical `NCode.Registration` builder sets this
  shape; keep it uniform everywhere, including tests.

## 5. Formatting & build gates

- ⏳ **CSharpier** formatting (`dotnet csharpier check .`, wired into [`build/dod.ps1`](../../build/dod.ps1)). Run
  `dotnet csharpier format .` before committing, but always via the **repo-pinned** tool (`dotnet tool restore` first) —
  a globally-installed CSharpier can rewrite a constructor-initialized collection (`new T(args) { … }`) into the C# 14
  **preview** `[with(args), …]` collection-expression-arguments form, which fails the build under `LangVersion=latest`
  (CS8652). The gate is `dotnet csharpier check .` and it accepts the constructor form; if `format` ever emits
  `[with(…)]`, revert to the constructor form. CSharpier 1.x formats XML too; generated output is excluded via
  [`.csharpierignore`](../../.csharpierignore). The house style CSharpier enforces: **file-scoped namespaces**, 4-space
  indentation, and a **trailing comma** on every multi-line object / collection / enum member list. Line endings are
  **LF** ([`.gitattributes`](../../.gitattributes), [`.editorconfig`](../../.editorconfig)), and the check fails a file
  with CRLF endings ("different line endings than formatting it would result in") — which a file created on Windows by a
  tool that ignores `.editorconfig` gets; `dotnet csharpier format <file>` fixes it.
- ⏳ **Code-style analyzers run on build** — the template's build settings
  ([project-template ADR-0100](../../docs/decisions/project-template/0100-warnings-are-errors-in-every-project.md)); a
  rule [`.editorconfig`](../../.editorconfig) raises to `warning` fails the build.
- ✅ **No unused `using` directives (`IDE0005`)** — template [Build](csharp.instructions.md#build);
  [`.editorconfig`](../../.editorconfig) raises it solution-wide, and CSharpier runs again after
  `dotnet format style --diagnostics IDE0005`.
- ✅ **Every C# file starts with the two-line license header** `// Copyright © NCode Group` and
  `// SPDX-License-Identifier: Apache-2.0`, then a blank line — no `#region`, no year.
  [`.editorconfig`](../../.editorconfig) sets it as `file_header_template` and raises `IDE0073` to `warning`, so a
  missing or different header fails the build, tests included; Visual Studio and Rider insert it in new files, and the
  `IDE0073` fix adds it. Generated code (EF migrations, `// <auto-generated>` files) is exempt
  ([ADR-1309](../../docs/decisions/1309-c-files-carry-a-two-line-spdx-header-that-the-build-checks.md)).
- ✅ **Banned APIs** (`Microsoft.CodeAnalysis.BannedApiAnalyzers`, `RS0030`) from
  [`build/BannedSymbols.txt`](../../build/BannedSymbols.txt), from the project template, in every project, tests
  included — no `Newtonsoft.Json` (use `System.Text.Json`), no sync-over-async, no `JsonDocument.Parse` — and from
  [`BannedSymbols.txt`](../../BannedSymbols.txt), this repository's own list for shipping code: no legacy
  `JwtSecurityTokenHandler` / `JwtSecurityToken` (use `JsonWebTokenHandler`) and no throwing Unix-time factories. Add
  house rules to that file as they emerge. `BannedSymbols.Encoding.txt` bans lenient text encodings and the .NET Base64,
  base64url and hexadecimal members in every project, tests included, `BannedSymbols.Buffers.txt` bans the bare buffer
  sources in every project but the test projects, and `BannedSymbols.PropertyBag.txt` bans the property-bag factories in
  every project, tests included
  ([ADR-1266](../../docs/decisions/1266-binary-data-uses-bufferfactory-rentals-with-explicit-sensitivity-and-text-only-strict-encodings.md)).
- ⏳ **Warnings-as-errors in every project, tests and hosts included, and NuGet vulnerability advisories (`NU190x`) as
  errors in CI** — template [Build](csharp.instructions.md#build) and
  [ADR-1127](../../docs/decisions/1127-every-project-builds-with-zero-warnings-and-the-familys-own-banned-apis-bind-shipping-code.md).
- ✅ **The whole gate is [`build/dod.ps1`](../../build/dod.ps1)** — template [Build](csharp.instructions.md#build).
- ⏳ **Local inner loop: `./build/dod.ps1 -Fast`, narrowed with `-Filter`** — template
  [Build](csharp.instructions.md#build). `./build/dod.ps1 -Fast -Affected -MaxCpuCount 2` (only the test projects the
  change reaches since its merge base with `origin/main`, at the cap an agent build takes) is the **local pre-push
  gate**, and the plain `./build/dod.ps1` is the full gate, which runs in the merge queue, on `main` and on release
  lines
  ([ADR-1263](../../docs/decisions/1263-branches-and-pull-requests-run-an-affected-gate-and-the-merge-queue-runs-the-full-gate.md)).
- 👁 **Never run two `dotnet build` / `dotnet test` invocations concurrently in one clone** — template
  [Build](csharp.instructions.md#build); here they fail with `MSB4018` on Nerdbank.GitVersioning's
  `obj/<config>/<tfm>/<Project>.Version.cs.new`.
- 👁 **Run the full `dod.ps1` before calling a structural change done** — template
  [Build](csharp.instructions.md#build); a `git mv` of a file open in the editor can be undone by the editor re-saving
  its stale buffer, leaving a duplicate type that only a clean Release build surfaces.

## 6. Clean Code / Refactoring (review-only)

Drawn from _Clean Code_ (R. C. Martin) and _Refactoring_ (Fowler / Beck). All 👁:

The template's [Clean Code](csharp.instructions.md#clean-code) rules: small functions that do one thing, few parameters,
command-query separation, no `null` where an empty form exists, intention-revealing names, typed exceptions and no empty
`catch` or `async void`, comments that say why and no commented-out code, a type for a concept with invariants, and the
Law of Demeter. The family adds:

- ✅ **No call, `await` or object creation nested in another call's arguments** — template
  [Clean Code](csharp.instructions.md#clean-code); hoist it into a named local first. `NCID0006`, from
  `analyzers/NCode.Identity.Analyzers`, fails the build in production code (`src/`, `hosts/`, and `analyzers/` through
  its test) on such an expression, and exempts a lambda argument, `nameof`, `typeof`, `default` and `sizeof`, a place C#
  cannot declare a local in (an initializer, a constructor initializer, an attribute argument, a parameter default, a
  catch filter, a `when` clause or a query expression), a lambda converted to an `Expression<TDelegate>`, and the
  arguments of a `[Conditional]` method
  ([ADR-1522](../../docs/decisions/1522-an-analyzer-fails-the-build-on-a-call-await-or-object-creation-nested-in-another-calls-arguments.md)).
- **Few parameters**: a clump that mirrors a well-known BCL shape
  (`ClaimsIdentity(authenticationType, nameType, roleType)`) is acceptable, and a private single-call-site helper isn't
  worth a parameter object.
- **No repeated magic string literals** — template [Clean Code](csharp.instructions.md#clean-code); a sentinel in
  `HttpContext.Items` or `AuthenticationProperties.Items` carries a package prefix.
- 👁 **A value two members must agree on, and a helper two types share, each live in one place.** An offer's lifetime
  and the interval that prunes it are one member both read: `TenantMoveOfferPruneService.PruneInterval` reads
  `DefaultDirectoryStore.MoveOfferLifetime`
  ([ADR-1514](../../docs/decisions/1514-a-tenant-moves-between-cells-of-one-region-through-an-encrypted-export-and-import.md)).
  A helper that two types need lives in one type both call, never as a copy in each.
- **Dispose what you own** — template [Clean Code](csharp.instructions.md#clean-code); never leave an
  `HttpResponseMessage`, a `Stream` or an `IHttpClientFactory`-created client undisposed. **Parse JSON into a detached
  `JsonElement`** — template [Serialized and Stored Data](csharp.instructions.md#serialized-and-stored-data);
  `NCode.Jose.Json` also parses a `ReadOnlySequence<byte>`, so a token segment decoded into a rented buffer parses
  straight from the span, and a parsed `JsonElement` is named for what it holds, or `jsonElement`, never `document`.
- **Read `JsonElement` members with the `NCode.Jose.Json.JsonElements` extension methods, not hand-rolled accessors.**
  Use `TryGetPropertyValue<T>` / `TryGetValue<T>` — which convert by `ValueKind` and never throw — in place of a
  `TryGetProperty(name, out var e) + e.ValueKind == JsonValueKind.X + e.GetString()/GetInt64()/…` chain (the bare
  `GetInt64()`/`GetString()` form also throws on a mismatched kind); `IsNullOrUndefined()` in place of a bare
  `ValueKind == JsonValueKind.Null` absence check; and `EmptyObject` / `OrEmptyObject()` in place of re-parsing `"{}"`.
  The property readers (`TryGetPropertyValue<T>`, `TryGetPropertyNumericDate`) call `JsonElement.TryGetProperty`, which
  throws `InvalidOperationException` on anything but an object, so JSON parsed from wire input — a token's header or
  payload, a request body — is rejected unless `ValueKind == JsonValueKind.Object` before its members are read.
  Reference the **`NCode.Jose.Json`** foundation package — the shared home for these helpers
  ([ADR-1500](../../docs/decisions/1500-every-package-names-one-capability-under-the-ncode-identity-prefix-as-an-abstractions-and-implementation-pair.md),
  [ADR-1543](../../docs/decisions/1543-ncode-identity-json-keeps-the-persisted-payload-serializer-and-ncode-identity-time-the-periods-over-ncode-jose-json-and-ncode-jose-time.md)).
- **Parse a date/time string with `NCode.Jose.Json.DateCoercion`, never a hand-rolled `DateTime(Offset).TryParse`.**
  `TryParseDateTimeOffset` / `TryParseDateTime` are the family's single lenient, invariant-culture date policy
  (zone-less → UTC, explicit offset honored, an out-of-range instant fails instead of clamping), so every package
  accepts the same formats and produces the same values. Apply it only where the value is **declared** to be a date (an
  explicit claim value type, a date-typed target) — **never** to sniff whether an arbitrary string "looks like" a date:
  lenient parsing turns `"1.2"` or `"10:30"` into dates and would rewrite them. A decoded JSON string claim stays a
  verbatim `ClaimValueTypes.String`. See
  [NCodeGroup/Jose ADR-1122](https://github.com/NCodeGroup/Jose/blob/v0.1.0/docs/decisions/1122-jwt-claim-values-map-to-and-from-json-by-their-declared-type-alone.md).

## 7. Testability & unit-test-friendliness

Production code **must** be unit-test-friendly. These are 👁 review-only except the `InternalsVisibleTo` wiring.

- 👁 **Prefer an instance service behind an interface, registered as a singleton, to a `static` utility class, and
  minimize `static`** — template [Testability](csharp.instructions.md#testability).
- 👁 **Never capture request or ambient context in stored state** — template
  [Testability](csharp.instructions.md#testability); a read-over-ambient type is a **live view** over
  `IHttpContextAccessor`.
- 👁 **Constructor-inject every dependency** — template [Testability](csharp.instructions.md#testability); the
  sanctioned singleton case resolves a scoped or open-generic collaborator from `HttpContext.RequestServices` or
  `IServiceProvider` at the point of use and stays testable through a real `ServiceProvider`.
- 👁 **Facade un-mockable dependencies** — template [Testability](csharp.instructions.md#testability): the
  `internal interface` and its `internal sealed` forwarding implementation live under a `Facades/` folder, and the
  passthrough implementation is `[ExcludeFromCodeCoverage]`.
- 👁 **`internal virtual` is the sanctioned local override seam** — template
  [Testability](csharp.instructions.md#testability), for a helper or a factory method that allocates an object handed to
  a dependency; reach for an extracted interface when the seam is reused or substantial.
- 👁 **Internal implementations stay unsealed so tests can mock them; public types are mocked through their interface**
  — template [Testability](csharp.instructions.md#testability). `CA1852` doesn't ask to seal them: it skips every
  assembly with `InternalsVisibleTo`, which each package grants its tests, and flags only internal types in an assembly
  that grants none. Never reach for `public virtual` to make a public class mockable; `sealed` stays correct for data,
  options and event types (§2) and facade implementations.
- ✅/👁 **`internal` for test access** — the test template's
  [InternalsVisibleTo](csharp-tests.instructions.md#internalsvisibleto): each package grants its `.Tests` project and
  `DynamicProxyGenAssembly2`, and a package with a benchmark project also grants its `.Benchmarks` project
  ([ADR-1386](../../docs/decisions/1386-primitives-are-benchmarked-in-a-project-the-build-compiles-and-nothing-runs.md)).
- 👁 **Test the unit through its public surface; privates are covered transitively** — the test template's
  [What a Test Proves](csharp-tests.instructions.md#what-a-test-proves).
- 👁 **Tested-or-excluded.** Every type/member that can carry `[ExcludeFromCodeCoverage]` is **either** exercised by
  tests **or** annotated with it (with a one-line reason when non-obvious). Exclude thin passthrough infrastructure
  (facades), pure DI/registration wiring, and framework-event adapters; **test** anything with behavior.

### Tests

Test-project conventions (xUnit, Moq `.Verifiable()`, `MockBehavior.Strict`, `Method_State_Expected` naming, `#region`
organization) live in [`csharp-testing.instructions.md`](csharp-testing.instructions.md).

## 8. Provenance & versioning

The rules on versions, symbols and package references are in
[`csharp-packages.instructions.md`](csharp-packages.instructions.md).

## 9. Change intake (open source)

A change starts as a GitHub issue, and a change consumers can observe is decided and recorded as an ADR before or with
its pull request, as
[project-template ADR-0010](../../docs/decisions/project-template/0010-a-change-consumers-can-observe-is-decided-before-it-is-built.md)
says. Keep the `## [Unreleased]` catalog of [`CHANGELOG.md`](../../CHANGELOG.md) matching the code, as
[project-template ADR-0015](../../docs/decisions/project-template/0015-a-pre-release-project-describes-the-product-as-it-is.md)
says for a pre-release project.

## 10. XML documentation

- 👁 **New or changed API carries an XML doc comment with a substantive `<summary>`** — template
  [XML Documentation](csharp.instructions.md#xml-documentation).
- 👁 **Documentation describes the timeless present, never the change** — template
  [XML Documentation](csharp.instructions.md#xml-documentation); the same discipline applies to ADR prose.
- 👁 **A `<summary>` tag is multi-line, and a property summary opens with "Gets or sets", "Gets" or "Sets" by its
  accessors** — template [XML Documentation](csharp.instructions.md#xml-documentation).
- ✅ **A `///` line fits within 120 columns.** A paragraph fills each line with as many whole words as fit, and an
  element too long for one line opens and closes its tags on lines of their own, or keeps the continuation form its file
  already uses: the text starts after the opening tag, and the closing tag follows the last word. Two forms may run past
  120 columns on one line: the standard `<param name="cancellationToken">` sentence, which reads the same on every
  member, and a `<response>` element, whose text is the response description in the served OpenAPI document. The
  `doc comment fill` stage of [`build/dod.ps1`](../../build/dod.ps1) runs
  [`build/doc-comment-fill.ps1`](../../build/doc-comment-fill.ps1) over the whole tree, which fails a paragraph when a
  line runs past 120 columns or leaves room for the next line's first word; `-Fix` reflows them. The script exits 1 when
  it lists a paragraph and throws on a `-Path` that names no file, so a Done-when reads its exit code or counts the
  lines it prints, as [`powershell.instructions.md`](powershell.instructions.md) says. See
  [ADR-1515](../../docs/decisions/1515-comments-and-markdown-prose-fill-their-lines-to-120-columns-and-the-definition-of-done-checks-every-paragraph.md).
- ✅ **A `//` comment fills its lines to 120 columns too.** A paragraph of `//` lines at one indent fills each line with
  as many whole words as fit within 120 columns, and the `doc comment fill` stage checks every `//` paragraph under
  `src/`, `hosts/`, `analyzers/` and `tests/`; `-Fix` reflows them. A line whose text starts with white space or holds
  two spaces in a row keeps its layout, as an aligned ASN.1 listing does, and so do the file header, a `ReSharper`
  directive, a `// Cross-tenant: <why>` line, which the `NCID0004` analyzer reads on the line directly above an
  `IgnoreQueryFilters()` call, and a `// See ADR-NNNN.` citation line, which keeps its link on its line. A line inside a
  raw string literal is no comment.
- 👁 **Prose spells protocol terms the spec way, not the .NET-type way.** In `///` and `//` text write **"JSON Web Token
  (JWT)"** (and likewise JSON/JOSE/OAuth/OpenID in their canonical casing); do not carry the `JsonWebToken` type's
  Pascal casing into documentation. This applies only to prose — a `<see cref="JsonWebToken"/>` or an identifier keeps
  its real casing.
- ✅ **No internal citations in `///` doc comments** — template
  [XML Documentation](csharp.instructions.md#xml-documentation). Put the citation in a `//` line directly after the doc
  comment, above the declaration's attributes (`// See ADR-1150.`). The `doc comment citations` stage of
  [`build/dod.ps1`](../../build/dod.ps1) runs
  [`build/doc-comment-citations.ps1`](../../build/doc-comment-citations.ps1), which fails on any `///` line under
  `src/`, `hosts/`, `analyzers/` or `tests/` that matches `ADR-\d{4}` or `docs/decisions/`.
- 👁 **No internal implementation names in `///` doc comments** — template
  [XML Documentation](csharp.instructions.md#xml-documentation).
- 👁 **Size a collection from a count you already know, and keep per-call paths free of avoidable allocations** —
  template [Memory and Performance](csharp.instructions.md#memory-and-performance); test `Count == 0` before a `foreach`
  over an interface, so its boxed enumerator is not created for nothing
  ([ADR-1266](../../docs/decisions/1266-binary-data-uses-bufferfactory-rentals-with-explicit-sensitivity-and-text-only-strict-encodings.md)).

## 11. Logging & metrics

The rules on log messages, event IDs, metrics and traces are in
[`csharp-telemetry.instructions.md`](csharp-telemetry.instructions.md). The rule on surrogate keys is here, because it
governs every message, an exception's included:

- 👁 **A log or exception message names a public identifier, never a surrogate key**: a `client_id`, a resource
  identifier or a tenant identifier, never an entity's `Id` or a foreign key
  ([ADR-1517](../../docs/decisions/1517-internal-surrogate-keys-are-uuidv7-minted-in-process-behind-one-seam-and-never-reach-a-caller.md)).

## 12. Configuration & options

- 👁 **Configuration is a strongly-typed options class in an `Options/` folder** — template
  [Configuration and Options](csharp.instructions.md#configuration-and-options), bound through `BindStrictly` (§4).
- 👁 **`IOptions<T>` for start-up-fixed values and `IOptionsMonitor<T>` for values that change at runtime; an options
  class is a data type (§2)** — template [Configuration and Options](csharp.instructions.md#configuration-and-options).
- 👁 **A rule that validates configured data also validates the same data written at runtime** — template
  [Nullability and Invariants](csharp.instructions.md#nullability-and-invariants) and
  [Configuration and Options](csharp.instructions.md#configuration-and-options); the tenant-selection seam judges a
  tenant's address for configuration and the management API alike
  ([ADR-1160](../../docs/decisions/1160-a-tenant-is-named-by-its-creator-validated-by-its-strategy-and-never-reissued.md)).
- 👁 **Each strategy validates its own options** — template
  [Configuration and Options](csharp.instructions.md#configuration-and-options).
- 👁 **A default for runtime-written data is derived through the seam that judges it, then judged and stored like an
  explicit value** — template [Configuration and Options](csharp.instructions.md#configuration-and-options): every write
  path asks the owning seam (`ITenantResolver.GetDefaultIssuerAsync`) before it validates
  ([ADR-1165](../../docs/decisions/1165-a-tenants-stored-issuer-is-its-single-origin-and-its-mtls-alias-a-routed-second-host.md)).
- 👁 **A configuration seeder names exactly the target it seeds** — template
  [Configuration and Options](csharp.instructions.md#configuration-and-options): `BootstrapAdmin`,
  `DeveloperInteractiveSeed` and `ConformanceSeed` require their `TenantId`
  ([ADR-1166](../../docs/decisions/1166-a-tenant-is-created-and-seeded-through-one-provisioning-pipeline-under-every-strategy.md)).
- 👁 **A period that options hand to a timer is validated when the host starts with `TimerPeriod.IsValid`**
  (`NCode.Identity.Time`) — template [Configuration and Options](csharp.instructions.md#configuration-and-options) and
  [ADR-1137](../../docs/decisions/1137-configuration-binds-strictly-and-every-option-timer-period-and-retention-is-validated-at-startup.md).
