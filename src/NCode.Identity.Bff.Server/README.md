# NCode.Identity.Bff.Server

The turnkey composition root of NCode.Identity's backend for frontend: one call that composes events, secrets, JOSE,
JWT, the OpenID protocol client, the rate limiter and the BFF, configured from the host's configuration, and loads the
key rings the configuration names when the host starts.

## Registration

`services.AddIdentityBff(configuration)` composes the BFF from the `Bff` section, its rate limits from the
`RateLimiting` section, such as `RateLimiting:Limits:bff_address`, its key rings from the `KeyRings` section, and the
local development relaxations from the `LocalDevelopment` section, and returns `IIdentityBffBuilder`. The host's
`AllowedHosts` must list the deployment's host names, unless `LocalDevelopment:Enabled` is true. The host still provides
what is unsafe to default: the key rings its configuration names, NCode.Coordination through
`AddIdentityCoordination(configuration, cluster)`, whose records and sets hold the sessions, whose leases fence the
refresh of their tokens and whose counters count the rate limits, with a networked provider when it runs several
replicas.

```csharp
builder.Services.AddIdentityBff(builder.Configuration);
```

## Related Packages

- `NCode.Identity.Bff` is the BFF library it composes.
- `NCode.Identity.ManagementConsole` composes the management console's BFF on it.

## Documentation

- [NCode.Identity](https://github.com/NCodeGroup/Identity#readme), the family's overview: what it is, its packages and
  how they compose.
- [Backend for frontend](https://github.com/NCodeGroup/Identity/blob/main/docs/backend-for-frontend.md)
- [ADR-1290](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1290-the-bff-keeps-each-session-as-an-encrypted-server-side-record-under-a-cookie-handle.md):
  the BFF keeps each session as an encrypted server-side record under a cookie handle.
- [ADR-1439](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1439-a-bff-loads-its-configured-key-rings-at-start-and-refuses-frontends-naming-an-unknown-ring.md):
  a BFF loads its configured key rings at start and refuses frontends naming an unknown ring.
- NCode.Identity is pre-release: its API, settings and stored formats change without a deprecation cycle
  ([ADR-1025](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
