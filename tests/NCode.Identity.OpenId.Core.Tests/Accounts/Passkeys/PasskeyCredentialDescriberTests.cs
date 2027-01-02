// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Accounts.Authentication.Passkeys;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Core.Tests.Accounts.Totp;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.Passkeys;

public sealed class PasskeyCredentialDescriberTests : BaseSignedInAccountTests
{
    private PasskeyCredentialDescriber Describer { get; } = new(TotpTestData.CreateSerializer());

    private static PersistedLocalAccountCredential CreatePasskey(string relyingPartyId)
    {
        var data = new PasskeyCredentialData
        {
            CredentialId = "AQID",
            PublicKey = "AQID",
            RelyingPartyId = relyingPartyId,
            SignCount = 0,
            Transports = ["internal"],
            IsUserVerified = true,
            IsBackupEligible = false,
            IsBackedUp = false,
            Aaguid = Guid.Empty,
        };
        var credential = TotpTestData.CreateCredential("credential-1", kind: "passkey");
        credential.Data = TotpTestData
            .CreateSerializer()
            .Serialize(data, PasskeyJsonContext.Default.Options);
        return credential;
    }

    private void SetupIssuer(string issuer)
    {
        SetupBranding("Acme");
        MockTenant.SetupGet(x => x.Issuer).Returns(issuer).Verifiable();
    }

    [Fact]
    public void Kind_Always_IsPasskey()
    {
        Assert.Equal(SecondFactorKinds.Passkey, Describer.Kind);
    }

    [Fact]
    public void Describe_PasskeyOfAnotherHost_IsRegisteredElsewhere()
    {
        SetupIssuer("https://op.example/acme");

        var state = Describer.Describe(MockContext.Object, CreatePasskey("other.example"));

        Assert.True(state.IsRegisteredElsewhere);
        Assert.Null(state.RemainingCodes);
    }

    [Fact]
    public void Describe_PasskeyOfTheTenant_IsNot()
    {
        SetupIssuer("https://op.example/acme");

        var state = Describer.Describe(MockContext.Object, CreatePasskey("op.example"));

        Assert.False(state.IsRegisteredElsewhere);
    }

    [Fact]
    public void Describe_TenantWithoutARelyingParty_IsRegisteredElsewhere()
    {
        MockContext.SetupGet(x => x.Tenant).Returns(MockTenant.Object).Verifiable();
        MockTenant.SetupGet(x => x.Issuer).Returns("https://127.0.0.1/acme").Verifiable();

        var state = Describer.Describe(MockContext.Object, CreatePasskey("op.example"));

        Assert.True(state.IsRegisteredElsewhere);
    }
}
