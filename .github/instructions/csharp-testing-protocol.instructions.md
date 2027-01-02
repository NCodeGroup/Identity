---
description: "NCode.Identity C# conventions for tests that drive a protocol flow or serve revocation data."
applyTo: "tests/NCode.Identity.OpenId.Integration.Tests/**/*.cs,tests/NCode.Identity.Server.Tests/**/*.cs,tests/NCode.Identity.OpenId.Core.Tests/**/*.cs,tests/NCode.Identity.OpenId.Management.Tests/**/*.cs"
---

# C# conventions: testing protocol

NCode.Identity's rules for tests that drive a protocol flow or serve revocation data. They add to
[`csharp-testing.instructions.md`](csharp-testing.instructions.md), whose legend and precedence they share.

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
