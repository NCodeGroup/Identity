// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Moq;
using Xunit;

namespace NCode.Identity.OpenId.Authentication.Interactive.Tests;

public sealed class InteractiveSecondFactorEnrollersTests : IDisposable
{
    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);

    public void Dispose() => MockRepository.Verify();

    private IInteractiveSecondFactor CreateFactor(string kind, int order)
    {
        var mockFactor = MockRepository.Create<IInteractiveSecondFactor>();
        mockFactor.SetupGet(x => x.Kind).Returns(kind).Verifiable();
        mockFactor.SetupGet(x => x.Order).Returns(order).Verifiable();
        mockFactor.SetupGet(x => x.IsStandalone).Returns(false).Verifiable();
        return mockFactor.Object;
    }

    private IInteractiveSecondFactorEnroller CreateEnroller(string kind)
    {
        var mockEnroller = MockRepository.Create<IInteractiveSecondFactorEnroller>();
        mockEnroller.SetupGet(x => x.Kind).Returns(kind).Verifiable();
        return mockEnroller.Object;
    }

    private DefaultInteractiveSecondFactorCatalog CreateCatalog() =>
        new([CreateFactor("totp", 2), CreateFactor("passkey", 1), CreateFactor("email_code", 3)]);

    #region Constructor Tests

    [Fact]
    public void Constructor_KindWithoutAFactor_Throws()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            new InteractiveSecondFactorEnrollers(CreateCatalog(), [CreateEnroller("other")])
        );

        Assert.Contains("'other'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Constructor_TwoEnrollersOfOneKind_Throws()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            new InteractiveSecondFactorEnrollers(
                CreateCatalog(),
                [CreateEnroller("totp"), CreateEnroller("totp")]
            )
        );

        Assert.Contains("'totp'", exception.Message, StringComparison.Ordinal);
    }

    #endregion

    #region All Property Tests

    [Fact]
    public void All_Always_FollowsTheOrderOfTheKinds()
    {
        var totp = CreateEnroller("totp");
        var passkey = CreateEnroller("passkey");
        var enrollers = new InteractiveSecondFactorEnrollers(CreateCatalog(), [totp, passkey]);

        Assert.Equal([passkey, totp], enrollers.All);
    }

    #endregion

    #region TryGet Tests

    [Fact]
    public void TryGet_KindWithAnEnroller_FindsIt()
    {
        var totp = CreateEnroller("totp");
        var enrollers = new InteractiveSecondFactorEnrollers(CreateCatalog(), [totp]);

        Assert.True(enrollers.TryGet("totp", out var found));
        Assert.Same(totp, found);
    }

    [Fact]
    public void TryGet_KindWithoutAnEnroller_ReturnsFalse()
    {
        var enrollers = new InteractiveSecondFactorEnrollers(
            CreateCatalog(),
            [CreateEnroller("totp")]
        );

        Assert.False(enrollers.TryGet("email_code", out _));
    }

    #endregion
}
