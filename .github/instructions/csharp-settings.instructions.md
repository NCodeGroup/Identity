---
description: "NCode.Identity C# conventions for setting descriptors, scopes, security profiles and coherence rules."
applyTo: "src/NCode.Identity.Settings*/**/*.cs,src/**/Settings/**/*.cs,src/**/*Setting*.cs,src/**/*Coherence*.cs,src/**/*SecurityProfile*.cs,src/NCode.Identity.OpenId.Core/Platform/**/*.cs,src/NCode.Identity.OpenId.Core/Teams/**/*.cs,src/NCode.Identity.OpenId.Core/Tenants/**/*.cs,src/NCode.Identity.OpenId.Management/Endpoints/**/*.cs,src/NCode.Identity.OpenId.Management/Promotions/**/*.cs"
---

# C# conventions: settings

NCode.Identity's rules for setting descriptors, scopes, security profiles and coherence rules. They add to
[`csharp-production.instructions.md`](csharp-production.instructions.md), whose legend and precedence they share.

- 👁 **A stored settings document is a JSON object, and the empty object is one with no settings.** Code that stores a
  settings document with no settings writes `JsonElements.EmptyObject`, never a JSON `null`, and a management create
  stores its request's `settings` through `ToJsonObject`, which turns a `null` into `{}`. A reader of a stored
  document's raw JSON, such as a tenant-limit check, takes a document of any other kind as unreadable
  ([ADR-1139](../../docs/decisions/1139-setting-names-are-a-closed-vocabulary-changed-outright-and-settings-the-server-cannot-honor-fail-loudly.md)).
- 👁 **A relationship between a client's settings is a registered coherence rule.** When a value a client registers must
  be permitted by another of its effective settings, or may require one, add an `IClientCoherenceRule` with
  `TryAddEnumerable`. The rule reads a `ClientCoherenceContext` (the client's registered and its effective settings; a
  value a ceiling drops is visible only in the registered settings) and reports a missing companion with
  `ClientCoherenceViolation.Missing`. Every entry point that stores a client, a configuration seeder through
  `SeededClientValidator` included, and every platform, team or tenant settings change checks it with
  `IClientCoherenceValidator.Validate(tenantSettings, clientSettings)`; never add the check to one caller
  ([ADR-1206](../../docs/decisions/1206-a-clients-settings-are-checked-by-registered-coherence-rules-wherever-they-are-written-or-bounded.md)).
  List a tenant's incoherent clients, in a report or a background pass, only through `IClientCoherenceReporter`, which
  checks one page under the tenant's scope and reports a document the rules cannot read as
  `IncoherentClient.DocumentError`
  ([ADR-1245](../../docs/decisions/1245-management-requests-list-incoherent-clients-name-unreadable-stored-settings-and-let-a-write-repair-them.md)).
  A value the client registers in a setting whose merge is a meet (`SettingDescriptor.HasMeetMerge`: `Min`, `And`,
  `Intersect`) must survive into its effective settings, so a ceiling that lowers it is a violation, never a silent
  clamp, while a join only raises a value to a parent's floor and is never reported
  ([ADR-1206](../../docs/decisions/1206-a-clients-settings-are-checked-by-registered-coherence-rules-wherever-they-are-written-or-bounded.md)).
  A settings write that walks the stored clients logs and skips a document the settings vocabulary cannot honor and
  never counts it as a violation the change introduces
  ([ADR-1245](../../docs/decisions/1245-management-requests-list-incoherent-clients-name-unreadable-stored-settings-and-let-a-write-repair-them.md)).
- 👁 **Options validation never constructs a strategy that has dependencies.** `IOptions<OpenIdOptions>.Value` runs
  every `IValidateOptions<OpenIdOptions>`, which read the setting-descriptor catalog, so every setting data source, and
  every catalog it consults to name a domain (the client-authentication method descriptors, the redirect URI kinds, the
  security profiles), is built from dependency-free registrations; resolving a strategy with dependencies there builds
  its whole graph inside options validation and deadlocks composition when a constructor on that path reads `Value`.
  When a vocabulary's members are strategies, register a descriptor beside each one and check at composition that they
  correspond
  ([ADR-1145](../../docs/decisions/1145-a-client-authenticates-only-with-its-registered-method-which-a-registered-descriptor-names.md)).
- 👁 **State derived from settings converges by reconciliation, not by replaying an event.** A background pass reads the
  current state and repairs what differs, so a pass that a restart interrupted is run again and nothing depends on a
  queued job that a restart loses. Record durably what the pass reconciled against — the input itself beside its
  fingerprint (`PersistedTeam.ReconciledSettings`, `ReconciledSettingsFingerprint`) — and let each handler compare it
  with the current input (`ReconcileTeamSettingsCommand.PreviousSettings`) to skip what the change cannot affect,
  reconciling everything when there is nothing to compare with. Mark the record stale in the unit of work that changes
  its input, discard the compared input when a second change arrives before the first was reconciled, write the record
  alone so it never overwrites a concurrent write, and create a coordination record keyed by the input's version so one
  replica runs each pass
  ([ADR-1412](../../docs/decisions/1412-a-settings-change-reaches-every-replica-at-once-and-is-reconciled-per-team-against-what-changed.md)).
- 👁 **Setting names are a closed vocabulary.** Every setting a platform, team, tenant, client, or resource server
  carries has a registered `SettingDescriptor`, contributed through `ICollectionDataSource<SettingDescriptor>` by the
  package that reads or writes it; never read or write a setting through an ad-hoc `new SettingKey<T>("…")` without a
  descriptor. Settings are rejected wherever they enter — configuration on start, management writes
  (`ISettingSerializer.ValidateSettings` → `400`), and stored documents on read (fail closed). Until the first stable
  release ([#535](https://github.com/NCodeGroup/Identity/issues/535)), retiring, renaming, narrowing the scopes of a
  setting, or narrowing its domain edits its descriptor and writes no data migration: each host database context has one
  re-scaffolded `InitialCreate` that holds no data, and a stored document that names an unregistered setting or holds a
  value outside its domain fails closed
  ([ADR-1180](../../docs/decisions/1180-each-host-contexts-migrations-run-before-the-rollout-and-only-expand-the-schema.md)).
  A value that is metadata rather than a runtime control (RFC 7591 `client_name`, `contacts`) is still a registered
  setting. No descriptor stays registered for a name nothing reads, and a management request that loads a stored
  document naming an unregistered setting answers `409`. See
  [ADR-1139](../../docs/decisions/1139-setting-names-are-a-closed-vocabulary-changed-outright-and-settings-the-server-cannot-honor-fail-loudly.md).
- 👁 **A setting declares its domain, not only its type.** Give every descriptor whose type admits values the server
  would not honor a `Rule` (`SettingRules.OneOf`/`EmptyOr`/`AtLeast`/`Between`/`Each`/`Must`): an enumerated string is a
  `OneOf`, a lifetime or interval is at least one second, a timeout is positive, a list applies `Each` to its values,
  and a domain defined by registered strategies (security profiles, algorithms, client-authentication handlers) consults
  them with a `Must` predicate or a `OneOf` built from their names. Check a shape the way the runtime uses the value (a
  URI written with its scheme, a host exactly as `Uri.Host` reports it). The rule is enforced at every entry point
  alongside the name and type — configuration, management writes, dynamic client registration and seeders (validate the
  document before storing it), and stored documents (fail closed); it is **not** checked by `ISettingCollection.Set`, so
  a code-set value is trusted and a descriptor's `Default` must satisfy its own rule (a composed-server test pins it). A
  protocol value whose parts are unordered — a `response_type` such as `code id_token` — is a **whole value** stored,
  advertised, and compared in **one canonical form** (parts in ordinal order, single-space separated), which the rule
  enumerates; wire input is canonicalized at the protocol boundary before it is compared, never by a lenient setting
  reader, and is never split back into its parts to be enforced piecewise. See
  [ADR-1140](../../docs/decisions/1140-setting-values-are-validated-against-their-domain-not-only-their-type.md) and
  [ADR-1141](../../docs/decisions/1141-a-response-type-is-a-whole-value-and-the-listed-values-alone-control-front-channel-tokens.md).
- 👁 **A security profile binds every scope below the one that selects it.** Outside the live providers, resolve a
  scope's effective settings only through `IEffectiveSettingsResolver`. Use `Resolve(parent, scope, document)`, the
  platform's committed one with `ResolvePlatformAsync`, and a team's effective settings with `ResolveTeamAsync`. Never
  hand-merge a deserialized document, and never take platform settings from this replica's poll for a seed or a check.
  Only the platform factory and the root settings source call the catalog directly
  ([ADR-1204](../../docs/decisions/1204-a-scopes-effective-settings-are-resolved-by-one-service-and-previewed-through-the-management-api.md)).
  `security_profiles` accumulates down the cascade (`Union`), so enforcement evaluates the requirements of every profile
  in the effective settings and never picks "the" profile. A profile contributes its ceiling through
  `ISecurityProfileCeilingBuilder`, which accepts only a setting whose merge is a lattice operation
  (`SettingDescriptor.HasLatticeMerge`); a setting a profile must constrain gets a lattice merge, never a projection
  (`Replace`/`Keep`), which a child would override or which would ignore the ceiling. See
  [ADR-1148](../../docs/decisions/1148-a-scope-selects-security-profiles-that-accumulate-down-the-cascade-as-ceilings-defaults-and-requirements.md).
- 👁 **A setting declares the scopes it applies to.** Every descriptor sets the required `AppliesTo` — the names of the
  scopes whose effective settings the runtime reads it from (`OpenIdSettingScopes.Tenant` for discovery and the
  tenant-wide services, `.Client` for the protocol endpoints, `.ResourceServer` for the bounds a resource server puts on
  the access tokens issued for it; a discoverable setting always includes the tenant). Scopes are registered data, not a
  fixed set: a `SettingScopeDescriptor` (a name and its parent) contributed through
  `ICollectionDataSource<SettingScopeDescriptor>`, so a package that stores settings for an entity of its own registers
  that entity's scope beneath the scope it inherits from and declares its settings for it. A document may carry a
  setting only at a scope that applies it or cascades into one that does (`ISettingScopeCollection.AppliesWithin`), so
  every entry point passes the document's scope name (`ISettingSerializer.ValidateSettings`/`DeserializeSettings` and
  `ISecurityProfileCatalog.Expand`), and a management effective-settings preview shows only the settings that apply
  within its scope. **Read a per-client control from the client's effective settings** (`openIdClient.Settings`), never
  from `openIdContext.Tenant.SettingsProvider` — the tenant's collection ignores the client's narrowing and the ceilings
  of the profiles the client selects. Adding a reader at a new scope widens `AppliesTo`; narrowing it ships with a data
  migration that removes the setting from the documents of the scopes it leaves. See
  [ADR-1149](../../docs/decisions/1149-settings-declare-the-scopes-they-apply-to-and-the-scopes-are-a-registered-cascade.md).
- 👁 **A capability the server advertises and a requirement a client registers are two settings.** Advertised support
  never forces a client. The requirement is a client setting with an `Or` floor, and a coherence rule refuses it where
  support is off (`tls_client_certificate_bound_access_tokens` and `require_tls_client_certificate_bound_access_tokens`;
  `dpop_signing_alg_values_supported` and `require_dpop_bound_access_tokens`). A requirement is named `require_` plus
  its RFC client metadata member (`tls_client_certificate_bound_access_tokens`, `dpop_bound_access_tokens`). See
  [ADR-1097](../../docs/decisions/1097-access-tokens-are-sender-constrained-by-dpop-or-mutual-tls-through-one-proof-of-possession-seam.md).
- 👁 **A value nobody chose sits beneath a security profile's default.** At the platform root the descriptor defaults,
  the computed `*_supported` values and the default-settings providers are the baseline passed to
  `ISecurityProfileCatalog.Expand(scopeSettings, OpenIdSettingScopes.Platform, baselineSettings)`, and only the
  configuration is the root's own settings, so a selected profile's default replaces the baseline and never a configured
  value. Every `Expand` names its scope, and a default applies only to a setting that applies within that scope. See
  [ADR-1148](../../docs/decisions/1148-a-scope-selects-security-profiles-that-accumulate-down-the-cascade-as-ceilings-defaults-and-requirements.md).
- 👁 **Sibling scopes combine; a cascade merges.** When two scopes that are not parent and child govern one operation —
  an access token is bound by its client **and** every resource server it targets — join their effective settings with
  `IReadOnlySettingCollection.Combine`, never `Merge`: it accepts only lattice merges, so the result binds both and does
  not depend on order, and it throws on a projection. A setting that applies to resource servers therefore merges with a
  lattice operation (a composed-server test pins it). Read every access-token setting from the token's governing
  settings (`AccessTokenPolicy.Settings` from `IAccessTokenPolicyService`), never from `openIdClient.Settings` alone,
  which ignores the targeted resource servers' bounds; and never fall back to a weaker or different credential when the
  combined bounds cannot be met — refuse (`invalid_request` when the request can avoid it, `server_error` when the
  configuration cannot be satisfied). See
  [ADR-1158](../../docs/decisions/1158-the-tenant-signs-an-access-token-and-its-client-and-targeted-resource-servers-bound-it.md).
- 👁 **A stored settings document that cannot be honored is answered `409` once, by the management route group.** A
  management request resolves a document a store holds with
  `IEffectiveSettingsResolver.ResolveStored(parent, scopeName, ownerId, document)`, and the platform's committed one
  with `ResolvePlatformAsync`; both throw `UnreadableSettingsException` naming the scope and the owner, and
  `UnreadableSettingsEndpointFilter` answers it with a `409` problem (`settingsScope`, `ownerId`, `documentError`), so
  no handler catches it. Resolve only after authorization (a read resolves in the `mapperAsync` of `ProcessGetAsync`),
  and keep `Resolve` for a proposed document and for a write that replaces the document it cannot read
  ([ADR-1245](../../docs/decisions/1245-management-requests-list-incoherent-clients-name-unreadable-stored-settings-and-let-a-write-repair-them.md)).
