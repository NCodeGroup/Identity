---
description: "NCode.Identity's package catalog — what each package, host, analyzer and web app is for, by capability family."
applyTo: "**/*.csproj,analyzers/**/*.cs,brand/**,docs/architecture.md,docs/site/packages/**,frontend/apps/*/package.json,tests/NCode.Identity.Site.Tests/Packages/PackageFamilies.cs"
---

# Package catalog

What each package, host, analyzer and web app is for, by capability family, with the decisions behind it. The
[Layout](../../AGENTS.md#layout) section of `AGENTS.md` says which folder each kind of project lives in. A change that
adds, renames or removes a package, a host, an analyzer or a web app keeps this list matching it.

- **Foundation** — `NCode.Identity.Json` (the schema-versioned serializer of the payloads stored at rest as JSON),
  `NCode.Identity.Time` (timer and time periods) and `NCode.Identity.AspNetCore(.Abstractions)` (page and response
  security, front-channel metadata, host hardening and the HTTP result contracts), which any package may reference
  ([ADR-1500](../../docs/decisions/1500-every-package-names-one-capability-under-the-ncode-identity-prefix-as-an-abstractions-and-implementation-pair.md)),
  over the NCode.Jose product's foundations `NCode.Jose.Json` (the JSON value model of JOSE, OAuth and OpenID Connect
  and its strict readers) and `NCode.Jose.Time` (`NumericDate` whole-second precision), which any package of either
  product may reference
  ([ADR-1543](../../docs/decisions/1543-ncode-identity-json-keeps-the-persisted-payload-serializer-and-ncode-identity-time-the-periods-over-ncode-jose-json-and-ncode-jose-time.md))
- **NCode.Jose and NCode.Secrets** — the JOSE, JWT, JWK, COSE and CWT packages and the foundations `NCode.Jose.Json` and
  `NCode.Jose.Time` are the NCode.Jose product, a dependency that [NCodeGroup/Jose](https://github.com/NCodeGroup/Jose)
  publishes to nuget.org, and the key model `NCode.Secrets(.Abstractions)` and its remote-key providers are the
  NCode.Secrets product, which [NCodeGroup/Secrets](https://github.com/NCodeGroup/Secrets) publishes and NCode.Jose
  builds on; a key's JSON Web Key form is NCode.Jose's, behind `IJsonWebKeyProjectionCatalog` in
  `NCode.Jose.JsonWebKeys`; `Directory.Packages.props` pins each product's packages at one release and no project here
  holds their code
  ([ADR-1544](../../docs/decisions/1544-ncode-identity-references-the-ncode-jose-product-only-as-packages-from-nuget-org.md),
  [ADR-1545](../../docs/decisions/1545-ncode-identity-takes-the-ncode-jose-and-ncode-secrets-products-releases-through-directory-packages-props.md));
  tenants', clients' and BFFs' keys can stay in a key management service through NCode.Secrets' providers
  ([ADR-1471](../../docs/decisions/1471-a-tenants-signing-and-encryption-keys-can-be-held-in-a-key-management-service.md),
  [ADR-1478](../../docs/decisions/1478-a-background-job-destroys-the-key-management-service-keys-that-no-stored-secret-names.md),
  [ADR-1479](../../docs/decisions/1479-a-protocol-clients-and-a-bffs-keys-can-be-held-in-a-key-management-service.md))
- **Secrets** — `NCode.Identity.Secrets.Abstractions` (key wrapping, the client-secret verifiers and key residency, over
  the key model), `NCode.Identity.Secrets.Persistence(.Abstractions)`, whose one adapter wraps root keys under any
  NCode.Secrets key wrapper, and `NCode.Identity.Secrets.RemoteKeys` (`AddRemoteKeyProvidersIfConfigured()`, which
  registers the AWS KMS, Azure Key Vault, Google Cloud KMS and key ring providers whose sections exist, for every host,
  and `AddRemoteKeyWrappers()`, which registers the three services' key wrappers)
  ([ADR-1235](../../docs/decisions/1235-stored-secrets-and-grant-payloads-are-protected-by-a-key-hierarchy-under-an-external-root-key.md),
  [ADR-1260](../../docs/decisions/1260-a-key-wrapper-is-one-open-contract-and-one-adapter-wraps-under-the-keys-of-every-key-management-service.md))
- **OpenID** — `NCode.Identity.OpenId.Abstractions` + `.Core` (environments, errors, messages, serialization),
  `.Authentication(.Abstractions)` (endpoints, grant handlers, token/claims services), `.Management(.Abstractions)` (the
  `.Abstractions` package holds the wire contracts under the `NCode.Identity.OpenId.Management.Contracts` namespace),
  `.Messages.Abstractions`, `.Persistence.Abstractions` (the persisted models and store contracts),
  `.Persistence.EntityFramework` (their stores) with its slices
  `NCode.Identity.OpenId.Persistence.EntityFramework.Core`, `NCode.Identity.OpenId.Persistence.EntityFramework.Accounts`
  and `NCode.Identity.OpenId.Persistence.EntityFramework.Dispatch`
  ([ADR-1052](../../docs/decisions/1052-entity-framework-persistence-is-a-reusable-framework-that-domain-slices-plug-into.md)),
  and `NCode.Identity.OpenId.Protocol.Abstractions` (the dependency-free OAuth/OIDC wire vocabulary `OpenIdProtocol`,
  shared by the OP and the protocol client —
  [ADR-1276](../../docs/decisions/1276-the-oauth-and-openid-connect-wire-vocabulary-lives-in-a-dependency-free-package.md))
- **Accounts** — `NCode.Identity.OpenId.Accounts(.Abstractions)` (local accounts behind one store seam),
  `NCode.Identity.OpenId.Accounts.AspNetIdentity` (the local-account store over ASP.NET Core Identity),
  `NCode.Identity.OpenId.Accounts.AspNetIdentity.EntityFrameworkCore` (the Entity Framework Core model configuration of
  that store's columns), `NCode.Identity.OpenId.Accounts.Authentication` (the password grant and interactive credential
  verification against local accounts) and `NCode.Identity.OpenId.Accounts.Management(.Abstractions)` (the management
  API's local-account endpoints)
  ([ADR-1051](../../docs/decisions/1051-a-local-account-belongs-to-one-local-connection-behind-a-named-pluggable-store-seam.md))
- **Directory** — `NCode.Identity.OpenId.GlobalDirectory(.Abstractions)` (the directory ports, the cell identity, and
  the remote adapters of the directory and the control plane) and `NCode.Identity.OpenId.GlobalDirectory.Server` (the
  directory API): the global directory reserves tenant and team identifiers platform-wide, places each tenant in a cell
  and publishes team documents
  ([ADR-1411](../../docs/decisions/1411-a-platform-is-a-global-directory-over-independent-cells-and-a-cells-tenants-share-one-database.md))
- **Interactive login and consent** — `NCode.Identity.OpenId.Authentication.Interactive(.Abstractions)`: the opt-in
  sign-in, consent and account surface that the OP serves from the `apps/auth` bundle, with a pluggable credential
  verifier
  ([ADR-1062](../../docs/decisions/1062-the-op-serves-an-opt-in-interactive-sign-in-and-consent-surface-with-a-pluggable-credential-verifier.md));
  the surface verifies email addresses, resets passwords and requires an email second factor through seams the
  local-account capability implements
  ([ADR-1533](../../docs/decisions/1533-an-end-user-verifies-an-email-address-resets-a-password-and-signs-in-with-a-second-factor-through-one-time-email-codes.md));
  its security page lists and removes second factors and enrolls authenticator apps
  ([ADR-1566](../../docs/decisions/1566-a-second-factor-is-a-registered-kind-that-a-sign-in-asks-for-through-one-seam.md))
- **Instance setup** — `NCode.Identity.OpenId.Setup(.Abstractions)`: the one-time `/setup` wizard and `setup` command
  that create the root administrator
  ([ADR-1512](../../docs/decisions/1512-an-instance-is-set-up-once-through-a-one-time-setup-token-that-creates-a-root-global-administrator.md))
- **OpenID protocol client** — `NCode.Identity.OpenId.Client(.Abstractions)`: an OAuth 2.0 / OIDC client for server-side
  callers (discovery, JWKS, client authentication, token and revocation requests) built on the family's JOSE stack
  ([ADR-1285](../../docs/decisions/1285-the-protocol-client-is-a-framework-free-library-over-the-familys-jose-stack-and-named-key-rings.md))
- **Enterprise connections** — `NCode.Identity.OpenId.Connections.OpenIdConnect`: the opt-in `oidc` connection strategy,
  which references abstractions alone so a host without the interactive surface can still accept a provider's tokens
  ([ADR-1562](../../docs/decisions/1562-a-redirect-connection-signs-a-user-in-through-a-single-use-transaction-bound-to-the-browser.md),
  [ADR-1563](../../docs/decisions/1563-a-connection-owns-its-upstream-credentials-as-secrets-and-fetches-provider-documents-on-use.md),
  [ADR-1564](../../docs/decisions/1564-a-connection-maps-only-listed-claims-and-vouches-for-emails-only-in-its-trusted-domains.md),
  [ADR-1565](../../docs/decisions/1565-an-upstream-token-selects-its-connection-by-issuer-and-counts-only-for-opted-in-uses.md))
- **Backend for frontend** — `NCode.Identity.Bff(.Abstractions)`: makes an ASP.NET Core app the confidential client of
  its browser frontend, or several, each a `Bff:Frontends:<name>` entry that a registered rule selects per request
  ([ADR-1442](../../docs/decisions/1442-a-bff-serves-the-frontends-its-configuration-lists-each-selected-per-request-by-an-open-rule.md)),
  with an opaque `__Host-` cookie over an encrypted server-side session every replica sees
  ([ADR-1290](../../docs/decisions/1290-the-bff-keeps-each-session-as-an-encrypted-server-side-record-under-a-cookie-handle.md)),
  forwards remote APIs with the right token through YARP, its own `MapBffRemoteApi` or configured routes
  (`AddBffTransforms()`, `AsBffRemoteApis()`)
  ([ADR-1381](../../docs/decisions/1381-the-bff-serves-client-and-exchanged-tokens-without-a-lease-and-forwards-remote-apis-through-yarp.md)),
  refuses to start when an endpoint's BFF metadata is incomplete
  ([ADR-1433](../../docs/decisions/1433-a-bff-host-checks-every-endpoints-bff-metadata-at-start-and-again-whenever-the-endpoints-change.md)),
  and on opt-in sends browser security headers (`UseBffSecurityHeaders()`) and publishes its client keys at `/bff/jwks`
  ([ADR-1382](../../docs/decisions/1382-the-bffs-browser-security-headers-and-its-client-key-endpoint-are-each-opt-in-for-the-host.md));
  `NCode.Identity.Bff.Server` is its turnkey composition root (`AddIdentityBff(configuration)`), which also loads the
  key rings that `KeyRings` names, through the protocol client
  ([ADR-1439](../../docs/decisions/1439-a-bff-loads-its-configured-key-rings-at-start-and-refuses-frontends-naming-an-unknown-ring.md));
  the opt-in `NCode.Identity.Bff.Blazor` (`AddBffBlazorLibrary()`, `AsBffComponents()`) and
  `NCode.Identity.Bff.Blazor.Client` (`AddBffBlazorClient()`) serve Blazor's interactive server and WebAssembly render
  modes over the same session, and server-rendered pages and SignalR hubs use the core
  ([ADR-1435](../../docs/decisions/1435-server-rendered-and-blazor-hosts-use-the-bff-session-through-pages-hubs-and-opt-in-packages.md));
  the dependency-free `NCode.Identity.Bff.Protocol.Abstractions` holds the names the server and the WebAssembly client
  share; `NCode.Identity.ManagementConsole` composes the management console's BFF host, and
  `NCode.Identity.ManagementConsole.Host` is its reference host
  ([ADR-1437](../../docs/decisions/1437-the-management-console-is-a-confidential-client-whose-own-bff-host-serves-only-the-console.md))
- **Settings, claims and cryptography** — `NCode.Identity.Settings(.Abstractions)`,
  `NCode.Identity.Claims(.Abstractions)` and `NCode.Identity.Cryptography(.Abstractions)`, each registered by its own
  `Add…Library()` and composed under `AddOpenIdCoreLibrary`
- **Persistence** — `NCode.Identity.Persistence.Abstractions` (every persistence contract, and the UUIDv7 default of the
  surrogate key generator)
- **Infrastructure ports** — `NCode.Identity.Dispatch(.Abstractions)` (background jobs),
  `NCode.Identity.Events(.Abstractions)`, `NCode.Identity.Mail(.Abstractions)` (outbound mail), its MIME form
  `NCode.Identity.Mail.Mime` and its opt-in `NCode.Identity.Mail.Smtp` and `NCode.Identity.Mail.AmazonSes` adapters
  ([ADR-1532](../../docs/decisions/1532-outbound-mail-is-a-port-that-composes-each-queued-message-at-delivery-for-a-replaceable-transport-with-smtp-and-amazon-ses-adapters.md)),
  `NCode.Identity.WebAuthn(.Abstractions)` (`AddWebAuthnLibrary()`, a passkey's WebAuthn ceremonies without attestation
  — [ADR-1568](../../docs/decisions/1568-a-passkey-is-a-second-factor-scoped-to-its-tenants-issuer-host.md)),
  `NCode.Identity.Coordination.Abstractions` (the coordination keys, the tenant keyspaces, their digest and the periodic
  pass's window claim that the packages share) and `NCode.Identity.Coordination` (`AddIdentityCoordination()`, the
  hosts' composition of the NCode.Coordination product, its provider binding and each need's guarantees —
  [ADR-1554](../../docs/decisions/1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md))
- **Rate limiting** — `NCode.Identity.RateLimiting(.Abstractions)`: the surface-neutral rate-limit descriptors, scope,
  stages and decision, and the limiter that counts them in the shared NCode.Coordination counters, which the OpenID
  provider and every other endpoint group register their limits into
  ([ADR-1246](../../docs/decisions/1246-rate-limits-are-registered-descriptors-counted-in-shared-coordination-counters.md))
- **Composition** — the registration builder `IServiceBuilder<TMarker>`, from the `NCode.Registration` package that
  `NCodeGroup/Registration` publishes
  ([ADR-1541](../../docs/decisions/1541-the-registration-builder-is-ncode-registration-a-standalone-package-in-a-repository-of-its-own.md)),
  `NCode.Identity.Registration` (`IStartupPrerequisite` and `HealthCheckTags`, the host composition contracts) and
  `NCode.Identity.Registration.AspNetCore` (endpoint registration), `NCode.Identity.Server` (`AddIdentityServer()`), and
  the opt-in `NCode.Identity.AspNetCore.OpenTelemetry` (`AddOpenTelemetryMetrics()`, the OpenTelemetry metrics
  registration that only a host references —
  [ADR-1197](../../docs/decisions/1197-telemetry-has-one-owner-per-signal-bounded-attributes-and-spans-that-mirror-their-histograms.md))
- **Hosts (`hosts/`)** — the deployables, which no package ships: `NCode.Identity.OpenId.Host` (the ASP.NET Core
  reference OP), `NCode.Identity.OpenId.Host.Database` (the host's EF Core migrations and Npgsql wiring),
  `NCode.Identity.OpenId.Host.MigrationService` (the migration worker the host image carries),
  `NCode.Identity.ManagementConsole.Host` (the management console's BFF host),
  `NCode.Identity.OpenId.GlobalDirectory.Host` (the directory host, with a `migrate` command) and
  `NCode.Identity.OpenId.LocalDev` (the .NET Aspire local-dev orchestrator); project-template's `Container image` check
  builds, checks and scans the three hosts' images, and each release publishes them
  ([ADR-1411](../../docs/decisions/1411-a-platform-is-a-global-directory-over-independent-cells-and-a-cells-tenants-share-one-database.md),
  [ADR-1073](../../docs/decisions/1073-one-postgresql-database-holds-the-hosts-schema-and-key-ring-migrated-by-a-worker-and-drift-checked.md),
  [ADR-1180](../../docs/decisions/1180-each-host-contexts-migrations-run-before-the-rollout-and-only-expand-the-schema.md),
  [ADR-1437](../../docs/decisions/1437-the-management-console-is-a-confidential-client-whose-own-bff-host-serves-only-the-console.md),
  [ADR-1071](../../docs/decisions/1071-the-aspire-apphost-runs-the-local-stack-in-health-gated-order-after-checking-the-frontend-toolchain.md))
- **Build analyzers** — `NCode.Identity.Analyzers`, under `analyzers/`, the repository's own Roslyn analyzers, which
  every project's build loads and no package ships: `NCID0001` reports a field that could be an auto-property
  ([ADR-1486](../../docs/decisions/1486-the-repositorys-own-analyzer-project-fails-the-build-on-a-field-an-auto-property-could-replace.md)),
  `NCID0004` reports an `IgnoreQueryFilters()` call that no `// Cross-tenant: <why>` comment explains
  ([ADR-1018](../../docs/decisions/1018-tenant-selection-is-shared-and-tenant-bound-rows-are-scoped-at-the-persistence-layer.md)),
  `NCID0005` reports a `Guid` member of a public type in a `Contracts` or `DataContracts` namespace, where a surrogate
  key would reach a caller
  ([ADR-1517](../../docs/decisions/1517-internal-surrogate-keys-are-uuidv7-minted-in-process-behind-one-seam-and-never-reach-a-caller.md)),
  `NCID0006` reports a call, `await` or object creation nested in another call's arguments in production code
  ([ADR-1522](../../docs/decisions/1522-an-analyzer-fails-the-build-on-a-call-await-or-object-creation-nested-in-another-calls-arguments.md)),
  and `NCID0007` reports a synchronous disposal of an asynchronously disposable value in a test
  ([ADR-1555](../../docs/decisions/1555-a-test-disposes-an-asynchronously-disposable-value-with-await-using-which-ncid0007-enforces.md))
- **Frontend (`frontend/`)** — the pnpm workspace of the web apps (`apps/auth`, `apps/conformance`,
  `apps/conformance-runner`, `apps/mgmt`, `apps/playground`, `apps/setup`) and their shared `@ncodegroup/identity-*`
  packages, themed with NCode Brand's Instrument, whose files `frontend/packages/brand` vendors from the release
  `brand/` takes
  ([ADR-1516](../../docs/decisions/1516-the-frontends-are-themed-with-ncode-brands-instrument-design-system-taken-from-a-vendored-release.md)),
  with a gate of its own
  ([ADR-1064](../../docs/decisions/1064-one-frontend-platform-of-shared-packages-and-thin-app-shells-serves-every-web-surface.md))
- **Logo** — `brand/`, the family's logo kit: the `{id}` mark as SVG masters and as the PNG and ICO files each platform
  takes, which every package, the host chart and the README show. Every file there is vendored from a release of
  NCodeGroup/brand, which draws it: `brand/brand.lock.json` pins each file's SHA-256, the `brand kit` stage of
  `./build/dod.ps1` checks them and the theme's files under `frontend/packages/brand`, which name the same release, and
  `node brand/vendor-brand.mjs --update <version> --lock brand/brand.lock.json` takes another release, never a hand edit
  ([ADR-1492](../../docs/decisions/1492-the-familys-id-logo-is-vendored-from-an-ncodegroup-brand-release-and-every-web-app-shows-its-icon.md))
