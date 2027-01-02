// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using NCode.Identity.OpenId.Client;
using NCode.Identity.OpenId.Connections.OpenIdConnect.Logging;
using NCode.Secrets.Collections;
using NCode.Secrets.Keys;

namespace NCode.Identity.OpenId.Connections.OpenIdConnect;

/// <summary>
/// Reaches the provider of an <c>oidc</c> connection over the <c>upstream</c> transport: its metadata and signing keys,
/// and the credentials the tenant presents there. A provider that cannot be reached, or whose document the client
/// refuses, answers <see langword="null"/> and is logged without the provider's own text.
/// </summary>
// See ADR-1563.
internal class OpenIdConnectProvider(
    IProviderMetadataResolver metadataResolver,
    IProviderKeySetResolver keySetResolver,
    IConnectionCredentialProvider credentialProvider,
    ILogger<OpenIdConnectProvider> logger
)
{
    private IProviderMetadataResolver MetadataResolver { get; } = metadataResolver;

    private IProviderKeySetResolver KeySetResolver { get; } = keySetResolver;

    private IConnectionCredentialProvider CredentialProvider { get; } = credentialProvider;

    private ILogger<OpenIdConnectProvider> Logger { get; } = logger;

    /// <summary>
    /// Creates the registration the protocol client uses for the connection, over the <c>upstream</c> transport.
    /// </summary>
    /// <param name="options">The options of the connection.</param>
    /// <param name="credentials">The keys the registration presents, or <see langword="null"/> for none.</param>
    /// <returns>The <see cref="ClientRegistration"/>.</returns>
    public virtual ClientRegistration CreateRegistration(
        OpenIdConnectConnectionOptions options,
        IReadOnlyList<SecretKey>? credentials
    )
    {
        ArgumentNullException.ThrowIfNull(options);

        return new ClientRegistration(
            options.Issuer,
            options.ClientId,
            options.ClientAuthenticationMethod
        )
        {
            Transport = OpenIdClientTransports.Upstream,
            Credentials = credentials,
        };
    }

    /// <summary>
    /// Reads the provider's metadata.
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <param name="options">The options of the connection.</param>
    /// <param name="cancellationToken">A token to observe while waiting.</param>
    /// <returns>The metadata, or <see langword="null"/> when the provider could not be used.</returns>
    public virtual async ValueTask<OpenIdProviderMetadata?> GetMetadataOrDefaultAsync(
        ResolvedConnection connection,
        OpenIdConnectConnectionOptions options,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(options);

        return await ReadOrDefaultAsync(
            connection,
            async token =>
            {
                var metadata = await MetadataResolver.GetMetadataAsync(
                    options.Issuer,
                    OpenIdClientTransports.Upstream,
                    token
                );

                if (string.Equals(metadata.Issuer, options.Issuer, StringComparison.Ordinal))
                    return metadata;

                LogUnreachable(connection, RedirectSignInFailureReasons.IssuerMismatch);
                return null;
            },
            cancellationToken
        );
    }

    /// <summary>
    /// Reads the provider's signing keys.
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <param name="options">The options of the connection.</param>
    /// <param name="cancellationToken">A token to observe while waiting.</param>
    /// <returns>The keys, or <see langword="null"/> when the provider could not be used.</returns>
    public virtual async ValueTask<ISecretKeyCollection?> GetSigningKeysOrDefaultAsync(
        ResolvedConnection connection,
        OpenIdConnectConnectionOptions options,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(options);

        return await ReadOrDefaultAsync(
            connection,
            async token =>
                await KeySetResolver.GetSigningKeysAsync(
                    options.Issuer,
                    OpenIdClientTransports.Upstream,
                    token
                ),
            cancellationToken
        );
    }

    /// <summary>
    /// Refreshes the provider's signing keys, which the client fetches again at most once in its minimum refresh
    /// interval.
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <param name="options">The options of the connection.</param>
    /// <param name="cancellationToken">A token to observe while waiting.</param>
    /// <returns>The keys, or <see langword="null"/> when the provider could not be used.</returns>
    public virtual async ValueTask<ISecretKeyCollection?> RefreshSigningKeysOrDefaultAsync(
        ResolvedConnection connection,
        OpenIdConnectConnectionOptions options,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(options);

        return await ReadOrDefaultAsync(
            connection,
            async token =>
                await KeySetResolver.RefreshSigningKeysAsync(
                    options.Issuer,
                    OpenIdClientTransports.Upstream,
                    token
                ),
            cancellationToken
        );
    }

    /// <summary>
    /// Reads the credentials the tenant presents at the provider. The caller disposes them.
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <param name="cancellationToken">A token to observe while waiting.</param>
    /// <returns>The <see cref="ConnectionCredentials"/>.</returns>
    public virtual ValueTask<ConnectionCredentials> GetCredentialsAsync(
        ResolvedConnection connection,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(connection);

        return CredentialProvider.GetActiveAsync(connection, cancellationToken);
    }

    /// <summary>
    /// Runs a read of the provider and maps its failure to the reason it is logged with: a provider that cannot be
    /// reached, or a document or an issuer the client refuses.
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <param name="read">The read to run, which observes the token.</param>
    /// <param name="cancellationToken">A token to observe while waiting.</param>
    /// <typeparam name="T">The type the read returns.</typeparam>
    /// <returns>The value the read returns, or <see langword="null"/> when it failed.</returns>
    private async ValueTask<T?> ReadOrDefaultAsync<T>(
        ResolvedConnection connection,
        Func<CancellationToken, ValueTask<T?>> read,
        CancellationToken cancellationToken
    )
        where T : class
    {
        try
        {
            return await read(cancellationToken);
        }
        catch (OpenIdProviderException)
        {
            LogUnreachable(connection, RedirectSignInFailureReasons.ProviderUnavailable);
            return null;
        }
        catch (ArgumentException exception) when (exception is not ArgumentNullException)
        {
            // The client refuses an issuer that is not an absolute https URL without a query with an ArgumentException;
            // the connection's options hold the issuer, so the connection's metadata is what is invalid.
            LogUnreachable(connection, RedirectSignInFailureReasons.InvalidMetadata);
            return null;
        }
    }

    /// <summary>
    /// Logs that the connection's provider could not be used, with the reason.
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <param name="reason">The reason, one of the <see cref="RedirectSignInFailureReasons"/>.</param>
    private void LogUnreachable(ResolvedConnection connection, string reason) =>
        Logger.ProviderUnreachable(connection.Connection.TenantId, connection.Name, reason);
}
