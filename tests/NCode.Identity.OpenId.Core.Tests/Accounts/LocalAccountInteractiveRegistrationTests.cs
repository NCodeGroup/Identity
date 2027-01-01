// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.Mail;
using NCode.Identity.OpenId.Accounts;
using NCode.Identity.OpenId.Accounts.Authentication;
using NCode.Identity.OpenId.Accounts.Authentication.Totp;
using NCode.Identity.OpenId.Authentication;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Registration;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts;

public sealed class LocalAccountInteractiveRegistrationTests : BaseTests
{
    private ServiceCollection AddLocalAccountInteractiveAuthentication()
    {
        var serviceCollection = new ServiceCollection();

        // The surface's defaults, which the capability replaces whatever the order of the registrations.
        serviceCollection.AddSingleton(CreateStrictMock<IInteractivePasswordConfirmer>().Object);
        serviceCollection.AddSingleton(CreateStrictMock<IInteractiveSecondFactorManager>().Object);

        var mockBuilder = CreateStrictMock<IServiceBuilder<OpenIdAuthenticationLibrary>>();
        mockBuilder.SetupGet(x => x.ServiceCollection).Returns(serviceCollection).Verifiable();
        mockBuilder.Object.AddLocalAccountInteractiveAuthentication(
            CreateStrictMock<IServiceBuilder<LocalAccountLibrary>>().Object,
            CreateStrictMock<IServiceBuilder<MailLibrary>>().Object
        );
        return serviceCollection;
    }

    #region AddLocalAccountInteractiveAuthentication Tests

    [Fact]
    public void AddLocalAccountInteractiveAuthentication_Always_RegistersTheAuthenticatorAppKind()
    {
        var serviceCollection = AddLocalAccountInteractiveAuthentication();

        Assert.Equal(
            [typeof(LocalAccountEmailCodeSecondFactor), typeof(LocalAccountTotpSecondFactor)],
            serviceCollection
                .Where(descriptor => descriptor.ServiceType == typeof(IInteractiveSecondFactor))
                .Select(descriptor => descriptor.ImplementationType)
        );
        var enroller = Assert.Single(
            serviceCollection,
            descriptor => descriptor.ServiceType == typeof(IInteractiveSecondFactorEnroller)
        );
        Assert.Equal(typeof(LocalAccountTotpEnroller), enroller.ImplementationType);
    }

    [Fact]
    public void AddLocalAccountInteractiveAuthentication_Always_ReplacesTheSurfacesDefaults()
    {
        var serviceCollection = AddLocalAccountInteractiveAuthentication();

        var manager = Assert.Single(
            serviceCollection,
            descriptor => descriptor.ServiceType == typeof(IInteractiveSecondFactorManager)
        );
        var confirmer = Assert.Single(
            serviceCollection,
            descriptor => descriptor.ServiceType == typeof(IInteractivePasswordConfirmer)
        );
        Assert.Equal(
            typeof(LocalAccountInteractiveSecondFactorManager),
            manager.ImplementationType
        );
        Assert.Equal(
            typeof(LocalAccountInteractivePasswordConfirmer),
            confirmer.ImplementationType
        );
    }

    #endregion
}
