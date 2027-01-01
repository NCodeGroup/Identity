---
description: "NCode.Identity C# conventions for tests over a store, a database or a password."
applyTo: "tests/NCode.Identity.OpenId.Integration.Tests/**/*.cs,tests/*Persistence*/**/*.cs,tests/*Database*/**/*.cs,tests/*GlobalDirectory*/**/*.cs,tests/*Accounts*/**/*.cs,tests/NCode.Identity.Server.Tests/**/*.cs,tests/NCode.Identity.OpenId.Core.Tests/**/*.cs,tests/NCode.Identity.OpenId.Management.Tests/**/*.cs,tests/NCode.Identity.OpenId.Setup.Tests/**/*.cs"
---

# C# conventions: testing persistence

NCode.Identity's rules for tests over a store, a database or a password. They add to
[`csharp-testing.instructions.md`](csharp-testing.instructions.md), whose legend and precedence they share.

- 👁 **Store and EF behavior is tested against a real provider, not a mocked store** — template
  [Entity Framework Core](csharp-tests.instructions.md#entity-framework-core); a `SavingChanges`-only interceptor never
  runs, because the codebase saves through `SaveChangesAsync`
  ([ADR-1012](../../docs/decisions/1012-concurrency-tokens-are-interceptor-managed-and-a-lost-race-surfaces-as-a-store-neutral-exception.md)).
- 👁 **A handler that writes through more than one store needs an end-to-end test** — template
  [Entity Framework Core](csharp-tests.instructions.md#entity-framework-core): a store resolves the tenant that owns a
  row with a database query, so a row a tenant owns can be added only after the tenant row commits
  (`TenantProvisioningTests`).
- 👁 **EF InMemory enforces no concurrency token, unique index (filtered or not) or foreign key** — template
  [Entity Framework Core](csharp-tests.instructions.md#entity-framework-core); test them on SQLite in-memory
  (`ClientStoreRelationalRemovalTests`, `TenantStoreRelationalRemovalTests`).
- 👁 **EF Core's SQLite provider cannot compare or order a `DateTimeOffset`** — template
  [Entity Framework Core](csharp-tests.instructions.md#entity-framework-core); test a grant's `ExpiresWhen` or
  `RevokedWhen` query on EF InMemory.
- 👁 **Name an EF InMemory database once, outside the options lambda** — template
  [Entity Framework Core](csharp-tests.instructions.md#entity-framework-core)
  (`AuditRecordStoreTests.CreateInMemoryProvider`).
- 👁 **A test that adds an entity to the `OpenIdDbContext` model registers an `IOpenIdModelContributor` of a type of its
  own, and keeps Entity Framework's service provider cached.** The context caches its model by the types of its
  contributors, so a contributor type names one model. This overrides the template's
  `EnableServiceProviderCaching(false)` rule
  ([Entity Framework Core](csharp-tests.instructions.md#entity-framework-core)) for this context
  (`TenantStoreContributedEntityRemovalTests`,
  [ADR-1052](../../docs/decisions/1052-entity-framework-persistence-is-a-reusable-framework-that-domain-slices-plug-into.md)).
- 👁 **A lost race through the store manager is `StoreConcurrencyException`;** only a test that calls
  `DbContext.SaveChangesAsync` directly sees EF's `DbUpdateConcurrencyException`. See
  [ADR-1012](../../docs/decisions/1012-concurrency-tokens-are-interceptor-managed-and-a-lost-race-surfaces-as-a-store-neutral-exception.md).
- 👁 **Build a stored grant's payload with `TestGrantPayloadProtector.Protect(...)`** (which wraps the real serializer
  that `AddPersistedPayloadSerializer()` registers), never a bare `JsonSerializer` call. The server stores a protected,
  versioned envelope, so a test that hands the code the bare payload passes while the code fails on every stored row
  (`DefaultSessionServiceTests`).
- 👁 **Seed a settings document the vocabulary cannot honor through the store, and prove it unreadable first.** The
  management API refuses such a document, so `SeedPublicClientWithSettingsAsync` writes it with an unregistered setting
  name; assert that the incoherent-client report lists it with a `documentError` before the behavior under test, so the
  test cannot pass on a document the server reads (`UnreadableSettingsDocumentTests`).
- 👁 **Make a served tenant's own settings document unreadable after the management client authenticates.**
  `HostApplicationFactory.ReplaceTenantSettingsAsync` writes the document through the store and leaves the materialized
  tenant cached, so the token still validates and the management request reads the document
  (`UnreadableSettingsDocumentTests`). A handler test that a read authorizes before it resolves gives the strict
  resolver no setup (`GetEffectiveSettingsAsync_WhenForbidden_ReturnsForbiddenWithoutReadingTheClient`).
- 👁 **A global query filter is bypassed for change-tracked entities** — template
  [Entity Framework Core](csharp-tests.instructions.md#entity-framework-core); the tenant-scoping filter
  ([ADR-1018](../../docs/decisions/1018-tenant-selection-is-shared-and-tenant-bound-rows-are-scoped-at-the-persistence-layer.md))
  behaves this way, and EF InMemory honors query filters, so it covers the case.
- 👁 **A password a test sets through an entry point meets the password policy.** The management API, the
  change-password page and the seeders refuse a password shorter than 15 characters or on the common-password list
  (`passwordpassword` is), so such a test uses a long, unlisted passphrase; `SeedLocalAccountAsync` writes to the store
  and skips the policy. A test of the failed-attempt limit lowers `password_failed_attempts_limit` with
  `SeedTenantSettingsAsync` before the first request (`PasswordAttemptLimitTests`).
- 👁 **Prove an equal-time verification by recording that the hasher ran, never by measuring time.** Elapsed time is
  flaky in the parallel gate. Assert that the path without a stored hash verifies the dummy hash: a strict
  `IPasswordHasher<TUser>` setup for the ASP.NET Core Identity adapter, a recording `IPasswordHasher` fake for the
  Entity Framework store (Moq cannot match its span arguments), and a recording decorator that a derived
  `HostApplicationFactory` registers end to end (`PasswordVerificationTimingTests`). A refusal at the attempt limit is
  proven the same way (`SignIn_WhenTheLimitIsReached_VerifiesAgainstTheDummyHash`).
- 👁 **Test the ASP.NET Core Identity adapter against a real `UserManager<TUser>` as well as a mocked one.** A mocked
  `UserManager` hides what its own methods do: `CreateAsync(user, password)` runs the password validators, and
  `CheckPasswordAsync` rehashes and rotates the security stamp. `AspNetIdentityLocalAccountStoreEntityFrameworkTests`
  composes `AddIdentityCore<IdentityUser>().AddEntityFrameworkStores<IdentityDbContext>()` over EF InMemory with the
  adapter's own registration. Write a password that is not in NFC with escapes (`"cafe\u0301"`), never as a pasted
  character an editor may normalize. The user manager's hasher is the adapter's `NormalizingPasswordHasher<TUser>`, so a
  hash of a password as typed comes from a raw `PasswordHasher<TUser>` (`SetStoredPasswordHashAsync`), and a mocked
  `UserManager<TUser>` is built with a hasher wrapped in it.
