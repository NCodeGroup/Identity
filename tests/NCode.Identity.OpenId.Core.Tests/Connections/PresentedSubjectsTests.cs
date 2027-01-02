// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using System.Text.Json;
using Moq;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Environments;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.PrincipalResolution;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Connections;

public class PresentedSubjectsTests : BaseTests
{
    private const string ConnectionId = "connection-1";
    private const string ConnectionName = "employees";

    private ResolvedConnection CreateConnection() =>
        new()
        {
            Connection = new PersistedConnectionBuilder
            {
                ConnectionId = ConnectionId,
                Name = ConnectionName,
            }.BuildSignInProjection(),
            Strategy = CreateStrictMock<IConnectionStrategy>().Object,
            Settings = CreateStrictMock<IReadOnlySettingCollection>().Object,
        };

    #region CreateConnectedSubject Tests

    [Fact]
    public void CreateConnectedSubject_WhenCalled_AddsTheConnectionClaimToTheNormalizedSubject()
    {
        const string principalId = "principal-1";
        var connection = CreateConnection();
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "upstream-sub")]));
        var normalized = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", principalId)]));
        var mockContext = CreateStrictMock<OpenIdContext>();
        mockContext
            .Setup(x => x.NormalizeSubjectId(principal, principalId))
            .Returns(normalized)
            .Verifiable();
        var mockEnvironment = CreateStrictMock<OpenIdEnvironment>();
        mockEnvironment
            .Setup(x => x.GetSubjectIdentity(normalized))
            .Returns(normalized.Identities.First())
            .Verifiable();
        mockContext.SetupGet(x => x.Environment).Returns(mockEnvironment.Object).Verifiable();

        var result = PresentedSubjects.CreateConnectedSubject(
            mockContext.Object,
            connection,
            principal,
            principalId
        );

        Assert.Same(normalized, result);
        var connectionClaim = Assert.Single(result.FindAll(ConnectionClaimTypes.Connection));
        Assert.Equal(ConnectionId, connectionClaim.Value);
    }

    #endregion

    #region ResolvePrincipalIdAsync Tests

    [Fact]
    public async Task ResolvePrincipalIdAsync_WhenCalled_ResolvesThroughTheConnectionIdentity()
    {
        const string subject = "upstream-sub";
        const string issuer = "https://upstream.test";
        var connection = CreateConnection();
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", subject)]));
        var mockContext = CreateStrictMock<OpenIdContext>();
        var mockResolver = CreateStrictMock<IPrincipalResolver>();
        mockResolver
            .Setup(x =>
                x.ResolvePrincipalIdAsync(
                    mockContext.Object,
                    It.Is<ConnectionIdentity>(identity =>
                        ReferenceEquals(identity.Connection, connection)
                        && identity.Subject == subject
                        && identity.Issuer == issuer
                        && ReferenceEquals(identity.User, principal)
                    ),
                    CancellationToken.None
                )
            )
            .ReturnsAsync("principal-1")
            .Verifiable();

        var result = await PresentedSubjects.ResolvePrincipalIdAsync(
            mockResolver.Object,
            mockContext.Object,
            connection,
            principal,
            subject,
            issuer,
            CancellationToken.None
        );

        Assert.Equal("principal-1", result);
    }

    #endregion

    #region TryReadUnverifiedIssuer Tests

    [Fact]
    public void TryReadUnverifiedIssuer_WhenTheFirstStrategyCannotRead_UsesTheNextThatCan()
    {
        const string token = "token";
        const string issuer = "https://upstream.test";
        var first = CreateStrictMock<IPresentedTokenStrategy>();
        string? none;
        first.Setup(x => x.TryReadIssuer(token, out none)).Returns(false).Verifiable();
        var second = CreateStrictMock<IPresentedTokenStrategy>();
        string? read = issuer;
        second.Setup(x => x.TryReadIssuer(token, out read)).Returns(true).Verifiable();

        var result = PresentedSubjects.TryReadUnverifiedIssuer(
            [first.Object, second.Object],
            token,
            out var actual
        );

        Assert.True(result);
        Assert.Equal(issuer, actual);
    }

    [Fact]
    public void TryReadUnverifiedIssuer_WhenNoStrategyCanRead_ReturnsFalse()
    {
        const string token = "token";
        var strategy = CreateStrictMock<IPresentedTokenStrategy>();
        string? none;
        strategy.Setup(x => x.TryReadIssuer(token, out none)).Returns(false).Verifiable();

        var result = PresentedSubjects.TryReadUnverifiedIssuer(
            [strategy.Object],
            token,
            out var actual
        );

        Assert.False(result);
        Assert.Null(actual);
    }

    [Fact]
    public void TryReadUnverifiedIssuer_WhenAStrategyJudgesNoPresentedToken_SkipsIt()
    {
        const string token = "token";
        const string issuer = "https://upstream.test";
        var plain = CreateStrictMock<IConnectionStrategy>();
        var presented = CreateStrictMock<IPresentedTokenStrategy>();
        string? read = issuer;
        presented.Setup(x => x.TryReadIssuer(token, out read)).Returns(true).Verifiable();

        var result = PresentedSubjects.TryReadUnverifiedIssuer(
            [plain.Object, presented.Object],
            token,
            out var actual
        );

        Assert.True(result);
        Assert.Equal(issuer, actual);
    }

    #endregion

    #region ReadAuthTime Tests

    private static DateTimeOffset RequestTime { get; } =
        DateTimeOffset.FromUnixTimeSeconds(2_000_000_000);

    [Fact]
    public void ReadAuthTime_WhenTheTokenHasAnAuthTime_ReturnsIt()
    {
        var payload = JsonElement.Parse("""{"auth_time":1900000000,"iat":1800000000}""");

        var result = PresentedSubjects.ReadAuthTime(payload, RequestTime);

        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_900_000_000), result);
    }

    [Fact]
    public void ReadAuthTime_WhenThereIsNoAuthTime_UsesIat()
    {
        var payload = JsonElement.Parse("""{"iat":1800000000}""");

        var result = PresentedSubjects.ReadAuthTime(payload, RequestTime);

        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000), result);
    }

    [Fact]
    public void ReadAuthTime_WhenTheTimeIsLaterThanTheRequest_ReturnsTheRequestTime()
    {
        var payload = JsonElement.Parse("""{"auth_time":2100000000}""");

        var result = PresentedSubjects.ReadAuthTime(payload, RequestTime);

        Assert.Equal(RequestTime, result);
    }

    [Fact]
    public void ReadAuthTime_WhenThereIsNeither_ReturnsTheRequestTime()
    {
        var payload = JsonElement.Parse("""{}""");

        var result = PresentedSubjects.ReadAuthTime(payload, RequestTime);

        Assert.Equal(RequestTime, result);
    }

    #endregion
}
