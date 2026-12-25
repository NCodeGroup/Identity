// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.OpenId.Authentication;
using NCode.Identity.OpenId.Authentication.Coordination;
using NCode.Registration;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Coordination;

public sealed class DefaultRegistrationTests
{
    #region AddCoordinationServices Tests

    [Fact]
    public void AddCoordinationServices_Always_RegistersTheTenantKeyspacesAsASingleton()
    {
        var serviceCollection = new ServiceCollection();

        new ServiceBuilder<OpenIdAuthenticationLibrary>(
            serviceCollection
        ).AddCoordinationServices();

        var keyspaces = Assert.Single(
            serviceCollection,
            descriptor => descriptor.ServiceType == typeof(TenantKeyspaces)
        );
        Assert.Equal(typeof(TenantKeyspaces), keyspaces.ImplementationType);
        Assert.Equal(ServiceLifetime.Singleton, keyspaces.Lifetime);
    }

    #endregion
}
