# 1564. A connection maps only listed claims and vouches for emails only in its trusted domains

- **Status:** Accepted
- **Date:** 2026-12-31
- **Deciders:** NCode Group

## Context

An upstream provider says who a user is in claims of its own choosing.
[ADR-1535](1535-a-tenant-signs-users-in-through-named-connections-and-a-local-account-belongs-to-one.md) keys the user's
identity by the connection and the subject and reserves the connection and `idp` claims to the server.
[ADR-1035](1035-an-end-user-is-one-tenant-scoped-principal-that-every-authentication-entry-point-resolves-to.md)
resolves the identity to a principal and attaches a new identity to an existing principal when both carry the same
verified join key, by default the email address.

The forces:

- **Providers name things differently.** One provider sends `upn` where another sends `preferred_username`, SAML sends
  URIs, and an operator wants one set of claims in the tenant's tokens.
- **A claim is a statement of its issuer.** A relying party reads `sub`, `amr` or `email_verified` in a token of this
  server as this server's statement. Copying the provider's value makes the server repeat what it never checked.
- **The upstream chooses its values.** The administrator of a partner's provider can give a user any subject and any
  email address, with `email_verified` set. Under linking by verified email, a connection that is believed for every
  address can sign in as any user of the tenant.
- **Providers differ on email.** Google documents that it is authoritative for `@gmail.com` addresses and for Workspace
  accounts, and not for other addresses even when `email_verified` is `true`. Entra ID documents that its `email` claim
  can change and must never be used for authorization, and lists no `email_verified` claim.
- **Only the subject is stable.** OpenID Connect Core 1.0 §5.7 makes `iss` and `sub` together the only stable identifier
  of a user, and names `email` and `preferred_username` as claims that must not identify one.

The decision is right if the claims of an identity can be read from the connection's options alone, and if, under the
default linking settings, no value a provider sends lets its connection reach a principal outside the email domains the
operator listed.

## Decision

**A strategy returns what the provider asserted, and the server turns it into a principal in one place: it copies only
the claims the connection's mapping lists, refuses every claim type the server owns, keys the identity by the upstream
subject within its connection, and marks an email verified only when its domain is one the operator listed for that
connection.**

### 1. One result and one factory

`UpstreamIdentity`, in `NCode.Identity.OpenId.Abstractions`, namespace `NCode.Identity.OpenId.Connections`, is what a
strategy returns for a validated response, token or assertion: the `Subject`, the `Issuer`, the time and the methods of
the authentication and the end of the user's session with the provider when the provider asserts them, the upstream
claims, the connection's `ConnectionClaimMapping`, which the strategy reads from its options, and the strategy's default
mapping.

`IUpstreamPrincipalFactory`, with its default in `NCode.Identity.OpenId.Core`, turns it into a `ClaimsPrincipal`. The
callback of a redirect sign-in
([ADR-1562](1562-a-redirect-connection-signs-a-user-in-through-a-single-use-transaction-bound-to-the-browser.md)), token
exchange and the bearer assertion grants
([ADR-1565](1565-an-upstream-token-selects-its-connection-by-issuer-and-counts-only-for-opted-in-uses.md),
[ADR-1576](1576-a-saml-assertion-is-a-presented-token-that-the-saml-bearer-grant-spends-once.md)) all build their
principal through it. The mapping itself is a pure function of the upstream claims and the mapping document, so each
rule is tested without a server.

Each rule the factory applies is a seam of its own, so a factory a host registers in place of the default applies the
same rules: `IConnectionClaimMapper` maps the claims and judges the email of section 6, and
`IServerOwnedClaimTypeCatalog` answers which claim types section 3 gives the server.

### 2. The mapping

Every strategy of an upstream provider embeds the same object in its options, as the member `claim_mapping`:

```json
{
  "claims": {
    "name": ["name"],
    "preferred_username": ["preferred_username", "upn"],
    "email": ["email"],
    "department": ["https://claims.partner.example/department"]
  },
  "trusted_email_domains": ["partner.example"],
  "trust_unmarked_email": false,
  "trust_authentication_methods": false
}
```

- `claims` names each claim type the identity gets and the upstream claim types it is read from. The first source the
  provider asserts supplies every value, and later sources are not merged in. Upstream names are compared ordinally.
- An upstream claim that no entry reads is dropped, so a provider that starts to send a claim changes nothing in the
  tenant.
- Without `claims`, the strategy's default mapping applies. For `oidc` it copies `name`, `given_name`, `family_name`,
  `middle_name`, `nickname`, `preferred_username`, `profile`, `picture`, `website`, `gender`, `birthdate`, `zoneinfo`,
  `locale`, `email` and `phone_number` under their own names. For `saml` it reads the attribute names that
  [ADR-1574](1574-a-saml-sign-in-takes-one-solicited-signed-assertion-and-one-name-identifier-format.md) section 6
  lists.
- A mapping holds no template, expression or constant. A deployment that must compute a claim replaces the factory or
  registers a claim shaper ([ADR-1570](1570-claim-shapers-shape-a-stages-claims-through-a-guarded-context.md)).
- `IConnectionClaimMappingValidator` validates the document when the connection is written, against the effective
  settings of the connection's tenant, which `IConnectionStrategy.ValidateOptions` receives: a target that the server
  owns, a target that is empty or holds white space, two targets that differ only in case, an empty source list, an
  unknown member, a member of the wrong type and a malformed domain are each refused with the member's name.

### 3. The claims no mapping may produce

The server owns these claim types. A mapping that targets one is refused at the write, and the factory drops one from
any source, so neither a stored document nor a strategy can produce it:

| Claim types | Whose statement they are |
| --- | --- |
| `sub` and every other type of the tenant's `subject_claim_types` | The `PrincipalId`, once resolved |
| `iss`, `aud`, `azp`, `client_id`, `exp`, `nbf`, `iat`, `jti`, `nonce`, `scope`, `cnf` | The token's issuer and its envelope |
| `at_hash`, `c_hash`, `s_hash`, `events`, `typ` | The token's envelope |
| `idp`, `urn:ncode:identity:connection`, `tid`, `sid` | The connection, the tenant and the session |
| `auth_time`, `amr`, `acr` | The authentication, under section 4 |
| `act`, `may_act` | Delegation ([ADR-1101](1101-token-exchange-issues-delegation-and-impersonation-tokens-from-tokens-the-tenant-issued.md)) |
| `urn:ncode:identity:presented` | A token's descent from a presented token ([ADR-1565](1565-an-upstream-token-selects-its-connection-by-issuer-and-counts-only-for-opted-in-uses.md)) |
| `email_verified`, `phone_number_verified` | The server's own verification, or the trust rule of section 6 |
| `profile_metadata`, `system_metadata` | The principal's metadata ([ADR-1055](1055-subject-metadata-lives-on-the-principal-and-projects-into-tokens-as-nested-claims-at-issuance.md)) |

A claim type the server owns is recognized whatever its case, because a `ClaimsPrincipal` finds its claims without
regard to case: a mapped `Email_Verified` would otherwise be read as the server's own `email_verified`. A stored mapping
can target a type that the tenant adds to `subject_claim_types` later, which is why the factory checks again.

The list is registered data, contributed through `ICollectionDataSource<ServerOwnedClaimType>`
([ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md)), so a package that stamps a claim of its own adds it
and every connection respects it. The claims of a local account follow the same list, except a type whose registration
sets `CanLocalAccountHold`, such as `phone_number_verified`
([ADR-1051](1051-a-local-account-belongs-to-one-local-connection-behind-a-named-pluggable-store-seam.md)).

### 4. What the server stamps

The factory stamps the upstream subject under the tenant's first subject claim type, the connection's identifier, the
connection's name as `idp`, the tenant as `tid` and `auth_time`, as every sign-in path does.

The upstream issuer is recorded on the federated identity for audit and display and is never a claim. The `acr` resolver
([ADR-1039](1039-requested-claims-acr-and-auth-time-follow-the-request-and-the-authentication-event.md)) is asked with
the connection's name and settings. The provider's authentication methods reach it, and the `amr` claim, only when
`trust_authentication_methods` is set, because the default resolver answers a multi-factor `acr` for a method named
`mfa`, and a relying party that asks for that `acr` relies on it. Without the member the principal carries no upstream
`amr`, and its `acr` is the tenant's `default_acr`, when it has one.

### 5. The subject

The identity's subject is the provider's subject, unchanged: the `sub` of an OpenID provider, or the value of a SAML
provider's `NameID` in the one format the connection accepts
([ADR-1574](1574-a-saml-sign-in-takes-one-solicited-signed-assertion-and-one-name-identifier-format.md) section 5). No
option selects another claim, because every other claim can be reassigned to another person.

An upstream subject means something only inside its connection. A path that has authenticated an `UpstreamIdentity`
hands `IPrincipalResolver.ResolvePrincipalIdAsync` a `ConnectionIdentity`: the connection, the provider's subject and
issuer, and the `ClaimsPrincipal` the factory built. It resolves by `(ConnectionId, Subject)`, compared verbatim, and by
nothing else: it is never read as a `PrincipalId` or as the principal of a client, the two readings that
[ADR-1035](1035-an-end-user-is-one-tenant-scoped-principal-that-every-authentication-entry-point-resolves-to.md) gives
the subject of a principal the server issued. Without that rule, a provider that chose another user's `PrincipalId` as a
subject would sign in as that user.

### 6. When an email is verified

The factory stamps `email_verified` beside a mapped `email`. It is `true` only when all of these hold, and `false`
otherwise:

1. The mapping produced exactly one `email` value, and it holds one address with an unquoted local part and nothing
   else, such as a display name or a second address.
2. The text after its last `@`, as an ASCII-compatible domain name compared without case, equals an entry of
   `trusted_email_domains`. An entry names one domain; it covers no subdomain, and there is no wildcard.
3. The provider asserted `email_verified` as `true`, as a boolean or as the string that some providers send. That
   assertion speaks for the upstream `email` claim alone (OpenID Connect Core 1.0 §5.1), so an address the mapping read
   from another claim counts as one the provider asserted nothing about. When it asserted nothing,
   `trust_unmarked_email` decides, `false` by default, for a provider that owns the domain and sends no such claim, such
   as a company's own Entra ID tenant. An assertion of anything but `true`, such as `false` or two that disagree, is
   final.

`trusted_email_domains` is empty by default, so a connection links nobody until its operator says which domains its
provider speaks for. `IFederatedIdentityLinkingPolicy` reads the result through the connection's settings, unchanged:
with the default settings an unverified email is neither recorded as a join key nor matched, so a connection can attach
only to a principal whose join key lies in its listed domains.

A join key matches only a key of the same kind, which is the claim it was read from
([ADR-1035](1035-an-end-user-is-one-tenant-scoped-principal-that-every-authentication-entry-point-resolves-to.md)), so
an email this section vouches for is never compared with a value another connection read from another claim. When equal
keys belong to several principals, the identity attaches to none of them and gets a principal of its own.

A tenant that joins on another claim sets `federated_identity_join_claim` and `federated_identity_verified_claim`, the
latter a claim type the server does not own, and maps both from the provider. That setting, like turning
`federated_identity_require_verified` off, gives up the bound of the trusted domains: the connection's provider is then
trusted for every join key it sends, which can be another user's, and that is the operator's explicit choice. The trust
reaches only the principals whose recorded key was read from the same claim, never one known by another claim alone.

### 7. The first sign-in

The first time a connection authenticates a subject, the principal and its identity are provisioned, or the identity is
attached to the principal its join key finds, on every path that authenticates an upstream identity. An operator who
wants a closed set of users restricts who the provider lets in, or which clients list the connection.

Each sign-in maps the claims again, and none is stored on the principal. The join key is recorded at the first sign-in
alone, so an address that changes at the provider later moves nobody to another principal, and listing a domain later
merges no two principals
([ADR-1035](1035-an-end-user-is-one-tenant-scoped-principal-that-every-authentication-entry-point-resolves-to.md)).

## Options considered

For the mapping:

- **Copying every upstream claim but the server's own.** Rejected: a provider would decide what the tenant's tokens say,
  and a claim it adds later would appear in them.
- **Templates or an expression language.** Rejected: an expression over a provider's text is a parser and an injection
  surface, for a need the claims pipeline already serves in code.
- **A mapping in each strategy's own shape.** Rejected: the console, the documentation and the server-owned list would
  exist once per protocol.
- **A mapping in settings.** Rejected: settings cascade, and a tenant-wide mapping would apply to providers it was never
  written for.

For the subject:

- **An operator-chosen subject claim, such as Entra ID's `oid`.** Rejected: OpenID Connect Core guarantees only `sub`,
  and an option that accepts `email` turns an address change into an account takeover.

For a verified email:

- **Believing `email_verified` from any provider.** Rejected: it lets the administrator of one connection take over any
  account of the tenant.
- **Believing it for a list of well-known providers.** Rejected: Google itself says it is not authoritative for a
  third-party address, so the domain decides and not the provider's name.
- **A wildcard for a provider the tenant trusts completely.** Rejected: it is the first option under another name, and
  it would be copied into connections that do not deserve it.
- **Never linking by email.** Rejected:
  [ADR-1035](1035-an-end-user-is-one-tenant-scoped-principal-that-every-authentication-entry-point-resolves-to.md) links
  by a verified join key by default, and a listed domain gives that key an owner.
- **Mailing a code before the first link.** Not decided here: it proves the mailbox to this server and could be added
  beside the domain list for addresses outside it.

For the first sign-in:

- **Refusing a subject the tenant does not know.** Rejected as the default: it makes every enterprise user a manual
  import, and the connection is already an allow-list the client must accept.

Chosen: a closed list of claims, a registered list of the server's own, and an email believed by domain.

## Consequences

- An operator reads the claims a connection produces, and the accounts it can reach, from one object.
- An operator of a consumer Google connection lists `gmail.com`. A Google account under another address signs in as a
  principal of its own.
- Entra ID gives each application its own `sub` for one user, so a token issued to another application
  ([ADR-1565](1565-an-upstream-token-selects-its-connection-by-issuer-and-counts-only-for-opted-in-uses.md)) resolves to
  a second identity, which joins the first only through a trusted email.
- A provider provisions as many principals as it authenticates subjects, and each counts as a user of the tenant.
- A domain that changes owner keeps its entry until an operator removes it, as a DNS record would.
- A smell that this is wrong: a request for a constant in the mapping, or a connection that lists domains its
  organization does not own.

## References

- Issue [#1419](https://github.com/NCodeGroup/Identity/issues/1419).
- [ADR-1035](1035-an-end-user-is-one-tenant-scoped-principal-that-every-authentication-entry-point-resolves-to.md): An
  end user is one tenant-scoped principal that every authentication entry point resolves to
- [ADR-1535](1535-a-tenant-signs-users-in-through-named-connections-and-a-local-account-belongs-to-one.md): A tenant
  signs users in through named connections, and a local account belongs to one
- [ADR-1051](1051-a-local-account-belongs-to-one-local-connection-behind-a-named-pluggable-store-seam.md): A local
  account belongs to one local connection behind a named, pluggable store seam
- [ADR-1039](1039-requested-claims-acr-and-auth-time-follow-the-request-and-the-authentication-event.md): Requested
  claims, acr and auth_time follow the request and the authentication event
- [ADR-1055](1055-subject-metadata-lives-on-the-principal-and-projects-into-tokens-as-nested-claims-at-issuance.md):
  Subject metadata lives on the principal and projects into tokens as nested claims at issuance
- [ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md): Vocabularies are open unless provably closed
- [ADR-1570](1570-claim-shapers-shape-a-stages-claims-through-a-guarded-context.md): Claim shapers shape a stage's
  claims through a guarded context
- [ADR-1562](1562-a-redirect-connection-signs-a-user-in-through-a-single-use-transaction-bound-to-the-browser.md): A
  redirect connection signs a user in through a single-use transaction bound to the browser
- [ADR-1565](1565-an-upstream-token-selects-its-connection-by-issuer-and-counts-only-for-opted-in-uses.md): An upstream
  token selects its connection by issuer and counts only for opted-in uses
- [OpenID Connect Core 1.0](https://openid.net/specs/openid-connect-core-1_0.html#ClaimStability) §5.7.
- [Google: verify the Google ID token](https://developers.google.com/identity/gsi/web/guides/verify-google-id-token):
  when Google is authoritative for an address.
- [Entra ID: ID token claims](https://learn.microsoft.com/en-us/entra/identity-platform/id-token-claims-reference): the
  pairwise `sub` and the mutable `email`.
