# NCode.Identity.OpenId.GlobalDirectory.Server

The global directory server of NCode.Identity: the store that reserves tenant and team identifiers platform-wide, places
tenants in cells and publishes team and platform documents, with the `directory/v1` API that serves it to the cells. The
directory issues and validates its own bearer tokens.

## Registration

`builder.AddOpenIdDirectoryServer(configuration, rateLimiting)` extends the `IServiceBuilder<OpenIdClientLibrary>` that
`AddOpenIdClientLibrary()` returns and takes the `IServiceBuilder<RateLimitingLibrary>` that `AddRateLimitingServices()`
from `NCode.Identity.RateLimiting` returns, the proof that the request rate limiter is registered. It registers the
store as the tenant, team, cell, platform and replicated-document directories, runs a hosted service that deletes the
expired tenant move offers every hour, registers the `directory` rate-limit surface and its limits, and binds
`DirectoryServerOptions` strictly from the `DirectoryServer` section, which names the issuer, the control-plane cell and
that cell's root tenant and is validated when the host starts. `endpoints.MapDirectory()` maps the API.

```csharp
var rateLimiting = builder.Services.AddRateLimitingServices();
builder.Services.AddStrictOptions<RateLimitingOptions>(
    builder.Configuration.GetSection(RateLimitingOptions.SectionName)
);
builder
    .Services.AddSecretsLibrary()
    .AddJoseLibrary()
    .AddJwtLibrary()
    .AddOpenIdClientLibrary()
    .AddOpenIdDirectoryServer(builder.Configuration, rateLimiting);
```

The host registers the `IDbContextFactory<DirectoryDbContext>`, the JWT library, NCode.Jose's `IReplayCache` over
coordination records, an `IPublicJwksReader` and the coordination counters the rate limits count in
(`AddIdentityCoordination`), binds the `RateLimiting` section that sets the limits, and lists its host names in
`AllowedHosts`.

## Rate Limits

Every route of the directory API, the token route included, is limited in the host scope of
`NCode.Identity.RateLimiting`, counted in the shared coordination counters: `directory_address`, 6,000 requests a minute
from one remote address, judged before the token route reads its client assertion and before a bearer token is
validated, and `directory_client`, 3,000 requests a minute of one authenticated cell, judged once its access token is
validated. A request over either is answered `429 Too Many Requests` with `Retry-After` and `Cache-Control: no-store`,
as a problem document whose `retryAfterSeconds` member repeats `Retry-After`. A request without a remote address is not
counted by `directory_address`, and a coordination store that does not answer admits every request uncounted, as every
rate limit does. `RateLimiting:Limits:directory_address` and `RateLimiting:Limits:directory_client` set other limits.

## Related Packages

- `NCode.Identity.OpenId.GlobalDirectory.Abstractions` holds the directory ports this package implements.
- `NCode.Identity.OpenId.GlobalDirectory` is the cells' remote adapter of this API.

## Documentation

- [NCode.Identity](https://github.com/NCodeGroup/Identity#readme), the family's overview: what it is, its packages and
  how they compose.
- [ADR-1411](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1411-a-platform-is-a-global-directory-over-independent-cells-and-a-cells-tenants-share-one-database.md):
  a platform is a global directory over independent cells, and a cell's tenants share one database.
- [ADR-1536](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1536-a-platforms-global-plane-is-a-standalone-directory-and-a-dedicated-control-plane-cell-and-every-other-cell-runs-and-is-managed-on-its-own.md):
  a platform's global plane is a standalone directory and a dedicated control-plane cell.
- NCode.Identity is pre-release: its API, settings and stored formats change without a deprecation cycle
  ([ADR-1025](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
