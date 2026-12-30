# 1246. Rate limits are registered descriptors counted in shared coordination counters

- **Status:** Accepted
- **Date:** 2026-12-28
- **Deciders:** NCode Group
- **Refines:** [project-template ADR-0144](project-template/0144-correctness-guards-fail-closed-capacity-guards-fail-open.md)

## Context

Under [project-template ADR-0144](project-template/0144-correctness-guards-fail-closed-capacity-guards-fail-open.md) a
correctness guard fails closed and a capacity guard fails open, behind a short timeout and a breaker; the family's rate
limiter is a capacity guard.

Customers run their dev, test and prod environments as separate tenants on one production platform
([ADR-1495](1495-the-hosted-platform-runs-customer-environments-as-tenants-on-production-under-the-ncodeid-net-platform-domain.md)),
so a load test against one tenant shares hardware with every other tenant's production traffic, and a tenant whose
request rate is unlimited can exhaust the capacity the others depend on.

The family serves more than the OpenID protocol endpoints: the interactive sign-in and consent pages, the management
API, the one-time setup, the backend for frontend and the management console host built on it, and the global directory
API. A deployment whose hosting gives it no rate limiting, with no API gateway, ingress or WAF limit in front, needs
each of them to refuse a flood, and an endpoint that carries rate-limiting code of its own drifts from the others.

A limit has to hold across replicas
([ADR-1134](1134-the-platform-and-the-host-follow-written-cloud-native-operating-principles.md)): a limiter whose state
lives in one process admits N times its limit on N replicas. The hosts compose NCode.Coordination
([ADR-1554](1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md)),
whose counters every node bound to one provider shares.

Some surfaces serve a tenant and some serve none. A tenant's limit is set by the authority above its scope and a
narrower scope only tightens it, as the settings merge lattice says
([ADR-1010](1010-settings-merge-as-ceilings-and-floors-unset-lists-restrict-nothing-and-a-secure-baseline-supplies-defaults.md)).
The protocol endpoints have five limits: a per-minute limit per remote address, per tenant and per authenticated client,
and a daily quota of requests and of token requests, each quota with a bounded overage and a usage meter
([ADR-1198](1198-a-daily-quota-counts-a-utc-day-and-a-tier-may-admit-a-bounded-billed-overage.md),
[ADR-1199](1199-tenant-usage-is-a-daily-ledger-that-replicas-add-to-once-and-prune-in-batches.md)). The management API,
the setup, the backend for frontend and the directory serve no tenant, and the setup runs before any tenant exists. A
package must be able to add a limit or a surface by registering it, because a vocabulary is open unless provably closed
([ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md)), and every package names one capability as an
abstractions and implementation pair
([ADR-1500](1500-every-package-names-one-capability-under-the-ncode-identity-prefix-as-an-abstractions-and-implementation-pair.md)).

Minimal APIs bind a route's parameters, its body included, before any endpoint filter runs, and an endpoint filter runs
only for a minimal API route handler, so it limits neither a route YARP forwards, a Blazor component nor a static asset.
An `IEndpointGate` wraps the request delegate of any endpoint and runs before that binding
([ADR-1520](1520-a-caller-is-authenticated-before-its-request-body-is-read.md)).

Judged one by one, the limits would cost up to five sequential round trips to a networked provider before an endpoint
runs.

## Decision

**A rate limit is a `RateLimitDescriptor` registered as data for the surfaces it counts, a stage judges every descriptor
registered for it in one batch of increments to the shared coordination counters, one gate judges every endpoint that
doesn't opt out, and a request over a limit is answered `429 Too Many Requests`. The counter store fails open at a
bounded cost.**

1. **The capability is a surface-neutral package pair.** `NCode.Identity.RateLimiting.Abstractions` holds
   `RateLimitDescriptor`, `IRateLimitSurface`, `RateLimitScope`, `RateLimitContext`, `RateLimitStages`,
   `RateLimitDecision`, `RateLimitSelectors`, `IRequestRateLimiter`, `IRateLimitGate`, `IHostRateLimitScopeProvider` and
   the extension `WithRateLimiting(surface)`, which adds the `IRateLimitGate` the request's services resolve, so an
   implementation package that references only the contracts limits its own group. `NCode.Identity.RateLimiting` holds
   the limiter over `ICounterService`, the descriptor and surface catalogs, `DefaultRateLimitGate`, which it registers
   as the `IRateLimitGate`, and the host scope with its `RateLimitingOptions`, and references no OpenID package. The
   endpoint metadata `IRateLimitingMetadata`, which names an endpoint's surface or opts it out, lives in
   `NCode.Identity.AspNetCore.Abstractions`, so a package's own endpoint attribute names a surface without a reference
   to the capability. Its implementation `RateLimitingMetadata` and `WithoutRateLimiting()` are
   `NCode.Identity.AspNetCore`'s, so an endpoint that package maps, such as a health probe, opts out without a reference
   to the capability. What is tenant- and OpenID-specific stays in `NCode.Identity.OpenId.Authentication` and registers
   into the capability as data: the tenant scope, which reads the per-tenant limit settings and records tenant usage,
   the tenant, client and daily selectors, the stages `client_authentication` and `token_request`, and the `openid`
   surface. `NCode.Identity.OpenId.Authentication.Abstractions` holds the surface names `OpenIdRateLimitSurfaces` and
   `ITenantRateLimitScopeProvider`, which gives another surface the tenant scope, so
   `NCode.Identity.OpenId.Authentication.Interactive` registers the `interactive-authentication` surface the same way,
   referencing only the contracts.
2. **A descriptor is a limit.** `RateLimitDescriptor` is a public sealed class, contributed through
   `ICollectionDataSource<RateLimitDescriptor>` like the descriptors of
   [ADR-1145](1145-a-client-authenticates-only-with-its-registered-method-which-a-registered-descriptor-names.md). Its
   members:
   - `Name`, unique across every surface, part of the counter key and the metric's
     `ncode.identity.rate_limiting.partition` attribute;
   - `Surfaces`, the surfaces whose requests it counts; a descriptor of two surfaces counts both in one counter;
   - `Stage`, and `Order` within the stage;
   - `Window`, and `IsSliding`;
   - `DefaultLimit`, the limit that applies when the scope sets none, where none is unlimited;
   - `PartitionValueSelector`, a function of the `RateLimitContext`: null when the limit does not apply to the request,
     and an empty string when it counts every request in one partition.

   Every partition lies within its scope's keyspace, because each counter key does.
3. **A surface owns its scope and its refusal's body.** A surface is an open name. `IRateLimitSurface` is a strategy
   collection ([ADR-1001](1001-behavior-is-a-service-a-strategy-collection-or-a-mediator-seam-chosen-by-one-ladder.md))
   selected by its `Name`: it gives the `RateLimitScope` of a request, or null for a request that has none, which is
   admitted uncounted, and the `IResult` that writes a refusal's body. A `RateLimitScope` gives the keyspace, reads a
   descriptor's limit and overage allowance, and observes each judgement. There are two scopes:
   - **The tenant scope**, of the `openid` and `interactive-authentication` surfaces, counts in the tenant's keyspace.
     The OpenID package registers each tenant limit as data: the descriptor's name, its `LimitKey` (the
     `SettingKey<int>` that holds the limit), its `OverageKey` (the setting that holds a fixed window's overage
     allowance), and its `UsageMeter` and `OverageUsageMeter`. A limit is read from the client's effective settings when
     the stage names a client, and from the tenant's otherwise, and an unset limit is unlimited. A package reaches it
     through `ITenantRateLimitScopeProvider.GetScope(openIdContext)`, as the `interactive-authentication` surface does
     for the tenant its request resolved.
   - **The host scope**, of every surface without a tenant, counts in the host's keyspace. It serves the surfaces a
     registered `HostRateLimitSurface` names: a package registers one, a singleton of its surface's name, for each
     surface it gives the host scope, and `IHostRateLimitScopeProvider.GetScope(surface)` throws an
     `InvalidOperationException` naming any other surface. The surface catalog, built as the host starts, throws one
     naming a `HostRateLimitSurface` that no registered `IRateLimitSurface` matches, and a host surface takes its scope
     as it is created, so one that no `HostRateLimitSurface` names stops the host as the catalog creates it. A limit is
     read from `RateLimiting:Limits:<descriptor name>` (`RateLimitingOptions`, an integer of at least 1 that names a
     registered descriptor of a surface the host scope serves, bound strictly and validated at start,
     [ADR-1137](1137-configuration-binds-strictly-and-every-option-timer-period-and-retention-is-validated-at-startup.md)),
     and otherwise is the descriptor's `DefaultLimit`. A limit set for a descriptor only the tenant scope judges, such
     as `address`, stops the host with an error that names the surfaces the descriptor counts and those the host scope
     serves. The host scope has no overage and records no usage, and no host surface reads a tenant setting. A package
     reaches it through `IHostRateLimitScopeProvider.GetScope(surface)`, which its surface returns.
4. **Stages are open names, and the limiter is public.** `RateLimitStages.Request` (`request`) is the stage
   `DefaultRateLimitGate` judges for an endpoint's surface. `RateLimitStages.Authenticated` (`authenticated`) is the
   stage a surface's own authentication judges once it knows its caller, through
   `IRateLimitGate.JudgeAsync(httpContext, stage, subject, cancellationToken)` with the caller as the context's
   `Subject`. The OpenID package names `client_authentication`, judged by the client authentication service once per
   request after a confidential client authenticates, its refusal replacing the authentication result, so the client
   limit refuses before the token quota counts; and `token_request`, judged by the token endpoint for a confidential
   client. `IRequestRateLimiter.AcquireAsync(stage, context, scope, cancellationToken)` and `RateLimitDecision` are
   public, so a package judges a stage of its own. `RateLimitContext` carries the request's `HttpContext`, its surface
   and the stage's `Subject`, the caller it has authenticated, if any.
5. **One gate judges every endpoint.** `DefaultRateLimitGate` is an `IEndpointGate` that judges the `request` stage of
   the endpoint's surface before minimal APIs bind the endpoint's parameters, for a minimal API, a route YARP forwards,
   a Blazor component, a SignalR hub and a static asset alike. Its `JudgeAsync` judges any other stage of that surface,
   in the scope the surface gives and with the refusal the surface writes, so the management API's, the directory's and
   the backend for frontend's authenticated stages share the gate's code. It judges each stage of a surface once for a
   request, at the first call that finds the request's scope, so a gate that runs before the one that resolves what the
   surface counts in, such as a root group's before a child group's, leaves the request to the later gate, and a request
   that an error handler re-executes counts once in each surface whose endpoints it runs. A refusal is answered before
   any endpoint work. A middleware that answers requests before they reach their endpoint calls the gate itself, so they
   count too: `UseBff()` judges the `request` stage of an endpoint that names the `bff` surface before its anti-forgery
   and Fetch Metadata checks and before any session is read, so a flood that those checks or authorization refuse is
   counted and a forged session cookie over the limit costs no session-store read, and it judges the `authenticated`
   stage of a guarded endpoint once the checks passed and the session is resolved, before authorization. The gate on
   such an endpoint then leaves the judged request be.
6. **Every endpoint is limited unless it opts out.** `MapEndpointGroups()` limits each root endpoint group by the
   surface its `Name` names, through an `IRootEndpointGroupConvention` that the rate-limiting library registers and that
   runs after the group's own conventions: it adds the rate-limit gate after the group's own gates, so a gate that
   resolves the tenant its surface counts in runs first, and it names the surface as the endpoints' first
   `RateLimitingMetadata`, so a `WithRateLimiting` or `WithoutRateLimiting()` that the group, a child group or an
   endpoint adds wins over it. Its child groups and endpoints inherit it. A group that must judge before one of its own
   gates calls `WithRateLimiting` there, as the management API does before `ManagementCallerGate`, so a refused request
   spends no authentication. A host's map extension outside the group tree names its surface itself: `MapDirectory()`,
   `MapBffEndpoints()`, `MapBffRemoteApi()`, `MapBffRemoteApis()`, `AsBffRemoteApis()`, `AsBffComponents()` and
   `MapManagementConsole()`. The BFF's attributes `BffApiAttribute`, `BffPageAttribute` and `BffHubAttribute` implement
   `IRateLimitingMetadata` and name the `bff` surface, so what they mark is limited with nothing on its mapping: a
   controller, an action, a Razor Page, a hub class or a route handler that carries one, and an endpoint that
   `AsBffApi()`, `AsBffPage()` or `AsBffHub()` adds one to. A hub's negotiate request and each of its connect requests
   count as requests. `MapBffEndpoints()` names the `bff-backchannel-logout` surface on its back-channel logout
   endpoint, which the provider calls server to server, so the browser requests and any other requests from the
   provider's address never refuse a logout notification, which would leave a session the user ended at the provider
   valid. `WithoutRateLimiting()` opts an endpoint or a group out, and the later of the two in an endpoint's metadata
   wins. The opted-out endpoints are the health probes (`MapHealthProbes()`), whose callers are the platform's own and
   which must answer during a flood; the OpenAPI document and the API reference (`MapIdentityServerApiReference()`),
   public metadata a host maps only where it configures them; the frontend bootstrap document
   (`/config/bootstrap.json`), public metadata the same for every caller of a tier; and the interactive bundle assets,
   which resolve no tenant and serve the same public files to every caller. A test enumerates every endpoint each host
   maps and fails on one that names neither a registered surface nor the opt-out. A host that registers the
   rate-limiting library refuses to start when an endpoint names a surface that no `IRateLimitSurface` registers, such
   as a root group named for no surface that does not opt out: `RateLimitSurfaceStartupCheck` checks every endpoint once
   the host has started, as
   [ADR-1433](1433-a-bff-host-checks-every-endpoints-bff-metadata-at-start-and-again-whenever-the-endpoints-change.md)'s
   BFF check does, and the catalog throws an `InvalidOperationException` naming such a surface at its first request, the
   backstop for an endpoint added after start.
7. **The surfaces.** Each surface's descriptors, in its scope, with each window's default limit:

   | Surface                      | Endpoints                                                                                      | Scope  | `request` stage                                              | After authentication                                                                   |
   |------------------------------|------------------------------------------------------------------------------------------------|--------|--------------------------------------------------------------|----------------------------------------------------------------------------------------|
   | `openid`                     | the OpenID protocol group                                                                      | tenant | `address`, `tenant`, `daily_requests`                        | `client` (`client_authentication`), `daily_token_requests` (`token_request`)           |
   | `interactive-authentication` | every route of the interactive sign-in and consent surface                                     | tenant | `address`, `tenant`                                          | none                                                                                   |
   | `api`                        | the management API                                                                             | host   | `api_address`, 1,200 a minute                                | `api_principal` (`authenticated`, by `ManagementCallerGate`), 600 a minute             |
   | `setup`                      | the one-time setup                                                                             | host   | `setup_attempts`, 10 a minute, fixed, its `POST` routes only | none                                                                                   |
   | `bff`                        | the backend for frontend, the management console host and the Blazor and server-rendered hosts | host   | `bff_address`, 1,200 a minute                                | `bff_user` (`authenticated`, by `UseBff()`), 600 a minute                              |
   | `bff-backchannel-logout`     | the back-channel logout endpoint of the backend for frontend and the management console host   | host   | `bff_backchannel_logout`, 6,000 a minute                     | none                                                                                   |
   | `directory`                  | the global directory API                                                                       | host   | `directory_address`, 6,000 a minute                          | `directory_client` (`authenticated`, by `DirectoryAuthenticationGate`), 3,000 a minute |

   `address` and `tenant` count the `openid` and `interactive-authentication` surfaces together, so a tenant's
   per-minute limits cap its protocol and its interactive requests as one. Every host window but the setup's is one
   minute and sliding; `setup_attempts` counts a token check and a root creation together in a fixed minute, as
   [ADR-1512](1512-an-instance-is-set-up-once-through-a-one-time-setup-token-that-creates-a-root-global-administrator.md)
   limits them. The `setup` surface gives a scope only to a `POST` that the setup surface serves, so its pages, their
   assets and its status, and every route once the instance is initialized, are admitted uncounted.
8. **The OpenID groups judge once their tenant is resolved.** The protocol group's work before its endpoint runs is
   gates, in this order: the endpoint's metric tag, the `x-fapi-interaction-id` header, the request environment
   (`OpenIdEnvironmentGate`, which creates and publishes the `OpenIdContext` and answers a tenant it cannot resolve),
   admission, which sheds a request before any limit counts it, and `DefaultRateLimitGate`. The interactive group's
   gates are the request environment and `DefaultRateLimitGate`. What stays a filter is the work that wraps the endpoint
   or follows it: `OpenIdEnvironmentEndpointFilter` opens the ambient tenant scope of the context the gate published,
   `OpenIdExceptionEndpointFilter` renders an exception as a protocol error, and `TenantUsageEndpointFilter` records the
   usage meters of the admitting stages through `ITenantUsageRecorder`, each at most once, once the endpoint has run,
   unless a stage refused the request. So a refused request is answered before any endpoint work, carries its
   interaction id and its endpoint's metric tag, spends no count when admission sheds it, and is not audited as a
   protocol error.
9. **Selectors.** `RateLimitSelectors.RemoteAddress` counts an IPv6 address by its `/64`, the smallest block a host is
   usually assigned, an IPv4-mapped address as its IPv4 address, and returns null without a remote address.
   `setup_attempts` counts the setup attempts without a remote address together in one partition, so no setup attempt
   escapes the limit. The client selector counts only confidential clients, by client ID: a confidential client has
   proven its identity before the limit is judged, and a public client's `client_id` is public (the address limit covers
   its callers). The tenant and daily selectors count every request in one partition, and `daily_requests` counts only a
   request its endpoint meters. `api_principal` counts the management caller by its subject, `directory_client` the
   directory's calling client, a cell, by its client ID once `DirectoryAuthenticationGate` has validated its bearer
   access token, and `bff_user` the signed-in user by the digest of the issuer and subject of the session
   (`BffSessionMetadata`) that `UseBff()` gives the stage as its subject. A request to an endpoint the BFF's cookie
   authenticates no request to, such as the login route, has no session there, so it counts in `bff_address` alone, as
   does a request that `UseBff()`'s checks refuse. `bff_backchannel_logout` counts the back-channel logout requests by
   remote address apart from `bff_address`, with a default high enough for a provider that ends many sessions at once
   from one address. `directory_address` counts every directory request by remote address, the token route's included,
   since its client assertion is its authentication, with a default high enough for the cells behind one egress address
   or one ingress controller, and `directory_client`'s default stays far above a cell's change-feed polling and outbox
   publishing. Behind a proxy, a deployment must forward the client address for an address limit to count callers, not
   the proxy.
10. **The per-minute tenant limits are settings.** Each is an integer of at least 1 with no default, a limit (`IsLimit`)
    merged with `Min`, and not discoverable. `rate_limit_client_per_minute` applies to tenants and clients, the others
    to tenants. The authority that writes a limit is
    [ADR-1418](1418-limits-are-set-by-the-authority-above-their-scope-and-readers-learn-which-they-may-change.md)'s.
11. **Windows start at multiples of `Window`.** The multiples are counted from the first tick of `DateTimeOffset`, so a
    one-day window starts at midnight UTC. A sliding window keeps its counter for two windows and estimates
    `previous × (1 − elapsed / W) + current`, reading the previous counter with that weight; a rejected request is still
    counted, so a client that keeps retrying stays limited. A fixed window counts exactly, expires when it ends, and
    alone may carry an overage, which compares the exact count with the limit and with the limit plus the allowance.
12. **The counters.** `ICounterService`, which the composition root registers (`AddIdentityCoordination`), counts every
    limit:
    - A stage's increments go to one `IncrementBatchAsync`, which applies them in order atomically and stops after the
      first count over its limit; a stage with more than `CoordinationLimits.MaxBatchIncrements` (16) increments makes
      one call per 16.
    - A `CounterIncrement` has a key, an amount of 1, a limit and a `TimeToLive`, which the store applies when the
      increment creates the counter.
    - A fixed window increments its counter against the limit plus the overage, and the counter lasts until the window
      ends.
    - A sliding window first reads the previous window's counter with `ReadAsync`, then increments its own counter
      against `floor(limit − previous × (1 − elapsed / W))`, at least 0, and the counter lasts one window past its own,
      so the next window can read it. The read and the batch are two steps, so racing requests can overshoot a limit
      slightly, which a capacity guard tolerates.
    - The limiter judges each count admitted, overage or rejected.
13. **Each scope has a keyspace.** `TenantKeyspaces.ForTenant` builds a tenant's keyspace from `Coordination:Host` and
    the tenant, and the host scope's keyspace is the one `Coordination:Host` names followed by the segment
    `rate-limits`. `CoordinationKeys.Create` builds a key from a purpose and the base64url SHA-256 of its
    length-prefixed UTF-8 components, so no client ID, address, subject or session appears in the store.
14. **The response.** `DefaultRateLimitGate`, and a stage a package judges, answer a refusal `429 Too Many Requests`
    ([RFC 6585 §4](https://www.rfc-editor.org/rfc/rfc6585#section-4)) with `Retry-After` in whole seconds (rounded up,
    at least 1) until the estimate would admit another request or the fixed window ends, and `Cache-Control: no-store`,
    whatever the surface. The surface writes only the body: the `openid` surface the protocol error
    `temporarily_unavailable`, which the internal `RateLimitErrors` builds; the `api`, `setup` and `directory` surfaces
    a problem document whose `retryAfterSeconds` member repeats `Retry-After` (`RetryAfterProblem`,
    [ADR-1483](1483-every-management-error-is-a-problem-document-that-its-route-declares.md)); the
    `bff-backchannel-logout` surface none of its own, since no browser calls the endpoint; and the
    `interactive-authentication` and `bff` surfaces a page under the surface's content security policy
    ([ADR-1256](1256-every-page-the-server-writes-has-a-strict-content-security-policy-and-is-framed-only-by-design.md))
    for a navigation request, one whose `Sec-Fetch-Mode` is `navigate`, and none of their own otherwise, a request
    without `Sec-Fetch-Mode` included, since every browser that shows a page sends it; `IsNavigation()` in
    `NCode.Identity.AspNetCore` reads the header for both. The `bff` surface's page is a static page that names the
    wait, under a policy that allows nothing, and the BFF's security headers (`UseBffSecurityHeaders()`) add each header
    it does not set. The `interactive-authentication` surface's page is a standalone page in the tenant's branding and
    the request's locale, without the single-page bundle, which would draw the refused route's own page over it. A
    refusal whose surface writes no body gets the gate's: a `Too Many Requests` problem document whose
    `retryAfterSeconds` member repeats `Retry-After`, so every refusal the gate answers has a body. The refusal is
    logged as `RateLimitExceeded(surface, partition, limit, window)`, with the tenant's identifier where the scope has a
    tenant, never with an address, a client ID, a subject or a session, and the request is never handled.
15. **An unreachable counter store fails open, at a bounded cost.** Unlike a single-use check, which fails closed, the
    capacity guard admits a request whose counter cannot be read, so an outage of the coordination store is not an
    authentication outage. Failing open is kept cheap, or the outage would cost every request the store client's own
    timeout once per stage:
    - The reads and the batch of a stage are bounded together to 100 ms; a stage unanswered by then is abandoned and the
      request admitted.
    - A failed or late call opens a breaker: for 10 seconds the limiter admits every request uncounted without calling
      the store, then tries again. A further failure keeps it open another 10 seconds; only an answer to a call made
      after it opened closes it, so a slow earlier call cannot undo a newer failure. The breaker is timed on the
      monotonic clock, so a wall-clock step cannot hold it open.
    - The failure that opens the breaker logs one warning (`RateLimitStoreUnavailable`, naming the stage) and the
      closing answer one information message.
    - A request admitted without the store counts as `store_unavailable`, and the tenant scope still adds its usage
      meters.
    - The coordination store is a readiness dependency
      ([ADR-1554](1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md)):
      the password and client-authentication attempt limiters count on the same coordination counters and fail closed
      without it. The setup's limit fails open too, because the setup token it guards is at least 32 characters or 256
      random bits
      ([ADR-1512](1512-an-instance-is-set-up-once-through-a-one-time-setup-token-that-creates-a-root-global-administrator.md)).
16. **Usage stays the tenant's.** A request is usage only when a descriptor with a usage meter admits it, and only the
    tenant scope reads usage meters: the `openid` surface's `daily_requests` and `daily_token_requests` carry them, and
    no other descriptor does, so the `interactive-authentication` surface and every surface without a tenant record no
    usage.
17. **A catalog validates the descriptors.** The internal `IRateLimitDescriptorCatalog`, built on first use, throws an
    `InvalidOperationException` naming a misregistered descriptor: a blank or duplicate name, no surface, a blank stage,
    a window that is not positive, a default limit below 1, or a missing selector. The OpenID package validates its
    tenant limits the same way: a key that names no registered `int` setting, a sliding window with an overage, an
    overage meter without an overage setting, or a usage meter longer than `OpenIdMaxLengths.UsageMeter`. Descriptors
    order by `Order`, then by ordinal `Name`.
18. **NCode.Coordination measures the store, and the limiter counts every judgement.** NCode.Coordination records the
    batch as the operation `counter.increment-batch`. The request rate limiter counts each judged limit of every scope
    in `ncode.identity.rate_limiting.requests`, on `NCode.Identity.RateLimiting`'s meter
    (`RateLimitingMetrics.MeterName`), by partition and result (`admitted`, `rejected`, `overage`, `store_unavailable`),
    with the bounded attributes the scope adds through `RateLimitScope.GetMeasurementTags()`: the tenant's environment
    type in the tenant scope, none in the host scope. A judgement of a descriptor the scope sets no limit for is not
    counted.

## Options considered

- **ASP.NET Core's built-in limiters and its rate-limiting middleware.** Rejected: their state is per process, so a
  deployment's limit grows with its replica count, and their partition key is computed before the endpoint knows its
  tenant.
- **A limiter of each surface's own.** Rejected: each would repeat the counting, the windows, the breaker and the
  refusal, and one in process, such as a fixed window per address, admits N times its limit on N replicas.
- **An endpoint filter as the seam.** Rejected: a filter runs only for a minimal API route handler and only after
  binding, so it limits no route YARP forwards, no Blazor component and no static asset, and the interactive form posts
  would be read before they are refused.
- **The OpenID groups keep judging in a filter.** Rejected: the interactive group binds its forms before any filter, and
  the family would keep two ways to judge one stage.
- **An MVC application model convention that adds the `bff` surface and the gate to the actions the BFF's attributes
  mark.** Rejected: it covers controllers alone, not a hub class, a Razor Page or an attribute on a route handler, and
  it states a second time what the attribute already says; endpoint metadata reaches every kind of endpoint.
- **The `bff` surface judged at the endpoint's gate alone.** Rejected: the BFF's checks and authorization answer before
  the endpoint, so a flood of requests they refuse would never count, and each forged session cookie would cost a
  session-store read before the address limit is judged.
- **`UseBff()` judges every surface.** Rejected: another surface's package decides where its request stage runs, such as
  after its tenant is resolved or after admission.
- **Rate limiting each group opts into.** Rejected: a new group would be unlimited by omission; an opt-out is explicit
  and a test finds the endpoint that has neither.
- **A tenant's settings for the surfaces without a tenant**, such as the control-plane tenant's. Rejected: the backend
  for frontend and the directory have no tenant, the setup runs before any tenant exists, and a host operator, not a
  tenant administrator, sizes a host.
- **The address selector in the OpenID package.** Rejected: every host surface counts by address.
- **The client limit applied per address.** Rejected: clients behind one address (a NAT gateway or a backend) would be
  throttled as one; the address limit is a setting of its own.
- **A token bucket or GCRA algorithm.** Rejected: it needs a script per algorithm and an exact in-process twin; the
  two-window estimate suffices for capacity and needs only the counter primitive.
- **Counting only admitted requests.** Rejected: a client that retries without backing off would be readmitted at every
  window start.
- **Closed partitions or surfaces, a pipeline of single increments, or increment-then-compensate.** Rejected: a closed
  set cannot gain a limit or a surface from a package (ADR-1150); a pipeline cannot stop at the first refusal, so an
  address refusal would still spend the tenant's allowance; compensation leaves an over-count that refuses other callers
  until it runs.
- **An `enum` of window kinds.** Rejected: a window is data, a length and whether it slides.
- **Chosen:** registered descriptors of open surfaces, judged by stage in batches of atomic increments to the shared
  coordination counters, by one gate on every endpoint that doesn't opt out.

## Consequences

- A stage costs one batch per 16 limits plus the reads of its sliding limits, which are separate calls from the batch,
  started together, so on a networked provider a stage costs one round trip for the reads and one per batch; a package
  adds a limit by registering a descriptor, and a `request` limit adds an increment to the batch, not a round trip.
- A request to an endpoint the BFF guards costs two stages, the address's and the user's, because the session that names
  the user is read only once the address is admitted.
- A package adds a surface by registering an `IRateLimitSurface` and its descriptors; a new endpoint group is limited by
  its surface with no rate-limiting code of its own, and fails the enumeration test or its first request until its
  surface is registered or it opts out.
- A package's stage judged inside an endpoint of the OpenID endpoint group is billed by `TenantUsageEndpointFilter`; one
  judged elsewhere records its own usage through `ITenantUsageRecorder`.
- An operator tunes a host surface's limits in `RateLimiting:Limits` without a tenant setting, and a tenant
  administrator never sees them.
- A deployment of several replicas sets `Coordination:Provider` to a networked provider for its limits to hold across
  them; with the in-process provider each replica enforces the limit alone.
- A host that maps endpoints resolves the limiter, so it calls `AddIdentityCoordination`.
- A brief outage of the coordination store lets traffic through unlimited for at least the breaker's 10 seconds, and
  costs at most one 100 ms wait per replica per 10 seconds. Brute-force protection for credentials is a separate
  control.
- A misregistered descriptor or an unregistered surface fails the first request that builds the catalog, not the host's
  start.

## References

- [RFC 6585 §4](https://www.rfc-editor.org/rfc/rfc6585#section-4) — `429 Too Many Requests`
- [ADR-1010](1010-settings-merge-as-ceilings-and-floors-unset-lists-restrict-nothing-and-a-secure-baseline-supplies-defaults.md):
  Settings merge as ceilings and floors, unset lists restrict nothing, and a secure baseline supplies defaults — an
  unset limit is unlimited
- [ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md) — vocabularies are open
- [ADR-1500](1500-every-package-names-one-capability-under-the-ncode-identity-prefix-as-an-abstractions-and-implementation-pair.md)
  — the package pair
- [ADR-1520](1520-a-caller-is-authenticated-before-its-request-body-is-read.md) — `IEndpointGate`
- [ADR-1523](1523-a-replica-sheds-a-tenants-protocol-requests-once-its-in-flight-requests-fill-the-tenants-share-of-its-capacity.md)
  — admission before the rate limit
- [ADR-1554](1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md):
  The hosts compose NCode.Coordination through one package that binds the configured provider and requires each need's
  guarantees — the counters and the store's readiness
- [ADR-1198](1198-a-daily-quota-counts-a-utc-day-and-a-tier-may-admit-a-bounded-billed-overage.md) — daily quotas and
  the bounded overage
- [ADR-1199](1199-tenant-usage-is-a-daily-ledger-that-replicas-add-to-once-and-prune-in-batches.md) — the usage ledger
- [ADR-1145](1145-a-client-authenticates-only-with-its-registered-method-which-a-registered-descriptor-names.md) —
  registered descriptors and their catalog
- [ADR-1237](1237-failed-password-attempts-are-limited-per-account-and-a-refusal-costs-what-a-wrong-password-costs.md) —
  `ResetAsync` and the password limiter
- [ADR-1418](1418-limits-are-set-by-the-authority-above-their-scope-and-readers-learn-which-they-may-change.md) — who
  writes a limit
- Code: `NCode.Identity.RateLimiting.RateLimitDescriptor`, `IRateLimitSurface`, `IRequestRateLimiter`,
  `DefaultRateLimitGate`, `IRateLimitGate`, `IHostRateLimitScopeProvider`,
  `NCode.Identity.RateLimiting.Options.RateLimitingOptions`, `NCode.Identity.AspNetCore.IRateLimitingMetadata`,
  `NCode.Identity.AspNetCore.RateLimitingMetadata`, `NCode.Identity.Bff.Antiforgery.BffMiddleware`,
  `NCode.Identity.Registration.AspNetCore.IRootEndpointGroupConvention`,
  `NCode.Identity.OpenId.Authentication.RateLimiting.TenantUsageEndpointFilter`,
  `NCode.Identity.OpenId.Authentication.Coordination.TenantKeyspaces`, `CoordinationKeys`,
  `NCode.Coordination.ICounterService`
