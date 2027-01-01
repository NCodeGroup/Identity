# 1567. A TOTP code and a recovery code are each accepted once and limited per account

- **Status:** Accepted
- **Date:** 2026-12-31
- **Deciders:** NCode Group

## Context

`totp` and `recovery_code` are two of the second-factor kinds of
[ADR-1566](1566-a-second-factor-is-a-registered-kind-that-a-sign-in-asks-for-through-one-seam.md). The end user types
both, so both can be watched and replayed, a short one can be guessed, and the server holds what verifies them. Forces:

- **Authenticator apps fix the parameters.** An app reads the secret from an `otpauth://` URI, and Google
  Authenticator's documentation says that its implementations ignore the URI's algorithm and period, and on some
  platforms its digits. A server that uses other parameters than SHA-1, six digits and 30 seconds refuses those apps'
  codes.
- **RFC 6238 sets the rules of verification.** §5.2 recommends 30 seconds and at most one time step of network delay,
  and forbids accepting a code twice. RFC 4226 §4 recommends a secret of 160 bits. A TOTP verifier has to hold the
  secret itself, not a hash.
- **NIST bounds guessing.** SP 800-63B-4 §3.2.2 allows at most 100 consecutive failed attempts on an authenticator
  before it is disabled, and a disabled one has to be enrolled again. Six digits and three accepted time steps give a
  guess three chances in a million.
- **NIST asks for a way back.** SP 800-63B-4 §4.2.1 requires a recovery method such as saved codes, and §4.2.2.2
  recovers an account at AAL2 with one recovery code and one authenticator still held, such as the password. §3.1.2.2
  has a look-up secret stored hashed, and one of less than 112 bits under a salted password hash.
- **An account without mail needs recovery too.** The root administrator of an instance may have neither an address nor
  a mail transport.

## Decision

**A TOTP authenticator follows RFC 6238 with the parameters that authenticator apps use, and its secret is shown only
while its enrollment is pending. An end user can save ten recovery codes, each of 125 random bits and stored as a hash.
A code of either kind is accepted once, and 100 consecutive failures suspend the credential.**

### TOTP

1. **The algorithm is RFC 6238 with HMAC-SHA-1, six digits and a 30-second step from the Unix epoch.** None is a
   setting. Each authenticator's data records its algorithm, digits and period, so a credential enrolled with other
   parameters would verify beside the rest. The server's `TimeProvider` gives the time.
2. **The secret is 160 random bits** from the platform's cryptographic generator. It is stored as an envelope under the
   tenant's master key (ADR-1566 decision 5) and read only to judge a code.
3. **Three time steps are accepted:** the current one, the one before and the one after, so a code is good for at most
   90 seconds. No clock offset is learned or stored.
4. **A time step is accepted once.** The credential keeps the last step it accepted, and only a later one is accepted.
   The new step is saved by the one conditional write of ADR-1566 decision 5, so of two requests with one code exactly
   one signs in. A code whose save loses each of its three attempts is refused with `second_factor_unavailable`, not
   thrown to the caller as a grant's last loss is, so the end user enters another code instead of losing the sign-in to
   an error.
5. **An enrollment is confirmed with a current code.** `BeginAsync` creates the secret in the pending enrollment, and
   `ConfirmAsync` stores the credential once a code made from the secret is right. A wrong code leaves the enrollment
   pending until its 10 minutes end, and five wrong codes end it. The step of the confirming code is stored as accepted,
   so that code can't sign in as well.
6. **An account holds at most five TOTP authenticators.** A code is judged against each that isn't suspended.
   Confirmations at once can each find room and store one, so each reads the account again after its save and removes
   every authenticator after the first five, in the order of their creation and then of their identifiers. All of them
   agree on which ones those are, whichever checks first, so five stay. A confirmation whose own authenticator is
   removed is refused with `too_many_credentials`. One that removes an authenticator another confirmation stored audits
   it as a `second_factor.removal` and mails the account, since the other may have answered that it was added.
7. **The secret is shown while the enrollment is pending, and never after.**
   - The URI is `otpauth://totp/<issuer>:<account>?secret=<secret>&issuer=<issuer>&algorithm=SHA1&digits=6&period=30`.
     The issuer is the tenant's `branding_display_name`, else its issuer's host; the account is the user name, else the
     email address, else the account's identifier. Both are percent-encoded, and a colon in either is written as a
     space, because a colon separates them. The secret is Base32 (RFC 4648 §6) without padding, a text format that
     belongs to NCode.Buffers
     ([ADR-1190](1190-hashing-names-the-framework-algorithm-and-text-is-an-ncode-buffers-binary-text-format.md)).
   - The no-JavaScript page shows the secret in groups of four characters and the URI as text. The bundle also draws the
     URI as a QR code, an inline SVG that it computes in the browser with no request.
   - The secret and the URI are only ever in the body of an uncacheable response to the session or the pending sign-in
     that began the enrollment. The surface's group carries `WithConfidentialBodies()`, so HTTP logging never writes
     that body
     ([ADR-1503](1503-http-logging-writes-a-body-only-for-an-endpoint-that-opts-in-and-never-for-one-that-carries-credentials.md)).
     Neither is in a URL, a redirect, a header, a log entry, an exception, an audit record or a mail.

### Recovery codes

8. **A set is ten codes of 25 characters**, written in five groups of five, such as `7K2QD-0XWAB-M4T9R-HZC31-VPE6N`.
   Each character is drawn from the 32 of Crockford's Base32 alphabet, which leaves out I, L, O and U, by the platform's
   cryptographic generator, so a code has 125 bits. An entry is read without regard to case, spaces or hyphens, with I
   and L as 1 and O as 0.
9. **Only a hash is stored.** The set is one credential of the kind `recovery_code`, whose data holds the SHA-256 hash
   of each code left. At 125 bits a code needs no salt and no password hash (NIST SP 800-63B-4 §3.1.2.2). An entry is
   compared with every hash in constant time.
10. **A code signs in once.** The conditional write that spends it removes its hash, and the security page says how many
    are left.
11. **The end user asks for the set.** The security page generates it for an account that holds an authenticator, after
    the proof of ADR-1566 decision 10, and shows it once, in the response that creates it. A new set replaces the one
    before it in one write. No set is made unasked, at an enrollment or during a sign-in: codes that nobody saved
    recover nothing. The security page points out that an account with an authenticator has none.
12. **Codes stand in for an authenticator and never replace one.** They complete a second factor and the proof before a
    change of factors, so an end user who lost a device signs in with one, removes the lost authenticator and enrolls
    another. They go with the last authenticator (ADR-1566 decision 14).
13. **An administrator's removal and the break-glass commands are the other way back**, for an end user who lost the
    device and the codes.

### Limits

14. **100 consecutive failures suspend a credential.** Beside the per-account limit of ADR-1566 decision 9, each
    credential that a wrong code was judged against counts one more consecutive failure in its row, and an accepted code
    sets that credential's count to zero. At 100 the credential is suspended: it judges no code, the listings show it as
    suspended, and it stays so until the end user, with another factor, or an administrator removes it, or a new set
    replaces the recovery codes. A suspended authenticator still counts as held, so failing on purpose never opens an
    enrollment to someone who has only the password.

## Options considered

- **SHA-256 or eight digits for TOTP.** Rejected: apps that ignore the parameters would show codes that never match.
  NIST's end of SHA-1 by the end of 2030 is why the parameters are stored with each credential.
- **Only the current time step.** Rejected: OWASP ASVS 5.0 V6.5.5 asks for a lifetime of 30 seconds, but a code typed as
  its step ends, or read from a phone a few seconds off, would fail. RFC 6238 §5.2 and NIST SP 800-63B-4 §3.1.4.2 allow
  for drift and delay, and a step is accepted once in any case.
- **A larger window, or a stored clock offset.** Rejected: each further step adds a chance to every guess, and phones
  keep time from the network.
- **A replay record in the coordination store.** Rejected: the credential's row changes at every use in any case, and a
  step kept there survives a failover of the store.
- **A secret shown again on request.** Rejected: an open session would then copy an authenticator without a trace.
- **A pending secret stored in the account's row.** Rejected: every abandoned enrollment would leave a secret behind and
  need a cleanup.
- **A QR code drawn by the server.** Rejected: an image has to be fetched by a URL or allowed as a `data:` source, and
  the no-JavaScript page has the text.
- **Recovery codes of 8 to 10 characters.** Rejected: under 112 bits each needs a salted password hash, so one entry
  costs up to ten slow hashes.
- **One recovery code instead of a set.** Rejected: using it would leave the account without one until the end user
  saves the next.
- **Each confirmation that finds too many removes its own authenticator.** Rejected: two at once on an account with four
  would both withdraw and leave four.
- **A confirmation removes its own authenticator only when it is past the fifth.** Rejected: one that checks before an
  earlier-dated one is saved finds five and keeps its own, and the earlier-dated one keeps its own too, so six stay.
- **Codes generated at the first enrollment.** Rejected: they would interrupt a sign-in, and an end user who closes the
  page has a set they never saw.
- **No recovery codes, an administrator's removal alone.** Rejected: the only administrator of an instance would have no
  one to ask, and NIST names saved codes as a recovery method.
- **A mailed recovery code.** Rejected: whoever holds the mailbox and the password would pass the stronger factor.
- **Only a waiting period, with no suspension.** Rejected: at 10 attempts in 15 minutes a guesser who knows the password
  gets 960 a day without end, about one chance in four within 100 days.
- **RFC 6238 as the apps implement it, and hashed codes of 125 bits.** Chosen.

## Consequences

- Against one authenticator, 100 guesses succeed with a chance of 0.03%, and against five, with 0.15%. After that the
  credential is suspended.
- Someone who knows an account's password can suspend its authenticators within a few hours. The audit trail shows each
  failure, the account isn't opened by it, and a passkey, which can't be guessed, isn't suspended.
- A TOTP code can be phished within its 90 seconds; a passkey can't.
- A TOTP secret is readable to a process that holds the tenant's master key, as every stored secret is.
- A failed attempt writes a row for each credential it was judged against, and a successful one writes one.
- The secret is written and read through the Base32 text format of NCode.Buffers.

## References

- [ADR-1566](1566-a-second-factor-is-a-registered-kind-that-a-sign-in-asks-for-through-one-seam.md): A second factor is
  a registered kind that a sign-in asks for through one seam
- [RFC 6238](https://www.rfc-editor.org/rfc/rfc6238) §4.1 and §5.2, and
  [RFC 4226](https://www.rfc-editor.org/rfc/rfc4226) §4, read 2026-12-31
- [NIST SP 800-63B-4](https://pages.nist.gov/800-63-4/sp800-63b.html) §3.1.2, §3.1.4, §3.2.2 and §4.2, read 2026-12-31
- [NIST Transitioning Away from SHA-1 for All Applications](https://csrc.nist.gov/news/2022/nist-transitioning-away-from-sha-1-for-all-apps),
  read 2026-12-31
- [Key Uri Format](https://github.com/google/google-authenticator/wiki/Key-Uri-Format), Google Authenticator, read
  2026-12-31
- [OWASP ASVS 5.0 V6](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x15-V6-Authentication.md) V6.5.1 to V6.5.3 and
  V6.5.5, read 2026-12-31
- Issue [#1375](https://github.com/NCodeGroup/Identity/issues/1375)
