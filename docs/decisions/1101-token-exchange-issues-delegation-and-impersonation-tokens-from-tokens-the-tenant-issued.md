# 1101. Token exchange issues delegation and impersonation tokens from tokens the tenant issued

- **Status:** Accepted
- **Date:** 2026-10-14
- **Deciders:** NCode Group

## Context

[OAuth 2.0 Token Exchange (RFC 8693)](https://datatracker.ietf.org/doc/html/rfc8693) lets a client present a
`subject_token` and, for delegation, an `actor_token` to the token endpoint and receive a token minted for a different
audience or scope. It underpins service-to-service API chaining and the difference between impersonation and delegation:
an impersonation token says "Alice", while a delegation token says "the calendar app, acting for Alice" by carrying an
`act` claim, so a resource server can audit and constrain what the actor does on the subject's behalf.

The token endpoint dispatches to any registered `ITokenGrantHandler` whose `GrantTypes` includes the request's
`grant_type`, the RFC 6749 section 4.5 extension-grant seam, so the grant needs no endpoint change. Subject resolution,
token minting, scope and audience resolution and proof of possession already exist, because the authorization-code,
refresh-token, CIBA, device-code, client-credentials and password grants are built on them.

The open question is the trust boundary of the presented tokens. Mature implementations restrict `subject_token` to
tokens the authorization server itself issued. Accepting tokens minted by external or enterprise identity providers is a
separate, much larger capability: identity brokering, with per-tenant trusted-issuer configuration, discovery and
caching of keys, and for SAML an XML assertion stack.

## Decision

**`DefaultTokenExchangeGrantHandler` serves `urn:ietf:params:oauth:grant-type:token-exchange` for both impersonation and
delegation, and judges a token of the tenant's own issuer by the issued-token policy alone, validated through
`ISubjectTokenValidator`.**

- **Extension-grant seam.** The handler advertises `GrantTypes = { token-exchange }` and the token endpoint routes to it
  with no endpoint change. The grant is not in the default `grant_types_supported`: like `client_credentials` and
  `password` it is a powerful grant an operator opts into, which is the secure baseline of
  [ADR-1010](1010-settings-merge-as-ceilings-and-floors-unset-lists-restrict-nothing-and-a-secure-baseline-supplies-defaults.md).
- **Tokens the tenant issued, and the validator seam.** `ISubjectTokenValidator`, whose default is
  `DefaultSubjectTokenValidator`, judges a `subject_token` of the tenant's issuer through `IIssuedTokenValidator` by the
  issued-token policy alone and resolves it to a `ClaimsPrincipal`. It accepts a token of type `access_token` under the
  access-token policy, of type `id_token` under the ID-token policy, and of type `jwt` only when it validates as one of
  those two. Any other type is `invalid_request`. A `subject_token` of another issuer goes to
  `IPresentedTokenValidator`, which trusts it only through a connection that opts in, as
  [ADR-1565](1565-an-upstream-token-selects-its-connection-by-issuer-and-counts-only-for-opted-in-uses.md) decides.
- **The actor is the tenant's own.** An `actor_token` is always a token of the tenant, judged through
  `ISubjectTokenValidator.ValidateActorAsync` by the issued-token policy alone, and never reaches the presented-token
  validator.
- **A token issued from a presented token.** A token issued from a presented token carries
  `urn:ncode:identity:presented` and gets no refresh token. An exchange of such a token issues one that keeps the claim,
  gets no refresh token and expires no later than it.
- **Requester entitlement.** The requester must be a confidential client, and the presented token must be issued to it
  (`client_id`) or name it in `aud`, so a client cannot exchange a token never meant for it.
- **Impersonation and delegation.** Without an `actor_token` the exchange is impersonation. With one it is delegation:
  the actor's token is validated and must belong to the requester, the subject token's `may_act.sub` must equal the
  actor's `sub` (with `client_id` and `iss` matching when present), the subject and the actor must differ, and the
  issued token carries `act`, nesting any `act` the subject token already holds.
- **Forward subject resolution.** The subject is resolved from the validated claims forward through
  `IPrincipalResolver`, never by reversing a pairwise `sub`. It passes subject validation
  (`DefaultValidateTokenExchangeGrantHandler`,
  [ADR-1225](1225-every-grant-that-issues-tokens-for-a-subject-validates-it.md)) and carries its tenant in
  `AuthenticationProperties` (`OpenIdConstants.AuthenticationPropertyItems.TenantId`) and the connection it signed in
  through in its claims. The actor is not subject-validated.
- **Refusals.** An input token that is invalid, or that a policy refuses, is answered with `invalid_request` and status
  `400`, as RFC 8693 section 2.2.2 requires, never with `invalid_grant`. That covers the validation of either token, the
  requester entitlement, a `subject_token` of a client that acts for itself, the delegation rules, a subject that
  resolves to no principal, an `idp` that names no connection of the tenant, an `auth_time` that is missing or too old
  to start a refresh token's family, and a subject that subject validation refuses. The description names the reason.
- **Outputs.** `requested_token_type` defaults to `access_token`. `refresh_token` also returns an access token, is gated
  per client by `token_exchange_allow_refresh_token` and starts its family at the subject token's `auth_time`
  ([ADR-1297](1297-a-refresh-token-family-expires-at-a-fixed-horizon-that-the-token-response-announces.md)). `id_token`
  is returned in `access_token` with `token_type` `N_A`, per RFC 8693 section 2.2.1. The response carries
  `issued_token_type`.
- **Scopes and audience.** The effective scopes are the requested, validated scopes, or else the subject token's scopes
  intersected with the client's allowed scopes, so an exchange never widens the requester's authority. `resource` and
  `audience` narrow the issued audience through the resource-server resolver.
- **Policy seam.** `ValidateTokenGrantCommand<TokenExchangeGrant>` lets a host add exchange policy per client.
- **Encrypted tokens.** A token encrypted to a resource server's own key cannot be exchanged.

## Options considered

- **Accept a token of any issuer.** Rejected: it would widen the trust boundary of every tenant by default.
- **Tokens the tenant issued, and those of a connection that opts in.** Chosen: the trust boundary stays the tenant's
  own keys, and a token of another issuer counts only through a connection its operator opted in.

## Consequences

- The OP mints delegation and impersonation tokens for service-to-service chaining from the tokens it issued, with
  spec-correct `act` and `may_act` handling and an opt-in grant.
- A token of another issuer is exchanged only through a connection that lists the `subject_token` use, and the token
  issued from it carries `urn:ncode:identity:presented`, so it never becomes a refresh token.
- A pairwise `sub` is never reversed, so an exchange whose subject token carries one resolves only when
  `IPrincipalResolver` can resolve it forward; the default public subject type resolves directly.
- A client tells a bad input token, which is `invalid_request`, from a grant it may not use, which is
  `unauthorized_client`, and from a target it may not reach, which is `invalid_target`.
- Tests cover each accepted and rejected token type, the requester entitlement, the `may_act` and `act` rules, the three
  requested token types, the scope intersection and the error code of each refusal.

## References

- [RFC 8693](https://datatracker.ietf.org/doc/html/rfc8693), [RFC 8707](https://datatracker.ietf.org/doc/html/rfc8707)
  and [RFC 6749](https://datatracker.ietf.org/doc/html/rfc6749) section 4.5.
- `DefaultTokenExchangeGrantHandler`, `ISubjectTokenValidator`, `DefaultSubjectTokenValidator`, `IIssuedTokenValidator`,
  `DefaultValidateTokenExchangeGrantHandler`, `ValidateTokenGrantCommand<TokenExchangeGrant>`.
- [ADR-1010](1010-settings-merge-as-ceilings-and-floors-unset-lists-restrict-nothing-and-a-secure-baseline-supplies-defaults.md),
  [ADR-1167](1167-the-server-validates-the-tokens-it-issued-under-one-policy.md),
  [ADR-1225](1225-every-grant-that-issues-tokens-for-a-subject-validates-it.md),
  [ADR-1297](1297-a-refresh-token-family-expires-at-a-fixed-horizon-that-the-token-response-announces.md),
  [ADR-1565](1565-an-upstream-token-selects-its-connection-by-issuer-and-counts-only-for-opted-in-uses.md).
