# 1572. A tenant federates over OpenID Connect or SAML and not over WS-Federation

- **Status:** Accepted
- **Date:** 2026-12-31
- **Deciders:** NCode Group

## Context

A tenant trusts an enterprise provider through a connection of a registered strategy
([ADR-1535](1535-a-tenant-signs-users-in-through-named-connections-and-a-local-account-belongs-to-one.md)). Enterprise
providers speak three browser sign-in protocols: OpenID Connect, SAML 2.0 and WS-Federation. Each protocol the family
offers is a package, a validator that decides who a user is, a console form and a guide, kept secure for as long as the
family exists.

The forces:

- **Reach.** Entra ID, Okta, Ping, Auth0 and Google each speak OpenID Connect and SAML 2.0. The provider that made
  WS-Federation common is Active Directory Federation Services (AD FS), which many companies run themselves.
- **What AD FS speaks.** Microsoft's protocol documents date each protocol by the Windows Server release that first had
  it: WS-Federation in every AD FS, SAML 2.0 from Windows Server 2008 R2, OAuth 2.0 from Windows Server 2012 R2, and
  OpenID Connect from Windows Server 2016. AD FS 2.0, a download for Windows Server 2008 and 2008 R2, speaks SAML 2.0 as
  well.
- **Which AD FS is supported.** The last Extended Security Update of Windows Server 2012 R2 ended on 2026-10-13. Every
  release Microsoft still supports, 2016 and later, speaks all three protocols.
- **What a WS-Federation response proves.** The response carries a security token and, optionally, `wctx`, a context
  value the provider echoes. The signed token names no request: it has no counterpart of an OpenID Connect `nonce` or of
  SAML 2.0's signed `InResponseTo`, so a token captured from one sign-in fits another as long as it is valid.
- **What it costs to read.** A WS-Federation response wraps its token in a WS-Trust envelope, and AD FS issues SAML 1.1
  tokens as well as SAML 2.0 ones. SAML 1.1 is an assertion format of its own, with its own subject, conditions and
  signature reference rules, so its reader shares little with SAML 2.0's.

The decision is right if every enterprise provider on a release its vendor supports can be reached, and if each protocol
the family offers binds a provider's signed answer to the request that caused it.

## Decision

**The family ships two strategies for enterprise providers, `oidc` and `saml`. OpenID Connect comes first and is the one
to choose wherever a provider speaks it; SAML 2.0 serves the providers and the companies that federate over SAML. No
strategy of the family speaks WS-Federation.**

1. **`oidc` comes first.** It is built before `saml`, because the redirect sign-in, the credentials, the claim mapping
   and the presented tokens of a connection
   ([ADR-1562](1562-a-redirect-connection-signs-a-user-in-through-a-single-use-transaction-bound-to-the-browser.md),
   [ADR-1563](1563-a-connection-owns-its-upstream-credentials-as-secrets-and-fetches-provider-documents-on-use.md),
   [ADR-1564](1564-a-connection-maps-only-listed-claims-and-vouches-for-emails-only-in-its-trusted-domains.md),
   [ADR-1565](1565-an-upstream-token-selects-its-connection-by-issuer-and-counts-only-for-opted-in-uses.md)) then have
   one consumer that uses the family's own JOSE stack, before a second one brings XML. The documentation recommends it
   to an operator whose provider speaks both.
2. **`saml` comes second,** as a service provider of the SAML 2.0 Web Browser SSO profile
   ([ADR-1573](1573-the-saml-strategy-reads-only-the-octets-a-verified-signature-covers.md),
   [ADR-1574](1574-a-saml-sign-in-takes-one-solicited-signed-assertion-and-one-name-identifier-format.md),
   [ADR-1575](1575-a-saml-connection-trusts-its-providers-metadata-and-publishes-its-own.md)). Its assertions are
   presented tokens too
   ([ADR-1576](1576-a-saml-assertion-is-a-presented-token-that-the-saml-bearer-grant-spends-once.md)).
3. **AD FS is reached with either.** An operator of AD FS on Windows Server 2016 or later registers this server as an
   OpenID Connect application or as a SAML 2.0 relying party. AD FS 2.0 on Windows Server 2008 and 2008 R2, and the AD
   FS of Windows Server 2012 and 2012 R2, speak SAML 2.0, so `saml` reaches them as well, though Microsoft supports none
   of those Windows Server releases.
4. **WS-Federation is declined, not deferred.** No strategy name, package name or option is reserved for it. The
   strategy vocabulary is open ([ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md)), so a deployment that
   must accept it registers a strategy of its own behind the redirect seam, and owns that validator.
5. **Single logout with a provider is not part of either strategy.** A user's session here ends by this server's own
   rules ([ADR-1220](1220-an-end-user-session-is-a-grant-keyed-by-its-sid-bounded-by-idle-and-absolute-lifetimes.md)).

## Options considered

| | OpenID Connect alone | OpenID Connect and SAML 2.0 | All three |
| --- | --- | --- | --- |
| Entra ID, Okta, Ping, Auth0, Google | Yes | Yes | Yes |
| AD FS on a supported Windows Server | Yes | Yes | Yes |
| A company whose policy or whose provider's plan offers SAML alone | No | Yes | Yes |
| The signed answer names the request | Yes | Yes | Not over WS-Federation |
| Assertion formats to validate | JWT | JWT, SAML 2.0 | JWT, SAML 2.0, SAML 1.1 |

- **OpenID Connect alone.** Rejected: SAML 2.0 is what many companies' identity teams run and approve, and the providers
  with no OpenID Connect at all, such as a Shibboleth deployment without its OpenID Connect plugin, are reached by
  nothing else.
- **WS-Federation too.** Rejected: it reaches no provider on a supported release that the other two do not reach, and it
  adds a second assertion format and a sign-in whose signed answer is bound to no request. Microsoft's guide to
  federating Entra External ID with AD FS recommends WS-Federation and names no reason; the same page sets the same AD
  FS up over SAML 2.0.
- **WS-Federation with a SAML 2.0 token alone,** through the SAML reader. Rejected: it saves the second assertion
  format, but the signed answer still names no request, and it still reaches no provider that `saml` does not.
- **SAML 2.0 first.** Rejected: the seams would be proven by the protocol with the larger attack surface.

Chosen: `oidc`, then `saml`, and nothing for WS-Federation.

## Consequences

- A company that runs AD FS 1.x, which speaks WS-Federation alone, or whose policy allows WS-Federation alone, cannot
  federate without a strategy of its deployment's own.
- One XML reader and one assertion format carry the whole risk of XML, in one opt-in package.
- An operator who asks for WS-Federation is pointed at the SAML 2.0 relying party of the same AD FS.
- A smell that this is wrong: several deployments that each register a WS-Federation strategy of their own.

## References

- [#64](https://github.com/NCodeGroup/Identity/issues/64): the epic these strategies belong to.
- [ADR-1535](1535-a-tenant-signs-users-in-through-named-connections-and-a-local-account-belongs-to-one.md): A tenant
  signs users in through named connections, and a local account belongs to one
- [ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md): Vocabularies are open unless provably closed
- [MS-ADFSOD, Appendix A](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-adfsod/1b6d72e4-5503-4afd-81f5-bb1eaff01ca7):
  the Windows Server release that first had each protocol.
- [AD FS OpenID Connect and OAuth concepts](https://learn.microsoft.com/en-us/windows-server/identity/ad-fs/development/ad-fs-openid-connect-oauth-concepts):
  "Applies to Active Directory Federation Services (AD FS) 2016 and later".
- [Availability and description of AD FS 2.0](https://learn.microsoft.com/en-us/troubleshoot/windows-server/identity/availability-description-afds):
  the Windows Server releases it installs on.
- [Windows Server 2012 R2 lifecycle](https://learn.microsoft.com/en-us/lifecycle/products/windows-server-2012-r2).
- [WS-Federation 1.2](https://docs.oasis-open.org/wsfed/federation/v1.2/os/ws-federation-1.2-spec-os.html) §13: the
  passive requestor's parameters, `wresult` and the optional `wctx`.
- [Set up AD FS federation for Entra External ID](https://learn.microsoft.com/en-us/entra/external-id/direct-federation-adfs).
