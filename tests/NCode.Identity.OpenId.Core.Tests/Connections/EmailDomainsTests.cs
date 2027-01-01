// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Connections;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Connections;

public class EmailDomainsTests
{
    #region TryNormalize Tests

    [Theory]
    [InlineData("partner.example", "partner.example")]
    [InlineData("Partner.EXAMPLE", "partner.example")]
    [InlineData("bücher.example", "xn--bcher-kva.example")]
    [InlineData("XN--BCHER-KVA.example", "xn--bcher-kva.example")]
    public void TryNormalize_WhenTheValueIsADomain_ReturnsItsComparableForm(
        string domain,
        string expected
    )
    {
        Assert.True(EmailDomains.TryNormalize(domain, out var normalizedDomain));
        Assert.Equal(expected, normalizedDomain);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("*.partner.example")]
    [InlineData("@partner.example")]
    [InlineData("partner.example.")]
    [InlineData(".partner.example")]
    [InlineData("partner..example")]
    [InlineData("-partner.example")]
    [InlineData("partner.example:25")]
    [InlineData("https://partner.example")]
    [InlineData("partner example")]
    [InlineData("partner.example\n")]
    [InlineData("192.0.2.1")]
    [InlineData("[192.0.2.1]")]
    public void TryNormalize_WhenTheValueIsNotADomain_ReturnsFalse(string domain)
    {
        Assert.False(EmailDomains.TryNormalize(domain, out _));
    }

    #endregion
}
