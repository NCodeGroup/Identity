# NCode.Identity.RateLimiting.Abstractions

The contracts of NCode.Identity's rate limiting, for any endpoint group: the `RateLimitDescriptor` a package registers
for each limit, the `IRateLimitSurface` a package registers for each surface it names, the `RateLimitContext` and
`RateLimitScope` of a request, the `RateLimitStages`, the `RateLimitDecision` and `IRequestRateLimiter`, the
remote-address selector `RateLimitSelectors.RemoteAddress`, the `IRateLimitGate` and the `WithRateLimiting(surface)`
extension that adds it to an endpoint or a group, the `IHostRateLimitScopeProvider` of the surfaces that serve no
tenant, the `HostRateLimitSurface` a package registers for each surface it gives that host scope, and the
`RateLimitingLibrary` marker.

## Registration

The package holds contracts only and registers nothing: `AddRateLimitingServices()` from `NCode.Identity.RateLimiting`
registers the limiter, the rate-limit gate and the host scope. A package adds a surface by registering an
`IRateLimitSurface`, which gives the `RateLimitScope` of each request the gate judges and the body of the answer to a
request it refuses, adds a limit by contributing a `RateLimitDescriptor` through
`ICollectionDataSource<RateLimitDescriptor>`, and judges another stage of an endpoint's surface, such as `authenticated`
once it knows the request's caller, by calling `IRateLimitGate.JudgeAsync(httpContext, stage, subject, …)`, which counts
in the surface's scope and returns the refusal to answer with. A stage outside any endpoint's surface is judged by
calling `IRequestRateLimiter.AcquireAsync` with the `RateLimitScope` that gives the request's keyspace and limits, such
as the host scope `IHostRateLimitScopeProvider.GetScope(surface)` gives. A group that must be judged before one of its
own gates calls `WithRateLimiting(surface)` before adding that gate:

```csharp
group.WithRateLimiting("reports").AddEndpointGate<RouteGroupBuilder, ReportCallerGate>();
```

A package that gives the host scope a surface registers a `HostRateLimitSurface` of its name beside the surface's
`IRateLimitSurface`. The host stops at start when a `HostRateLimitSurface` names no registered `IRateLimitSurface`, and
when a surface asks `IHostRateLimitScopeProvider.GetScope(surface)` for a surface no `HostRateLimitSurface` names.

## Related Packages

- `NCode.Identity.RateLimiting` is the implementation.
- `NCode.Coordination.Abstractions` holds the keyspace a scope counts in.

## Documentation

- [NCode.Identity](https://github.com/NCodeGroup/Identity#readme), the family's overview: what it is, its packages and
  how they compose.
- [ADR-1246](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1246-rate-limits-are-registered-descriptors-counted-in-shared-coordination-counters.md):
  rate limits are registered descriptors counted in shared coordination counters.
- NCode.Identity is pre-release: its API, settings and stored formats change without a deprecation cycle
  ([ADR-1025](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
