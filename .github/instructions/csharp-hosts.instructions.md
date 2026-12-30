---
description: "NCode.Identity C# conventions for the host projects, their commands, probes and posture."
applyTo: "hosts/**/*.cs,src/NCode.Identity.Server/**/*.cs"
---

# C# conventions: hosts

NCode.Identity's rules for the host projects, their commands, probes and posture. They add to
[`csharp-production.instructions.md`](csharp-production.instructions.md), whose legend and precedence they share.

- 👁 **A host `Program.cs` is composition-only** — template
  [DI Registration and Extension Methods](csharp.instructions.md#di-registration-and-extension-methods), and the
  most-repeated review miss here. Developer-only helpers for the OpenID server live beside their siblings in
  [`NCode.Identity.Server/DevelopmentEnvironment/`](../../src/NCode.Identity.Server/DevelopmentEnvironment)
  (`AddDeveloperKeyPruning`/`GetDeveloperKeysOptions`, `AddDeveloperCors`/`UseDeveloperCors`) behind the server's
  turnkey surface, the production signing key is a host input, and the host makes one
  `ConfigureKestrel(k => k.ConfigureHttpsDefaults(...))` call that holds every HTTPS default, such as the reference
  host's `AllowAnyClientCertificate()` for mutual TLS
  ([ADR-1202](../../docs/decisions/1202-fapi-1-0-advanced-is-a-registered-profile-and-only-a-request-objects-parameters-count.md)).
- 👁 **A host command reports every failure as its exit code.** A command that a host's entry point dispatches (`setup`,
  `secret-protection`, the directory host's `migrate`) catches every exception while its cancellation token is not
  cancelled, logs it at Error and returns `1`, so `Main` returns and the process ends. An exception that escapes `Main`
  leaves the end of the process to the runtime's crash path, which does not end a process that runs as PID 1 in its
  container, as the hosts' images run `dotnet`
  ([dotnet/runtime#112580](https://github.com/dotnet/runtime/issues/112580)), so a Job would run until its deadline.
- 👁 **A host maps its probes with `MapHealthProbes()`** (`NCode.Identity.AspNetCore`), and a package tags a check a
  replica cannot serve without with `HealthCheckTags.Readiness` (`NCode.Identity.Registration`)
  ([ADR-1456](../../docs/decisions/1456-the-hosts-map-their-health-probes-through-one-general-helper.md)).
- 👁 **A host registers HTTP logging with `AddGuardedHttpLogging()` and calls `UseHttpLogging()` right after
  `UseRouting()`** (`NCode.Identity.AspNetCore`). Nothing sets a body, query or trailer field or allow-lists a
  credential header on `HttpLoggingOptions` (the host refuses to start); an endpoint opts in to its own body with
  `WithRequestBodyLogging()` or `WithResponseBodyLogging()`, and a package marks every route group whose bodies carry
  credentials or personal data with `WithConfidentialBodies()`
  ([ADR-1503](../../docs/decisions/1503-http-logging-writes-a-body-only-for-an-endpoint-that-opts-in-and-never-for-one-that-carries-credentials.md)).
- 👁 **A host's posture keys on `LocalDevelopment:Enabled`, never on the host environment's name; where the template's
  `csharp.instructions.md` says "outside Development" or "In Production", read "unless `LocalDevelopment:Enabled`"**
  ([ADR-1370](../../docs/decisions/1370-a-host-runs-the-deployment-posture-unless-configured-for-local-development-and-always-names-its-root-key-provider.md)).
