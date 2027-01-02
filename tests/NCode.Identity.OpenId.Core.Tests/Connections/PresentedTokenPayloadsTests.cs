// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Connections;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Connections;

public class PresentedTokenPayloadsTests
{
    #region TryReadUnverifiedPayload Tests

    [Fact]
    public void TryReadUnverifiedPayload_WhenTheTokenIsAJws_ReturnsThePayload()
    {
        // {"iss":"https://issuer.test"}
        const string token = "a.eyJpc3MiOiJodHRwczovL2lzc3Vlci50ZXN0In0.c";

        var result = PresentedTokenPayloads.TryReadUnverifiedPayload(token, out var payload);

        Assert.True(result);
        var issuer = payload.GetProperty("iss").GetString();
        Assert.Equal("https://issuer.test", issuer);
    }

    [Fact]
    public void TryReadUnverifiedPayload_WhenThePayloadHasAnIllegalCharacter_ReturnsFalse()
    {
        var result = PresentedTokenPayloads.TryReadUnverifiedPayload("a.b!.c", out _);

        Assert.False(result);
    }

    [Fact]
    public void TryReadUnverifiedPayload_WhenThePayloadLengthIsInvalid_ReturnsFalse()
    {
        var result = PresentedTokenPayloads.TryReadUnverifiedPayload("a.b.c", out _);

        Assert.False(result);
    }

    [Fact]
    public void TryReadUnverifiedPayload_WhenTheTokenHasFiveParts_ReturnsFalse()
    {
        var result = PresentedTokenPayloads.TryReadUnverifiedPayload("a.b.c.d.e", out _);

        Assert.False(result);
    }

    [Fact]
    public void TryReadUnverifiedPayload_WhenThePayloadIsNotAnObject_ReturnsFalse()
    {
        // [1]
        const string token = "a.WzFd.c";

        var result = PresentedTokenPayloads.TryReadUnverifiedPayload(token, out _);

        Assert.False(result);
    }

    #endregion
}
