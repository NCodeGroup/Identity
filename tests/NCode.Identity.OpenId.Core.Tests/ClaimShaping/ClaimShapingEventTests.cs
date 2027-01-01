// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.ClaimShaping;
using NCode.Identity.OpenId.Principals;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.ClaimShaping;

public class ClaimShapingEventTests
{
    private static ClaimShapingEvent CreateEvent(
        string? subjectId,
        Func<CancellationToken, ValueTask<PrincipalMetadata?>> metadataFactory
    ) =>
        new(
            stage: ClaimShapingStages.AccessToken,
            tenantId: "tenant-1",
            clientId: "client-1",
            grantType: null,
            effectiveScopes: [],
            resources: [],
            requestClaims: null,
            subjectId: subjectId,
            acr: null,
            authenticationMethods: [],
            authTime: null,
            identityProvider: null,
            metadataFactory: metadataFactory
        );

    #region GetMetadataAsync Tests

    [Fact]
    public async Task GetMetadataAsync_CalledTwice_LoadsOnce()
    {
        var calls = 0;
        var metadata = PrincipalMetadata.Empty;
        var shapingEvent = CreateEvent(
            "subject-1",
            _ =>
            {
                calls++;
                return new ValueTask<PrincipalMetadata?>(metadata);
            }
        );

        var first = await shapingEvent.GetMetadataAsync(CancellationToken.None);
        var second = await shapingEvent.GetMetadataAsync(CancellationToken.None);

        Assert.Equal(1, calls);
        Assert.Equal(metadata, first);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task GetMetadataAsync_NoSubject_LoadsNothing()
    {
        var calls = 0;
        var shapingEvent = CreateEvent(
            null,
            _ =>
            {
                calls++;
                return new ValueTask<PrincipalMetadata?>(PrincipalMetadata.Empty);
            }
        );

        var result = await shapingEvent.GetMetadataAsync(CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(0, calls);
    }

    #endregion
}
