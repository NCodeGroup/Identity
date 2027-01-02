# NCode.Identity.OpenId.Connections.OpenIdConnect

The opt-in oidc connection strategy of NCode.Identity's OpenID Connect provider: a tenant's connection that trusts one
upstream OpenID provider, signs users in through it with the authorization code flow and PKCE, and judges the tokens it
issued.

## Registration

`builder.AddOpenIdConnectConnections()` registers the `oidc` strategy, so a tenant can create connections of that
strategy.

## Connection options

An `oidc` connection's options are a closed object:

- `issuer`: the upstream provider's issuer, an absolute `https` URL with no query or fragment.
- `client_id`: the client identifier the provider registered for the tenant.
- `client_authentication_method`: `client_secret_basic`, `client_secret_post` or `private_key_jwt`.
- `scopes`: the scopes to request, as an array of scope tokens. `openid` is always sent; the default is
  `["openid", "profile", "email"]`.
- `claim_mapping`: how the provider's claims map to the tenant's.
- `presented_tokens`: which tokens the provider issued that the tenant accepts.

## Redirect address

Register `{issuer}/account/connections/{name}/callback` at the provider as the client's redirect address, where
`{issuer}` is the tenant's issuer and `{name}` is the connection's name.

## Related Packages

- `NCode.Identity.OpenId.Authentication.Interactive` sends the browser to the provider and completes the sign-in on the
  connection's callback.
- `NCode.Identity.OpenId.Client` is the protocol client that reaches the provider.

## Documentation

- [NCode.Identity](https://github.com/NCodeGroup/Identity#readme), the family's overview: what it is, its packages and
  how they compose.
- [ADR-1562](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1562-a-redirect-connection-signs-a-user-in-through-a-single-use-transaction-bound-to-the-browser.md):
  a redirect connection signs a user in through a single-use transaction bound to the browser.
- [ADR-1563](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1563-a-connection-owns-its-upstream-credentials-as-secrets-and-fetches-provider-documents-on-use.md):
  a connection owns its upstream credentials as secrets and fetches provider documents on use.
- [ADR-1564](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1564-a-connection-maps-only-listed-claims-and-vouches-for-emails-only-in-its-trusted-domains.md):
  a connection maps only listed claims and vouches for emails only in its trusted domains.
- [ADR-1565](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1565-an-upstream-token-selects-its-connection-by-issuer-and-counts-only-for-opted-in-uses.md):
  an upstream token selects its connection by issuer and counts only for opted-in uses.
- NCode.Identity is pre-release: its API, settings and stored formats change without a deprecation cycle
  ([ADR-1025](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
