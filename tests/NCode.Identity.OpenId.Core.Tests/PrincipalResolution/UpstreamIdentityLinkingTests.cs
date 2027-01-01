// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Claims;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Core.Tests;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.PrincipalResolution;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.PrincipalResolution;

// The linking policy judges the principal the server built from an upstream identity, so these tests run the real
// mapper and factory in front of it (ADR-1564).
public sealed class UpstreamIdentityLinkingTests : BaseTests
{
    private const string TenantId = "tenant-1";
    private const string ConnectionId = "connection-1";
    private const string MatchedPrincipalId = "principal-9";
    private const string Address = "user@partner.example";
    private const string EmployeeId = "E-1001";

    private static ConnectionClaimMapping TrustsPartner { get; } =
        new()
        {
            Claims = new Dictionary<string, ImmutableArray<string>>
            {
                ["Email_Verified"] = ["forged"],
                ["email"] = ["email"],
            },
            TrustedEmailDomains = ["partner.example"],
        };

    private static ConnectionClaimMapping MapsEmployeeId { get; } =
        new()
        {
            Claims = new Dictionary<string, ImmutableArray<string>>
            {
                ["employee_id"] = ["employee"],
                ["employee_id_verified"] = ["employee_checked"],
            },
        };

    #region Scaffolding

    private ResolvedConnection CreateConnection(
        string joinClaim,
        string verifiedClaim,
        bool readsExplicitOnly
    )
    {
        var settings = CreateStrictMock<IReadOnlySettingCollection>();
        settings
            .Setup(x => x.GetValue(OpenIdSettingKeys.SubjectClaimTypes))
            .Returns(["sub"])
            .Verifiable();
        settings
            .Setup(x => x.GetValue(OpenIdSettingKeys.FederatedIdentityJoinClaim))
            .Returns(joinClaim)
            .Verifiable();
        settings
            .Setup(x => x.GetValue(OpenIdSettingKeys.FederatedIdentityVerifiedClaim))
            .Returns(verifiedClaim)
            .Verifiable();
        settings
            .Setup(x => x.GetValue(OpenIdSettingKeys.FederatedIdentityRequireVerified))
            .Returns(true)
            .Verifiable();
        if (readsExplicitOnly)
        {
            settings
                .Setup(x => x.GetValue(OpenIdSettingKeys.FederatedIdentityExplicitOnly))
                .Returns(false)
                .Verifiable();
        }

        return new ResolvedConnection
        {
            Connection = new PersistedConnectionBuilder
            {
                TenantId = TenantId,
                ConnectionId = ConnectionId,
                Strategy = "test",
            }.BuildSignInProjection(),
            Strategy = CreateStrictMock<IConnectionStrategy>().Object,
            Settings = settings.Object,
        };
    }

    private async ValueTask<ConnectionIdentity> CreateIdentityAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ConnectionClaimMapping claimMapping,
        IReadOnlyList<Claim> claims,
        CancellationToken cancellationToken
    )
    {
        var upstreamIdentity = new UpstreamIdentity
        {
            Subject = "subject-1",
            Issuer = "https://upstream.example",
            Claims = [.. claims],
            ClaimMapping = claimMapping,
            DefaultClaims = new Dictionary<string, ImmutableArray<string>>(),
        };

        var resolver = CreateStrictMock<IAuthenticationContextReferenceResolver>();
        resolver
            .Setup(x =>
                x.ResolveAsync(
                    It.IsAny<AuthenticationContextReferenceRequest>(),
                    CancellationToken.None
                )
            )
            .ReturnsAsync((string?)null)
            .Verifiable();
        var catalog = new DefaultServerOwnedClaimTypeCatalog([
            new DefaultServerOwnedClaimTypeDataSource(),
        ]);
        var factory = new DefaultUpstreamPrincipalFactory(
            new DefaultConnectionClaimMapper(),
            catalog,
            resolver.Object,
            new FakeTimeProvider()
        );

        var user = await factory.CreateAsync(
            openIdContext,
            connection,
            upstreamIdentity,
            "test",
            cancellationToken
        );
        return new ConnectionIdentity
        {
            Connection = connection,
            Subject = upstreamIdentity.Subject,
            Issuer = upstreamIdentity.Issuer,
            User = user,
        };
    }

    private OpenIdContext CreateContext()
    {
        var mockTenant = CreateStrictMock<OpenIdTenant>();
        mockTenant.Setup(x => x.TenantId).Returns(TenantId).Verifiable();
        var mockContext = CreateStrictMock<OpenIdContext>();
        mockContext.Setup(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        return mockContext.Object;
    }

    // A strict store manager without a setup also proves that an unverified key reads no stored identity.
    private IStoreManager CreateStoreManager(FederatedIdentityJoinKey? expectedJoinKey)
    {
        var storeManager = CreateStrictMock<IStoreManager>();
        if (expectedJoinKey is not { } joinKey)
        {
            return storeManager.Object;
        }

        var match = new PersistedFederatedIdentity
        {
            TenantId = TenantId,
            FederatedIdentityId = "identity-9",
            PrincipalId = MatchedPrincipalId,
            ConnectionId = "connection-9",
            Issuer = null,
            Subject = "subject-9",
            JoinKey = joinKey,
            ConcurrencyToken = string.Empty,
        };
        var identityStore = CreateStrictMock<IFederatedIdentityStore>();
        identityStore
            .Setup(x => x.GetByJoinKeyAsync(joinKey, CancellationToken.None))
            .ReturnsAsync([match])
            .Verifiable();
        storeManager
            .Setup(x => x.GetStore<IFederatedIdentityStore>())
            .Returns(identityStore.Object)
            .Verifiable();
        return storeManager.Object;
    }

    private async ValueTask<FederatedIdentityLinkDecision> ResolveAsync(
        ConnectionClaimMapping claimMapping,
        IReadOnlyList<Claim> claims,
        FederatedIdentityJoinKey? expectedJoinKey,
        CancellationToken cancellationToken
    )
    {
        var joinsOnEmail = claimMapping == TrustsPartner;
        var connection = CreateConnection(
            joinsOnEmail ? "email" : "employee_id",
            joinsOnEmail ? "email_verified" : "employee_id_verified",
            readsExplicitOnly: expectedJoinKey is not null
        );
        var openIdContext = CreateContext();
        var identity = await CreateIdentityAsync(
            openIdContext,
            connection,
            claimMapping,
            claims,
            cancellationToken
        );

        var storeManager = CreateStoreManager(expectedJoinKey);
        return await new DefaultFederatedIdentityLinkingPolicy().ResolveLinkAsync(
            openIdContext,
            identity,
            storeManager,
            cancellationToken
        );
    }

    #endregion

    #region ResolveLinkAsync Tests

    [Fact]
    public async Task ResolveLinkAsync_WhenTheProviderVouchesForATrustedDomain_AttachesToThePrincipal()
    {
        var joinKey = new FederatedIdentityJoinKey("email", Address);

        var decision = await ResolveAsync(
            TrustsPartner,
            [new Claim("email", Address), new Claim("email_verified", "true")],
            joinKey,
            CancellationToken.None
        );

        Assert.Equal(MatchedPrincipalId, decision.LinkedPrincipalId);
        Assert.Equal(joinKey, decision.JoinKey);
    }

    [Theory]
    [InlineData("victim@other.example", "true")]
    [InlineData(Address, "false")]
    [InlineData(Address, null)]
    public async Task ResolveLinkAsync_WhenTheEmailIsNotVerified_NeitherAttachesNorRecordsAKey(
        string address,
        string? assertion
    )
    {
        // The mapping also aims a claim of the provider's at the server's own claim type, in another case.
        List<Claim> claims = [new("email", address), new("forged", "true")];
        if (assertion is not null)
        {
            claims.Add(new Claim("email_verified", assertion));
        }

        var decision = await ResolveAsync(TrustsPartner, claims, null, CancellationToken.None);

        Assert.Null(decision.LinkedPrincipalId);
        Assert.Null(decision.JoinKey);
    }

    [Fact]
    public async Task ResolveLinkAsync_WhenAnotherMappedJoinClaimIsVerified_AttachesToThePrincipal()
    {
        var joinKey = new FederatedIdentityJoinKey("employee_id", EmployeeId);

        var decision = await ResolveAsync(
            MapsEmployeeId,
            [new Claim("employee", EmployeeId), new Claim("employee_checked", "true")],
            joinKey,
            CancellationToken.None
        );

        Assert.Equal(MatchedPrincipalId, decision.LinkedPrincipalId);
        Assert.Equal(joinKey, decision.JoinKey);
    }

    [Theory]
    [InlineData("false")]
    [InlineData(null)]
    public async Task ResolveLinkAsync_WhenAnotherMappedJoinClaimIsNotVerified_DoesNotAttach(
        string? assertion
    )
    {
        List<Claim> claims = [new("employee", EmployeeId)];
        if (assertion is not null)
        {
            claims.Add(new Claim("employee_checked", assertion));
        }

        var decision = await ResolveAsync(MapsEmployeeId, claims, null, CancellationToken.None);

        Assert.Null(decision.LinkedPrincipalId);
        Assert.Null(decision.JoinKey);
    }

    #endregion
}
