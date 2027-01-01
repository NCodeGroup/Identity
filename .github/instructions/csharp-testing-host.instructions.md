---
description: "NCode.Identity C# conventions for tests over a database, a served host or a protocol flow."
applyTo: "tests/NCode.Identity.OpenId.Integration.Tests/**/*.cs,tests/*Persistence*/**/*.cs,tests/*Database*/**/*.cs,tests/*GlobalDirectory*/**/*.cs,tests/*Accounts*/**/*.cs,tests/NCode.Identity.Server.Tests/**/*.cs,tests/NCode.Identity.ManagementConsole.Tests/**/*.cs"
---

# C# conventions: testing host

NCode.Identity's rules for tests over a database, a served host or a protocol flow. They add to
[`csharp-testing.instructions.md`](csharp-testing.instructions.md), whose legend and precedence they share.

- 👁 **Store and EF behavior is tested against a real provider, not a mocked store** — template
  [Entity Framework Core](csharp-tests.instructions.md#entity-framework-core); a `SavingChanges`-only interceptor never
  runs, because the codebase saves through `SaveChangesAsync`
  ([ADR-1012](../../docs/decisions/1012-concurrency-tokens-are-interceptor-managed-and-a-lost-race-surfaces-as-a-store-neutral-exception.md)).
- 👁 **A handler that writes through more than one store needs an end-to-end test** — template
  [Entity Framework Core](csharp-tests.instructions.md#entity-framework-core): a store resolves the tenant that owns a
  row with a database query, so a row a tenant owns can be added only after the tenant row commits
  (`TenantProvisioningTests`).
- 👁 **EF InMemory enforces no concurrency token, unique index (filtered or not) or foreign key** — template
  [Entity Framework Core](csharp-tests.instructions.md#entity-framework-core); test them on SQLite in-memory
  (`ClientStoreRelationalRemovalTests`, `TenantStoreRelationalRemovalTests`).
- 👁 **EF Core's SQLite provider cannot compare or order a `DateTimeOffset`** — template
  [Entity Framework Core](csharp-tests.instructions.md#entity-framework-core); test a grant's `ExpiresWhen` or
  `RevokedWhen` query on EF InMemory.
- 👁 **Name an EF InMemory database once, outside the options lambda** — template
  [Entity Framework Core](csharp-tests.instructions.md#entity-framework-core)
  (`AuditRecordStoreTests.CreateInMemoryProvider`).
- 👁 **A test that adds an entity to the `OpenIdDbContext` model registers an `IOpenIdModelContributor` of a type of its
  own, and keeps Entity Framework's service provider cached.** The context caches its model by the types of its
  contributors, so a contributor type names one model. This overrides the template's
  `EnableServiceProviderCaching(false)` rule
  ([Entity Framework Core](csharp-tests.instructions.md#entity-framework-core)) for this context
  (`TenantStoreContributedEntityRemovalTests`,
  [ADR-1052](../../docs/decisions/1052-entity-framework-persistence-is-a-reusable-framework-that-domain-slices-plug-into.md)).
- 👁 **A lost race through the store manager is `StoreConcurrencyException`;** only a test that calls
  `DbContext.SaveChangesAsync` directly sees EF's `DbUpdateConcurrencyException`. See
  [ADR-1012](../../docs/decisions/1012-concurrency-tokens-are-interceptor-managed-and-a-lost-race-surfaces-as-a-store-neutral-exception.md).
- 👁 **Build a stored grant's payload with `TestGrantPayloadProtector.Protect(...)`** (which wraps the real serializer
  that `AddPersistedPayloadSerializer()` registers), never a bare `JsonSerializer` call. The server stores a protected,
  versioned envelope, so a test that hands the code the bare payload passes while the code fails on every stored row
  (`DefaultSessionServiceTests`).
- 👁 **Seed a settings document the vocabulary cannot honor through the store, and prove it unreadable first.** The
  management API refuses such a document, so `SeedPublicClientWithSettingsAsync` writes it with an unregistered setting
  name; assert that the incoherent-client report lists it with a `documentError` before the behavior under test, so the
  test cannot pass on a document the server reads (`UnreadableSettingsDocumentTests`).
- 👁 **Make a served tenant's own settings document unreadable after the management client authenticates.**
  `HostApplicationFactory.ReplaceTenantSettingsAsync` writes the document through the store and leaves the materialized
  tenant cached, so the token still validates and the management request reads the document
  (`UnreadableSettingsDocumentTests`). A handler test that a read authorizes before it resolves gives the strict
  resolver no setup (`GetEffectiveSettingsAsync_WhenForbidden_ReturnsForbidWithoutResolvingTheSettings`).
- 👁 **A global query filter is bypassed for change-tracked entities** — template
  [Entity Framework Core](csharp-tests.instructions.md#entity-framework-core); the tenant-scoping filter
  ([ADR-1018](../../docs/decisions/1018-tenant-selection-is-shared-and-tenant-bound-rows-are-scoped-at-the-persistence-layer.md))
  behaves this way, and EF InMemory honors query filters, so it covers the case.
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
  background work needs (`InteractiveSecurityTests`, `ManagementRateLimitTests`).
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
- 👁 **Seed through the provider before a relying party under test calls it.** A BFF or a protocol client bounds its
  calls with the timeouts of `OpenIdClientOptions`, and the provider's first request starts the host and materializes
  the tenant, which can outlast those timeouts on a busy machine. Each seeding method of `HostApplicationFactory` but
  `SeedTenantSettingsAsync` and `SeedClientDirectlyAsync`, which write through the store alone, sends that first request
  itself, so register the client with one that does before the relying party's first call. A BFF answers a login that
  failed with a `302` too, to its error page, so assert where a login redirects, not its status alone
  (`BffRateLimitTests.AssertAdmitted`).
- 👁 **Drive the authorization endpoint the way a conforming client does.** Every authorization code is bound to an
  `S256` PKCE challenge by default
  ([ADR-1144](../../docs/decisions/1144-authorization-codes-are-bound-to-an-s256-pkce-challenge-unless-an-attested-client-uses-the-nonce.md)),
  so an integration test that requests a code sends `TestPkce.QueryParameters` (or `TestPkce.FormFields` at the pushed
  authorization request endpoint) and redeems it with `TestPkce.CodeVerifier`; a test without them exercises the
  refusal, not the flow. Sign a user in with `InteractiveLogin.SignInAsync` rather than another copy of the antiforgery
  dance.
- 👁 **Call the management API through the one management token request.** `ManagementTokenRequest` is the
  `client_credentials` request (`client_secret_basic`, scope `read:clients`) a test sends for a management token.
  `BootstrapAdminApplicationFactory.CreateAdministratorClientAsync` returns a client acting as the bootstrap
  administrator, with the token path when the control plane's tenant is served under its own path;
  `HostApplicationFactory.CreateManagementClientAsync` one acting as another shared-secret client; and
  `BootstrapAdminApplicationFactory.TokenRequest` builds the message, reads the access token, authorizes an existing
  client or creates one from a `WithWebHostBuilder` host, so no test writes another copy of the request.
- 👁 **Drive the device flow through its endpoints.** Start it at `/oauth2/device_authorization`, sign the user in with
  `InteractiveLogin.SignInAsync`, approve at `/oauth2/device` with the session cookie and the form fields `user_code`
  and `action=approve`, and redeem the `device_code` at `/oauth2/token` (`LocalAccountLifecycleTests`).
- 👁 **Post an interactive form through `InteractiveLogin.PostFormAsync`.** It reads the page's antiforgery tokens and
  posts the fields with them and the session cookie; a bundle page answers `503` in the integration host but still
  issues the tokens. Assert a refused sign-in with `SubmitLoginAsync`, which returns the response, and
  `ReadSessionCookie`.
- 👁 **Prove a page's security headers over HTTP, for a returning browser too** — template
  [Integration Tests](csharp-tests.instructions.md#integration-tests): find the policy's nonce in the page and prove a
  `'sha256-…'` source by hashing the page's own `<script>` text (`HtmlPageSecurityTests`).
- 👁 **Prove a header that depends on the forwarded scheme with a forwarded request** — template
  [Integration Tests](csharp-tests.instructions.md#integration-tests): send `X-Forwarded-Proto: https` over `http`
  through a host that trusts `127.0.0.1` in `ForwardedHeaders:KnownProxies`, with a control whose host trusts no proxy
  (`StrictTransportSecurityTests`).
- 👁 **A password a test sets through an entry point meets the password policy.** The management API, the
  change-password page and the seeders refuse a password shorter than 15 characters or on the common-password list
  (`passwordpassword` is), so such a test uses a long, unlisted passphrase; `SeedLocalAccountAsync` writes to the store
  and skips the policy. A test of the failed-attempt limit lowers `password_failed_attempts_limit` with
  `SeedTenantSettingsAsync` before the first request (`PasswordAttemptLimitTests`).
- 👁 **Prove an equal-time verification by recording that the hasher ran, never by measuring time.** Elapsed time is
  flaky in the parallel gate. Assert that the path without a stored hash verifies the dummy hash: a strict
  `IPasswordHasher<TUser>` setup for the ASP.NET Core Identity adapter, a recording `IPasswordHasher` fake for the
  Entity Framework store (Moq cannot match its span arguments), and a recording decorator that a derived
  `HostApplicationFactory` registers end to end (`PasswordVerificationTimingTests`). A refusal at the attempt limit is
  proven the same way (`SignIn_WhenTheLimitIsReached_VerifiesAgainstTheDummyHash`).
- 👁 **Test the ASP.NET Core Identity adapter against a real `UserManager<TUser>` as well as a mocked one.** A mocked
  `UserManager` hides what its own methods do: `CreateAsync(user, password)` runs the password validators, and
  `CheckPasswordAsync` rehashes and rotates the security stamp. `AspNetIdentityLocalAccountStoreEntityFrameworkTests`
  composes `AddIdentityCore<IdentityUser>().AddEntityFrameworkStores<IdentityDbContext>()` over EF InMemory with the
  adapter's own registration. Write a password that is not in NFC with escapes (`"cafe\u0301"`), never as a pasted
  character an editor may normalize. The user manager's hasher is the adapter's `NormalizingPasswordHasher<TUser>`, so a
  hash of a password as typed comes from a raw `PasswordHasher<TUser>` (`SetStoredPasswordHashAsync`), and a mocked
  `UserManager<TUser>` is built with a hasher wrapped in it.
- 👁 **Assert a URI the server must deliver as written on `Headers.Location.OriginalString`** — template
  [Assertions](csharp-tests.instructions.md#assertions).
- 👁 **A private-use redirect URI in a test is a reverse domain name** (`com.example.app:/callback`); `myapp://callback`
  is of no registered kind and is refused
  ([ADR-1203](../../docs/decisions/1203-redirect-uris-are-matched-exactly-as-written-and-their-kinds-are-narrowed-by-settings.md)).
- 👁 **Seed a client registered for the method the test authenticates with.** A client authenticates only with its
  registered `token_endpoint_auth_method`
  ([ADR-1145](../../docs/decisions/1145-a-client-authenticates-only-with-its-registered-method-which-a-registered-descriptor-names.md)),
  so each integration-test seeder registers one: `SeedConfidentialClientAsync` (`client_secret_post`),
  `SeedClientSecretBasicClientAsync`, `SeedClientSecretJwtClientAsync`, `SeedSharedSecretClientWithSettingsAsync`
  (either shared-secret method, with redirect URIs and settings), the certificate and `jwks_uri` seeders
  (`private_key_jwt`), the mutual-TLS seeders, and `SeedPublicClientAsync` (`none`). A negative test whose client is
  registered for another method is refused for the wrong reason — `invalid_client` from the method mismatch — and passes
  without exercising the rule it names.
- 👁 **Drive the protocol client against the host, and record what it sends.** Route
  `OpenIdClientDefaults.HttpClientName` to `factory.Server.CreateHandler()` with `ConfigurePrimaryHttpMessageHandler`,
  and add `RecordingHttpMessageHandler` with `AddHttpMessageHandler` over one `ConcurrentQueue<RecordedHttpExchange>`.
  Each exchange keeps the request's path, `Authorization` scheme, `DPoP` header and body with the response's status
  code, `DPoP-Nonce` header and body, so a test proves the wire — a `201` push that carries `client_id` once and no
  `request_uri` — as well as the client's result (`AuthorizationRequestClientEndToEndTests`).
- 👁 **Run DPoP end to end with a nonce, and model a key rotation with a ring per state.** Set `dpop_nonce_required` in
  the seeded client's settings so the first token request gets the `use_dpop_nonce` challenge; register static
  `DPoPKeyRing`s — the old key, a stranger key, and the rotated ring with both — and switch registrations of the same
  client between them, because the client resolves the ring on every call; compare `cnf.jkt` with an RFC 7638 thumbprint
  computed in the test; and authorize again for each code a test expects to be refused, because the OP consumes a code
  before it checks `dpop_jkt` (`TokenClientDPoPEndToEndTests`).
- 👁 **Read the logout token the server delivers from the back-channel logout client.** Set
  `HostApplicationFactory.BackChannelLogoutExchanges` to a `ConcurrentQueue<RecordedHttpExchange>` before the first
  request, which replaces the primary handler of the one SSRF-guarded client (`GuardedHttpClient.Name`,
  [ADR-1315](../../docs/decisions/1315-calls-to-caller-supplied-urls-share-one-guarded-bounded-client-and-one-single-flight-helper.md))
  with a stub whose `POST` handler is `StubRecordingHttpMessageHandler` (answers `200`, records each `POST`); the server
  notifies a client only after it issued that client an ID token in the session, so run the code flow first, end the
  session with `GET /oauth2/end_session` and the session cookie, and poll the queue with a deadline because a background
  job delivers the token; the protocol client's container composes the in-process single-node coordination provider and
  a cluster with `ClientCoordination.AddSingleNode`, because `AddOpenIdClientLibrary()` registers no `IRecordService`
  and the logout-token validator looks each `jti` up in a record and `TryRecordHandledAsync` creates it
  (`LogoutTokenValidatorEndToEndTests`).
- 👁 **Serve revocation data through a stub handler, never the network.** Build a CRL with
  `CertificateRevocationListBuilder` (`TestCrls` for the extensions and entries the builder cannot write), signed by a
  CA whose key usage includes `CrlSign`, and an OCSP response with `TestOcspResponses`, signed by the issuer or by a
  responder from `TestCertificates.CreateOcspResponder`. Unit tests stub `IHttpClientFactory` and answer by
  `RequestUri`: an OCSP GET appends the URL-encoded base64 request to the responder's location. Integration tests set
  `HostApplicationFactory.CertificateRevocationListResponder` before the first request.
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
