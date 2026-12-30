# NCode.Identity.OpenId.Management

The management API of NCode.Identity's OpenID Connect provider: the endpoints that manage the platform, teams, tenants
and their promotion, connections, clients and machine clients, resource servers and client grants, principals and their
roles, grants and sessions, audit records and audit streams, the dispatch jobs a cell parked, the caller's own
assignments, and the capabilities the deployment offers. Each route authorizes the caller at the resource node it names
before it reads.

## Registration

`builder.AddOpenIdManagementLibrary(rateLimitingBuilder)` extends the `IServiceBuilder<OpenIdCoreLibrary>` that
`AddOpenIdCoreLibrary(…)` returns and takes the `IServiceBuilder<RateLimitingLibrary>` that `AddRateLimitingServices()`
returns, registers the management endpoints, which `MapEndpointGroups()` maps, and their `api` rate-limit surface, and
returns `IServiceBuilder<OpenIdManagementLibrary>`, which `AddInstanceSetup(…)` and `AddLocalAccountManagement(…)`
extend. `services.AddIdentityServer()` from `NCode.Identity.Server` makes this call for you.

## Rate Limits

Every management route is limited in the host scope of `NCode.Identity.RateLimiting`, counted in the shared coordination
counters: `api_address`, 1,200 requests a minute from one remote address, judged before the caller is authenticated, so
a refused request spends no authentication or store work, and `api_principal`, 600 requests a minute of one
authenticated caller, judged once its access token is validated. A request over either is answered
`429 Too Many Requests` with `Retry-After` and `Cache-Control: no-store`, as a problem document whose
`retryAfterSeconds` member repeats `Retry-After`. `RateLimiting:Limits:api_address` and
`RateLimiting:Limits:api_principal` set other limits.

## Related Packages

- `NCode.Identity.OpenId.Management.Abstractions` holds the wire contracts of the API.
- `NCode.Identity.OpenId.Accounts.Management` adds the local-account endpoints.

## Documentation

- [NCode.Identity](https://github.com/NCodeGroup/Identity#readme), the family's overview: what it is, its packages and
  how they compose.
- [ADR-1424](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1424-a-management-route-authorizes-at-the-node-it-names-before-it-reads-through-replaceable-validators.md):
  a management route authorizes at the node it names before it reads.
- [ADR-1246](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1246-rate-limits-are-registered-descriptors-counted-in-shared-coordination-counters.md):
  rate limits are registered descriptors counted in shared coordination counters.
- [ADR-1044](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1044-the-management-api-authenticates-its-own-access-tokens-and-a-configured-client-bootstraps-the-first-globaladmin.md):
  the management API authenticates its own access tokens.
- [ADR-1014](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1014-management-resources-carry-opaque-server-identifiers-and-list-one-keyset-page-at-a-time.md):
  management resources carry opaque server identifiers and list one keyset page at a time.
- NCode.Identity is pre-release: its API, settings and stored formats change without a deprecation cycle
  ([ADR-1025](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
