---
description: "NCode.Identity C# conventions for package references, the recorded public API, DefaultRegistration.cs and versions."
applyTo: "src/**/*.csproj,src/**/PublicAPI.*.txt,src/**/DefaultRegistration.cs,src/**/*Registration*.cs,version.json"
---

# C# conventions: packages

NCode.Identity's rules for package references, the recorded public API, `DefaultRegistration.cs` and versions. They add
to [`csharp-production.instructions.md`](csharp-production.instructions.md), whose legend and precedence they share.

## Package references

- 👁 **No cross-assembly `InternalsVisibleTo` in production** — template [Public API](csharp.instructions.md#public-api)
  and [project-template ADR-0104](../../docs/decisions/project-template/0104-no-cross-assembly-internalsvisibleto.md).
- 👁 **An implementation package references only `*.Abstractions`, foundation and composition-contract packages — never
  another implementation package.** Cross-implementation collaboration flows through an interface owned by an
  `*.Abstractions` package, resolved from DI; the concrete type is registered by its own package's
  `DefaultRegistration.cs` (below) and referenced in exactly one place — the composition root (`AddIdentityServer()` on
  the `NCode.Registration` `IServiceBuilder<TMarker>` builder). A new capability shared by more than one implementation
  therefore ships as an abstraction/implementation **pair**. An implementation `.csproj` whose `ProjectReference` names
  any other package is a violation. A foundation package (`NCode.Identity.Json`, `NCode.Identity.Time`,
  `NCode.Identity.AspNetCore`, and the NCode.Jose product's `NCode.Jose.Json` and `NCode.Jose.Time`) is an exception:
  any package may reference it. So are NCode.Identity's composition contracts, `NCode.Identity.Registration` and
  `NCode.Identity.Registration.AspNetCore`, whose contracts, such as `IStartupPrerequisite`, `IEndpointGroup` and
  `IRootEndpointGroupConvention`, an implementation implements to join the host's composition
  ([ADR-1500](../../docs/decisions/1500-every-package-names-one-capability-under-the-ncode-identity-prefix-as-an-abstractions-and-implementation-pair.md)
  decision 3,
  [ADR-1543](../../docs/decisions/1543-ncode-identity-json-keeps-the-persisted-payload-serializer-and-ncode-identity-time-the-periods-over-ncode-jose-json-and-ncode-jose-time.md)).
- 👁 **An `.Abstractions` package holds contracts, data and the pure form rules of the values its contracts carry**
  (`TenantIdentifierRules`, `CellLabelRules`, `AbsoluteUri`, `DatabaseRoleNameRules` with the Postgres identifier
  quoting and runtime-role grant statements built on it, `PostgresIdentifiers` and `RuntimeRoleGrants`, and
  `ConnectionNameRules`, and the UUIDv7 default of `ISurrogateKeyGenerator` with `AddSurrogateKeyGenerator()`, and
  `LocalAccountStoreCatalog`, `LocalConnectionStrategy`, `LocalAccountStoreCatalogWarmup` (resolves the catalog as the
  host starts, so a bad registration stops the host) and `AddLocalAccountStore()`, which every local-account store
  registration calls, `LocalAccountIdentifierShadowing`, which the management validator and the seeded-account validator
  of `NCode.Identity.Server` both call and which implementation packages that cannot reference each other cannot host,
  and `PageCursorProtectorExtensions`, the cursor position of a surrogate key or a text key), so every implementation of
  a contract applies one rule; it holds no service logic and never logs. See
  [ADR-1500](../../docs/decisions/1500-every-package-names-one-capability-under-the-ncode-identity-prefix-as-an-abstractions-and-implementation-pair.md)
  and
  [ADR-1517](../../docs/decisions/1517-internal-surrogate-keys-are-uuidv7-minted-in-process-behind-one-seam-and-never-reach-a-caller.md).

## The recorded public API

- ⏳ The public surface is deliberate and tracked by `PublicApiAnalyzers` (`RS0016` / `RS0017` / `RS0024`): a public
  change not recorded in the sibling `PublicAPI.{Shipped,Unshipped}.txt` fails the build. A breaking change is a
  **major** version bump. See
  [ADR-1025](../../docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md).
  After a large refactor (types moved/renamed, members added/removed), regenerate the entries with
  `dotnet format analyzers <project> --diagnostics RS0016 RS0017`; it reliably **adds** the missing entries (`RS0016`)
  but does **not** reliably remove the stale ones (`RS0017`), so delete by hand the entries for symbols that moved or
  were removed, then rebuild to confirm — rather than editing dozens of lines by hand. A `record` whose only `required`
  members are inherited has **no** public parameterless constructor on its surface, so it carries no
  `….<Type>() -> void` entry. Entries are a **set**, so exact sort order is not required for the build, though the file
  is kept sorted. A C# 14 `extension(Receiver)` member needs **two** entries — the `….extension(Receiver!)` container
  line **and** the member line — so when hand-editing (every `DefaultRegistration` method is such a member), add both.
  An `abstract override` member is recorded as `override abstract …`. `dotnet format analyzers` can rewrite a
  `PublicAPI.Unshipped.txt` it edits with CRLF line endings; the repository's files are LF, so restore LF before
  committing (`git diff --stat` shows the whole file changed when this happens).

## Registration

- 👁 **A package registers its own services from `DefaultRegistration.cs`** (the class is **always**
  `DefaultRegistration`) using `extension(IServiceBuilder<TMarker>)` + `TryAdd*` so a consumer can override a default,
  per
  [ADR-1069](../../docs/decisions/1069-di-registration-proves-every-prerequisite-at-compile-time-through-marker-builders.md).
  **The receiver marker is the compile-time prerequisite:** a package root's `AddXLibrary()` extends its prerequisite
  library's builder
  (`extension(IServiceBuilder<OpenIdCoreLibrary>) { AddOpenIdManagementLibrary(rateLimitingBuilder) }`), and an **opt-in
  bolt-on capability** extends the marker of the library it augments (`AddLocalAccountManagement()` on
  `IServiceBuilder<OpenIdManagementLibrary>`, `AddInteractiveAuthentication()` on
  `IServiceBuilder<OpenIdAuthenticationLibrary>`) — **never** a naked `IServiceCollection`, so it is
  compile-time-impossible to add a capability without its framework. A library marker a cross-package bolt-on must name
  lives in that library's `.Abstractions` (a marker is an empty `readonly struct` implementing
  `IRegistrationMarker<TMarker>` — its type identity is the whole signal, with no `DisplayName` or `ConfigureMethod`
  data to keep in sync). **A second litmus governs which `.Abstractions` packages own a marker: a registerable library
  _layer_ does (minted by its `AddXLibrary()`), and a dependency-inverted _seam that other registrations build on_ owns
  a _presence marker_ minted by every implementation.** Two seams own one: the persistence framework owns
  `StoreManagerLibrary` (`NCode.Identity.Persistence.Abstractions`, minted by `AddEntityFrameworkCorePersistence`), and
  the local-account store owns `LocalAccountLibrary` (per
  [ADR-1051](../../docs/decisions/1051-a-local-account-belongs-to-one-local-connection-behind-a-named-pluggable-store-seam.md)):
  each store registration (`AddLocalAccountEntityFramework`, `AddAspNetIdentityLocalAccountStore`, a custom store)
  registers under a store name and receives `IServiceBuilder<StoreManagerLibrary>` and **returns**
  `IServiceBuilder<LocalAccountLibrary>`, and the account bolt-ons take it as a **required
  `IServiceBuilder<LocalAccountLibrary>` parameter** (their receiver stays the OpenId library they extend), so a
  capability cannot even be written without a store (the accepted cost: a custom store must mint/return it too). Pure
  contract/DTO abstractions, cross-library helpers, foundational marker-less infrastructure, and **the interactive
  credential verifier** (registered after its surface, so there is no builder to thread and a missing verifier surfaces
  at resolution) own **none** — a compile-time seam marker applies exactly when the seam is registered **before** its
  dependent. A **larger package organized into subfolders** registers each folder from its own `DefaultRegistration.cs`
  and may introduce **additional registration markers — most often `internal`, though not required to be — to scope a
  nested folder**, created with `builder.NewBuilder<TChildMarker>()` (e.g. `Endpoints` →
  `OpenIdAuthenticationEndpoints`). **The litmus for a naked `IServiceCollection` receiver is "would this registration
  do the right thing registered alone?":** a registration that **replaces, hooks, or consumes another marker-bearing
  library's services** is a bolt-on and **must** gate on that library's `IServiceBuilder<TMarker>` (e.g. the dev-host
  `AddDeveloperKeyPruning` / `AddDeveloperInteractiveSeed`, which hook the server's command handlers, extend
  `IServiceBuilder<IdentityServer>` — never the bare collection). Only a chain **root** with no prerequisite
  (`AddSettingsLibrary`, `AddClaimsLibrary`, `AddCryptographyLibrary`, `AddSecretsLibrary`, `AddEventServices` which
  mints `EventsLibrary`, and the persistence-framework root `AddEntityFrameworkCorePersistence` which mints
  `StoreManagerLibrary`), a **generic utility helper**, or **foundational marker-less cross-cutting infrastructure**
  (`AddDataProtection`) takes a naked `IServiceCollection`; a dependency-inverted store instead receives its framework
  seam's builder (`IServiceBuilder<StoreManagerLibrary>`), and the event opt-ins (`AddEventHandler`,
  `AddBackgroundEventDelivery`) receive `IServiceBuilder<EventsLibrary>`. A **cross-library helper** invoked from more
  than one library's builder (so it cannot name a single marker) takes the **non-generic `IServiceBuilder`** receiver —
  stronger than a naked collection (the caller must hold _some_ library builder) but library-agnostic (e.g.
  `AddMessageFactory<TMessage>`, `AddEndpointProvider<T>`, `AddEndpointGroup<T>`); never pin such a helper to one marker
  or drop it to a naked collection. Register a stateless capability as a singleton; register a long-running loop as an
  `AddHostedService<T>` over a `BackgroundService`. Wire-up stays out of the type that does the work, so the work stays
  constructor-injectable and testable.
- 👁 **A registration that supersedes another package's default registers with `Replace`.** A package whose registration
  exists to supersede another package's default for the same service — the global directory's remote adapters over the
  local tenant, team, platform and cell directories, and the team-chain `ISecretOwnerParentResolver` over the secret
  persistence library's — registers with `Replace` (or `RemoveAll` then `Add`), so the order of the `Add…` calls cannot
  leave the default in place. `TryAdd*` stays the rule for a package's own defaults.
- 👁 **The package that owns a consumer registers that consumer's ambient dependencies** — template
  [DI Registration and Extension Methods](csharp.instructions.md#di-registration-and-extension-methods), so composing
  the server (`AddIdentityServer()`) is turnkey: the owning package registers routing, `IHttpClientFactory`,
  `AddAuthentication()` and the default `ISurrogateKeyGenerator` (`AddSurrogateKeyGenerator()`) with `TryAdd*`. Only the
  database provider and connection string and the production signing key stay host inputs
  ([ADR-1370](../../docs/decisions/1370-a-host-runs-the-deployment-posture-unless-configured-for-local-development-and-always-names-its-root-key-provider.md));
  host wiring that works only by pulling in a framework service by accident, such as `AddControllers` dragging in
  authentication, is a smell.

## Versions and symbols

- ✅ Versioning is stamped by **Nerdbank.GitVersioning** (single root [`version.json`](../../version.json)), **lockstep**
  across the family. `AssemblyVersion` is pinned to `major` precision so patches/minors are drop-in within a major.
  Every workflow that builds or tests a .NET project checks out the full history (`fetch-depth: 0`): the version is
  computed from commit height, and the build fails on the shallow clone `actions/checkout` makes by default. See
  [ADR-1003](../../docs/decisions/1003-the-family-versions-in-lockstep-from-one-version-json-and-ships-source-linked-symbol-packages.md).
- ✅ Packages are **source-linked to GitHub** and ship a portable symbol package (`.snupkg`) so consumers can step into
  the exact released source. See
  [ADR-1003](../../docs/decisions/1003-the-family-versions-in-lockstep-from-one-version-json-and-ships-source-linked-symbol-packages.md).
- ✅ **Package versions live centrally** — template [Build](csharp.instructions.md#build).
