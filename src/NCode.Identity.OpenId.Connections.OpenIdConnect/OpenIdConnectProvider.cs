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
    private const string InvalidMetadata = "invalid_metadata";
    private const string IssuerMismatch = "issuer_mismatch";
    private const string ProviderUnavailable = "provider_unavailable";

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

        try
        {
            var metadata = await MetadataResolver.GetMetadataAsync(
                options.Issuer,
                OpenIdClientTransports.Upstream,
                cancellationToken
            );

            if (string.Equals(metadata.Issuer, options.Issuer, StringComparison.Ordinal))
                return metadata;

            LogUnreachable(connection, IssuerMismatch);
            return null;
        }
        catch (OpenIdProviderException)
        {
            LogUnreachable(connection, ProviderUnavailable);
            return null;
        }
        catch (ArgumentException)
        {
            LogUnreachable(connection, InvalidMetadata);
            return null;
        }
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

        try
        {
            return await KeySetResolver.GetSigningKeysAsync(
                options.Issuer,
                OpenIdClientTransports.Upstream,
                cancellationToken
            );
        }
        catch (OpenIdProviderException)
        {
            LogUnreachable(connection, ProviderUnavailable);
            return null;
        }
        catch (ArgumentException)
        {
            LogUnreachable(connection, InvalidMetadata);
            return null;
        }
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

        try
        {
            return await KeySetResolver.RefreshSigningKeysAsync(
                options.Issuer,
                OpenIdClientTransports.Upstream,
                cancellationToken
            );
        }
        catch (OpenIdProviderException)
        {
            LogUnreachable(connection, ProviderUnavailable);
            return null;
        }
        catch (ArgumentException)
        {
            LogUnreachable(connection, InvalidMetadata);
            return null;
        }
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

    private void LogUnreachable(ResolvedConnection connection, string reason) =>
        Logger.ProviderUnreachable(connection.Connection.TenantId, connection.Name, reason);
}
