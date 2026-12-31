// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.Secrets.Persistence.Protection;

public class SecretProtectionContextTests
{
    #region ForAccountCredential Tests

    [Fact]
    public void ForAccountCredential_Always_UsesThePurposeAndNamesTheAccountTheKindAndTheCredential()
    {
        var context = SecretProtectionContext.ForAccountCredential(
            "account-1",
            "totp",
            "credential-one"
        );

        Assert.Equal("account-credential", context.Purpose);
        Assert.Equal("9:account-1|4:totp|credential-one", context.ItemId);
    }

    [Fact]
    public void ForAccountCredential_PartsSplitDifferently_GiveDifferentItems()
    {
        var first = SecretProtectionContext.ForAccountCredential("ab", "c", "d");
        var second = SecretProtectionContext.ForAccountCredential("a", "bc", "d");

        Assert.NotEqual(first.ItemId, second.ItemId);
    }

    #endregion
}
