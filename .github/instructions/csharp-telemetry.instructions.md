---
description: "NCode.Identity C# conventions for log messages, event IDs, metrics and traces."
applyTo: "src/**/Logging/**/*.cs,src/**/Metrics/**/*.cs,src/**/*Metric*.cs,src/**/*Tracing*.cs,src/NCode.Identity.AspNetCore.OpenTelemetry/**/*.cs"
---

# C# conventions: telemetry

NCode.Identity's rules for log messages, event IDs, metrics and traces. They add to
[`csharp-production.instructions.md`](csharp-production.instructions.md), whose legend and precedence they share.

## Logging

- 👁 **A library never registers or removes a logging provider** — template [Logging](csharp.instructions.md#logging);
  the reference hosts log with `builder.Logging.ClearProviders().AddConsole().AddEventSourceLogger()`
  ([project-template ADR-0115](../../docs/decisions/project-template/0115-a-host-logs-to-standard-output.md)).
- 👁 **Log through source-generated `[LoggerMessage]` methods** in `Logging/Log.cs` — template
  [Logging](csharp.instructions.md#logging); mark the `Log` class `[ExcludeFromCodeCoverage]` (generated plumbing).
- ✅ **A shipping package never switches off its consumers' `[LoggerMessage]` generator** — `Directory.Build.targets`
  fails the build of a packable project that depends on `Microsoft.Extensions.Telemetry.Abstractions` (which
  `Microsoft.Extensions.Http.Resilience` brings) or sets `DisableMicrosoftExtensionsLoggingSourceGenerator`; bound
  outbound calls with `Polly.Core` instead. See
  [ADR-1385](../../docs/decisions/1385-no-shipping-package-replaces-its-consumers-logging-generator-or-carries-microsoft-extensions-http-resilience.md).
- 👁 **A message template is a constant with named placeholders** — template [Logging](csharp.instructions.md#logging);
  a value that also feeds an error or a response is defined once (`csharp-production.instructions.md` §6).
- 👁 **Event IDs are named `const`s in a per-package `Logging/EventIds.cs`** — template
  [Logging](csharp.instructions.md#logging): an `internal static class EventIds` with a `private const int Base` set to
  the package's band (below) and one `public const int` per event, `Base + n`, named exactly as its `[LoggerMessage]`
  method. An added constant carries a `///` summary that names the event it identifies ("Identifies the warning that …")
  — template [XML Documentation](csharp.instructions.md#xml-documentation).
- 👁 **Every runtime package is pre-assigned a disjoint 1000-wide Event-ID band** in the registry below; a package
  starts using its band when it adds its first log. An `EventId` only has to be unique within an `ILogger<T>` category,
  but a family-wide band makes it **globally unique across packages**, so an operator's log filter or alert keys on a
  stable number regardless of which assembly emitted it. IDs are **append-only** — never renumber or reuse a shipped
  value (same discipline as enum members and the public API, `csharp-production.instructions.md` §2), and a band, once
  assigned, is never renumbered. Until the first stable release no ID has shipped: the ID of a removed event is free,
  and no comment reserves it
  ([ADR-1025](../../docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
  `*.Abstractions` packages are pure contracts with no behavior, so they never log and get no band. A **new** runtime
  package added to the family claims the next free band and **adds a row here**:

    | Band            | Package                                             |
    | --------------- | --------------------------------------------------- |
    | `1000`–`1999`   | `NCode.Identity.OpenId.Core`                        |
    | `2000`–`2999`   | `NCode.Identity.OpenId.Authentication`              |
    | `3000`–`3999`   | `NCode.Identity.OpenId.Management`                  |
    | `5000`–`5999`   | `NCode.Identity.OpenId.Persistence.EntityFramework` |
    | `6000`–`6999`   | `NCode.Secrets`                                     |
    | `7000`–`7999`   | `NCode.Identity.Secrets.Persistence`                |
    | `8000`–`8999`   | `NCode.Jose`                                        |
    | `9000`–`9999`   | `NCode.Jwt`                                         |
    | `10000`–`10999` | `NCode.Identity.Settings`                           |
    | `11000`–`11999` | `NCode.Identity.Registration`                       |
    | `12000`–`12999` | `NCode.Identity.Server`                             |
    | `13000`–`13999` | `NCode.Identity.OpenId.Host`                        |
    | `14000`–`14999` | `NCode.Identity.Events`                             |
    | `15000`–`15999` | `NCode.Identity.Dispatch`                           |
    | `18000`–`18999` | `NCode.Identity.OpenId.Client`                      |
    | `19000`–`19999` | `NCode.Identity.Bff`                                |
    | `20000`–`20999` | `NCode.Identity.OpenId.Host.MigrationService`       |
    | `21000`–`21999` | `NCode.Jwt.SdJwt`                                   |
    | `22000`–`22999` | `NCode.Cose`                                        |
    | `23000`–`23999` | `NCode.Cwt`                                         |
    | `24000`–`24999` | `NCode.Identity.Bff.Blazor.Client`                  |
    | `25000`–`25999` | `NCode.Identity.Bff.Blazor`                         |
    | `26000`–`26999` | `NCode.Identity.Claims`                             |
    | `27000`–`27999` | `NCode.Identity.Cryptography`                       |
    | `28000`–`28999` | `NCode.Identity.AspNetCore`                         |
    | `29000`–`29999` | `NCode.Identity.OpenId.Setup`                       |
    | `30000`–`30999` | `NCode.Identity.OpenId.Host.Database`               |
    | `31000`–`31999` | `NCode.Identity.OpenId.GlobalDirectory`             |
    | `32000`–`32999` | `NCode.Identity.Mail`                               |
    | `33000`–`33999` | `NCode.Identity.Mail.Smtp`                          |
    | `34000`–`34999` | `NCode.Identity.Mail.Mime`                          |
    | `35000`–`35999` | `NCode.Identity.Mail.AmazonSes`                     |
    | `36000`–`36999` | `NCode.Identity.OpenId.GlobalDirectory.Host`        |
    | `37000`–`37999` | `NCode.Identity.OpenId.GlobalDirectory.Server`      |
    | `38000`–`38999` | `NCode.Identity.Coordination`                       |
    | `39000`–`39999` | `NCode.Identity.RateLimiting`                       |
    | `40000`–`40999` | `NCode.Identity.OpenId.Accounts.Authentication`     |
    | `41000`–`41999` | `NCode.Identity.OpenId.Authentication.Interactive`  |
    | `42000`–`42999` | `NCode.Identity.OpenId.Connections.OpenIdConnect`   |

## Metrics

- 👁 **Measure a signal once, through its owner** — template
  [Metrics and Traces](csharp.instructions.md#metrics-and-traces) and
  [ADR-1197](../../docs/decisions/1197-telemetry-has-one-owner-per-signal-bounded-attributes-and-spans-that-mirror-their-histograms.md):
  enrich `http.server.request.duration` through `IHttpMetricsTagsFeature`, count domain outcomes through the event
  seam's counter, and add a family instrument only for a mechanism such as rate limiting.
- 👁 **Create meters through `IMeterFactory`** — template
  [Metrics and Traces](csharp.instructions.md#metrics-and-traces); a package's instruments live in one internal
  `…Metrics` singleton, and a meter name starts with `NCode.Identity.`, so the host's `AddOpenTelemetryMetrics`
  subscribes to it without a change.
- 👁 **Only `NCode.Identity.AspNetCore.OpenTelemetry` references the OpenTelemetry SDK** — a library package records
  through `System.Diagnostics.Metrics` alone, and only a host references that opt-in package; the build fails any other
  shipping package whose references hold an OpenTelemetry package
  ([ADR-1197](../../docs/decisions/1197-telemetry-has-one-owner-per-signal-bounded-attributes-and-spans-that-mirror-their-histograms.md)).
- 👁 **An event adds metric dimensions by implementing `ISupportMetricAttributes`**, never through a counter at its call
  site; an endpoint tags the request through `OpenIdMetricAttributes.Add`.
- 👁 **Name instruments and attributes `ncode.identity.{area}.…`** — template
  [Metrics and Traces](csharp.instructions.md#metrics-and-traces); counts use a `{noun}` unit.
- 👁 **A metric attribute's value comes from a vocabulary the server controls** — template
  [Metrics and Traces](csharp.instructions.md#metrics-and-traces); a tenant, client, subject or address is never one.
- 👁 **Test every instrument with `MetricCollector<T>`** — template
  [Metrics and Traces](csharp.instructions.md#metrics-and-traces).
- 👁 **A new or renamed instrument or attribute updates `docs/site/reference/metrics.mdx`,
  [the metrics reference](https://identity.ncode.io/reference/metrics/)** in the same change — template
  [Metrics and Traces](csharp.instructions.md#metrics-and-traces).

## Traces

- 👁 **Trace only your own mechanisms, through one `ActivitySource` named like your meter** — template
  [Metrics and Traces](csharp.instructions.md#metrics-and-traces) and
  [ADR-1197](../../docs/decisions/1197-telemetry-has-one-owner-per-signal-bounded-attributes-and-spans-that-mirror-their-histograms.md);
  a span never carries a handle, subject or client id either.
