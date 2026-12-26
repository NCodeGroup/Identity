// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.Coordination;
using System.Text;
using Microsoft.Extensions.Logging;
using NCode.Coordination;
using NCode.Identity.OpenId.Authentication.Coordination;
using NCode.Identity.OpenId.Authentication.Logging;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Settings;

namespace NCode.Identity.OpenId.Authentication.Passwords;

/// <summary>
/// Provides the default <see cref="IPasswordAttemptLimiter"/>. It counts the failed attempts of an account through the
/// coordination store's <see cref="ICounterService"/>, in the tenant's keyspace, keyed by the connection and the folded
/// account key, so every node of a deployment counts the same attempts. The first failure starts a window of
/// <c>password_failed_attempts_window</c>; once <c>password_failed_attempts_limit</c> failures are counted, every
/// password is refused until the window ends. A counter store that throws propagates the exception, so the limit fails
/// closed.
/// </summary>
// See ADR-1237.
internal class DefaultPasswordAttemptLimiter(
    ICounterService counterService,
    TenantKeyspaces keyspaces,
    ILogger<DefaultPasswordAttemptLimiter> logger
) : IPasswordAttemptLimiter
{
    internal const string Purpose = "password-attempts";

    /// <summary>
    /// Builds the coordination key that counts an account's failed attempts.
    /// </summary>
    /// <param name="keyspace">The tenant's keyspace.</param>
    /// <param name="connectionId">The identifier of the connection.</param>
    /// <param name="accountKey">The account key that <c>LocalAccountAttemptKeys</c> builds.</param>
    /// <returns>The key, with the account key folded.</returns>
    internal static CoordinationKey CreateKey(
        Keyspace keyspace,
        string connectionId,
        string accountKey
    )
    {
        var normalizedKey = NormalizeAccountKey(accountKey);
        return CoordinationKeys.Create(keyspace, Purpose, connectionId, normalizedKey);
    }

    /// <summary>
    /// Folds the account key so every spelling a store treats as the same name counts together.
    /// </summary>
    /// <param name="accountKey">The account key that <c>LocalAccountAttemptKeys</c> builds, which holds either an
    /// account's identifier or a submitted identifier, such as a user name or an email address.</param>
    /// <returns>The folded key.</returns>
    // The stores compare names differently (EF lower-cases; ASP.NET Core Identity composes and upper-cases), and
    // folding through both gives every spelling a store treats as the same name one count. The account keys here wrap
    // identifiers from form or JSON readers, which never yield a lone surrogate, so normalization cannot fail.
    private static string NormalizeAccountKey(string accountKey) =>
        accountKey.Normalize(NormalizationForm.FormKC).ToUpperInvariant().ToLowerInvariant();

    private ICounterService CounterService { get; } = counterService;

    private TenantKeyspaces Keyspaces { get; } = keyspaces;

    private ILogger<DefaultPasswordAttemptLimiter> Logger { get; } = logger;

    /// <inheritdoc />
    public async ValueTask<bool> IsLimitReachedAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        string accountKey,
        CancellationToken cancellationToken
    )
    {
        var tenant = openIdContext.Tenant;
        var limit = connection.Settings.GetValue(OpenIdSettingKeys.PasswordFailedAttemptsLimit);

        var keyspace = Keyspaces.ForTenant(tenant.TenantId);
        var key = CreateKey(keyspace, connection.ConnectionId, accountKey);
        var count = await CounterService.ReadAsync(key, options: null, cancellationToken);
        if (count < limit)
            return false;

        Logger.PasswordAttemptLimitReached(tenant.TenantId, limit);
        return true;
    }

    /// <inheritdoc />
    public async ValueTask RecordFailureAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        string accountKey,
        CancellationToken cancellationToken
    )
    {
        var tenant = openIdContext.Tenant;
        var window = connection.Settings.GetValue(OpenIdSettingKeys.PasswordFailedAttemptsWindow);

        var keyspace = Keyspaces.ForTenant(tenant.TenantId);
        var key = CreateKey(keyspace, connection.ConnectionId, accountKey);
        var timeToLive = new TimeToLive(window);
        await CounterService.IncrementAsync(
            key,
            amount: 1,
            timeToLive,
            options: null,
            cancellationToken
        );
    }

    /// <inheritdoc />
    public async ValueTask ResetAsync(
        string tenantId,
        string connectionId,
        string accountKey,
        CancellationToken cancellationToken
    )
    {
        var keyspace = Keyspaces.ForTenant(tenantId);
        var key = CreateKey(keyspace, connectionId, accountKey);
        await CounterService.ResetAsync(key, options: null, cancellationToken);
    }
}
