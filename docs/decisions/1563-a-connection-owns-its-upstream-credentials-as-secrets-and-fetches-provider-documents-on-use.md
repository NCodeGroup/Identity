# 1563. A connection owns its upstream credentials as secrets and fetches provider documents on use

- **Status:** Accepted
- **Date:** 2026-12-31
- **Deciders:** NCode Group

## Context

A connection of an upstream provider needs two things that its other data does not: a credential the server presents to
the provider, such as a client secret or a private key, and the provider's own documents, its metadata and its signing
keys. [ADR-1535](1535-a-tenant-signs-users-in-through-named-connections-and-a-local-account-belongs-to-one.md) gives a
connection an `Options` document, which the management API returns, a promotion copies and an audit record carries.

The forces:

- **The server is the holder.** A client's secret is a credential the server checks, so it is stored as a verifier where
  it can be ([ADR-1391](1391-a-client-secret-is-a-one-way-verifier-unless-its-method-keys-from-its-utf-8-octets.md)). An
  upstream credential is one the server presents, so it must be readable, and only at the moment it is used.
- **The provider issues a shared secret.** The server generates every secret it issues and shows it once
  ([ADR-1050](1050-a-secret-is-generated-by-the-server-revealed-once-and-never-cached.md)), and accepts only public key
  material from a caller
  ([ADR-1104](1104-caller-supplied-public-keys-are-imported-through-the-key-types-descriptor-and-stored-by-an-encoding-independent-of-the-key-type.md)).
  A client secret of an upstream provider comes from that provider, so it has to be written, and never read back.
- **Rotation happens at the provider.** The provider accepts the old and the new credential for a while, as
  [ADR-1320](1320-a-rotated-client-secret-overlaps-its-replacement-until-it-expires-or-is-deleted.md) arranges on this
  side for the clients it serves.
- **A tenant's administrator names the provider.** An issuer is a URL that a tenant supplies, and its metadata names
  further URLs, so each is a server-side request forgery vector
  ([ADR-1315](1315-calls-to-caller-supplied-urls-share-one-guarded-bounded-client-and-one-single-flight-helper.md)).
- **A provider is somebody else's service.** It can be down when a connection is written and up when a user signs in, or
  the reverse.
- **An environment has its own registration.** A development tenant and a production tenant are different clients at the
  provider, with different credentials
  ([ADR-1425](1425-a-team-promotes-one-tenants-configuration-to-another-and-environment-bound-values-stay.md)).

## Decision

**An upstream credential is a secret the connection owns, stored, protected, rotated and rewrapped as every other
owner's secrets are, written through routes that never return it and read through one runtime seam. The provider's
metadata and keys are fetched when a user or a token first needs them, through the guarded client and a cache that
serves no document older than an hour.**

### 1. A connection owns secrets

A connection is an owner of stored secrets, as a tenant, a client and a resource server are. Each of its secrets is a
`PersistedSecret`, an envelope under the tenant's master key with the purpose `persisted-secret`
([ADR-1235](1235-stored-secrets-and-grant-payloads-are-protected-by-a-key-hierarchy-under-an-external-root-key.md)),
reached from the connection through a row that implements `ISupportSecretEntity`. The connection carries a secrets
concurrency token, which every write to its secrets changes. Every such write changes the connection's own concurrency
token too, so an update of its options that read no secret fails with `412` when another request stores one meanwhile.

`Options` never holds a credential or names one. A strategy validates its options as a closed object, so a member such
as `client_secret` is refused, not stored in the clear.

Two kinds of credential exist:

- **A shared secret the provider issued.** It is written through the API and stored as reversible octets
  (`symmetric_raw`) with the origin `supplied`, because `client_secret_basic` and `client_secret_post` present its text.
- **A key pair the server generated.** Its private half never enters or leaves the server. The operator registers its
  public half, which the public-key route answers as a JSON Web Key and in PEM
  ([ADR-1268](1268-an-asymmetric-secrets-public-key-is-stored-beside-it-and-read-without-its-private-key.md)), at the
  provider. Its `use` says whether it signs, as `private_key_jwt` and a signed SAML request need, or decrypts. A key
  pair of a `saml` connection also has a self-signed certificate, public as its key is, because SAML providers take one
  ([ADR-1575](1575-a-saml-connection-trusts-its-providers-metadata-and-publishes-its-own.md) section 5).

### 2. The routes

Under `/tenants/{tenantId}/connections/{connectionId}`, authorized at the tenant's node with
`TenantScopeResource.For(tenantId)`
([ADR-1424](1424-a-management-route-authorizes-at-the-node-it-names-before-it-reads-through-replaceable-validators.md)):

| Route | Effect |
| --- | --- |
| `GET /secrets`, `GET /secrets/{id}` | Metadata: identifier, type, use, algorithm and the four instants, from which the lifecycle state follows |
| `POST /secrets/shared` | Stores a shared secret the provider issued: its `value` and a required `expiresWhen` |
| `POST /secrets` | Generates a key pair: type, size or curve, `use`, `alg`, `expiresWhen` and an optional activation and retirement |
| `GET /secrets/{id}/public-key` | The public half of a key pair; `404` for a shared secret |
| `POST /secrets/{id}/rotate` | Adds a replacement beside the secret and can bound the secret's expiry |
| `PUT /secrets/{id}` | Changes metadata, never material |
| `DELETE /secrets/{id}` | Removes the secret |

- Every route that answers a secret answers the material-free `SecretResource`. No route of a connection returns a
  value, not even once: the caller supplied the shared secret and never holds the private key.
- A key pair names its `use` and its `alg`, on create and after every metadata change, because they decide whether the
  connection signs or decrypts with it. It never rolls over by itself, because its public half has to be registered at
  the provider first.
- A shared secret's metadata is its expiry alone, which it also retires at. It signs and decrypts nothing and is
  presented as soon as it is stored, so a metadata change that names a use, an algorithm, an activation or a retirement
  for one is refused with `400`.
- A supplied value is bound to a `Secret<char>`, zeroed when the request ends, and appears in no response, log line,
  trace or audit record. The routes are uncacheable and carry the confidential-bodies mark
  ([ADR-1503](1503-http-logging-writes-a-body-only-for-an-endpoint-that-opts-in-and-never-for-one-that-carries-credentials.md)).
- A connection whose strategy presents no credential, one whose `CredentialOptions` (section 5) is empty, such as
  `local`, answers `409` to a write, and so does one whose strategy is not registered. A secret that such a connection
  holds, because its strategy changed or was removed, can still be deleted.
- A connection has no import route
  ([ADR-1104](1104-caller-supplied-public-keys-are-imported-through-the-key-types-descriptor-and-stored-by-an-encoding-independent-of-the-key-type.md)):
  it judges a response by the keys its provider publishes, and no public key of anyone else's is a secret of its own. A
  SAML provider that publishes its certificates in a file alone has them in the connection's `Options`, where they are
  configuration ([ADR-1575](1575-a-saml-connection-trusts-its-providers-metadata-and-publishes-its-own.md) section 1).
- A shared secret goes only to the provider that issued it. A strategy names the options member that identifies the
  provider, its `IssuerOption`: `issuer` for `oidc`, `entity_id` for `saml`, and none for `local`. A write that changes
  that member is refused with `409` while the connection holds a shared secret, an expired one included, because an
  administrator who cannot read the secret could otherwise have the server send it to an address of their own.
- A connection keeps its issuer while it has a federated identity: a write that changes it is refused with `409`. A
  subject is unique only within its issuer (OpenID Connect Core 1.0 §5.7), and the identity is keyed by the connection
  and the subject, so another provider's user with the same subject would sign in as the earlier user.

### 3. Rotation overlaps

`rotate` takes the replacement's `expiresWhen` and an optional `rotatedExpiresWhen`, under the bounds of
[ADR-1320](1320-a-rotated-client-secret-overlaps-its-replacement-until-it-expires-or-is-deleted.md). For a shared secret
it also takes the `value` the provider issued. For a key pair it generates one of the same type, size or curve, `use`
and `alg`, and the request names the replacement's `activatesWhen`, so the operator chooses when the server signs with
it and can register the public half first.

Both credentials stay stored until the rotated one expires or is deleted, so an operator who wrote a wrong value deletes
the replacement and the connection presents the earlier one again.

### 4. The runtime seam

`IConnectionCredentialProvider`, in `NCode.Identity.OpenId.Abstractions` with its default in
`NCode.Identity.OpenId.Core`, gives a strategy the credentials of a `ResolvedConnection` for one use, as a collection
the caller disposes.

- To present or to sign, it returns the shared secrets and the key pairs whose `use` is not `enc` that are in their
  active window
  ([ADR-1403](1403-a-stored-secret-has-an-active-window-inside-its-validity-window-honored-on-every-use.md)), the one
  that activated last first, and the strategy takes the first that fits the connection's authentication method. A
  rotation therefore takes effect whatever the two expiries are.
- To decrypt, it returns every key pair whose `use` is `enc` that is in its validity window, in the same order.
- It reads the store on each use and caches nothing, as the connection itself is read, so a rotation, an expiry or a
  deletion holds on the next request of every replica.
- A `ResolvedConnection` carries no credential. `IConnectionStore` answers the resolver with a
  `ConnectionSignInProjection`, which has no member for the secrets, so a connection picker, a password check and a
  subject validation query none of them, and no holder can take the projection for a connection that owns none. A
  `PersistedConnection` always carries the secrets it owns, and no sign-in path reads one.
- A connection without a usable credential fails the sign-in with the reason `credential_unavailable`.

The protocol client takes these keys from its `ClientRegistration` for the call, not from a named key ring, because a
key ring is registered when the host starts and a connection is created at run time.

### 5. What happens to a credential

| Event | Effect |
| --- | --- |
| Connection deleted | Its secrets are removed in the same unit of work ([ADR-1212](1212-deleting-a-client-resource-server-principal-or-tenant-removes-what-it-owns.md)) |
| Tenant deleted | The tenant store erases the rows, and the deleted master key makes every copy unreadable |
| Master key rewrapped | The tenant's stored-secret source covers a connection's secrets as it covers a client's ([ADR-1407](1407-a-master-key-rotates-its-data-keys-are-rewrapped-and-it-is-destroyed-once-unnamed.md)) |
| Tenant moved | The envelopes travel in the package's core section with the connections, under the master keys that travel with them ([ADR-1514](1514-a-tenant-moves-between-cells-of-one-region-through-an-encrypted-export-and-import.md)) |
| Tenant promoted | No credential is copied, and the configuration document holds none |

A promotion must not point a target's credential at another registration. A strategy therefore names the members of its
options that a credential belongs to, its `CredentialOptions`: `issuer`, `client_id` and `client_authentication_method`
for `oidc`, `entity_id`, `metadata_url`, `single_sign_on_url` and `signing_certificates` for `saml`, and none for
`local`. A strategy with credential options lists its `IssuerOption` among them, and the catalog refuses one that does
not when the host starts.

- A promotion that updates a connection keeps the target's values of those members, leaves out one the target lacks and
  copies the rest.
- A promotion that creates a connection of such a strategy copies them, creates the connection disabled and notes
  `credential_required`, as it does for a client without a secret. The operator sets the environment's own registration
  and credential, then enables it.
- A promotion never enables a connection of such a strategy that holds no credential, and never disables, for want of a
  credential, one that the target already enabled. It notes `credential_required` until the connection holds a
  credential. Promoting twice therefore changes nothing the second time.

### 6. Documents are fetched on use

A write of a connection validates the shape of its options and makes no outbound call and no name lookup. The metadata
is fetched when a sign-in or a token first needs it, and the key set when a signature does.

The fetches follow the protocol client's rules for discovery, import and refresh
([ADR-1285](1285-the-protocol-client-is-a-framework-free-library-over-the-familys-jose-stack-and-named-key-rings.md)
decisions 6 to 8). The metadata's `issuer` must equal the connection's issuer ordinally. The metadata of a SAML provider
is read by the rules of [ADR-1575](1575-a-saml-connection-trusts-its-providers-metadata-and-publishes-its-own.md)
section 2, over the same transport and within the same bounds. The host also calls providers its operator configured,
which can lie on a private network, so the network a call may reach is a property of the call: a `ClientRegistration`
names the transport its calls use, the host's own by default and `upstream` for a connection. Every HTTP client of the
`upstream` transport connects through the forgery guard of
[ADR-1315](1315-calls-to-caller-supplied-urls-share-one-guarded-bounded-client-and-one-single-flight-helper.md), whose
contract `NCode.Identity.OpenId.Authentication.Abstractions` publishes, follows no redirect and calls `https` alone.
That covers the issuer, the `jwks_uri`, the token endpoint and any other address the metadata names. Where a bound below
differs from those rules, the bound holds for `upstream`.

| Bound | Value for `upstream` |
| --- | --- |
| A cached document is refreshed after | 15 minutes |
| A cached document is served at most, since it was fetched | 1 hour |
| Two refreshes for an unknown `kid` are apart at least | 5 minutes |
| A failed fetch is remembered for | 1 minute |
| One attempt, and the whole call, take at most | 10 and 15 seconds |
| A response body is at most | 512 KiB |

- The values are host options, validated at startup, not settings: they protect the server's capacity, and a setting
  would let a tenant switch the protection off
  ([ADR-1106](1106-a-clients-jwks-uri-key-set-is-fetched-when-needed-shared-between-callers-and-never-served-stale.md)
  decision 10).
- A refresh that fails leaves the last document in use until its hour ends, so a short outage of a provider stops
  nobody, and a key the provider withdrew is trusted for at most an hour. Past the hour nothing is served and the entry
  is dropped, so an issuer that nothing uses costs memory for an hour at most.
- Concurrent callers share one fetch, which runs on no caller's token. The cache is keyed by the transport and the
  document's address: the documents are public, so two tenants that trust one provider share them, while a document
  fetched over the host's own transport, which is unguarded and can be served for longer, never answers an `upstream`
  call.
- The transports are a closed pair, `host` and `upstream`, because a transport is a trust posture, not a routing choice:
  each fixes the network a call may reach, the schemes it may use, its bounds and the cache entries that may answer it,
  and every caller of the client relies on all of them holding together. A `ClientRegistration` names one of the two and
  refuses any other name, so no package adds a posture that the forgery guard and the caches were not built for. This is
  the proof of closure that [ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md), which keeps a vocabulary
  open unless it is provably closed, asks for; a third posture is a change to this record.

A fetch that fails, a refused address and invalid metadata fail the sign-in or the token, never the write. The server
logs the reason from `OutboundFetchFailureReasons`, or `invalid_metadata` or `issuer_mismatch`, with the tenant and the
connection, and tells the caller none of it.

## Options considered

For the credential:

- **A protected member of `Options`.** Rejected: every reader of the document, the API, the promotion, the audit record
  and the strategy, would have to know the member and strip it, and a missed reader leaks it. A document has no expiry
  and no overlap either.
- **A setting of the connection.** Rejected: settings are previewed, merged and exported, which is what a credential
  must never be.
- **A protected-value table of its own, as an audit stream's signing secrets have.** Rejected: those secrets have one
  shape and no public half. A connection's need types, algorithms, instants and a public key, which the stored-secret
  model has.
- **Importing a private key.** Rejected:
  [ADR-1104](1104-caller-supplied-public-keys-are-imported-through-the-key-types-descriptor-and-stored-by-an-encoding-independent-of-the-key-type.md)
  accepts public material only, and a generated key gives the same result with no private key in transit.
- **A key ring in the host's configuration.** Rejected: a tenant's administrator has no access to it.
- **A connection read whose secrets are empty or marked as not loaded.** Rejected: the promotion, the move and the
  issuer refusal decide by the secrets a `PersistedConnection` holds, and a reader that misses the mark would enable,
  move or repoint a connection as if it owned none. A projection without the member can't be misread.
- **The latest expiry first, as a tenant's keys are ordered.** Rejected: a replacement that expires before the secret it
  replaces would never be presented.

For the promotion:

- **Copying the options whole.** Rejected: each promotion would replace the production client id with the development
  one and break every sign-in.
- **Taking the values from the request, as an environment-bound setting does.** Rejected: a registration is useless
  without its credential, which the request must not carry, so the connection waits for the operator in any case.

For the documents:

- **Fetching when the connection is written.** Rejected: a provider that is down blocks an unrelated edit, and a
  document fetched then says nothing about the one a sign-in needs later.
- **Checking the issuer's host at the write, as
  [ADR-1106](1106-a-clients-jwks-uri-key-set-is-fetched-when-needed-shared-between-callers-and-never-served-stale.md)
  decision 11 does for a `jwks_uri`.** Rejected: a `jwks_uri` is the whole address that will be called, while a
  provider's metadata names the token endpoint and the key set, so the check would approve a connection that the guard
  then refuses.
- **Never serving a document after a failed refresh.** Rejected: a one-minute outage at the moment of a refresh would
  stop every sign-in of a tenant. The hour bounds what an attacker gains by making a provider unreachable.
- **The protocol client's 24-hour stale window.** Rejected: a presented token is judged by the provider's key alone
  ([ADR-1565](1565-an-upstream-token-selects-its-connection-by-issuer-and-counts-only-for-opted-in-uses.md)), so a
  withdrawn key would mint accepted tokens for a day.
- **A second OpenID client for connections.** Rejected: it would be a second discovery, key import and token validation
  to keep right.

Chosen: the stored-secret model for the credential, and the protocol client over a guarded transport for the documents.

## Consequences

- One model of stored secrets serves four owners, so the management console, the rewrap, the transfer and the erasure
  cover a connection by covering owners.
- An operator can never read a credential back. A lost one is replaced at the provider.
- An `oidc` connection authenticates with `client_secret_basic`, `client_secret_post` or `private_key_jwt`. A method
  that needs a certificate, mutual TLS or Entra ID's `private_key_jwt`, is not offered, because the key pair of an
  `oidc` connection has none; Entra ID is reached with a client secret.
- The first sign-in after an hour without traffic waits for two fetches.
- A connection to a provider on a private network fails with `blocked_address`, and no setting permits it.
- A connection a promotion creates signs no one in until an operator completes it.
- Smells that this is wrong: an option that names a secret, a strategy that keeps a credential between calls, or a
  second list of bounds for upstream calls.

## References

- Issues [#1418](https://github.com/NCodeGroup/Identity/issues/1418) and
  [#1423](https://github.com/NCodeGroup/Identity/issues/1423).
- [ADR-1535](1535-a-tenant-signs-users-in-through-named-connections-and-a-local-account-belongs-to-one.md): A tenant
  signs users in through named connections, and a local account belongs to one
- [ADR-1235](1235-stored-secrets-and-grant-payloads-are-protected-by-a-key-hierarchy-under-an-external-root-key.md):
  Stored secrets and grant payloads are protected by a key hierarchy under an external root key
- [ADR-1320](1320-a-rotated-client-secret-overlaps-its-replacement-until-it-expires-or-is-deleted.md): A rotated client
  secret overlaps its replacement until it expires or is deleted
- [ADR-1403](1403-a-stored-secret-has-an-active-window-inside-its-validity-window-honored-on-every-use.md): A stored
  secret has an active window inside its validity window, honored on every use
- [ADR-1407](1407-a-master-key-rotates-its-data-keys-are-rewrapped-and-it-is-destroyed-once-unnamed.md): A master key
  rotates, its data keys are rewrapped, and it is destroyed once unnamed
- [ADR-1425](1425-a-team-promotes-one-tenants-configuration-to-another-and-environment-bound-values-stay.md): A team
  promotes one tenant's configuration to another, and environment-bound values stay
- [ADR-1514](1514-a-tenant-moves-between-cells-of-one-region-through-an-encrypted-export-and-import.md): A tenant moves
  between cells of one region through an encrypted export and import
- [ADR-1285](1285-the-protocol-client-is-a-framework-free-library-over-the-familys-jose-stack-and-named-key-rings.md):
  The protocol client is a framework-free library over the family's JOSE stack and named key rings
- [ADR-1315](1315-calls-to-caller-supplied-urls-share-one-guarded-bounded-client-and-one-single-flight-helper.md): Calls
  to caller-supplied URLs share one guarded, bounded client and one single-flight helper
- [ADR-1106](1106-a-clients-jwks-uri-key-set-is-fetched-when-needed-shared-between-callers-and-never-served-stale.md): A
  client's jwks_uri key set is fetched when needed, shared between callers, and never served stale
- [Entra ID certificate credentials](https://learn.microsoft.com/en-us/entra/identity-platform/certificate-credentials):
  the assertion names the registered certificate in `x5t#S256`.
