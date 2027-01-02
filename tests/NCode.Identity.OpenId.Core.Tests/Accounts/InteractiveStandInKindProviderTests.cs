// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Moq;
using NCode.Identity.OpenId.Accounts.Authentication;
using NCode.Identity.OpenId.Authentication.Interactive;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts;

public sealed class InteractiveStandInKindProviderTests : BaseTests
{
    private IInteractiveSecondFactor CreateFactor(
        string kind,
        bool isStandalone,
        bool raisesContext
    )
    {
        var mockFactor = CreateStrictMock<IInteractiveSecondFactor>();
        mockFactor
            .SetupGet(x => x.Kind)
            .Returns(kind)
            .Verifiable(Times.Between(0, int.MaxValue, Moq.Range.Inclusive));
        mockFactor.SetupGet(x => x.IsStandalone).Returns(isStandalone).Verifiable();
        mockFactor
            .SetupGet(x => x.RaisesAuthenticationContext)
            .Returns(raisesContext)
            .Verifiable(Times.Between(0, int.MaxValue, Moq.Range.Inclusive));
        return mockFactor.Object;
    }

    [Fact]
    public void GetStandInKinds_Catalog_NamesOnlyTheNonStandaloneKindsThatRaiseTheContext()
    {
        var mockCatalog = CreateStrictMock<IInteractiveSecondFactorCatalog>();
        mockCatalog
            .SetupGet(x => x.Factors)
            .Returns([
                CreateFactor("totp", isStandalone: true, raisesContext: true),
                CreateFactor("email_code", isStandalone: false, raisesContext: false),
                CreateFactor("recovery_code", isStandalone: false, raisesContext: true),
            ])
            .Verifiable();
        var provider = new InteractiveStandInKindProvider(mockCatalog.Object);

        var kinds = provider.GetStandInKinds().ToList();

        Assert.Equal(["recovery_code"], kinds);
    }
}
