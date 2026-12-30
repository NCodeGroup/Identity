// Splits the family's two C# instruction files into topic files, moving each rule word for word, and checks that none
// was lost. Run from the repository root:
//   node build/split-csharp-rules.mjs                    splits the files in place
//   node build/split-csharp-rules.mjs --check <commit>   compares every rule with its text at the commit
import { execFileSync } from 'node:child_process';
import { readFileSync, readdirSync, writeFileSync } from 'node:fs';

const DIR = '.github/instructions/';
const PRODUCTION = `${DIR}csharp-production.instructions.md`;
const TESTING = `${DIR}csharp-testing.instructions.md`;
const POWERSHELL = `${DIR}powershell.instructions.md`;

// Each topic: what its file holds, the change that needs it, the files it loads for and its rules, by heading, each
// named by the start of its text. A topic whose name starts with "testing-" comes from the test file.
const TOPICS = {
  "accounts": {
    holds: "passwords, one-time codes and the security effects that follow a committed change",
    when: "sets, judges, hashes or verifies a password or a one-time code, or ends sessions after such a change",
    globs: [
      "src/NCode.Identity.OpenId.Accounts*/**/*.cs",
      "src/**/Passwords/**/*.cs",
      "src/**/*Password*.cs",
    ],
    rules: {
      "": [
        "**A security effect that",
        "**A password is judged by",
        "**Every password verification",
        "**A password is judged, hashed",
        "**A password or one-time",
      ],
    },
  },
  "background": {
    holds: "hosted services, background passes, state every replica shares and guarded outbound calls",
    when: "adds a hosted service, a background pass, a cache another replica must hear about, a coordination record or counter, a property bag, or a fetch of a URL someone else supplies",
    globs: [
      "src/NCode.Identity.Coordination*/**/*.cs",
      "src/NCode.Identity.Dispatch*/**/*.cs",
      "src/NCode.Identity.Events/**/*.cs",
      "src/**/Coordination/**/*.cs",
      "src/**/OutboundHttp/**/*.cs",
      "src/**/Hosting/**/*.cs",
      "src/**/*Service.cs",
      "src/**/*Warmup.cs",
      "src/**/*Worker.cs",
      "src/**/*Check.cs",
      "src/**/*Reconcil*.cs",
      "src/**/*ChangedHandler.cs",
      "src/**/*Announcer.cs",
      "src/**/*Limiter.cs",
      "src/**/*Publisher.cs",
      "src/**/*Leases.cs",
      "src/**/*Loader.cs",
      "src/**/*PropertyBag*.cs",
    ],
    rules: {
      "Hosted services and background passes": [
        "**A background loop treats",
        "**Work proportional to the",
        "**A hosted service whose",
        "**A hosted service that reads",
        "**A start check that needs",
        "**A start step that must",
      ],
      "State every replica shares": [
        "**A change other replicas",
        "**A single-use or freshness",
        "**A record every replica",
        "**A count every replica must",
      ],
      "Outbound calls and shared objects": [
        "**A fetch of a URL a tenant",
        "**A retrieval that concurrent",
        "**A long-lived object owns",
      ],
    },
  },
  "browser": {
    holds: "cookies, HTML pages and the static files of the web apps",
    when: "authenticates a cookie, writes an HTML page or serves a frontend bundle's files",
    globs: [
      "src/NCode.Identity.Bff*/**/*.cs",
      "src/NCode.Identity.OpenId.Authentication.Interactive*/**/*.cs",
      "src/NCode.Identity.ManagementConsole/**/*.cs",
      "src/NCode.Identity.OpenId.Setup*/**/*.cs",
      "src/**/*Html*.cs",
      "src/**/*Page*.cs",
    ],
    rules: {
      "": [
        "**A cookie authentication",
        "**The interactive surface",
        "**A page the bundle draws",
        "**A content-hashed static",
        "**Every HTML page the server",
      ],
    },
  },
  "endpoints": {
    holds: "routes, request binding, management answers, rate limits and OpenAPI documents",
    when: "maps a route, binds a request, answers a problem, limits a caller or contributes to an OpenAPI document",
    globs: [
      "src/**/Endpoints/**/*.cs",
      "src/**/OpenApi/**/*.cs",
      "src/**/RateLimiting/**/*.cs",
      "src/NCode.Identity.RateLimiting*/**/*.cs",
      "src/**/*Endpoint*.cs",
    ],
    rules: {
      "Routes and requests": [
        "**A form body that cannot",
        "**Restrict a caller to some",
        "**Keep CORS off a front-channel",
        "**Build a protocol endpoint",
        "**Protocol endpoints are",
        "**Minimal-API endpoints are",
        "**An API authenticates its",
        "**A response that reveals",
      ],
      "The management API": [
        "**A management route answers",
        "**A management route reads",
      ],
      "Rate limits": [
        "**Every endpoint is rate",
        "**A problem document that",
        "**Public metadata is unmetered,",
      ],
      "OpenAPI": [
        "**A minimal-API handler's",
        "**OpenAPI document contributions",
        "**Never embed secret material",
        "**A renderer builds a `x-www-form-urle",
      ],
    },
  },
  "grants": {
    holds: "client authentication, stored grants, sessions and subjects",
    when: "authenticates a client, issues, spends, rotates or revokes a grant, or ends a session",
    globs: [
      "src/NCode.Identity.OpenId.Authentication*/**/*.cs",
      "src/**/*Grant*.cs",
      "src/**/*Session*.cs",
    ],
    rules: {
      "": [
        "**A client authenticates",
        "**A credential with a stored",
        "**Every grant that issues",
        "**A refresh-token rotation",
        "**A revocation wins a lost",
        "**Change a stored grant's",
        "**When a request and a background",
        "**Background work that runs",
        "**Read a stored grant's payload",
      ],
    },
  },
  "hosts": {
    holds: "the host projects, their commands, probes and posture",
    when: "edits a host's `Program.cs`, a host command, a health probe, HTTP logging or the local-development posture",
    globs: [
      "hosts/**/*.cs",
      "src/NCode.Identity.Server/**/*.cs",
    ],
    rules: {
      "": [
        "**A host `Program.cs` is",
        "**A host command reports",
        "**A host maps its probes",
        "**A host registers HTTP logging",
        "**A host's posture keys on",
      ],
    },
  },
  "jose": {
    holds: "JSON Web Tokens, JSON Web Keys, client certificates and protocol times",
    when: "reads, validates or issues a JWT, reads or writes a JSON Web Key or a client certificate, or reads or stamps a protocol time",
    globs: [
      "src/NCode.Identity.OpenId.Client*/**/*.cs",
      "src/NCode.Identity.OpenId.Authentication*/**/Tokens/**/*.cs",
      "src/NCode.Identity.OpenId.Authentication*/**/Clients/**/*.cs",
      "src/**/ClientCertificates/**/*.cs",
      "src/**/Jwks/**/*.cs",
      "src/**/Keys/**/*.cs",
      "src/**/*Jwt*.cs",
      "src/**/*Jwk*.cs",
      "src/**/*JsonWebKey*.cs",
      "src/**/*Assertion*.cs",
      "src/**/*Claim*.cs",
      "src/**/*Logout*.cs",
      "src/**/*Request*Reader*.cs",
    ],
    rules: {
      "": [
        "**A token the server issued",
        "**Read an RFC 7519 `NumericDate`",
        "**Read a count of seconds",
        "**Stamp an instant that a",
        "**Bound a received JWT's",
        "**Validate a received JWT",
        "**Protect a JWT addressed",
        "**A key in a JOSE header",
        "**Bring a client's key in",
        "**Read and write every JSON",
        "**Read a client's certificate",
        "**Give a typed `Claim` its",
      ],
    },
  },
  "packages": {
    holds: "package references, the recorded public API, `DefaultRegistration.cs` and versions",
    when: "adds a package or a project reference, adds, renames or removes a public member, or registers a service",
    globs: [
      "src/**/*.csproj",
      "src/**/PublicAPI.*.txt",
      "src/**/DefaultRegistration.cs",
      "src/**/*Registration*.cs",
      "version.json",
    ],
    rules: {
      "Package references": [
        "**No cross-assembly `InternalsVisibleT",
        "**An implementation package",
        "**An `.Abstractions` package",
      ],
      "The recorded public API": [
        "The public surface is deliberate",
      ],
      "Registration": [
        "**A package registers its",
        "**A registration that supersedes",
        "**The package that owns a",
      ],
      "Versions and symbols": [
        "Versioning is stamped by",
        "Packages are **source-linked",
        "**Package versions live centrally**",
      ],
    },
  },
  "persistence": {
    holds: "Entity Framework Core models, stores, migrations and stored documents",
    when: "edits an entity, a store, a migration, a query that crosses tenants or a document stored at rest",
    globs: [
      "src/NCode.Identity.*Persistence*/**/*.cs",
      "src/**/Stores/**/*.cs",
      "src/**/*Store.cs",
      "hosts/*Database/**/*.cs",
      "hosts/*MigrationService/**/*.cs",
      "hosts/*GlobalDirectory.Host/**/*.cs",
    ],
    rules: {
      "": [
        "**A persisted-at-rest payload",
        "**An evolving set of optional",
        "**A store reports a lost",
        "**A query that reads across",
        "**Every stored row is keyed",
        "**A write that a background",
        "**Deleting an owner removes",
        "**An Entity Framework store",
        "**An EF Core model change",
        "**Every migration passes",
        "**Raw SQL in the EF model",
        "**Push store filtering into",
      ],
    },
  },
  "secrets": {
    holds: "secret bytes and text, buffers and binary encodings",
    when: "handles a key, a secret, a password or a token as bytes or text, encodes binary text, or rents or allocates a buffer",
    globs: [
      "src/NCode.Identity.Secrets*/**/*.cs",
      "src/NCode.Identity.Cryptography*/**/*.cs",
      "src/NCode.Identity.OpenId.Accounts*/**/*.cs",
      "src/NCode.Identity.OpenId.Client/**/*.cs",
      "src/NCode.Identity.OpenId.Authentication/Tokens/**/*.cs",
      "src/NCode.Identity.Bff/Sessions/**/*.cs",
      "src/**/Passwords/**/*.cs",
      "src/**/Protection/**/*.cs",
      "src/**/SecretProtection/**/*.cs",
      "src/**/KeyWrapping/**/*.cs",
      "src/**/*Secret*.cs",
      "src/**/*Protector*.cs",
      "src/**/*Credential*.cs",
      "src/**/*Digest*.cs",
    ],
    rules: {
      "": [
        "**Handle credential and secret",
        "**Use the rental helper for",
        "**Zero a secret `stackalloc`",
        "**Binary text goes only through",
        "**Encode and decode text",
        "**Prefer `Span<byte>` / `ReadOnlyMemor",
        "**Allocate a `byte[]` only",
        "**Parse a fixed-segment token",
        "**Sensitive text is never",
        "**Cryptographic and numeric",
      ],
    },
  },
  "settings": {
    holds: "setting descriptors, scopes, security profiles and coherence rules",
    when: "adds or reads a setting, resolves effective settings, or stores a settings document",
    globs: [
      "src/NCode.Identity.Settings*/**/*.cs",
      "src/**/Settings/**/*.cs",
      "src/**/*Setting*.cs",
      "src/**/*Coherence*.cs",
      "src/**/*SecurityProfile*.cs",
      "src/NCode.Identity.OpenId.Core/Platform/**/*.cs",
      "src/NCode.Identity.OpenId.Core/Teams/**/*.cs",
      "src/NCode.Identity.OpenId.Core/Tenants/**/*.cs",
      "src/NCode.Identity.OpenId.Management/Endpoints/**/*.cs",
      "src/NCode.Identity.OpenId.Management/Promotions/**/*.cs",
    ],
    rules: {
      "": [
        "**A stored settings document is",
        "**A relationship between",
        "**Options validation never",
        "**State derived from settings",
        "**Setting names are a closed",
        "**A setting declares its",
        "**A security profile binds",
        "**A setting declares the",
        "**A capability the server",
        "**A value nobody chose sits",
        "**Sibling scopes combine;",
        "**A stored settings document that",
      ],
    },
  },
  "telemetry": {
    holds: "log messages, event IDs, metrics and traces",
    when: "adds a log message, an event ID, an instrument, a metric attribute or a span",
    globs: [
      "src/**/Logging/**/*.cs",
      "src/**/Metrics/**/*.cs",
      "src/**/*Metric*.cs",
      "src/**/*Tracing*.cs",
      "src/**/*Activity*.cs",
      "src/NCode.Identity.AspNetCore.OpenTelemetry/**/*.cs",
    ],
    rules: {
      "Logging": [
        "**A library never registers",
        "**Log through source-generated",
        "**A shipping package never",
        "**A message template is a",
        "**Event IDs are named `const`s",
        "**Every runtime package is",
      ],
      "Metrics": [
        "**Measure a signal once,",
        "**Create meters through `IMeterFactory",
        "**Only `NCode.Identity.AspNetCore.Open",
        "**An event adds metric dimensions",
        "**Name instruments and attributes",
        "**A metric attribute's value",
        "**Test every instrument with",
        "**A new or renamed instrument",
      ],
      "Traces": [
        "**Trace only your own mechanisms,",
      ],
    },
  },
  "testing-end-to-end": {
    holds: "the end-to-end suites and their support projects",
    when: "adds or edits an end-to-end suite",
    globs: [
      "tests/*EndToEnd*/**/*.cs",
      "tests/NCode.Identity.Frontend.TestSupport/**/*.cs",
    ],
    rules: {
      "": [
        "**A suite is a `*.EndToEnd.Tests`",
        "**A project under `tests/`",
        "**Host a Blazor Web App through",
        "**Host an NCode host through",
        "**A suite that serves built",
        "**A suite that starts containers",
        "**Prove a page's policy in",
        "**Read a page's font set",
        "**An end-to-end suite is",
        "**One collection fixture",
        "**Browser theories run over",
        "**Assert server-side counters",
        "**`localhost` and `127.0.0.1`",
        "**A test reads its files,",
        "**Reproduce a pull request's",
        "**A client that calls Keycloak's",
      ],
    },
  },
  "testing-host": {
    holds: "tests over a database, a served host or a protocol flow",
    when: "reads or writes through a store, starts a host or drives a protocol flow",
    globs: [
      "tests/NCode.Identity.OpenId.Integration.Tests/**/*.cs",
      "tests/*Persistence*/**/*.cs",
      "tests/*Database*/**/*.cs",
      "tests/*GlobalDirectory*/**/*.cs",
      "tests/*Accounts*/**/*.cs",
      "tests/NCode.Identity.Server.Tests/**/*.cs",
      "tests/NCode.Identity.ManagementConsole.Tests/**/*.cs",
    ],
    rules: {
      "": [
        "**Store and EF behavior is",
        "**A handler that writes through",
        "**EF InMemory enforces no",
        "**EF Core's SQLite provider",
        "**Name an EF InMemory database",
        "**A test that adds an entity",
        "**A lost race through the",
        "**Build a stored grant's",
        "**Seed a settings document",
        "**Make a served tenant's",
        "**A global query filter is",
        "**Data-protection integration",
        "**Each `HostApplicationFactory`",
        "**Never assert a startup",
        "**The integration host is",
        "**The integration host logs",
        "**A directly built host that",
        "**Prove that composition",
        "**A test host pins an issuer",
        "**The integration host runs",
        "**The integration host seeds",
        "**Configuration the composition",
        "**A test that needs a tenant",
        "**Seed through the provider",
        "**Drive the authorization",
        "**Call the management API",
        "**Drive the device flow through",
        "**Post an interactive form",
        "**Prove a page's security",
        "**Prove a header that depends",
        "**A password a test sets",
        "**Prove an equal-time verification",
        "**Test the ASP.NET Core Identity",
        "**Assert a URI the server",
        "**A private-use redirect",
        "**Seed a client registered",
        "**Drive the protocol client",
        "**Run DPoP end to end with",
        "**Read the logout token the",
        "**Serve revocation data through",
        "**Test a contract with an",
        "**Change configuration at",
      ],
    },
  },
};
const POWERSHELL_RULES = ["**`dod.ps1` prints its stage", "**A `build/*.ps1` script"];

// The words a moved rule changes because the text it points at is in another file.
const EDITS = [
  ['`DefaultRegistration.cs` (§4) and referenced', '`DefaultRegistration.cs` (below) and referenced'],
  ['carries the `[JsonExtensionData]` bag above so', 'carries a `[JsonExtensionData]` bag so'],
  ['is defined once (§6).', 'is defined once (`csharp-production.instructions.md` §6).'],
  ['and the public API §2), and', 'and the public API, `csharp-production.instructions.md` §2), and'],
  ['are pure contracts (§2) with', 'are pure contracts with'],
  ['clean-code rules above,', 'clean-code rules of `csharp-production.instructions.md` §6,'],
  ['[Persistence & integration tests](#persistence--integration-tests)', '[Other practices](#other-practices)'],
];

const read = (path) => readFileSync(path, 'utf8');
const flat = (text) => text.replace(/\s+/g, ' ').trim();
const nameOf = (topic) => (topic === 'jose' ? 'JOSE' : topic.replaceAll('-', ' '));
const titleOf = (line) => line.replace(/^- (?:(?:✅\/👁|✅|👁|⏳|⚠️) )?/u, '');

// The file as blocks: a rule, from its "- " line to the next line that starts at the margin, or any other text.
function blocksOf(text) {
  const blocks = [];
  let fenced = false;
  for (const line of text.split('\n')) {
    if (line.startsWith('```')) fenced = !fenced;
    const rule = !fenced && line.startsWith('- ');
    const last = blocks.at(-1);
    const continues = last && (last.rule ? !rule && /^(\s|$)/.test(line) : !rule);
    if (continues) last.lines.push(line);
    else blocks.push({ rule, lines: [line] });
  }
  return blocks;
}

const rulesOf = (text) => blocksOf(text).filter((b) => b.rule).map((b) => b.lines.join('\n').trimEnd());

function edited(rule) {
  return EDITS.reduce((text, [from, to]) => text.replace(from, to), rule);
}

function split() {
  const sources = { [PRODUCTION]: blocksOf(read(PRODUCTION)), [TESTING]: blocksOf(read(TESTING)) };
  const take = (path, title) => {
    const found = sources[path].filter((b) => b.rule && !b.taken && titleOf(b.lines[0]).startsWith(title));
    if (found.length !== 1) throw new Error(`${path}: ${found.length} rules start with "${title}"`);
    found[0].taken = true;
    return edited(found[0].lines.join('\n').trimEnd());
  };

  for (const [name, topic] of Object.entries(TOPICS)) {
    const test = name.startsWith('testing-');
    const base = test ? 'csharp-testing' : 'csharp-production';
    const parts = Object.entries(topic.rules).map(([heading, titles]) =>
      [...(heading ? [`## ${heading}`, ''] : []), ...titles.map((t) => take(test ? TESTING : PRODUCTION, t))].join('\n'));
    const file = `${DIR}csharp-${name}.instructions.md`;
    writeFileSync(file, `---
description: "NCode.Identity C# conventions for ${topic.holds.replaceAll('`', '')}."
applyTo: "${topic.globs.join(',')}"
---

# C# conventions: ${nameOf(name)}

NCode.Identity's rules for ${topic.holds}. They add to [\`${base}.instructions.md\`](${base}.instructions.md), whose legend and precedence they share.

${parts.join('\n\n')}
`);
    writeFileSync(`.claude/rules/csharp-${name}.md`, `---
paths:
${topic.globs.map((g) => `  - "${g}"`).join('\n')}
---

# C# Conventions: ${nameOf(name)}

Before editing a file these paths name, read \`${file}\` and follow it. It holds this repository's rules for ${topic.holds}, shared with GitHub Copilot.
`);
  }

  const scripts = POWERSHELL_RULES.map((t) => take(PRODUCTION, t));
  writeFileSync(POWERSHELL, `${read(POWERSHELL).trimEnd()}\n${scripts.join('\n')}\n`);
  for (const [path, blocks] of Object.entries(sources)) writeFileSync(path, core(path, blocks));
}

// The index of the topics that came from a file, which goes right before its first section.
function index(test) {
  const lines = Object.entries(TOPICS)
    .filter(([name]) => name.startsWith('testing-') === test)
    .map(([name, t]) => `- [\`csharp-${name}.instructions.md\`](csharp-${name}.instructions.md), when the change ${t.when}.`);
  return `## Topic files

This file holds the rules that govern every ${test ? 'test' : 'production'} file. A rule that governs one kind of code is in a topic file, which loads by itself when a file its \`applyTo\` names is touched. A path doesn't show all that a change does, so before a change that a line below describes, read that file, whichever file the change is in:

${lines.join('\n')}

Put a new rule in the topic file whose code it governs, and here only when it governs every ${test ? 'test' : 'production'} file. Give a topic that fits none of them a file of its own, with a \`.claude/rules/\` file of the same name and paths and a line above.

`;
}

function core(path, blocks) {
  // A moved rule keeps the blank line and heading that follow it, which belong to the next section.
  const kept = blocks.map((b) => (b.taken ? b.lines.join('\n').slice(b.lines.join('\n').trimEnd().length + 1) : edited(b.lines.join('\n'))));
  const joined = kept.filter((t) => t !== '').join('\n').replace(/([^\n])\n(#{2,3} )/g, '$1\n\n$2');
  const text = `${joined.replace(/\n{3,}/g, '\n\n').trimEnd()}\n`;
  if (path === TESTING) {
    return text
      .replace('## Nested calls\n', () => `${index(true)}## Nested calls\n`)
      .replace('## Persistence & integration tests\n', '## Other practices\n')
      .replace(/\n## End-to-end tests\n+$/, '\n');
  }
  return text
    .replace('---\n\n## 1. ', () => `---\n\n${index(false)}## 1. `)
    .replace(/## 8\. Provenance & versioning\n+/, `$&The rules on versions, symbols and package references are in [\`csharp-packages.instructions.md\`](csharp-packages.instructions.md).\n\n`)
    .replace(/## 11\. Logging & metrics\n+/, `$&The rules on log messages, event IDs, metrics and traces are in [\`csharp-telemetry.instructions.md\`](csharp-telemetry.instructions.md); one governs every message:\n\n`)
    .replace(/### Metrics\n+### Traces\n+/, '');
}

function check(commit) {
  const show = (path) => execFileSync('git', ['show', `${commit}:${path}`], { encoding: 'utf8', maxBuffer: 1 << 26 });
  const count = (rules) => rules.reduce((m, r) => m.set(r, (m.get(r) ?? 0) + 1), new Map());
  const before = count([PRODUCTION, TESTING, POWERSHELL].flatMap((p) => rulesOf(show(p))).map((r) => flat(edited(r))));
  const names = readdirSync(DIR).filter((f) => /^(?:csharp-|powershell)/.test(f) && f !== 'csharp-tests.instructions.md');
  const after = count(names.flatMap((f) => rulesOf(read(DIR + f))).map(flat));
  const lost = [...before].filter(([r, n]) => after.get(r) !== n);
  const added = [...after].filter(([r]) => !before.has(r) && !r.startsWith('- [`csharp-'));
  for (const [r] of lost) console.log(`LOST ${r.slice(0, 120)}`);
  for (const [r] of added) console.log(`ADDED ${r.slice(0, 120)}`);
  console.log(`${before.size} rules at ${commit}, ${lost.length} lost, ${added.length} added`);
  return lost.length || added.length ? 1 : 0;
}

const [mode, commit] = process.argv.slice(2);
if (mode === '--check') process.exitCode = check(commit);
else split();
