---
description: "NCode.Identity C# conventions for tests over a served host or a built frontend bundle."
applyTo: "tests/NCode.Identity.OpenId.Integration.Tests/**/*.cs,tests/*GlobalDirectory*/**/*.cs,tests/NCode.Identity.Server.Tests/**/*.cs,tests/NCode.Identity.ManagementConsole.Tests/**/*.cs,tests/NCode.Identity.OpenId.Authentication.Interactive.Tests/**/*.cs,tests/NCode.Identity.OpenId.Setup.Tests/**/*.cs,tests/NCode.Identity.Frontend.*/**/*.cs"
---

# C# conventions: testing host

NCode.Identity's rules for tests over a served host or a built frontend bundle. They add to
[`csharp-testing.instructions.md`](csharp-testing.instructions.md), whose legend and precedence they share.

- 👁 **Data-protection integration tests are not hermetic under a shared host** — template
  [Integration Tests](csharp-tests.instructions.md#integration-tests): give each such test its own
  `using var factory = new HostApplicationFactory();`.
- 👁 **Each `HostApplicationFactory` instance owns one in-memory database and one root key, which every host it builds
  shares.** The factory keeps its `InMemoryDatabaseRoot` and root key on the instance. `factory.WithWebHostBuilder(…)`
  builds a separate host (its own service provider, caches, and hosted services) over that database and root key,
  because hosts that share a database must unwrap the same master keys. So data one host commits is visible to the
  others, but a tenant one host materialized, or usage it recorded and has not flushed, is not. Seed before the host
  that must see the data serves its first request. A test that needs isolation creates its own `HostApplicationFactory`.
  The factory also owns one Data Protection key ring, in its own in-memory `DeveloperDataProtectionDbContext` database,
  so no test reads or writes the machine's key directory; a directly built host that starts with `AddConfiguration` sets
  `KeyManagementOptions.XmlRepository` to an in-memory repository (`IdentityServerBuilderExtensionsTests`).
- 👁 **A test that stands the host's clock still registers a `ShiftedTimeProvider` in a `HostApplicationFactory`
  subclass,** never only through `WithWebHostBuilder(…)`. The subclass's `ConfigureWebHost` replaces the `TimeProvider`,
  so every host the factory builds, one from `WithWebHostBuilder(…)` included, reads the one clock. A clock registered
  only through `WithWebHostBuilder(…)` leaves the factory's own host, which seeds the data, on the system clock, so that
  host can date a tenant's keys after the time the clock stands at. `ShiftedTimeProvider` stands only the time of day
  still and moves it with `Shift`; a `FakeTimeProvider` also stops the timers and timestamps that a running host's
  background work needs (`InteractiveSecurityTests`, `ManagementRateLimitTests`). A test that moves the host's clock
  past the lifetime of a record the in-process coordination store keeps, which ages a record by the clock's timestamps,
  registers the suite's `OffsetTimeProvider` the same way instead: `Advance` moves its time of day and its timestamps
  ahead of the system's together, and its timers stay the system's (`RedirectConnectionApplicationFactory`,
  `FederatedTenantsApplicationFactory`, `OffsetTimeProviderTests`).
- 👁 **Never assert a startup failure through `WebApplicationFactory`** — template
  [Integration Tests](csharp-tests.instructions.md#integration-tests).
- 👁 **The integration host is stopped by its own run loop, once** — template
  [Integration Tests](csharp-tests.instructions.md#integration-tests): `HostApplicationFactory.CreateHost` returns an
  `ApplicationRunLoopHost`, whose `StopAsync` calls `StopApplication` and waits for `ApplicationStopped`, and whose
  `Dispose` leaves disposal to the run loop. Never call `StopAsync` or `Dispose` on a factory's host; dispose the
  factory.
- 👁 **The integration host logs only through the console and EventSource providers.** It inherits them from the host's
  composition root, so a test writes nothing to the machine's Windows Event Log; `ProgramTests` pins the set.
- 👁 **A directly built host that composes the whole server needs a store-factory stub.** `AddIdentityServer()` leaves
  the persistence provider to the host, yet a client-authentication handler, the effective-settings resolver, and
  services the host starts depend on `IStoreManagerFactory`. A configuration-only test registers a never-called strict
  `new Mock<IStoreManagerFactory>(MockBehavior.Strict).Object` rather than disabling DI validation or composing a
  database.
- 👁 **Prove that composition constructs no strategy by registering one that throws** — template
  [Real Collaborators](csharp-tests.instructions.md#real-collaborators)
  (`AddIdentityServer_ReadingTheOpenIdOptions_ConstructsNoClientAuthenticationHandler`).
- 👁 **A test host pins an issuer for every tenant it serves.** A tenant is served only beneath its stored issuer
  ([ADR-1165](../../docs/decisions/1165-a-tenants-stored-issuer-is-its-single-origin-and-its-mtls-alias-a-routed-second-host.md)),
  so `HostApplicationFactory` pins the static tenant to `HostApplicationFactory.TestServerIssuer` (`http://localhost`).
  A test that changes the tenant path pins a matching `StaticSingle:Issuer`; a test that selects a dynamic strategy
  configures its issuer template (or `Root:Issuer`, which the dynamic strategies require) and seeds tenants with an
  issuer; and a directly built host that starts configures `StaticSingle:Issuer`. A tenant seeded without an issuer
  fails closed when it is served.
- 👁 **The integration host runs in the `Development` environment, without its launch profile** — template
  [Integration Tests](csharp-tests.instructions.md#integration-tests): `HostApplicationFactory` loads
  `appsettings.Development.json`, never `launchSettings.json`, whose environment variables pin each launch profile's
  issuer and bootstrap administrator.
- 👁 **The integration host seeds no developer clients unless a test opts in.** The developer clients are public and use
  `http` redirect URIs, and the seeder checks them for coherence, so with them seeded a test that narrows the
  platform's, the team's or the tenant's ceilings (a FAPI profile, `token_endpoint_auth_methods_supported`,
  `redirect_uri_kinds_supported`) would stop the static tenant from being served.
  `HostApplicationFactory.SeedsDeveloperClients` is `false`, and a test that exercises the developer clients uses
  `DeveloperSeedingHostApplicationFactory`, which returns `true` (`DeveloperSpaClientSeedingTests`).
- 👁 **Configuration the composition root reads while it registers services is a host setting in a test factory** —
  template [Integration Tests](csharp-tests.instructions.md#integration-tests): supply
  `DeveloperKeys:PruneUnreadableKeys`, which `AddDevelopmentEnvironment` reads, with `builder.UseSetting(key, value)`,
  and assert an effect only that composition has, so a value that did not arrive fails the test.
- 👁 **A test that needs a tenant encryption key has the host provision it.** The host provisions only the default
  signing keys, and a tenant reads its settings and keys once, when it is first served, so neither can be added after a
  request reaches it. List a key-management algorithm such as `RSA-OAEP-256` beside a signing algorithm in
  `OpenId:Tenant:KeyProvisioning:Keys`
  ([ADR-1169](../../docs/decisions/1169-every-tenant-is-provisioned-with-a-persisted-key-for-each-configured-algorithm-it-uses.md)),
  and persist the settings the tenant needs with `HostApplicationFactory.SeedTenantSettingsAsync` before the first
  request. Assert that the token is a JWE (five segments), so a key that was never provisioned fails the test
  (`TokenIntrospectionEndpointTests`).
- 👁 **Prove a page's security headers over HTTP, for a returning browser too** — template
  [Integration Tests](csharp-tests.instructions.md#integration-tests): find the policy's nonce in the page and prove a
  `'sha256-…'` source by hashing the page's own `<script>` text (`HtmlPageSecurityTests`).
- 👁 **Prove a header that depends on the forwarded scheme with a forwarded request** — template
  [Integration Tests](csharp-tests.instructions.md#integration-tests): send `X-Forwarded-Proto: https` over `http`
  through a host that trusts `127.0.0.1` in `ForwardedHeaders:KnownProxies`, with a control whose host trusts no proxy
  (`StrictTransportSecurityTests`).
- 👁 **Test a contract with an artifact the .NET gate does not build through a fact the workflow that builds it runs** —
  template [Integration Tests](csharp-tests.instructions.md#integration-tests): `InteractiveBundleShellTests` reads the
  built `apps/auth` `index.html` under `[BuiltAuthBundleFact]`, which skips unless `NCODE_AUTH_BUNDLE_INDEX` names it.
  `ManagementConsolePageTests` and `SetupPageTests` read the built `apps/mgmt` and `apps/setup` bundles the same way,
  under `[BuiltConsoleBundleFact]` and `[BuiltSetupBundleFact]`, and the three share the typeface checks of
  `BuiltBundleTypefaces` and `TypefaceLicenses` in `NCode.Identity.Frontend.TestSupport`. Frontend CI sets
  `NCODE_AUTH_BUNDLE_INDEX`, `NCODE_MGMT_BUNDLE_INDEX` and `NCODE_SETUP_BUNDLE_INDEX` after `pnpm run build`; locally,
  run `pnpm exec vite build` in `frontend/apps/<app>` and set that app's variable to the absolute path of its
  `dist/index.html`.
- 👁 **Change configuration at runtime through the host's `IConfigurationRoot`** — template
  [Integration Tests](csharp-tests.instructions.md#integration-tests) (`TenantKeyProvisioningTests`).
