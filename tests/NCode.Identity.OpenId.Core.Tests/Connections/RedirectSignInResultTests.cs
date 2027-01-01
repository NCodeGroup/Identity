// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Connections;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Connections;

public class RedirectSignInResultTests
{
    #region Success Tests

    [Fact]
    public void Success_WhenGivenAnIdentity_IsSuccess()
    {
        var identity = new UpstreamIdentity
        {
            Subject = "subject-1",
            Issuer = null,
            Claims = [],
            ClaimMapping = new ConnectionClaimMapping(),
            DefaultClaims =
                new Dictionary<string, System.Collections.Immutable.ImmutableArray<string>>(),
        };

        var result = RedirectSignInResult.Success(identity);

        Assert.True(result.IsSuccess);
        Assert.Same(identity, result.Identity);
        Assert.Null(result.FailureReason);
    }

    #endregion

    #region Fail Tests

    [Fact]
    public void Fail_WhenGivenAReason_IsNotSuccess()
    {
        var result = RedirectSignInResult.Fail(RedirectSignInFailureReasons.ProviderError);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Identity);
        Assert.Equal("provider_error", result.FailureReason);
    }

    [Fact]
    public void Fail_WhenGivenAnEmptyReason_Throws()
    {
        Assert.Throws<ArgumentException>(() => RedirectSignInResult.Fail(string.Empty));
    }

    #endregion
}
