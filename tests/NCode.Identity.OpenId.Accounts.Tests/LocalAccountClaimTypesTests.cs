// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Moq;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.Settings;

namespace NCode.Identity.OpenId.Accounts.Tests;

public sealed class LocalAccountClaimTypesTests : IDisposable
{
    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);

    public void Dispose()
    {
        MockRepository.Verify();
    }

    #region CanHold Tests

    [Theory]
    [InlineData("name")]
    [InlineData("Name")]
    public void CanHold_WhenTheClaimTypeIsTheDisplayName_ReturnsFalse(string claimType)
    {
        // The catalog isn't asked: the display name is a field of the account, not a claim type the server owns.
        var catalog = MockRepository.Create<IServerOwnedClaimTypeCatalog>();
        var settings = MockRepository.Create<IReadOnlySettingCollection>();

        Assert.False(LocalAccountClaimTypes.CanHold(catalog.Object, claimType, settings.Object));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CanHold_WithAnotherClaimType_ReturnsTheAnswerOfTheCatalog(bool expected)
    {
        var settings = MockRepository.Create<IReadOnlySettingCollection>();
        var catalog = MockRepository.Create<IServerOwnedClaimTypeCatalog>();
        catalog
            .Setup(x => x.CanLocalAccountHold("department", settings.Object))
            .Returns(expected)
            .Verifiable();

        var actual = LocalAccountClaimTypes.CanHold(catalog.Object, "department", settings.Object);

        Assert.Equal(expected, actual);
    }

    #endregion
}
