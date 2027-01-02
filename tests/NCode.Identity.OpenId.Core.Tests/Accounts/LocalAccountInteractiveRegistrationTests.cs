// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.Mail;
using NCode.Identity.OpenId.Accounts;
using NCode.Identity.OpenId.Accounts.Authentication;
using NCode.Identity.OpenId.Accounts.Authentication.Passkeys;
using NCode.Identity.OpenId.Accounts.Authentication.RecoveryCodes;
using NCode.Identity.OpenId.Accounts.Authentication.Totp;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Authentication;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.WebAuthn;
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
            CreateStrictMock<IServiceBuilder<MailLibrary>>().Object,
            CreateStrictMock<IServiceBuilder<WebAuthnLibrary>>().Object
        );
        return serviceCollection;
    }

    #region AddLocalAccountInteractiveAuthentication Tests

    [Fact]
    public void AddLocalAccountInteractiveAuthentication_Always_RegistersItsSecondFactorKinds()
    {
        var serviceCollection = AddLocalAccountInteractiveAuthentication();

        Assert.Equal(
            [
                typeof(LocalAccountEmailCodeSecondFactor),
                typeof(LocalAccountTotpSecondFactor),
                typeof(LocalAccountPasskeySecondFactor),
                typeof(LocalAccountRecoveryCodeSecondFactor),
            ],
            serviceCollection
                .Where(descriptor => descriptor.ServiceType == typeof(IInteractiveSecondFactor))
                .Select(descriptor => descriptor.ImplementationType)
        );
        Assert.Contains(
            serviceCollection,
            descriptor =>
                descriptor.ServiceType == typeof(IInteractiveSecondFactorEnroller)
                && descriptor.ImplementationType == typeof(LocalAccountTotpEnroller)
        );
    }

    [Fact]
    public void AddLocalAccountInteractiveAuthentication_Always_RegistersTheCredentialDescribers()
    {
        var serviceCollection = AddLocalAccountInteractiveAuthentication();

        Assert.Equal(
            [typeof(PasskeyCredentialDescriber), typeof(RecoveryCodeCredentialDescriber)],
            serviceCollection
                .Where(descriptor =>
                    descriptor.ServiceType == typeof(ILocalAccountCredentialDescriber)
                )
                .Select(descriptor => descriptor.ImplementationType)
        );
    }

    [Fact]
    public void AddLocalAccountInteractiveAuthentication_Always_RegistersTheStandInKinds()
    {
        var serviceCollection = AddLocalAccountInteractiveAuthentication();

        Assert.Contains(
            serviceCollection,
            descriptor =>
                descriptor.ServiceType == typeof(ILocalAccountStandInKindProvider)
                && descriptor.ImplementationType == typeof(InteractiveStandInKindProvider)
        );
        Assert.Contains(
            serviceCollection,
            descriptor => descriptor.ServiceType == typeof(LocalAccountCredentialStandIns)
        );
    }

    [Fact]
    public void AddLocalAccountInteractiveAuthentication_Always_RegistersThePasskeyEnroller()
    {
        var serviceCollection = AddLocalAccountInteractiveAuthentication();

        Assert.Contains(
            serviceCollection,
            descriptor =>
                descriptor.ServiceType == typeof(IInteractiveSecondFactorEnroller)
                && descriptor.ImplementationType == typeof(LocalAccountPasskeyEnroller)
        );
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
