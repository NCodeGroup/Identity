// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using NCode.Secrets.KeyMaterial;

namespace NCode.Identity.Secrets.Persistence.Protection;

/// <summary>
/// Holds the service provider of NCode.Secrets that a test class shares, whose <see cref="ISecretKeyFactory"/> holds
/// the recovery keys the tests create.
/// </summary>
public sealed class SecretKeyFactoryFixture : IAsyncLifetime
{
    private ServiceProvider ServiceProvider { get; } = KeyModelServices.Create();

    /// <summary>
    /// Gets the factory that holds the recovery keys.
    /// </summary>
    public ISecretKeyFactory SecretKeyFactory =>
        ServiceProvider.GetRequiredService<ISecretKeyFactory>();

    /// <inheritdoc />
    public Task InitializeAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public async Task DisposeAsync() => await ServiceProvider.DisposeAsync();
}
