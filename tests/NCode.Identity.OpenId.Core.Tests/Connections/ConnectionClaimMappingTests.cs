// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using NCode.Identity.OpenId.Connections;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Connections;

public class ConnectionClaimMappingTests
{
    #region Deserialize Tests

    [Fact]
    public void Deserialize_WhenTheDocumentIsEmpty_TrustsNothing()
    {
        var mapping = JsonSerializer.Deserialize<ConnectionClaimMapping>("{}");

        Assert.NotNull(mapping);
        Assert.Null(mapping.Claims);
        Assert.Empty(mapping.TrustedEmailDomains);
        Assert.False(mapping.TrustUnmarkedEmail);
        Assert.False(mapping.TrustAuthenticationMethods);
    }

    #endregion

    #region Serialize Tests

    [Fact]
    public void Serialize_WhenTheDocumentIsRead_RoundTripsEveryMember()
    {
        const string document =
            """{"claims":{"name":["name","cn"]},"trusted_email_domains":["partner.example"],"trust_unmarked_email":true,"trust_authentication_methods":true,"other":1}""";

        var mapping = JsonSerializer.Deserialize<ConnectionClaimMapping>(document);

        Assert.NotNull(mapping);
        Assert.NotNull(mapping.Claims);
        Assert.Equal(["name", "cn"], mapping.Claims["name"]);
        Assert.Equal(["partner.example"], mapping.TrustedEmailDomains);
        Assert.True(mapping.TrustUnmarkedEmail);
        Assert.True(mapping.TrustAuthenticationMethods);
        Assert.Equal(document, JsonSerializer.Serialize(mapping));
    }

    #endregion
}
