// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.Secrets.Persistence.Protection;

public class SecretProtectionContextTests
{
    [Fact]
    public void ForAccountCredential_Always_UsesTheAccountCredentialPurpose()
    {
        var context = SecretProtectionContext.ForAccountCredential("credential-one");

        Assert.Equal("account-credential", context.Purpose);
        Assert.Equal("credential-one", context.ItemId);
    }
}
