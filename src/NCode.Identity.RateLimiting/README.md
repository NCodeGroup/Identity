# NCode.Identity.RateLimiting

Rate limiting for NCode.Identity's endpoint groups. The request rate limiter judges the rate-limit descriptors that
packages register for a surface and a stage in batches of atomic increments to the shared
[NCode.Coordination](https://github.com/NCodeGroup/Coordination#readme) counters, in the keyspace the request's scope
gives, so a limit holds across every replica that shares the coordination store. A sliding window estimates the last
window's count from two fixed windows, and a fixed window counts exactly and may admit a bounded overage. When the
counter store does not answer within 100 ms the limiter admits the request uncounted and stops calling the store for 10
seconds. Each judgement is counted in `ncode.identity.rate_limiting.requests`, on the meter
`RateLimitingMetrics.MeterName`, by its rate limit and result.

The rate-limit gate judges the `request` stage of an endpoint's surface before the endpoint binds its parameters, for a
minimal API, a route YARP forwards or a Blazor component alike, and answers a refused request `429 Too Many Requests`
with `Retry-After` in whole seconds and `Cache-Control: no-store`, and the body the surface writes or, when it writes
none, a problem document whose `retryAfterSeconds` member repeats `Retry-After`. It judges any other stage of the
surface, such as `authenticated`, when a package asks it to with `JudgeAsync`, and each stage of a surface once for a
request. Every root endpoint group that `MapEndpointGroups()` maps is limited by the surface its name names, after the
group's own gates; a group that must be judged before one of its own gates, and an endpoint or a group outside that
tree, is limited by a surface with `WithRateLimiting(surface)` from `NCode.Identity.RateLimiting.Abstractions`, and opts
out with `WithoutRateLimiting()` from `NCode.Identity.AspNetCore`:

```csharp
app.MapGroup("/reports").WithRateLimiting("reports");
app.MapGet("/status", () => "ok").WithoutRateLimiting();
```

A surface that serves no tenant counts in the host scope that `IHostRateLimitScopeProvider` gives: in the keyspace
`Coordination:Host` names followed by `rate-limits`, with the limit `RateLimiting:Limits:<descriptor name>` sets, or
else the descriptor's default limit. A limit there is at least 1 and names a registered descriptor, or the host stops at
start:

```json
{
  "RateLimiting": {
    "Limits": {
      "api_address": 2400
    }
  }
}
```

## Registration

`builder.Services.AddRateLimitingServices()` registers the request rate limiter, the catalogs of the registered
descriptors and surfaces, the rate-limit gate as the `IRateLimitGate` that `WithRateLimiting(surface)` adds, the
convention that limits every root endpoint group, the check that stops the host at start when an endpoint or a
`HostRateLimitSurface` names a surface no package registers, and the host scope with its `RateLimitingOptions`,
validated at start, and returns the `IServiceBuilder<RateLimitingLibrary>` that a package whose rate limits the limiter
judges takes as the proof that the limiter is registered, as
`AddOpenIdAuthenticationLibrary(joseBuilder, rateLimitingBuilder)` from `NCode.Identity.OpenId.Authentication` does.
`builder.Services.AddRateLimitingServices(builder.Configuration)` registers the same and binds `RateLimitingOptions`
strictly from the top-level `RateLimiting` section, so a key that maps to no option stops the host as it starts. The
limiter counts through the `ICounterService` that the host's `AddIdentityCoordination()` registers.
`builder.Services.AddIdentityServer()` from `NCode.Identity.Server` makes this call for you.

## Related Packages

- `NCode.Identity.RateLimiting.Abstractions` holds the contracts.
- `NCode.Identity.Coordination` composes the counter store the limiter counts in.

## Documentation

- [NCode.Identity](https://github.com/NCodeGroup/Identity#readme), the family's overview: what it is, its packages and
  how they compose.
- [ADR-1246](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1246-rate-limits-are-registered-descriptors-counted-in-shared-coordination-counters.md):
  rate limits are registered descriptors counted in shared coordination counters.
- NCode.Identity is pre-release: its API, settings and stored formats change without a deprecation cycle
  ([ADR-1025](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
