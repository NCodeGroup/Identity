---
description: "NCode.Identity C# conventions for the end-to-end suites and their support projects."
applyTo: "tests/*EndToEnd*/**/*.cs,tests/NCode.Identity.Frontend.TestSupport/**/*.cs"
---

# C# conventions: testing end to end

NCode.Identity's rules for the end-to-end suites and their support projects. They add to
[`csharp-testing.instructions.md`](csharp-testing.instructions.md), whose legend and precedence they share.

- 👁 **A suite is a `*.EndToEnd.Tests` project, which only `./build/e2e.ps1` and the `End-to-end` check run.**
  `./build/dod.ps1` never runs it
  ([ADR-1430](../../docs/decisions/1430-end-to-end-suites-run-the-bff-and-the-hosts-built-pages-in-real-browsers-in-their-own-gate.md)).
- 👁 **A project under `tests/` whose name does not end in `.Tests` is a support project.** The solution compiles it, no
  tier of `build/test-projects.ps1` lists it, and it is no test project and has no JUnit logger, so a suite references
  it and no gate runs it as tests. A `.Tests` project of its own unit-tests its logic, with what it drives mocked, and
  the Definition of Done runs that project (`NCode.Identity.EndToEnd.TestSupport.Tests` mocks Playwright)
  ([ADR-1430](../../docs/decisions/1430-end-to-end-suites-run-the-bff-and-the-hosts-built-pages-in-real-browsers-in-their-own-gate.md)).
- 👁 **Host a Blazor Web App through `WebApplicationFactory<TEntryPoint>.UseKestrel()` over the suite's certificate,
  then call `StartServer()`.** The factory locates the app's static web assets, which a `WebApplication.CreateBuilder`
  in the test process does not
  ([ADR-1441](../../docs/decisions/1441-a-bff-connection-ends-with-its-session-even-when-idle-and-every-watcher-learns-at-once.md)).
- 👁 **Host an NCode host through `WebApplicationFactory<TEntryPoint>.UseKestrel()` in its local-development posture
  with no database, and set its keys with `UseSetting`.** The host reads them while it registers its services. Without a
  connection the OP keeps its data in one in-memory database per process, so a suite starts one OP host per run
  (`OpenIdHostApplication`)
  ([ADR-1430](../../docs/decisions/1430-end-to-end-suites-run-the-bff-and-the-hosts-built-pages-in-real-browsers-in-their-own-gate.md)).
- 👁 **A suite that serves built frontend bundles names their packages in its project file's
  `EndToEndFrontendPackages`.** `./build/e2e.ps1` builds them with the workspace's pnpm before it builds the suite,
  `build/affected-tests.ps1` selects the suite for every change under `frontend/` and to `.node-version`, and the suite
  reads each bundle at `frontend/apps/<app>/dist` and fails, never skips, when one is not built (`FrontendBundles`)
  ([ADR-1430](../../docs/decisions/1430-end-to-end-suites-run-the-bff-and-the-hosts-built-pages-in-real-browsers-in-their-own-gate.md)).
- 👁 **A suite that starts containers sets `EndToEndContainers` to `true` in its project file.** `./build/e2e.ps1`
  checks for a running Docker engine before it runs such a suite, and a run of suites that set none needs no Docker
  ([ADR-1430](../../docs/decisions/1430-end-to-end-suites-run-the-bff-and-the-hosts-built-pages-in-real-browsers-in-their-own-gate.md)).
- 👁 **Prove a page's policy in the browser.** An init script records every `securitypolicyviolation` event before the
  page's own scripts run, and a test asserts none, no Content-Security-Policy console message, and the status and type
  of what the page fetched (`TypefaceProbe`). Open a page with `WaitUntilState.Load` and wait for the bundle to render:
  a page that polls never reaches `NetworkIdle`
  ([ADR-1430](../../docs/decisions/1430-end-to-end-suites-run-the-bff-and-the-hosts-built-pages-in-real-browsers-in-their-own-gate.md)).
- 👁 **Read a page's font set only once it settles, within a bound.** WebKit can report a family unloaded through
  `document.fonts.check` right after `document.fonts.load` resolves, so load the families again, await
  `document.fonts.ready` and poll `check` until it holds or one deadline passes, and report a load that rejects or never
  resolves as no face loaded, with the reason it failed, so a typeface that is blocked or never loads fails the test
  within the bound and says why (`TypefaceProbe`)
  ([ADR-1430](../../docs/decisions/1430-end-to-end-suites-run-the-bff-and-the-hosts-built-pages-in-real-browsers-in-their-own-gate.md)).
- 👁 **An end-to-end suite is not hermetic by design.** Every host stays on loopback over the run's throwaway
  certificate, the container reaches the host only through `TestcontainersSettings.ExposeHostPortsAsync`, and
  credentials are generated per run
  ([ADR-1430](../../docs/decisions/1430-end-to-end-suites-run-the-bff-and-the-hosts-built-pages-in-real-browsers-in-their-own-gate.md)).
- 👁 **One collection fixture serves all of a suite's tests, and each test gets a fresh browser context from the suite's
  `BrowserPool`**
  ([ADR-1430](../../docs/decisions/1430-end-to-end-suites-run-the-bff-and-the-hosts-built-pages-in-real-browsers-in-their-own-gate.md)).
- 👁 **Browser theories run over `BrowserNames.All` (in `NCode.Identity.EndToEnd.TestSupport`, which the browser suites
  reference):** Chromium and Firefox on every OS, and WebKit except on Windows, because Playwright's Windows WebKit port
  does not use Safari's cookie stack and mishandles `SameSite` and `Secure`
  ([ADR-1430](../../docs/decisions/1430-end-to-end-suites-run-the-bff-and-the-hosts-built-pages-in-real-browsers-in-their-own-gate.md)).
- 👁 **Assert server-side counters as well as browser outcomes, and read an API response through `fetch` in the page.**
  Firefox shows a JSON response in a viewer, so a navigation to it reads nothing
  ([ADR-1430](../../docs/decisions/1430-end-to-end-suites-run-the-bff-and-the-hosts-built-pages-in-real-browsers-in-their-own-gate.md)).
- 👁 **`localhost` and `127.0.0.1` are different sites;** a port never changes a site
  ([ADR-1430](../../docs/decisions/1430-end-to-end-suites-run-the-bff-and-the-hosts-built-pages-in-real-browsers-in-their-own-gate.md)).
- 👁 **A test reads its files, such as an image's build context, from the output directory.** Copy them there with
  `CopyToOutputDirectory` and resolve them from `AppContext.BaseDirectory`. A CI build (`CI=true`) is a
  `ContinuousIntegrationBuild` that maps source paths to `/_/`, so a path found from the source, such as
  `[CallerFilePath]` or Testcontainers' `CommonDirectoryPath.GetProjectDirectory()`, exists only on a developer's
  machine.
- 👁 **Reproduce a pull request's `End-to-end` failure on its merge with `main`.** The check runs on that merge, and
  Dependabot moves the provider image there, so a branch can pass locally against an older provider than the one CI
  runs.
- 👁 **A client that calls Keycloak's Admin API requests the `kc-admin-api` scope.** Keycloak accepts only a token whose
  audience is the realm's Admin API, which that client scope adds, so the realm lists it among the client's
  `optionalClientScopes` and the token request asks for it.
