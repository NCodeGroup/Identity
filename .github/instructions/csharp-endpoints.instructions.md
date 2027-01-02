---
description: "NCode.Identity C# conventions for routes, request binding, management answers, rate limits and OpenAPI documents."
applyTo: "src/**/Endpoints/**/*.cs,src/**/OpenApi/**/*.cs,src/**/RateLimiting/**/*.cs,src/NCode.Identity.RateLimiting*/**/*.cs,src/**/*Endpoint*.cs"
---

# C# conventions: endpoints

NCode.Identity's rules for routes, request binding, management answers, rate limits and OpenAPI documents. They add to
[`csharp-production.instructions.md`](csharp-production.instructions.md), whose legend and precedence they share.

## Routes and requests

- 👁 **A form body that cannot be read is the client's error.** `ReadFormAsync` throws `InvalidDataException` for a
  malformed body or one over the form limits, and `IOException` for a body that ends before its form does, such as a
  multipart section whose closing boundary never comes; the OpenID exception handler answers each with `500`. An OpenID
  endpoint reads its form once, first — before client authentication — through `TryReadFormAsync` and answers
  `UnreadableForm.CreateError` (`400 invalid_request`) when it returns `null`; a later reader gets the cached form.
  Every package reads a form through that one method, `NCode.Identity.AspNetCore.FormRequestExtensions.TryReadFormAsync`
  (`null` for no form or an unreadable one, and the `IOException` of a request the client aborted stays) — the OpenID
  endpoints and the BFF alike — never through a copy of its own
  ([ADR-1500](../../docs/decisions/1500-every-package-names-one-capability-under-the-ncode-identity-prefix-as-an-abstractions-and-implementation-pair.md)).
- 👁 **Restrict a caller to some endpoints with opt-in endpoint metadata that fails closed** — template
  [Security Defaults](csharp.instructions.md#security-defaults): `AcceptResourceServerClients()` adds
  `IOpenIdEndpointResourceServerClientMetadata`, which `DefaultOpenIdClientResolver` checks, and a request with no
  endpoint, such as background work, resolves no such client
  ([ADR-1168](../../docs/decisions/1168-introspection-reports-a-token-active-only-to-the-party-that-consumes-it.md)).
- 👁 **Keep CORS off a front-channel endpoint with `WithFrontChannel()`, never CORS metadata.** An endpoint the user
  agent navigates to (authorization, continue, end-session, the interactive surface) carries
  `NCode.Identity.AspNetCore`'s `IFrontChannelEndpointMetadata`, and the CORS middleware is branched around it
  (`UseDeveloperCors`); the same call routes a CORS preflight to the endpoint, which refuses it, since routing's own 405
  endpoint has no marker, and a preflight that selects no endpoint (an unmapped method) gets no policy either. Do not
  use `DisableCors()` / `DisableCorsAttribute` or any other `ICorsMetadata`: the endpoint middleware throws for an
  endpoint carrying CORS metadata when no CORS middleware ran, so it fails every request a production host without CORS
  serves. See
  [ADR-1256](../../docs/decisions/1256-every-page-the-server-writes-has-a-strict-content-security-policy-and-is-framed-only-by-design.md).
- 👁 **Build a protocol endpoint to the canonical shape** per
  [ADR-1086](../../docs/decisions/1086-endpoints-compose-as-a-declarative-group-tree-and-a-protocol-endpoint-is-a-thin-mediator-driven-provider.md):
  a **thin** `IEndpointProvider` whose `HandleRouteAsync` only orchestrates — verb/content-type guard →
  `IClientAuthenticationService.AuthenticateClientAsync` → load a **strongly-typed** `OpenIdMessage<T>` request
  (`FooRequest.Load(env, formData)` with `KnownParameter`-backed properties, registered via `AddMessageFactory<T>()`;
  **never** hand-rolled `form.TryGetValue(...)`) → dispatch mediator commands → render. Validation is a
  `ValidateFooRequestCommand : ICommand` + `ICommandHandler` (High priority) that **throws**
  `errorFactory.X().WithStatusCode(...).AsException()`; each replaceable protocol step (subject resolution, grant
  issuance, the processing tail) is a `DoFooCommand : ICommand<FooDisposition>` + `ICommandResponseHandler` whose
  **default handler reports “unsupported/undecided”** (reuse `AuthenticateSubjectDisposition` where it fits) so a
  capability package replaces it via `TryAddSingleton`. A side-effecting **transport** (notification, back-channel
  delivery) stays an injectable service invoked **from** a handler, not a mediator command. Exemplars: the token,
  end-session, and CIBA
  ([ADR-1085](../../docs/decisions/1085-ciba-is-a-pending-request-in-the-grant-store-delivered-by-poll-ping-or-push.md))
  endpoints; the device-authorization endpoint is the pre-convention outlier (issue
  [#56](https://github.com/NCodeGroup/Identity/issues/56)), **not** a template to copy.
- 👁 **Protocol endpoints are served under the tenant route.** The OpenID protocol group's prefix is the configured
  tenant route (`/{tenantId}`, a literal path, or empty), so an endpoint's own route is relative to the tenant; never
  hard-code an absolute protocol path into a published URL. Generate every URL that leaves the process with
  `GetTenantUriByName`, which takes the authority from the tenant and carries the tenant route's values over. Never hand
  the request's live `RouteValues` to a template binder — it consumes them; bind a copy. See
  [ADR-1165](../../docs/decisions/1165-a-tenants-stored-issuer-is-its-single-origin-and-its-mtls-alias-a-routed-second-host.md)
  and
  [ADR-1365](../../docs/decisions/1365-no-url-the-server-publishes-or-compares-takes-its-origin-from-the-requests-host.md).
- 👁 **Minimal-API endpoints are bound by the Request Delegate Generator; a project with form-bound endpoints opts
  out.** `Directory.Build.props` generates every project's request delegates at compile time, and a handler shape the
  generator cannot produce fails the build — fix the shape, never suppress the diagnostic. A project with an endpoint
  that binds `[FromForm]`, `IFormFile` or `IFormCollection` sets
  `<EnableRequestDelegateGenerator>false</EnableRequestDelegateGenerator>`, because the generated form binding ignores a
  failed antiforgery validation and answers 500, and each such endpoint has an integration test that a POST without the
  antiforgery token answers 4xx and changes nothing (issue [#186](https://github.com/NCodeGroup/Identity/issues/186)
  re-enables the generator). See
  [ADR-1262](../../docs/decisions/1262-minimal-api-request-delegates-are-generated-at-compile-time.md).
- 👁 **An API authenticates its caller before it reads the body.** Add the check as an `IEndpointGate` with
  `AddEndpointGate<TGate>()`, never as an endpoint filter, which runs after minimal APIs bind the request's parameters
  and read its body. See
  [ADR-1520](../../docs/decisions/1520-a-caller-is-authenticated-before-its-request-body-is-read.md).
- 👁 **A response that reveals a secret is marked `.WithNoStore()`.** Map every endpoint whose response can carry secret
  material (a generated secret or key, an initial access token, a `client_secret` or `registration_access_token`, or a
  one-time credential: a `request_uri`, a `device_code` and `user_code`, or an `auth_req_id`) with `.WithNoStore()`
  (`NCode.Identity.AspNetCore`), which writes `Cache-Control: no-store, no-cache, max-age=0` and `Pragma: no-cache`
  before the handler runs, so the mapping shows which routes reveal a secret and no handler path can forget it.
  `HttpResponse.SetNoStore()` writes the same headers where a response rather than a route carries the secret, as the
  authorization response writer does. Reference the `NCode.Identity.AspNetCore` foundation package. See
  [ADR-1050](../../docs/decisions/1050-a-secret-is-generated-by-the-server-revealed-once-and-never-cached.md),
  [ADR-1500](../../docs/decisions/1500-every-package-names-one-capability-under-the-ncode-identity-prefix-as-an-abstractions-and-implementation-pair.md)
  and
  [ADR-1256](../../docs/decisions/1256-every-page-the-server-writes-has-a-strict-content-security-policy-and-is-framed-only-by-design.md).

## The management API

- 👁 **A management route answers from what it read and declares every problem it answers.** A route answers `404` and
  `409` from the rows it loaded before the write — a secret's identifier with
  `BaseApiEndpointHandler.SecretIdConflictOrDefault`, an imported key's `kid` with `KeyIdConflictOrDefault`, a scope
  value or a system scope from the loaded resource server's scopes — and lets the store's `InvalidOperationException`
  propagate, so a store failure, such as an owner deleted after the read, is never reported as a conflict or a missing
  resource, and a lost race is answered `412` by `StoreConcurrencyEndpointFilter`. Every error is a problem document, a
  missing resource `ManagementProblems.ResourceNotFound()`, never a bare `TypedResults.NotFound()`. Each mapping
  declares its handler's problems with `ProducesProblem` (`ProducesValidationProblem` for a validation problem), and
  `412` when it saves or checks `If-Match`; `ManagementRootGroup` declares the `409` and `503` of its filters on every
  route. `ManagementProblemResponseMiddleware`, which the management library adds through an `IStartupFilter`, answers
  every error under the management prefix that carries no body as a problem, a failed request binding and the router's
  `404`, `405` and `415` included. A route that binds a JSON body declares `400` and `415`, and one with a parameter
  that can fail to parse declares `400`. A handler method's `<response>` lines describe the route's own answers, one per
  code; the route group describes `401`, `403`, `412`, `415`, its `409` and `503`, and the binding `400`. A handler's
  `Map_Always_DeclaresAndDescribesEveryProblemARouteAnswers`, `ManagementRouteProblemDeclarationTests`,
  `ManagementRequestBindingTests` and `ManagementOpenApiDocumentTests` pin them. See
  [ADR-1161](../../docs/decisions/1161-every-owners-public-keys-have-one-source-and-are-imported-under-one-key-policy.md),
  [ADR-1483](../../docs/decisions/1483-every-management-error-is-a-problem-document-that-its-route-declares.md),
  [ADR-1481](../../docs/decisions/1481-the-composition-layer-serves-the-api-reference-only-where-a-host-enables-it-and-each-management-problem-says-when-it-occurs.md)
  and
  [ADR-1067](../../docs/decisions/1067-the-management-api-publishes-one-composable-capabilities-document-that-only-an-authenticated-management-caller-reads.md).
- 👁 **A management route reads its caller only from what `ManagementCallerGate` published.** The gate answers `401`
  before the route binds its parameters to a request without a valid management access token, sets `HttpContext.User` to
  the principal a valid token authenticates whatever an authentication scheme set, and sets `IManagementCallerFeature`
  only for that authenticated caller. A route that authorizes reads `HttpContext.User`; a route that only authenticates
  its caller, such as `GET /api/capabilities` and `GET /api/me`, reads `IManagementCallerFeature`, answers
  `ManagementProblems.AuthenticationRequired(HttpContext)` without it and declares `401` and no `403`. See
  [ADR-1044](../../docs/decisions/1044-the-management-api-authenticates-its-own-access-tokens-and-a-configured-client-bootstraps-the-first-globaladmin.md).

## Rate limits

- ✅ **Every endpoint is rate limited by a registered surface or opts out.** `MapEndpointGroups()` limits a root endpoint
  group by the surface its `Name` names, after the group's own gates; an endpoint a host maps outside the group tree
  calls `WithRateLimiting(surface)` or carries an attribute that implements `IRateLimitingMetadata`, as `[BffApi]` does,
  and one that must not be limited, such as a health probe or public metadata, calls `WithoutRateLimiting()`. A package
  that names a surface registers its `IRateLimitSurface`, and no endpoint or endpoint filter judges the `request` stage
  itself. A gate or a middleware that judges another stage of its endpoint's surface, such as `authenticated` once it
  knows its caller, calls `IRateLimitGate.JudgeAsync`, which counts in the surface's scope and answers its refusal.
  `EndpointRateLimitingTests` and `DirectoryHostTests` fail on an endpoint a host maps with neither, and
  `RateLimitSurfaceStartupCheck` stops a host whose endpoint names a surface no package registers. See
  [ADR-1246](../../docs/decisions/1246-rate-limits-are-registered-descriptors-counted-in-shared-coordination-counters.md).
- 👁 **A problem document that asks the caller to wait answers through `RetryAfterProblem.Create`**
  (`NCode.Identity.AspNetCore`), which sets `Retry-After` and `retryAfterSeconds` (`RetryAfterProblem.MemberName`) to
  the same whole seconds, rounded up and at least one: the management API's waits, the directory API's `503` and the
  setup API's `429` alike. A detail that states the wait takes it from `RetryAfterProblem.GetWaitSeconds`, and a
  management problem's extension members are named by `ManagementProblemMembers`
  ([ADR-1483](../../docs/decisions/1483-every-management-error-is-a-problem-document-that-its-route-declares.md)).
- 👁 **Public metadata is unmetered, and a limit an endpoint enforces refuses through `RateLimitErrors.Refuse`.** An
  endpoint any anonymous caller or cache fetches (discovery, the JSON Web Key Set) is marked `WithOpenIdMetered(false)`,
  so it spends only the per-minute limits, never the tenant's daily quota or billable usage. The tenant's rate-limit
  scope marks a request a stage refuses and adds the usage meters of each admitting stage to the request, and
  `TenantUsageEndpointFilter` records them after the endpoint runs unless a stage refused it, so a meter is a
  `TenantRateLimit`'s `UsageMeter` or `OverageUsageMeter`, never an `ITenantUsageRecorder.Record` call beside a limit;
  answer a refusal with `RateLimitErrors.Refuse`. See
  [ADR-1198](../../docs/decisions/1198-a-daily-quota-counts-a-utc-day-and-a-tier-may-admit-a-bounded-billed-overage.md),
  [ADR-1199](../../docs/decisions/1199-tenant-usage-is-a-daily-ledger-that-replicas-add-to-once-and-prune-in-batches.md)
  and
  [ADR-1246](../../docs/decisions/1246-rate-limits-are-registered-descriptors-counted-in-shared-coordination-counters.md).
- 👁 **A new rate-limited or otherwise gated surface lands whole.** Every public type and member it adds has `///` docs,
  each class it adds is `sealed`, the host binds its options through the one `Add…Services(configuration)` call of the
  package that owns it, such as `AddRateLimitingServices(configuration)`, never in `Program.cs`, and its route group
  declares each refusal it answers with `ProducesProblem`. NCode Review raised each of these on several stories of epic
  [#834](https://github.com/NCodeGroup/Identity/issues/834).

## OpenAPI

- 👁 **A minimal-API handler's `///` reaches its OpenAPI operation only under specific conditions** — template
  [XML Documentation](csharp.instructions.md#xml-documentation).
- 👁 **OpenAPI document contributions belong in the composition layer, not the host.** The document describes the
  server's own endpoints, so register document transformers (security schemes, tag groups, request/response examples) in
  the composition root's `AddOpenApi(...)`, and expose the document and the API-reference UI through the server's
  turnkey map extension — a host never re-declares them. See
  [ADR-1481](../../docs/decisions/1481-the-composition-layer-serves-the-api-reference-only-where-a-host-enables-it-and-each-management-problem-says-when-it-occurs.md).
- 👁 **Never embed secret material in a served OpenAPI document or renderer configuration.** A renderer may pre-fill
  credentials for a one-click login, but pre-filling a **secret** bakes it into the served config where anyone who can
  load the reference page can read it — pre-fill a secret **only when `LocalDevelopment:Enabled` is set**. The login
  flow itself (for example OAuth2 `client_credentials`) must be wired in **every** host so the deployment
  cold-start/bootstrap path works; only the secret pre-fill is gated by the switch (the host's convenience gate is
  `LocalDevelopment:Enabled`, never the Development environment). See
  [ADR-1481](../../docs/decisions/1481-the-composition-layer-serves-the-api-reference-only-where-a-host-enables-it-and-each-management-problem-says-when-it-occurs.md)
  and [ADR-1050](../../docs/decisions/1050-a-secret-is-generated-by-the-server-revealed-once-and-never-cached.md).
- 👁 **A renderer builds a `x-www-form-urlencoded` body from the schema, not from examples.** Optional schema properties
  render unchecked and are omitted from the request, and a named `example` is not applied to form fields. To make a
  field pre-checked and pre-filled, a document transformer marks it `required` and sets its schema `Default`; the
  renderer's credential location must match the method the client is registered for (the bootstrap administrator
  registers `client_secret_basic`, so its credentials go in the `Authorization` **header**). See
  [ADR-1481](../../docs/decisions/1481-the-composition-layer-serves-the-api-reference-only-where-a-host-enables-it-and-each-management-problem-says-when-it-occurs.md)
  and
  [ADR-1145](../../docs/decisions/1145-a-client-authenticates-only-with-its-registered-method-which-a-registered-descriptor-names.md).
