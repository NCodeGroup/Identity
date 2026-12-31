// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Security.KeyVault.Keys;
using NCode.Secrets.AzureKeyVault.Options;

namespace NCode.Identity.OpenId.Integration.Tests.Infrastructure;

/// <summary>
/// Implements the client factory that NCode.Secrets' Azure Key Vault provider makes every call through, so the real
/// provider and the real Azure SDK client call a <see cref="KeyVaultHttpMessageHandler"/>. The factory's interface is
/// internal to its package and is the package's seam for replacing the service, so the proxy implements it by name. It
/// serves the calls that manage keys and refuses the ones that sign or decrypt with a key.
/// </summary>
public class KeyVaultClientFactoryProxy : DispatchProxy
{
    private const string FactoryTypeName =
        "NCode.Secrets.AzureKeyVault.Facades.IAzureKeyVaultClientFactory";

    /// <summary>
    /// Gets the type of the client factory's interface.
    /// </summary>
    public static Type FactoryType { get; } =
        typeof(AzureKeyVaultRemoteKeyProviderOptions).Assembly.GetType(
            FactoryTypeName,
            throwOnError: true
        )
        ?? throw new InvalidOperationException(
            $"NCode.Secrets.AzureKeyVault holds no type '{FactoryTypeName}'."
        );

    private KeyClient? Client { get; set; }

    /// <summary>
    /// Creates a client factory whose key client calls a vault.
    /// </summary>
    /// <param name="vault">The vault that answers the calls.</param>
    /// <returns>The client factory, an instance of <see cref="FactoryType"/>.</returns>
    public static object Create(KeyVaultHttpMessageHandler vault)
    {
        var credential = DelegatedTokenCredential.Create(
            (_, _) => new AccessToken("vault-token", DateTimeOffset.MaxValue)
        );
        var options = new KeyClientOptions { Transport = new HttpClientTransport(vault) };
        options.Retry.MaxRetries = 0;

        var factory = Create(FactoryType, typeof(KeyVaultClientFactoryProxy));
        ((KeyVaultClientFactoryProxy)factory).Client = new KeyClient(
            new Uri(KeyVaultHttpMessageHandler.VaultUri),
            credential,
            options
        );

        return factory;
    }

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        // Each method takes the operation to run and then the cancellation token, and returns the operation's result.
        if (args is not [.., Delegate operation, CancellationToken cancellationToken])
        {
            throw new NotSupportedException($"The factory does not serve '{targetMethod}'.");
        }

        if (operation.GetType().GenericTypeArguments[0] != typeof(KeyClient))
        {
            throw new NotSupportedException("The vault neither signs nor decrypts.");
        }

        return operation.DynamicInvoke(Client, cancellationToken);
    }
}
