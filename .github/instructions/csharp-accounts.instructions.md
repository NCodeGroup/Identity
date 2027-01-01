---
description: "NCode.Identity C# conventions for passwords, one-time codes, a local account's claims and the security effects that follow a committed change."
applyTo: "src/NCode.Identity.OpenId.Accounts*/**/*.cs,src/**/Passwords/**/*.cs,src/**/*Password*.cs,src/NCode.Identity.Bff/**/*.cs"
---

# C# conventions: accounts

NCode.Identity's rules for passwords, one-time codes, a local account's claims and the security effects that follow a
committed change. They add to [`csharp-production.instructions.md`](csharp-production.instructions.md), whose legend and
precedence they share.

- 👁 **A security effect that follows a committed change — ending the sessions after a password change or reset, an
  account disable or a principal block, or clearing the failed password attempts after a reset or an administrator sets
  a password — runs through `IPostCommitSecurityEffects`.** Each effect runs on its own token bounded by
  `PostCommitWork.Timeout`, so a client disconnect can't leave the change committed without its effect and a hung store
  can't hold the response; a failure is logged, never thrown, and the audit record follows. A step that precedes its
  commit keeps the request token. Likewise, once a request wins a single-use lease (the BFF refresh lease), the guarded
  operation and its write-back run with `CancellationToken.None`, bounded by the client's own timeout, and a logout
  removes the session before any outbound call it makes. See
  [ADR-1229](../../docs/decisions/1229-a-blocked-disabled-or-deleted-end-user-loses-its-sessions-and-is-refused-with-access-denied.md),
  [ADR-1291](../../docs/decisions/1291-the-bff-refreshes-a-sessions-token-single-flight-under-a-lease-its-winner-releases-by-owner-token.md),
  [ADR-1293](../../docs/decisions/1293-the-bff-ends-sessions-by-a-guarded-logout-form-post-and-by-back-channel-logout-through-indexes.md)
  and [ADR-1351](../../docs/decisions/1351-work-that-follows-a-committed-change-runs-on-its-own-bounded-token.md).
- 👁 **A password is judged by `IPasswordPolicy` wherever it is set.** The management API's create and reset, an
  `IInteractivePasswordChanger`, an `IInteractivePasswordResetter` and a configuration seeder pass the connection's
  effective settings, the account's user name and email, and the password to `IPasswordPolicy.ValidateAsync` before the
  store hashes it, and answer a refusal with its description (management `400`, the seeder's exception) or its error
  code (the change and reset pages). Another password the policy must refuse is a registered `IPasswordBlocklist`, never
  a check in one caller, and a store's own password validators are not the policy
  ([ADR-1236](../../docs/decisions/1236-a-password-is-judged-by-one-policy-wherever-it-is-set.md)).
- 👁 **Every password verification goes through `IPasswordAttemptLimiter`, inside the store's one call.** Pass the
  `IsRefusedAsync` of a `PasswordAttemptGate`, which asks `IsLimitReachedAsync`, as the `isRefusedAsync` of
  `ILocalAccountStore.VerifyCredentialAsync`, and answer the result of its `Enforce`, which fails a store that never
  asked and refuses a result verified after a refusal. The store runs each lookup its `LocalAccountSignInIdentifier`
  carries, calls `isRefusedAsync` once with the account key that `LocalAccountAttemptKeys` builds from the found
  account's id, or from the submitted identifier when none matches, and verifies a refused password against its dummy
  hash, so a refusal costs and answers what a wrong password does. Call `RecordFailureAsync` with
  `CancellationToken.None` and the result's `AccountKey` for every result that is not verified, a refusal included;
  after a verified password, call `ResetAsync` with that key; after a reset or an administrator sets a password, clear
  the count once the change commits through `IPostCommitSecurityEffects.ResetPasswordAttemptsAsync`. Never look the
  account up a second time to name the count. A count of a run of events that ends is cleared with
  `ICounterService.ResetAsync`
  ([ADR-1237](../../docs/decisions/1237-failed-password-attempts-are-limited-per-account-and-a-refusal-costs-what-a-wrong-password-costs.md),
  [ADR-1351](../../docs/decisions/1351-work-that-follows-a-committed-change-runs-on-its-own-bounded-token.md)).
- 👁 **A password is judged, hashed and verified in its Unicode Normalization Form C (NFC), and a failed verification
  takes as long whether or not the account exists.** `DefaultPasswordPolicy` judges the NFC form and every
  `IPasswordHasher` hashes and verifies it, verifying the submitted form as a fallback that reports
  `SuccessRehashNeeded`; the ASP.NET Core Identity adapter hashes and verifies only through
  `NormalizingPasswordHasher<TUser>`, which `AddAspNetIdentityLocalAccountStore<TUser>()` wraps around the host's
  `IPasswordHasher<TUser>` registration whatever its order, so the host's own pages hash and verify the same form. When
  a store holds no hash it may verify (no account matches the identifier, the account has no password or is locked out,
  the stored hash cannot be read, or the password is refused at the attempt limit), it verifies the submitted password
  against a dummy hash of the current parameters (`IPasswordHasher.DummyPasswordHash`) through the same code path and
  refuses it whatever the result. A store never sets a password through an API that runs the host's password validators
  (`UserManager<TUser>.CreateAsync(user, password)`, `ResetPasswordAsync`); it hashes and stores the hash itself
  ([ADR-1238](../../docs/decisions/1238-a-password-is-hashed-and-verified-in-its-nfc-form-on-every-path.md),
  [ADR-1239](../../docs/decisions/1239-a-password-is-verified-in-the-same-time-whether-or-not-its-account-exists.md)).
- 👁 **A path that takes a local account's claims from a request or a configuration, or states them about the user, asks
  `LocalAccountClaimTypes.CanHold`.** It answers over `IServerOwnedClaimTypeCatalog` and the effective settings of the
  account's connection. A write from a request or a configuration refuses a claim the account may not hold, such as
  `amr`, `sid` or `email_verified`, and a principal or a UserInfo response drops it, because a store holds claims that
  no writer of this server checked. A tenant transfer and the management API's claims route carry the stored claims as
  they are. A registered `ServerOwnedClaimType` sets `CanLocalAccountHold` only for a fact about the user that the
  account records as a claim, such as `phone_number_verified`
  ([ADR-1051](../../docs/decisions/1051-a-local-account-belongs-to-one-local-connection-behind-a-named-pluggable-store-seam.md)).
- 👁 **A password or one-time code crosses an interface as `Secret<char>`.** The endpoint that binds it wraps the bound
  value once (`Secret.Create`) in a `using`; every interface and implementation below takes `Secret<char>` and reveals
  it only to `IPasswordPolicy` (`RevealMemory()`) or into a sensitive UTF-8 rental; a test matches it through a helper
  method, because a setup expression cannot hold the span `Reveal()` returns.
