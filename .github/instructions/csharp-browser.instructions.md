---
description: "NCode.Identity C# conventions for cookies, HTML pages and the static files of the web apps."
applyTo: "src/NCode.Identity.Bff*/**/*.cs,src/NCode.Identity.OpenId.Authentication.Interactive*/**/*.cs,src/NCode.Identity.ManagementConsole/**/*.cs,src/NCode.Identity.OpenId.Setup*/**/*.cs,src/**/*Html*.cs,src/**/*Page*.cs"
---

# C# conventions: browser

NCode.Identity's rules for cookies, HTML pages and the static files of the web apps. They add to
[`csharp-production.instructions.md`](csharp-production.instructions.md), whose legend and precedence they share.

- 👁 **A cookie authentication handler authenticates only the endpoints its guard checked.** The BFF's handler
  authenticates the cookie on a guarded endpoint (an API, `/bff/user`, a page) and returns no result everywhere else, so
  a cookie the browser attaches to an unguarded endpoint is never a credential there. See
  [ADR-1292](../../docs/decisions/1292-the-bffs-cookie-authenticates-only-guarded-endpoints-which-refuse-cross-site-requests-and-reload-cookieless-navigations.md).
- 👁 **The interactive surface serves a cookie only while the session it names is active.** An interactive endpoint
  authenticates its cookie through the handler's `AuthenticateSessionAsync`, never `AuthenticateAsync` directly, and a
  refusal that resumes a parked authorization request answers it through `IContinueRefusalService`, which delivers the
  error to the client, never a redirect elsewhere. See
  [ADR-1229](../../docs/decisions/1229-a-blocked-disabled-or-deleted-end-user-loses-its-sessions-and-is-refused-with-access-denied.md).
- 👁 **A page the bundle draws over carries the state the bundle starts from.** The host writes what the bundle needs
  into the page, such as the tenant's branding as a `<script type="application/json" id="branding">` block serialized
  with `JsonSerializerOptions.Web`, whose encoder escapes `<`, `>` and `&`. The bundle reads it, and the server form's
  state, when it mounts. Never add an endpoint the bundle must call before it can render. See
  [ADR-1253](../../docs/decisions/1253-a-tenant-brands-its-sign-in-pages-through-settings-and-the-bundle-mounts-over-the-hosts-page.md).
- 👁 **A content-hashed static file is served by a route group that resolves no tenant.**
  `InteractiveBundleAssetEndpointGroup` takes the tenant-route prefix and adds no `OpenIdEnvironmentGate`. It reads
  through `NCode.Identity.AspNetCore`'s `SinglePageBundle<InteractiveBundleShell>`, whose file provider is rooted at
  `assets`, so nothing outside `assets`, the bundle's `index.html` included, is servable, and `ServeAsset` sends a
  served file `Cache-Control: public, max-age=31536000, immutable`. Every surface that serves a built bundle registers
  its own `SinglePageBundle<TIndex>`. See
  [ADR-1193](../../docs/decisions/1193-the-interactive-surface-uses-the-tenant-route-host-only-cookies-and-one-shared-single-page-bundle-helper.md).
- 👁 **Every HTML page the server writes sets its headers through `SetHtmlPageSecurity`.** Build the page's
  `HtmlPageSecurityPolicy` from the strict default (`default-src 'none'`, `base-uri 'none'`, `form-action 'none'`,
  `frame-ancestors 'none'` with `X-Frame-Options: DENY`) and list only the sources the page needs — an inline script by
  its `ContentSecurityPolicySources.Sha256` hash, the bundle by the response's nonce, never `'unsafe-inline'` — and
  write no `style` attribute (use `hidden`). Set `AllowsAnyFormAction` only on a page whose form submission can reach a
  client (the interactive surface, the `form_post` response), because Chrome and Safari check `form-action` against
  every redirect that follows it, and `AllowsFraming` only on a page a relying party frames by design (the
  `check_session_iframe`). List `FrameAncestors` to let only named origins frame a page (the `form_post` response, by
  its redirect URI's origin). Antiforgery adds `X-Frame-Options` only when it stores an antiforgery cookie, so never
  rely on it. See
  [ADR-1256](../../docs/decisions/1256-every-page-the-server-writes-has-a-strict-content-security-policy-and-is-framed-only-by-design.md).
