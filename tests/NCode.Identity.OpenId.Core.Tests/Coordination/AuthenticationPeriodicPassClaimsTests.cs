// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Coordination;
using Xunit;
using AuthenticationClaims = NCode.Identity.OpenId.Authentication.Coordination.PeriodicPassClaims;
using CoreClaims = NCode.Identity.OpenId.Coordination.PeriodicPassClaims;

namespace NCode.Identity.OpenId.Core.Tests.Coordination;

// Pins the Authentication copy of the helper to the Core copy, which PeriodicPassClaimsTests covers.
public sealed class AuthenticationPeriodicPassClaimsTests
{
    private static DateTimeOffset Now { get; } = new(2026, 12, 25, 12, 0, 30, TimeSpan.Zero);

    [Fact]
    public void Constants_MatchTheCoreCopy()
    {
        Assert.Equal(CoreClaims.Purpose, AuthenticationClaims.Purpose);
        Assert.Equal(CoreClaims.SkewAllowance, AuthenticationClaims.SkewAllowance);
    }

    [Fact]
    public void CreateName_MatchesTheCoreCopy()
    {
        var hostOptions = new CoordinationHostOptions { Cluster = "openid" };
        hostOptions.KeyspaceSegments.Add("eu");

        var name = AuthenticationClaims.CreateName(hostOptions, "pass-1");

        Assert.Equal(CoreClaims.CreateName(hostOptions, "pass-1"), name);
    }

    [Theory]
    [InlineData(60_000)]
    [InlineData(1_500)]
    public void GetWindow_MatchesTheCoreCopy(int milliseconds)
    {
        var interval = TimeSpan.FromMilliseconds(milliseconds) + TimeSpan.FromTicks(1);

        var window = AuthenticationClaims.GetWindow(Now, interval);

        Assert.Equal(CoreClaims.GetWindow(Now, interval), window);
    }
}
