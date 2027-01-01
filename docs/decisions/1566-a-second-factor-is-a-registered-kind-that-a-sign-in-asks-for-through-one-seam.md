# 1566. A second factor is a registered kind that a sign-in asks for through one seam

- **Status:** Accepted
- **Date:** 2026-12-31
- **Deciders:** NCode Group

## Context

A local account signs in with a password, and a connection can require a code mailed to the account's address as well
([ADR-1533](1533-an-end-user-verifies-an-email-address-resets-a-password-and-signs-in-with-a-second-factor-through-one-time-email-codes.md)).
Two stronger factors, an authenticator app's TOTP code and a passkey, need enrollment, and a lost device needs a way
back. Forces:

- **NIST does not accept email at AAL2, and accepts the other three.** NIST SP 800-63B-4 §3.1.3.1 says email shall not
  be used for out-of-band authentication. Its §2.2.1 accepts, beside a password at AAL2, a look-up secret such as a
  saved recovery code, a one-time password and single-factor cryptographic authentication, and §2.2.2 has a verifier
  offer at least one phishing-resistant option, which only the last of them is.
- **The factors work differently.** A mailed code is sent first, a TOTP code needs nothing first, a passkey answers a
  challenge through the browser's script, and a recovery code is gone once it is used. The sign-in endpoint can't hold a
  branch for each, and a vocabulary is open ([ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md)).
- **A narrower scope never loosens a broader one's security setting**
  ([ADR-1010](1010-settings-merge-as-ceilings-and-floors-unset-lists-restrict-nothing-and-a-secure-baseline-supplies-defaults.md)),
  so a tenant can't turn a team's requirement for a strong factor into one that a mailed code meets.
- **A factor is worth no more than the proof it was added with.** NIST SP 800-63B-4 §4.1.2.1 has a new authenticator
  bound only after an authentication at the highest level the account has, and OWASP ASVS 5.0 V7.5.1 asks for full
  re-authentication before a change of the MFA configuration.
- **Whoever guesses a second factor already holds the password.** A limit that a right password clears doesn't limit
  that guesser.

## Decision

**Each way to prove a second factor is a kind, registered by name behind the seam `IInteractiveSecondFactor`, and
enrollment is a second seam. An account that holds an authenticator, such as an authenticator app or a passkey, is
always asked for one of its factors, `mfa_required` refuses every other account, which enrolls one on its security page,
and the authentication context, the audit trail and the end of sessions follow what the factor proves.**

The product does the rest of this record, and these parts are decided and pending:

- passkeys and the rename of a credential, in [#1380](https://github.com/NCodeGroup/Identity/issues/1380) and
  [#1381](https://github.com/NCodeGroup/Identity/issues/1381);
- recovery codes, in [#1382](https://github.com/NCodeGroup/Identity/issues/1382);
- the enrollment during a sign-in, in [#1383](https://github.com/NCodeGroup/Identity/issues/1383);
- setup's requirement, which builds on that enrollment, in [#1387](https://github.com/NCodeGroup/Identity/issues/1387);
- the mail about an administrator's removal, a new set of recovery codes and a sign-in with one, in
  [#1466](https://github.com/NCodeGroup/Identity/issues/1466).

1. **The kinds.** `SecondFactorKinds` holds the known names, which the audit trail's `factor` uses too. Another package
   adds a kind by registering it.

   | Kind            | What the end user presents            | Enrolled | Accepted by NIST at AAL2 beside a password | Decided in |
   | --------------- | ------------------------------------- | -------- | ------------------------------------------ | ---------- |
   | `passkey`       | A signature over a WebAuthn challenge | Yes      | Yes, single-factor cryptographic           | ADR-1568   |
   | `totp`          | A code from an authenticator app      | Yes      | Yes, single-factor one-time password       | ADR-1567   |
   | `email_code`    | A code mailed to the account          | No       | No                                         | ADR-1533   |
   | `recovery_code` | A saved code, used once               | Yes      | Yes, look-up secret                        | ADR-1567   |

   An **authenticator**, in this record, is a credential of a standalone kind, one whose `IsStandalone` is `true`
   because the credential protects an account by itself: a TOTP authenticator, a passkey, or a credential of a
   registered kind that declares the same. A recovery code only stands in for one.
2. **One seam asks for a factor.** `IInteractiveSecondFactor`, in
   `NCode.Identity.OpenId.Authentication.Interactive.Abstractions`, is a strategy collection
   ([ADR-1001](1001-behavior-is-a-service-a-strategy-collection-or-a-mediator-seam-chosen-by-one-ladder.md)) with one
   implementation per kind, and `IInteractiveSecondFactorCatalog` indexes it. The catalog refuses two kinds of one name,
   and a kind whose `IsStandalone` is `true` and `RaisesAuthenticationContext` is `false`, because an account that holds
   such a credential would be asked for a factor that `mfa_required` doesn't accept. Each method takes the context, the
   resolved connection, the principal whose first factor is verified, by a password or by another provider's proof, and
   the page's locale.

   | Member                        | Meaning                                                                                                                                          |
   | ----------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------ |
   | `Kind`                        | The registered name                                                                                                                              |
   | `Order`                       | The kind's place on the challenge page: the order of the table above                                                                             |
   | `RequiresScript`              | Whether only the bundle's page can offer it                                                                                                      |
   | `IsStandalone`                | Whether a credential of the kind protects an account by itself: `true` for `passkey` and `totp`                                                  |
   | `RaisesAuthenticationContext` | Whether NIST accepts it at AAL2 beside a password: `false` for `email_code`, `true` for the other three                                          |
   | `GetDisplayName`              | The label of the kind on the chooser page, in the page's language                                                                                |
   | `GetStateAsync`               | Whether the account holds a credential of the kind, and whether it can complete the kind at this moment                                          |
   | `BeginAsync`                  | Starts a challenge: mails a code, creates a WebAuthn challenge or does nothing; returns the flow's handle, the script's options or an error code |
   | `CompleteAsync`               | Judges what the end user presented, and returns the `amr` values it proves or an error code                                                      |

   Results are sealed classes and their error codes an open vocabulary, as those of
   [ADR-1230](1230-an-end-user-changes-their-password-through-an-optional-seam-and-keeps-only-the-current-session.md)
   are. The interactive sign-in surface
   ([ADR-1062](1062-the-op-serves-an-opt-in-interactive-sign-in-and-consent-surface-with-a-pluggable-credential-verifier.md))
   owns what every kind shares: the pending sign-in cookie, antiforgery, the standing check, the limit of item 9 and the
   session. A surface whose backend registers no kind asks for none, and refuses a sign-in that requires one with
   `access_denied`.
3. **Enrollment is a second seam.** `IInteractiveSecondFactorEnroller` has one implementation per kind that an end user
   enrolls, with `Kind`, `RequiresScript`, `MaxNameLength`, `GetDisplayName`, `CanEnrollAsync`, `BeginAsync`,
   `GetSetupOrDefaultAsync` and `ConfirmAsync`. Each method but `GetDisplayName` takes one context object, with the end
   user, the connection, the page's locale and the identifier of the session or the pending sign-in that the enrollment
   is bound to. `BeginAsync` returns the enrollment's handle, and the page it redirects to reads what to set up with
   `GetSetupOrDefaultAsync`, so a page that follows a wrong code shows it again. `MaxNameLength` is the one source of
   the length of a name: the host writes it into the name's field, and the message of a refused name and the bundle take
   it from there. A mailed code has none, because there is nothing to enroll. A pending enrollment is a coordination
   record in the tenant's keyspace
   ([ADR-1554](1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md)):
   a 256-bit handle names it, its key names the kind, the account and the session or the pending sign-in that began it
   too, its secret is an envelope under the tenant's master key with the purpose of item 5, bound to the account, the
   kind and the handle, and it lives 10 minutes. The record also counts the responses to the enrollment, each by a write
   that names the revision it read, before the response is judged, so the count needs no counter of its own and ends
   with the enrollment. So a store holds no unconfirmed authenticator, and an abandoned enrollment leaves nothing
   behind. A record that can't be read, because it is malformed or the master key of its secret is gone, ends the
   enrollment and is logged as `PendingEnrollmentNotRead` at `Warning`. A set of recovery codes has nothing to prove:
   its `BeginAsync` stores the set and returns the codes, with no pending enrollment and nothing to confirm.
   `IInteractiveSecondFactorManager` lists and removes the signed-in end user's credentials, and `CanHoldAsync` tells
   whether their account can hold any without reading one, which is all that `/account/me` and every request of the
   security pages but the list itself need. Its default reports that none are supported, so the surface serves no
   security page.
4. **Where the code lives.** The three seams, `IInteractivePasswordConfirmer` of item 10 and `SecondFactorKinds` are in
   `NCode.Identity.OpenId.Authentication.Interactive.Abstractions`. The credential contracts are in
   `NCode.Identity.OpenId.Accounts.Abstractions`. The four kinds are implemented for local accounts in
   `NCode.Identity.OpenId.Accounts.Authentication` and registered by `AddLocalAccountInteractiveAuthentication`.
   WebAuthn verification is a package pair of its own (ADR-1568).
5. **A credential is stored with its account.** `ILocalAccountCredentialStore` adds, lists, updates and removes the
   `PersistedLocalAccountCredential`s of an account in the ambient tenant. It is a factory of the connection's
   `LocalAccountStoreRegistration`
   ([ADR-1051](1051-a-local-account-belongs-to-one-local-connection-behind-a-named-pluggable-store-seam.md)), as the
   transfer store is, and a registration without one, such as the ASP.NET Core Identity adapter's, supports no
   credential.
   - A credential has an opaque `CredentialId` that the server mints, its kind, a name of at most 64 characters that the
     end user chooses, the instants it was created and last used, a count of consecutive failures (ADR-1567), the kind's
     data as a payload of the one persisted-payload serializer
     ([ADR-1543](1543-ncode-identity-json-keeps-the-persisted-payload-serializer-and-ncode-identity-time-the-periods-over-ncode-jose-json-and-ncode-jose-time.md)),
     and a concurrency token. A credential can also carry an external identifier, unique for its kind among the accounts
     that the store holds in the tenant, and the store refuses to add one that is taken; a passkey's is its WebAuthn
     credential identifier (ADR-1568).
   - A secret inside the data is an envelope under the tenant's master key, with the purpose `account-credential` and an
     item that names the account, the kind and the credential, so an envelope moved to another account, kind or
     credential does not unprotect
     ([ADR-1235](1235-stored-secrets-and-grant-payloads-are-protected-by-a-key-hierarchy-under-an-external-root-key.md)).
     The envelopes are an `IProtectedValueSource`, so a rewrap of the master key reaches them
     ([ADR-1407](1407-a-master-key-rotates-its-data-keys-are-rewrapped-and-it-is-destroyed-once-unnamed.md)).
   - **One conditional write spends a factor.** A TOTP code's time step, a recovery code's removal and a passkey's
     counter are written with the last use, under the credential's concurrency token, after every check has passed and
     before what the factor allows, a session or a proof of item 10. A write that loses reads the credential again and
     judges again, so two requests that present one code never both succeed. A credential's change is tried at most
     three times in total, as a grant's is
     ([ADR-1222](1222-a-grant-is-changed-by-a-read-modify-write-and-a-revocation-that-retry-a-lost-race.md)). A response
     that loses each attempt was neither accepted nor wrong: it is refused with `second_factor_unavailable` and logged
     as `SecondFactorCodeNotSaved` at `Warning`, and no failed factor is audited, though the surface has counted the
     attempt (item 9). A removal that loses each attempt fails.
   - Deleting an account deletes its credentials. A password reset, by the end user or an administrator, keeps them.
6. **Two floors and three ceilings are the policy.** Each setting applies to tenants and connections and is not
   discoverable ([ADR-1149](1149-settings-declare-the-scopes-they-apply-to-and-the-scopes-are-a-registered-cascade.md)).

   | Setting                  | Default | Merge | Meaning                                                                         | Sign-in critical |
   | ------------------------ | ------- | ----- | ------------------------------------------------------------------------------- | ---------------- |
   | `mfa_required`           | `false` | `Or`  | Every sign-in completes a kind that raises the authentication context           | Yes              |
   | `email_mfa_required`     | `false` | `Or`  | Every sign-in completes a second factor, and a mailed code is enough (ADR-1533) | Yes              |
   | `passkey_enabled`        | `true`  | `And` | Passkeys can be enrolled and used                                               | No               |
   | `totp_enabled`           | `true`  | `And` | Authenticator apps can be enrolled and used                                     | No               |
   | `recovery_codes_enabled` | `true`  | `And` | Recovery codes can be generated and used                                        | No               |

   `mfa_required` is the stronger floor: under it a mailed code completes nothing, whatever `email_mfa_required` says,
   so no scope beneath a team loosens the team's requirement. A kind that is off is neither enrolled nor asked for; its
   credentials are kept, and count as not held until the kind is on again. Only a requirement can refuse every sign-in,
   so only the two floors are flagged `IsSignInCritical`, which lets `recover-sign-in` clear them. A kind of another
   package registers an enabling setting of its own.
7. **What a sign-in asks for.** The surface decides after the password and the end user's standing pass:

   | The account                                                                  | `mfa_required` | `email_mfa_required` | The sign-in                              |
   | ---------------------------------------------------------------------------- | -------------- | -------------------- | ---------------------------------------- |
   | Holds an authenticator, and can complete one of its kinds or a recovery code | Either         | Either               | Asks for one of them                     |
   | Holds an authenticator, and can complete neither                             | Either         | Either               | Is refused with `access_denied`          |
   | Holds none                                                                   | On             | Either               | Is refused with `access_denied` (item 8) |
   | Holds none and has an email address                                          | Off            | On                   | Asks for a mailed code                   |
   | Holds none and has no email address                                          | Off            | On                   | Is refused with `access_denied` (item 8) |
   | Holds none                                                                   | Off            | Off                  | Completes with the password              |

   - An account holds an authenticator when it has one of a kind that is on, whether or not it can be used at that
     moment, except a passkey registered for another address of the tenant (ADR-1568).
   - An enrolled authenticator is asked for even where nothing requires one, because the end user who enrolled it relies
     on it. The account that holds one isn't offered a mailed code, which would undo the stronger factor.
   - The surface decides by the two members of item 2, never by a kind's name. What the table says of a recovery code
     holds for every kind whose `IsStandalone` is `false` and `RaisesAuthenticationContext` is `true`. What it says of
     the mailed code holds for every kind whose two members are both `false`, and having an email address stands for
     being able to complete one of them.
   - The challenge page lists every kind the account can complete, in `Order`, and the end user chooses.
   - No browser is remembered in place of a factor.
8. **A sign-in enrolls nothing, and its enrollment is pending.** An account that would have to enroll is refused with
   `access_denied`, so its end user enrolls on the security page before the requirement binds them. The enrollment
   during the sign-in is pending in [#1383](https://github.com/NCodeGroup/Identity/issues/1383) and decided as follows.
   The account is sent to an enrollment page for that sign-in, which offers each standalone kind that the account can
   enroll. The pending sign-in cookie authorizes an enrollment for its own principal and nothing else, within its 15
   minutes from the password check (ADR-1533). A confirmed enrollment completes the second factor. It is confirmed only
   while the account holds no authenticator, so a pending sign-in that began before another enrollment adds no factor.
   The sign-in is refused with `access_denied` when no standalone kind can be enrolled, such as when every one is off or
   the connection's store holds no credentials.
9. **Failed attempts are counted per account.** The surface counts each attempt before it is judged, in a coordination
   counter of its own per `(tenant, connection, account)` that every kind whose `RaisesAuthenticationContext` is `true`
   shares, and `password_failed_attempts_limit` and `password_failed_attempts_window` bound it as they bound failed
   passwords
   ([ADR-1237](1237-failed-password-attempts-are-limited-per-account-and-a-refusal-costs-what-a-wrong-password-costs.md)).
   At the limit the pending sign-in ends and the login page says that there were too many attempts, and a confirmation
   of item 10 is refused. A completed factor and an administrator's removal clear the count; a verified password
   doesn't, because whoever guesses the factor knows the password. A mailed code keeps its own limits (ADR-1533). A
   failure of the counter store fails the sign-in.
10. **A change of factors needs a proof no older than 5 minutes.** Enrolling, removing or renaming a credential and
    generating recovery codes each need a recent proof of the end user: a verified password and, when the account holds
    an authenticator, a completed factor of a kind whose `RaisesAuthenticationContext` is `true`.
    - The proof is a coordination record keyed by the session's `sid`, with its instant and whether a factor completed
      it, that expires after 5 minutes. A record that can't be read proves nothing and is logged as
      `SessionProofNotRead` at `Warning`, with the tenant's identifier alone. A sign-in writes it as it creates the
      session, before it answers, so a change right after the sign-in asks for nothing again. Otherwise a confirmation
      page asks for the password through `IInteractivePasswordConfirmer`, under the limit on failed passwords, and then
      for a factor through the seam of item 2, whose challenge the record names while the end user answers it.
    - The proof and a pending enrollment (item 3) are coordination records, not payloads stored at rest, so each is
      plain JSON without the versioned envelope of
      [ADR-1395](1395-grant-payloads-have-one-versioned-serializer-and-a-stored-record-missing-written-members-fails-closed.md).
      A record ends within minutes, so none is ever migrated, and one that lacks a required member can't be read: it
      costs the end user one more confirmation or one more enrollment.
    - An enrollment needs the proof when it begins, when its page shows the secret and when it is confirmed.
    - Confirming an enrollment counts as completing that factor in the current proof and doesn't extend it, so an end
      user can enroll a second authenticator right after the first.
    - The enrollment during a sign-in (item 8) needs no proof beyond the pending cookie. The 5 minutes are fixed, not a
      setting.
11. **What a factor adds to the authentication context.** The surface adds the kind's `amr` values
    ([RFC 8176](https://www.rfc-editor.org/rfc/rfc8176)) to those that the principal has from its first factor, `pwd`
    for a password:

    | Kind            | `amr` values         | `acr`                                  |
    | --------------- | -------------------- | -------------------------------------- |
    | `passkey`       | `pop`, `user`, `mfa` | Resolved again                         |
    | `totp`          | `otp`, `mfa`         | Resolved again                         |
    | `recovery_code` | `otp`, `mfa`         | Resolved again                         |
    | `email_code`    | `otp`, `mfa`         | Kept as the first factor resolved it   |

    - For a kind whose `RaisesAuthenticationContext` is `true`, the surface calls
      `IAuthenticationContextReferenceResolver` again with every `amr` value and replaces the principal's `acr`
      ([ADR-1039](1039-requested-claims-acr-and-auth-time-follow-the-request-and-the-authentication-event.md)). The
      default resolver answers the PAPE multi-factor URN. The session and the tokens carry the result.
    - `pop` is proof of possession of a key without a claim of hardware or software, which is all the server knows
      without attestation. The IANA registry that RFC 8176 established lists it from
      [OpenID Connect EAP ACR Values 1.0](https://openid.net/specs/openid-connect-eap-acr-values-1_0.html).
      `OpenIdProtocol.AuthenticationMethods` names it, and the default resolver counts it as a possession factor, as it
      counts `hwk` and `swk`.
    - `auth_time` stays the instant of the first factor. Enrolling a factor in a session changes neither its `amr` nor
      its `acr`.
12. **A requirement binds every way in.** A connection requires a second factor when its effective `mfa_required` or
    `email_mfa_required` is set, and no way in which the server authenticates its users passes without one.
    - The resource-owner password grant carries no factor. It is refused for a connection that requires one, before the
      password is verified, and for an account that holds an authenticator, after it is; a credential of a kind that no
      registered factor names counts as an authenticator, so a host without the interactive surface fails closed. Both
      answers are a wrong password's, and both are audited with the code `second_factor_required`.
    - A grant that presents another provider's token carries no factor either, so it accepts no token of a connection
      that requires one.
    - A sign-in that another provider proves has no local account to hold an authenticator. It is refused with
      `access_denied` under `mfa_required`, and under `email_mfa_required` where no mailed code can reach the end user.
      The provider's own `amr` values meet neither requirement.
    - An approval of a backchannel authentication request
      ([ADR-1085](1085-ciba-is-a-pending-request-in-the-grant-store-delivered-by-poll-ping-or-push.md)) is the
      deployment's own authentication of the end user on a separate device. The server authenticates nobody there, so
      the deployment asks for the factor.
13. **Setup requires a second factor once a sign-in can enroll.** Until then (item 8), setup leaves `mfa_required`
    unset, because the requirement would refuse the administrator it creates. The requirement is pending in
    [#1387](https://github.com/NCodeGroup/Identity/issues/1387), which builds on
    [#1383](https://github.com/NCodeGroup/Identity/issues/1383). With the enrollment during a sign-in, setup, by the
    wizard and by the headless command alike, writes `mfa_required` as `true` into the settings of the tenant it creates
    the administrator in, the control-plane tenant or a workload cell's management tenant, in the same save, unless that
    tenant already has a value of its own
    ([ADR-1512](1512-an-instance-is-set-up-once-through-a-one-time-setup-token-that-creates-a-root-global-administrator.md)).
    The first sign-in enrolls an authenticator, which needs no mail transport. `recover-admin` removes every credential
    of the administrator it restores, and `recover-sign-in` clears both floors
    ([ADR-1536](1536-a-platforms-global-plane-is-a-standalone-directory-and-a-dedicated-control-plane-cell-and-every-other-cell-runs-and-is-managed-on-its-own.md)).
14. **A removal ends sessions.** The reason is `second_factor_removed`, an entry of the open vocabulary
    `SessionTerminationReasons`.
    - An administrator's removal of one credential or of all ends every session of the principal and revokes its grants,
      as a password reset does, because it answers a lost or stolen device
      ([ADR-1229](1229-a-blocked-disabled-or-deleted-end-user-loses-its-sessions-and-is-refused-with-access-denied.md)).
    - The end user's own removal ends every session but the current one, as a password change does (ADR-1230).
    - An enrollment, a rename and a new set of recovery codes end none.
    - The last authenticator takes the recovery codes with it, in the same write.
15. **The events.** Beside `subject.second_factor`, whose `factor` is the kind, the `authentication` category has
    `second_factor.enrollment`, `second_factor.removal`, `second_factor.rename` and `subject.reauthentication`, the
    password that the confirmation page of item 10 asks for; the factor it asks for after that is another
    `subject.second_factor`. Each has the account as its resource, and the first three write the kind and the
    credential's identifier as details. `second_factor.enrollment` is written when the credential is stored, so an
    enrollment that is never confirmed writes none. A new set of recovery codes is an enrollment of `recovery_code`, and
    a sign-in that enrolls (item 8) records the enrollment and then the second factor. An administrator's removal is the
    management event of a changed local account, and names the kinds and identifiers removed. No record holds a code, a
    secret, a credential's name, its public key or its WebAuthn identifier
    ([ADR-1283](1283-audit-records-are-cloudtrail-shaped-json-with-an-indexable-envelope.md)).
16. **The end user is told.** An enrollment, a removal by anyone, a new set of recovery codes and a sign-in with one
    each mail the account's address, when it has one and the host registers a mail transport, which
    `IMailTransport.IsConfigured` says
    ([ADR-1532](1532-outbound-mail-is-a-port-that-composes-each-queued-message-at-delivery-for-a-replaceable-transport-with-smtp-and-amazon-ses-adapters.md)).
    The mail says what changed and whom to contact and holds no link or code. It follows the commit on its own bounded
    token, and a failure is logged as `SecondFactorNoticeFailed`
    ([ADR-1351](1351-work-that-follows-a-committed-change-runs-on-its-own-bounded-token.md)).
17. **A tenant's move carries the credentials.** The export writes each account's credentials whole, with their secrets
    as the envelopes that the tenant's master keys, which travel too, open in the target cell
    ([ADR-1514](1514-a-tenant-moves-between-cells-of-one-region-through-an-encrypted-export-and-import.md)). A passkey
    keeps working, because the tenant keeps its issuer. An import whose store holds no credentials fails when an account
    carries one, so no account loses its factor silently. A promotion between tenants copies no account
    ([ADR-1425](1425-a-team-promotes-one-tenants-configuration-to-another-and-environment-bound-values-stay.md)).

## Options considered

- **One seam per factor, as `IInteractivePasswordResetter` is one flow.** Rejected: each factor would add a page, a
  cookie state and a branch in the sign-in, and a sibling package could add none.
- **Enrollment as members of the challenge seam.** Rejected: a mailed code has nothing to enroll, and a backend that
  provisions factors elsewhere would implement members it can't answer.
- **`email_mfa_required` alone, with every kind meeting it.** Rejected: a team couldn't require a factor stronger than
  the mailbox.
- **One requirement and an enabling setting for the mailed code.** Rejected: a tenant that turned the mailed code on
  beneath a team's requirement would loosen it, and a ceiling that keeps it off by default would leave it to the
  platform's configuration alone.
- **A list setting of allowed kinds.** Rejected: an unset list restricts nothing (ADR-1010), so a mailed code would meet
  a requirement by default.
- **Asking for an enrolled factor only where the policy requires one.** Rejected: the end user who enrolled one would be
  signed in without it.
- **Refusing an account that has no factor when one is required, for good.** Rejected: turning the requirement on locks
  out every account that hasn't enrolled. A sign-in refuses it only while its enrollment is pending (item 8).
- **Offering the mailed code as a fallback to an account that holds an authenticator.** Rejected: whoever holds the
  password and the mailbox would pass the stronger factor.
- **Counting second-factor failures in the password counter.** Rejected: each verified password clears it, so it never
  limits a guesser who knows the password.
- **A password alone before a change of factors.** Rejected: a stolen password and an open session would replace the
  authenticator it was meant to need.
- **`hwk` or `swk` for a passkey.** Rejected: without attestation the server can't tell which holds.
- **Omitting `mfa` or raising `acr` for a mailed code.** Rejected: the first hides from a relying party that two checks
  ran, and the second claims an authenticator that NIST doesn't accept.
- **Trusting a browser for a number of days.** Rejected: NIST SP 800-63B-4 §5.1 lets no remembered browser stand in for
  authentication.
- **A second factor of the administrator left to the operator.** Rejected: that account holds `GlobalAdmin`, and a
  password would be its only factor.
- **A provider's multi-factor authentication meeting a requirement.** Rejected: the server would count a factor it did
  not check, on the word of whoever administers the provider.
- **Kinds behind one challenge seam and one enrollment seam, with two floors.** Chosen.

## Consequences

- A sibling package adds a kind by registering a strategy, an enroller when it has something to enroll, and a setting.
- `mfa_required` on a connection whose store holds no credentials, such as one over ASP.NET Core Identity, refuses every
  sign-in through it.
- Turning `mfa_required` on refuses every account that holds no authenticator, so a tenant has its end users enroll on
  their security pages first. An end user who hasn't is let in only by turning it off again (item 8).
- A tenant under `mfa_required` signs no end user in through another provider. The tenant that setup prepares is one
  once setup writes the setting (item 13), until an administrator changes it.
- Until an account enrolls, whoever knows its password can enroll a factor of their own, where the password alone signs
  them in. The enrollment is audited and mailed, and an administrator's removal undoes it.
- Turning a kind off, or moving a tenant's issuer to another host, leaves an account that held nothing else to enroll
  again with its password alone.
- Once setup writes `mfa_required` (item 13), every local account of the tenant it prepares, and not only the first
  administrator, needs a second factor until an administrator changes the setting.
- A relying party that reads only `amr` sees `mfa` for a mailed code as for a passkey; `acr` tells them apart.
- A second factor costs a sign-in one read of the account's credentials, one counter increment and one write.
- The proof of item 10 costs every sign-in one coordination write, whether or not its end user opens the security page,
  and two more calls when the session still has a proof. The bound of ADR-1351 limits what a slow store adds to the
  sign-in, and a store that fails costs the end user a confirmation, never the sign-in.

## References

- [ADR-1567](1567-a-totp-code-and-a-recovery-code-are-each-accepted-once-and-limited-per-account.md): A TOTP code and a
  recovery code are each accepted once and limited per account
- [ADR-1568](1568-a-passkey-is-a-second-factor-scoped-to-its-tenants-issuer-host.md): A passkey is a second factor
  scoped to its tenant's issuer host
- [ADR-1062](1062-the-op-serves-an-opt-in-interactive-sign-in-and-consent-surface-with-a-pluggable-credential-verifier.md):
  The OP serves an opt-in interactive sign-in and consent surface with a pluggable credential verifier
- [ADR-1051](1051-a-local-account-belongs-to-one-local-connection-behind-a-named-pluggable-store-seam.md): A local
  account belongs to one local connection behind a named pluggable store seam
- [NIST SP 800-63B-4](https://pages.nist.gov/800-63-4/sp800-63b.html) §2.2, §3.1.3.1, §3.2.2, §4.1.2.1, §4.6 and §5.1,
  read 2026-12-31
- [OWASP ASVS 5.0 V7](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x16-V7-Session-Management.md) V7.4.3 and V7.5.1,
  read 2026-12-31
- [Authentication Method Reference Values](https://www.iana.org/assignments/authentication-method-reference-values/authentication-method-reference-values.xhtml),
  IANA, read 2026-12-31
- Issue [#1375](https://github.com/NCodeGroup/Identity/issues/1375)
