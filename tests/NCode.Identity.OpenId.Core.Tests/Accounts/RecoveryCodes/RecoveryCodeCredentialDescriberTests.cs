// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Accounts.Authentication.RecoveryCodes;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Core.Tests.Accounts.Totp;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.RecoveryCodes;

public sealed class RecoveryCodeCredentialDescriberTests : BaseSignedInAccountTests
{
    private RecoveryCodeCredentialDescriber Describer { get; } =
        new(TotpTestData.CreateSerializer());

    [Fact]
    public void Kind_Always_IsRecoveryCode()
    {
        Assert.Equal(SecondFactorKinds.RecoveryCode, Describer.Kind);
    }

    [Fact]
    public void Describe_Set_CountsTheCodesLeft()
    {
        var codes = TotpTestData.CreateCredential(
            "credential-1",
            kind: SecondFactorKinds.RecoveryCode
        );
        codes.Data = TotpTestData
            .CreateSerializer()
            .Serialize(
                new RecoveryCodeData(["hash-1", "hash-2", "hash-3"]),
                RecoveryCodeJsonContext.Default.Options
            );

        var state = Describer.Describe(MockContext.Object, codes);

        Assert.Equal(3, state.RemainingCodes);
        Assert.False(state.IsRegisteredElsewhere);
    }
}
