// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Buffers;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Authentication.Passwords;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.Accounts.Authentication;

/// <summary>
/// Verifies the current password of a signed-in end user's local account under the limit on failed password attempts,
/// through the same credential path the interactive sign-in uses.
/// </summary>
// See ADR-1230, ADR-1237 and ADR-1566.
internal sealed class LocalAccountCurrentPasswordVerifier(
    LocalAccountStoreCatalog localAccountStoreCatalog,
    IPasswordAttemptLimiter passwordAttemptLimiter
)
{
    /// <summary>
    /// Gets the catalog that gives the store of each local connection.
    /// </summary>
    private LocalAccountStoreCatalog LocalAccountStoreCatalog { get; } = localAccountStoreCatalog;

    /// <summary>
    /// Gets the limiter that counts the failed attempts of an account.
    /// </summary>
    private IPasswordAttemptLimiter PasswordAttemptLimiter { get; } = passwordAttemptLimiter;

    /// <summary>
    /// Verifies a password against an account. A wrong password, and one that the limit refuses, counts one more failed
    /// attempt; a right one clears the count. The store may rehash the password as it verifies it, which commits when
    /// the caller saves <paramref name="storeManager"/>.
    /// </summary>
    /// <param name="storeManager">The unit of work the store verifies in.</param>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> of the request.</param>
    /// <param name="connection">The connection that holds the account.</param>
    /// <param name="account">The account whose password is verified.</param>
    /// <param name="password">The password the end user presents.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns><see langword="true"/> when the password is the account's.</returns>
    public async ValueTask<bool> VerifyAsync(
        IStoreManager storeManager,
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        PersistedLocalAccount account,
        Secret<char> password,
        CancellationToken cancellationToken
    )
    {
        // Encode the password into a pinned, zeroed-on-return buffer so the credential never lingers on the GC heap.
        var passwordChars = password.Reveal();
        using var owner = SecureEncoding.UTF8.RentBytes(
            passwordChars,
            isSensitive: true,
            out Memory<byte> buffer
        );

        // The store asks the gate once, with the account key it holds, between its lookup and its verification, and a
        // password refused at the limit is verified against its dummy hash and counts as a failure, as a wrong one
        // does. The gate refuses a result that a store verified after a refusal and fails a store that never asked, so
        // no store lifts the limit. See ADR-1237.
        var accountStore = LocalAccountStoreCatalog.GetStore(storeManager, connection.Connection);
        var identifier = new LocalAccountSignInIdentifier
        {
            ConnectionId = connection.ConnectionId,
            UserName = account.UserName,
            Email = account.UserName is null ? account.Email : null,
        };
        var gate = new PasswordAttemptGate(PasswordAttemptLimiter, openIdContext, connection);
        var storedResult = await accountStore.VerifyCredentialAsync(
            identifier,
            buffer,
            gate.IsRefusedAsync,
            cancellationToken
        );
        var result = gate.Enforce(storedResult);
        if (
            !result.IsVerified
            || !string.Equals(
                result.Account.LocalAccountId,
                account.LocalAccountId,
                StringComparison.Ordinal
            )
        )
        {
            // A failure is recorded even when the client disconnects.
            await PasswordAttemptLimiter.RecordFailureAsync(
                openIdContext,
                connection,
                result.AccountKey,
                CancellationToken.None
            );
            return false;
        }

        await PasswordAttemptLimiter.ResetAsync(
            openIdContext.Tenant.TenantId,
            connection.ConnectionId,
            result.AccountKey,
            cancellationToken
        );
        return true;
    }
}
