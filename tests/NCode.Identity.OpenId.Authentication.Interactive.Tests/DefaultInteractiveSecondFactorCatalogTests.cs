// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Moq;
using Xunit;

namespace NCode.Identity.OpenId.Authentication.Interactive.Tests;

public sealed class DefaultInteractiveSecondFactorCatalogTests : IDisposable
{
    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);

    public void Dispose() => MockRepository.Verify();

    #region Scaffolding

    private IInteractiveSecondFactor CreateFactor(
        string kind,
        int order,
        bool isStandalone = false,
        bool raisesAuthenticationContext = false
    )
    {
        var mock = MockRepository.Create<IInteractiveSecondFactor>();
        mock.Setup(factor => factor.Kind).Returns(kind);
        mock.Setup(factor => factor.Order).Returns(order);
        mock.Setup(factor => factor.IsStandalone).Returns(isStandalone);
        mock.Setup(factor => factor.RaisesAuthenticationContext)
            .Returns(raisesAuthenticationContext);
        return mock.Object;
    }

    #endregion

    #region Constructor Tests

    [Fact]
    public void Constructor_KindWithoutAName_Throws()
    {
        var factor = CreateFactor(" ", 0);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new DefaultInteractiveSecondFactorCatalog([factor])
        );

        Assert.Contains("has no name", exception.Message);
    }

    [Fact]
    public void Constructor_DuplicateKind_Throws()
    {
        var first = CreateFactor("totp", 0);
        var second = CreateFactor("totp", 1);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new DefaultInteractiveSecondFactorCatalog([first, second])
        );

        Assert.Equal("The second-factor kind 'totp' is registered twice.", exception.Message);
    }

    [Fact]
    public void Constructor_StandaloneKindThatDoesNotRaise_Throws()
    {
        var factor = CreateFactor("passkey", 0, isStandalone: true);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new DefaultInteractiveSecondFactorCatalog([factor])
        );

        Assert.Equal(
            "The second-factor kind 'passkey' protects an account by itself, so it must raise the authentication context.",
            exception.Message
        );
    }

    #endregion

    #region Factors Property Tests

    [Fact]
    public void Factors_SeveralKinds_AreInOrder()
    {
        var b = CreateFactor("b", 1);
        var c = CreateFactor("c", 0);
        var a = CreateFactor("a", 1);

        var catalog = new DefaultInteractiveSecondFactorCatalog([b, c, a]);

        Assert.Equal([c, a, b], catalog.Factors);
        Assert.True(catalog.TryGet("b", out var found));
        Assert.Same(b, found);
    }

    [Fact]
    public void Factors_NoRegistration_IsEmpty()
    {
        var catalog = new DefaultInteractiveSecondFactorCatalog([]);

        Assert.Empty(catalog.Factors);
    }

    #endregion

    #region TryGet Tests

    [Fact]
    public void TryGet_UnknownKind_ReturnsFalse()
    {
        var catalog = new DefaultInteractiveSecondFactorCatalog([CreateFactor("totp", 0)]);

        Assert.False(catalog.TryGet("TOTP", out var factor));
        Assert.Null(factor);
    }

    #endregion
}
