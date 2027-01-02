// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Accounts.Authentication.Passkeys;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.Passkeys;

public sealed class PasskeyRelyingPartiesTests : BaseSignedInAccountTests
{
    private void SetupIssuer(string issuer, string displayName)
    {
        SetupBranding(displayName);
        MockTenant.SetupGet(x => x.Issuer).Returns(issuer).Verifiable();
    }

    [Fact]
    public void TryCreate_IssuerWithDefaultPortAndPath_UsesLowerCaseHostAndOrigin()
    {
        SetupIssuer("https://Login.Example.com:443/t1", string.Empty);

        var created = PasskeyRelyingParties.TryCreate(MockContext.Object, out var relyingParty);

        Assert.True(created);
        Assert.NotNull(relyingParty);
        Assert.Equal("login.example.com", relyingParty.Id);
        Assert.Equal("https://login.example.com", relyingParty.Origin);
        Assert.Equal("login.example.com", relyingParty.Name);
    }

    [Fact]
    public void TryCreate_IssuerWithPort_KeepsThePortInTheOrigin()
    {
        SetupIssuer("https://example.com:8443", string.Empty);

        var created = PasskeyRelyingParties.TryCreate(MockContext.Object, out var relyingParty);

        Assert.True(created);
        Assert.NotNull(relyingParty);
        Assert.Equal("example.com", relyingParty.Id);
        Assert.Equal("https://example.com:8443", relyingParty.Origin);
    }

    [Fact]
    public void TryCreate_IssuerOnAnInternationalizedHost_UsesItsAsciiFormInTheOrigin()
    {
        SetupIssuer("https://Bücher.Example:8443/t/acme", string.Empty);

        var created = PasskeyRelyingParties.TryCreate(MockContext.Object, out var relyingParty);

        Assert.True(created);
        Assert.NotNull(relyingParty);
        Assert.Equal("xn--bcher-kva.example", relyingParty.Id);
        Assert.Equal("https://xn--bcher-kva.example:8443", relyingParty.Origin);
    }

    [Fact]
    public void TryCreate_TenantWithDisplayName_NamesTheRelyingPartyAfterIt()
    {
        SetupIssuer("https://example.com", "Acme");

        var created = PasskeyRelyingParties.TryCreate(MockContext.Object, out var relyingParty);

        Assert.True(created);
        Assert.NotNull(relyingParty);
        Assert.Equal("Acme", relyingParty.Name);
    }

    [Theory]
    [InlineData("https://127.0.0.1")]
    [InlineData("https://[::1]:8443")]
    public void TryCreate_IssuerWithIpAddress_ReturnsFalse(string issuer)
    {
        MockContext.SetupGet(x => x.Tenant).Returns(MockTenant.Object).Verifiable();
        MockTenant.SetupGet(x => x.Issuer).Returns(issuer).Verifiable();

        var created = PasskeyRelyingParties.TryCreate(MockContext.Object, out var relyingParty);

        Assert.False(created);
        Assert.Null(relyingParty);
    }

    [Fact]
    public void CreateUserId_DifferentTenants_GivesDifferentValuesOf32Bytes()
    {
        var first = PasskeyRelyingParties.CreateUserId("tenant-1", "connection-1", "account-1");
        var second = PasskeyRelyingParties.CreateUserId("tenant-2", "connection-1", "account-1");

        Assert.Equal(32, first.Length);
        Assert.Equal(32, second.Length);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void CreateUserId_ValuesMovedAcrossTheirBoundaries_GivesDifferentValues()
    {
        var first = PasskeyRelyingParties.CreateUserId("ab", "c", "d");
        var second = PasskeyRelyingParties.CreateUserId("a", "bc", "d");

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void CreateExternalId_Identifier_Gives43Characters()
    {
        var externalId = PasskeyRelyingParties.CreateExternalId(new byte[] { 1, 2, 3, 4 });

        Assert.Equal(43, externalId.Length);
    }
}
