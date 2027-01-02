# NCode.Identity.OpenId.Authentication.Interactive

The opt-in interactive sign-in, consent and account surface of NCode.Identity's OpenID Connect provider, served from the
`apps/auth` single-page bundle beneath each tenant's route: the sign-in and consent pages the authorization endpoint
challenges into, a cookie scheme, antiforgery, and the end user's self-service pages, in the locales the host registers,
English first.

## Registration

`builder.AddInteractiveAuthentication(configuration, hostEnvironment)` extends the
`IServiceBuilder<OpenIdAuthenticationLibrary>` that `AddOpenIdAuthenticationLibrary(…)` returns. It binds
`InteractiveAuthenticationOptions` strictly from the `InteractiveAuthentication` section, registers the cookie scheme
and the surface's endpoint groups, which `MapEndpointGroups()` maps, and adds no middleware.
`AddInteractiveLocale(locale)` adds or rewords a UI locale.

The surface also signs users in through a tenant's redirect connections. The login page offers a client's allowed
connections as redirect buttons, a button posts to `/account/connections/{name}/start`, and the provider returns the
browser to `/account/connections/{name}/callback`. The `InteractiveAuthentication:RedirectSignInLifetime` option sets
the lifetime of the sign-in's transaction and of the cookie that binds it to the browser, between 1 and 30 minutes and
15 by default.

The host supplies the `IInteractiveCredentialVerifier` that checks credentials, such as the local-account one
`AddLocalAccountInteractiveAuthentication(…)` registers, and orders `UseAntiforgery()` after `UseAuthentication()` and
`UseAuthorization()`.

## Rate limits

Every route of the surface but the bundle's files is rate limited by the `interactive-authentication` surface it
registers, in the scope of the tenant the request resolves: the tenant's `rate_limit_address_per_minute` and
`rate_limit_tenant_per_minute` settings cap the surface's requests and the protocol endpoints' together, in the same
counters. A refused request is answered `429 Too Many Requests` with `Retry-After` and `Cache-Control: no-store`, and
before its form is read. A refused page navigation, one whose `Sec-Fetch-Mode` is `navigate`, gets a page a browser
shows, under the surface's content security policy, in the locale the request selects; any other refused request gets a
problem document whose `retryAfterSeconds` member repeats `Retry-After`.

## Related Packages

- `NCode.Identity.OpenId.Authentication.Interactive.Abstractions` holds the contracts this package implements and the
  seams the host fills.
- `NCode.Identity.OpenId.Accounts.Authentication` verifies credentials against local accounts.
- `NCode.Identity.OpenId.Connections.OpenIdConnect` registers the `oidc` connection strategy, which signs users in
  through an upstream OpenID provider.

## Documentation

- [NCode.Identity](https://github.com/NCodeGroup/Identity#readme), the family's overview: what it is, its packages and
  how they compose.
- [ADR-1062](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1062-the-op-serves-an-opt-in-interactive-sign-in-and-consent-surface-with-a-pluggable-credential-verifier.md):
  the OP serves an opt-in interactive sign-in and consent surface with a pluggable credential verifier.
- [ADR-1533](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1533-an-end-user-verifies-an-email-address-resets-a-password-and-signs-in-with-a-second-factor-through-one-time-email-codes.md):
  an end user verifies an email address, resets a password and signs in with a second factor through one-time email
  codes.
- [ADR-1566](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1566-a-second-factor-is-a-registered-kind-that-a-sign-in-asks-for-through-one-seam.md):
  a second factor is a registered kind that a sign-in asks for through one seam, and the security page enrolls, lists
  and removes them.
- [ADR-1402](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1402-the-interactive-surface-renders-in-the-locale-the-request-prefers-among-the-registered-ui-locales.md):
  the interactive surface renders in the locale the request prefers.
- [ADR-1246](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1246-rate-limits-are-registered-descriptors-counted-in-shared-coordination-counters.md):
  rate limits are registered descriptors counted in shared coordination counters.
- [Email codes](https://identity.ncode.io/concepts/email-codes/) and
  [Second factors](https://identity.ncode.io/concepts/second-factors/)
- NCode.Identity is pre-release: its API, settings and stored formats change without a deprecation cycle
  ([ADR-1025](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
