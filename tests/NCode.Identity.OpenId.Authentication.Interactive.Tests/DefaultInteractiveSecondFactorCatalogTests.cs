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
        int? order = null,
        bool? isStandalone = null,
        bool? raisesAuthenticationContext = null
    )
    {
        var mock = MockRepository.Create<IInteractiveSecondFactor>();
        mock.Setup(x => x.Kind).Returns(kind).Verifiable();
        if (order is { } orderValue)
            mock.Setup(x => x.Order).Returns(orderValue).Verifiable();
        if (isStandalone is { } standaloneValue)
            mock.Setup(x => x.IsStandalone).Returns(standaloneValue).Verifiable();
        if (raisesAuthenticationContext is { } raisesValue)
            mock.Setup(x => x.RaisesAuthenticationContext).Returns(raisesValue).Verifiable();
        return mock.Object;
    }

    #endregion

    #region Constructor Tests

    [Fact]
    public void Constructor_KindWithoutAName_Throws()
    {
        var factor = CreateFactor(" ");

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new DefaultInteractiveSecondFactorCatalog([factor])
        );

        Assert.Contains("has no name", exception.Message);
    }

    [Fact]
    public void Constructor_DuplicateKind_Throws()
    {
        var first = CreateFactor("totp", isStandalone: false);
        var second = CreateFactor("totp");

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new DefaultInteractiveSecondFactorCatalog([first, second])
        );

        Assert.Equal("The second-factor kind 'totp' is registered twice.", exception.Message);
    }

    [Fact]
    public void Constructor_StandaloneKindThatDoesNotRaise_Throws()
    {
        var factor = CreateFactor(
            "passkey",
            isStandalone: true,
            raisesAuthenticationContext: false
        );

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
        var b = CreateFactor("b", order: 1, isStandalone: false);
        var c = CreateFactor("c", order: 0, isStandalone: false);
        var a = CreateFactor("a", order: 1, isStandalone: false);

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
        var catalog = new DefaultInteractiveSecondFactorCatalog([
            CreateFactor("totp", isStandalone: false),
        ]);

        Assert.False(catalog.TryGet("TOTP", out var factor));
        Assert.Null(factor);
    }

    #endregion
}
