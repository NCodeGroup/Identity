// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Security.Claims;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Connections;

public class DefaultUpstreamPrincipalFactoryTests : BaseTests
{
    private const string TenantId = "tenant-1";
    private const string ConnectionId = "connection-1";
    private const string ConnectionName = "partner";
    private const string Subject = "Upstream-Subject-1";
    private const string AuthenticationType = "test-authentication-type";

    private static DateTimeOffset Now { get; } = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private Mock<IAuthenticationContextReferenceResolver> MockResolver { get; }
    private DefaultUpstreamPrincipalFactory Factory { get; }

    public DefaultUpstreamPrincipalFactoryTests()
    {
        MockResolver = CreateStrictMock<IAuthenticationContextReferenceResolver>();
        var catalog = new DefaultServerOwnedClaimTypeCatalog([
            new DefaultServerOwnedClaimTypeDataSource(),
        ]);
        Factory = new DefaultUpstreamPrincipalFactory(
            new DefaultConnectionClaimMapper(),
            catalog,
            MockResolver.Object,
            new FakeTimeProvider(Now)
        );
    }

    #region Scaffolding

    private OpenIdContext CreateContext()
    {
        var mockTenant = CreateStrictMock<OpenIdTenant>();
        mockTenant.Setup(x => x.TenantId).Returns(TenantId).Verifiable();

        var mockContext = CreateStrictMock<OpenIdContext>();
        mockContext.Setup(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        return mockContext.Object;
    }

    private ResolvedConnection CreateConnection(params string[] subjectClaimTypes)
    {
        IReadOnlyCollection<string> configured = subjectClaimTypes is []
            ? ["sub"]
            : subjectClaimTypes;
        var mockSettings = CreateStrictMock<IReadOnlySettingCollection>();
        mockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.SubjectClaimTypes))
            .Returns(configured)
            .Verifiable();
        return CreateConnection(mockSettings.Object);
    }

    private ResolvedConnection CreateConnection(IReadOnlySettingCollection settings) =>
        new()
        {
            Connection = new PersistedConnectionBuilder
            {
                TenantId = TenantId,
                ConnectionId = ConnectionId,
                Name = ConnectionName,
                Strategy = "test",
            }.BuildSignInProjection(),
            Strategy = CreateStrictMock<IConnectionStrategy>().Object,
            Settings = settings,
        };

    // The resolver answers the methods it was asked with, so a test reads from the acr which ones reached it.
    private void SetupResolver(ResolvedConnection connection) =>
        MockResolver
            .Setup(x =>
                x.ResolveAsync(
                    It.Is<AuthenticationContextReferenceRequest>(request =>
                        request.IdentityProvider == ConnectionName
                        && request.Settings == connection.Settings
                    ),
                    CancellationToken.None
                )
            )
            .ReturnsAsync(
                (AuthenticationContextReferenceRequest request, CancellationToken _) =>
                    string.Join(' ', request.AuthenticationMethods)
            )
            .Verifiable();

    private static UpstreamIdentity CreateIdentity(
        ImmutableArray<Claim>? claims = null,
        ConnectionClaimMapping? claimMapping = null,
        DateTimeOffset? authenticationTime = null,
        string subject = Subject
    ) =>
        new()
        {
            Subject = subject,
            Issuer = "https://upstream.example",
            Claims = claims ?? [],
            ClaimMapping = claimMapping ?? new ConnectionClaimMapping(),
            DefaultClaims = new Dictionary<string, ImmutableArray<string>> { ["name"] = ["name"] },
            AuthenticationTime = authenticationTime,
            AuthenticationMethods = ["pwd", "mfa"],
        };

    private static ConnectionClaimMapping MapTo(params string[] targets) =>
        new()
        {
            Claims = targets.ToDictionary(
                target => target,
                ImmutableArray<string> (_) => ["source"]
            ),
            TrustedEmailDomains = ["partner.example"],
            TrustUnmarkedEmail = true,
        };

    private async ValueTask<ClaimsPrincipal> CreateAsync(
        ResolvedConnection connection,
        UpstreamIdentity upstreamIdentity,
        CancellationToken cancellationToken
    )
    {
        var openIdContext = CreateContext();
        SetupResolver(connection);
        return await Factory.CreateAsync(
            openIdContext,
            connection,
            upstreamIdentity,
            AuthenticationType,
            cancellationToken
        );
    }

    #endregion

    #region CreateAsync Tests

    [Fact]
    public async Task CreateAsync_Always_StampsTheServersClaimsAndTheMappedOnes()
    {
        var identity = CreateIdentity([new Claim("name", "User"), new Claim("role", "admin")]);

        var principal = await CreateAsync(CreateConnection(), identity, CancellationToken.None);

        var authTime = Now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var claims = principal.Claims.Select(claim => (claim.Type, claim.Value));
        Assert.Equal(
            [
                ("sub", Subject),
                ("urn:ncode:identity:connection", ConnectionId),
                ("idp", ConnectionName),
                ("tid", TenantId),
                ("auth_time", authTime),
                ("name", "User"),
            ],
            claims
        );
        Assert.Equal(AuthenticationType, principal.Identity?.AuthenticationType);
    }

    [Fact]
    public async Task CreateAsync_WhenTheTenantNamesItsSubjectClaim_StampsTheSubjectUnderTheFirst()
    {
        var connection = CreateConnection("employee_number", "sub");

        var principal = await CreateAsync(connection, CreateIdentity(), CancellationToken.None);

        Assert.Equal(Subject, principal.FindFirstValue("employee_number"));
        Assert.Null(principal.FindFirst("sub"));
    }

    [Theory]
    [InlineData(-3600, -3600)]
    [InlineData(3600, 0)]
    public async Task CreateAsync_WhenTheProviderAssertsATime_StampsItButNeverALaterOne(
        int assertedOffset,
        int expectedOffset
    )
    {
        var identity = CreateIdentity(authenticationTime: Now.AddSeconds(assertedOffset));

        var principal = await CreateAsync(CreateConnection(), identity, CancellationToken.None);

        var authTime = principal.FindFirst("auth_time");
        var expected = Now.AddSeconds(expectedOffset).ToUnixTimeSeconds();
        Assert.Equal(expected.ToString(CultureInfo.InvariantCulture), authTime?.Value);
        Assert.Equal(ClaimValueTypes.Integer64, authTime?.ValueType);
    }

    [Fact]
    public async Task CreateAsync_WhenTheConnectionTrustsTheMethods_StampsThemAndResolvesTheAcr()
    {
        var mapping = new ConnectionClaimMapping { TrustAuthenticationMethods = true };
        var identity = CreateIdentity(claimMapping: mapping);

        var principal = await CreateAsync(CreateConnection(), identity, CancellationToken.None);

        Assert.Equal(["pwd", "mfa"], principal.FindAll("amr").Select(claim => claim.Value));
        Assert.Equal("pwd mfa", principal.FindFirstValue("acr"));
    }

    [Fact]
    public async Task CreateAsync_WhenTheConnectionDoesNotTrustTheMethods_KeepsThemFromTheAmrAndTheAcr()
    {
        var principal = await CreateAsync(
            CreateConnection(),
            CreateIdentity(),
            CancellationToken.None
        );

        Assert.Null(principal.FindFirst("amr"));
        Assert.Null(principal.FindFirst("acr"));
    }

    public static TheoryData<string> ServerOwnedClaimTypes { get; } =
        new(new DefaultServerOwnedClaimTypeDataSource().Collection.Select(x => x.Name));

    [Theory]
    [MemberData(nameof(ServerOwnedClaimTypes))]
    [InlineData("nameid")]
    [InlineData("Email_Verified")]
    public async Task CreateAsync_WhenAMappingTargetsAServerOwnedClaim_DropsIt(string target)
    {
        var identity = CreateIdentity([new Claim("source", "forged")], MapTo(target, "other"));

        var principal = await CreateAsync(
            CreateConnection("sub", "nameid"),
            identity,
            CancellationToken.None
        );

        Assert.DoesNotContain(principal.FindAll(target), claim => claim.Value == "forged");
        Assert.Equal("forged", principal.FindFirstValue("other"));
    }

    [Theory]
    [InlineData("user@partner.example", "true")]
    [InlineData("user@other.example", "false")]
    public async Task CreateAsync_WhenAnEmailIsMapped_StampsWhetherItIsVerified(
        string address,
        string expected
    )
    {
        var identity = CreateIdentity([new Claim("source", address)], MapTo("email"));

        var principal = await CreateAsync(CreateConnection(), identity, CancellationToken.None);

        Assert.Equal(address, principal.FindFirstValue("email"));
        var emailVerified = Assert.Single(principal.FindAll("email_verified"));
        Assert.Equal(expected, emailVerified.Value);
        Assert.Equal(ClaimValueTypes.Boolean, emailVerified.ValueType);
    }

    [Fact]
    public async Task CreateAsync_WhenNoEmailIsMapped_StampsNoVerification()
    {
        var identity = CreateIdentity([new Claim("email_verified", "true")]);

        var principal = await CreateAsync(CreateConnection(), identity, CancellationToken.None);

        Assert.Null(principal.FindFirst("email_verified"));
    }

    [Fact]
    public async Task CreateAsync_WhenTheEmailCarriesTheTenantsSubject_DropsItWithItsVerification()
    {
        var identity = CreateIdentity(
            [new Claim("source", "user@partner.example")],
            MapTo("email")
        );

        var principal = await CreateAsync(
            CreateConnection("sub", "email"),
            identity,
            CancellationToken.None
        );

        Assert.Null(principal.FindFirst("email"));
        Assert.Null(principal.FindFirst("email_verified"));
    }

    [Fact]
    public async Task CreateAsync_WhenTheIdentityHasNoSubject_Throws()
    {
        var openIdContext = CreateStrictMock<OpenIdContext>().Object;
        var settings = CreateStrictMock<IReadOnlySettingCollection>();
        var connection = CreateConnection(settings.Object);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            Factory
                .CreateAsync(
                    openIdContext,
                    connection,
                    CreateIdentity(subject: string.Empty),
                    AuthenticationType,
                    CancellationToken.None
                )
                .AsTask()
        );
    }

    #endregion
}
