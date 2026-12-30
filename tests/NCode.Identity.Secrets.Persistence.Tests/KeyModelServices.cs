// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using NCode.Jose;
using NCode.Secrets;
using NCode.Secrets.RemoteKeys;

namespace NCode.Identity.Secrets.Persistence;

/// <summary>
/// Builds the key model as an application registers it, so these tests use only its public contracts.
/// </summary>
internal static class KeyModelServices
{
    public static ServiceProvider Create(
        IEnumerable<IRemoteKeyDescriptorSource>? sources = null,
        IEnumerable<IRemoteKeyService>? services = null
    )
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSecretsLibrary().AddJoseLibrary();

        foreach (var source in sources ?? [])
            serviceCollection.AddSingleton<IRemoteKeyDescriptorSource>(source);

        foreach (var service in services ?? [])
            serviceCollection.AddSingleton<IRemoteKeyService>(service);

        return serviceCollection.BuildServiceProvider();
    }
}
