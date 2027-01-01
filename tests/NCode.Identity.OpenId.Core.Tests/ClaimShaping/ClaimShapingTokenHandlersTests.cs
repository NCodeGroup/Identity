// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.Metrics;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Identity.OpenId.Authentication.ClaimShaping;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Metrics;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Authentication.Tokens.Commands;
using NCode.Identity.OpenId.Authentication.Tokens.Models;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Principals;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Settings;
using NCode.Jose.Algorithms;
using NCode.Jose.Credentials;
using NCode.Secrets.Keys;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.ClaimShaping;

public class ClaimShapingTokenHandlersTests : BaseTests, IAsyncLifetime
{
    private const string TenantId = "tenant-1";
    private const string ClientId = "client-1";

    private Mock<IPrincipalMetadataProvider> MockMetadataProvider { get; }
    private FakeTimeProvider TimeProvider { get; } = new();
    private ServiceProvider MetricsProvider { get; } =
        new ServiceCollection().AddMetrics().BuildServiceProvider();

    public ClaimShapingTokenHandlersTests()
    {
        MockMetadataProvider = CreateStrictMock<IPrincipalMetadataProvider>();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await MetricsProvider.DisposeAsync();
    }

    #region Scaffolding

    private sealed class AddingShaper : IClaimShaper
    {
        public ClaimShapingEvent? Event { get; private set; }
        public bool SawSubjectClaim { get; private set; }
        public bool SawDefaultClaim { get; private set; }

        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        )
        {
            Event = context.Event;
            SawSubjectClaim = context.Api.TryGetValues("department", out _);
            SawDefaultClaim = context.Api.TryGetValues("default", out _);
            context.Api.Add("added", "yes");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ReplacingShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        )
        {
            context.Api.Set("default", "replaced");
            context.Api.Remove("department");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ActorRemovingShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        )
        {
            context.Api.Remove("act");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ThrowingShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        ) => throw new InvalidOperationException("boom");
    }

    private sealed class WaitingShaper : IClaimShaper
    {
        public async ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        ) => await Task.Delay(Timeout.Infinite, cancellationToken);
    }

    private sealed class IgnoringShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        ) => new(new TaskCompletionSource().Task);
    }

    private static ClaimShaperRegistration Register<TShaper>(string name, params string[] stages) =>
        new()
        {
            Name = name,
            Stages = [.. stages],
            ShaperType = typeof(TShaper),
        };

    private (
        ShapeAccessTokenClaimsHandler handler,
        GetAccessTokenPayloadClaimsCommand command,
        Dictionary<string, object> payloadClaims,
        List<Claim> subjectClaims
    ) Create(
        ClaimShaperRegistration[] registrations,
        Action<IServiceCollection> configureServices,
        bool runsShapers = true
    )
    {
        var services = new ServiceCollection();
        configureServices(services);
        var provider = services.BuildServiceProvider();
        DefaultHttpContext http = new() { RequestServices = provider };

        var mockContext = CreateStrictMock<OpenIdContext>();
        var mockClient = CreateStrictMock<OpenIdClient>();
        var mockTenant = CreateStrictMock<OpenIdTenant>();

        if (runsShapers)
        {
            mockContext.SetupGet(x => x.Http).Returns(http).Verifiable();
            mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
            mockTenant.SetupGet(x => x.TenantId).Returns(TenantId).Verifiable();
            mockClient.SetupGet(x => x.ClientId).Returns(ClientId).Verifiable();
        }

        var mockSettings = CreateStrictMock<IReadOnlySettingCollection>();
        IReadOnlyCollection<string>? selection = null;
        mockSettings
            .Setup(x =>
                x.TryGetValue(It.IsAny<SettingKey<IReadOnlyCollection<string>>>(), out selection)
            )
            .Returns(false)
            .Verifiable();
        mockClient.SetupGet(x => x.Settings).Returns(mockSettings.Object).Verifiable();

        var identity = new ClaimsIdentity("test");
        identity.AddClaim(new Claim("acr", "urn:acr"));
        identity.AddClaim(new Claim("amr", "pwd"));
        identity.AddClaim(new Claim("amr", "otp"));
        identity.AddClaim(new Claim("auth_time", "1735689600"));
        identity.AddClaim(new Claim("idp", "local"));
        var subject = new SubjectAuthentication(
            "scheme",
            new AuthenticationProperties(),
            new ClaimsPrincipal(identity),
            "subject-id"
        );

        var tokenRequest = new CreateSecurityTokenRequest
        {
            CreatedWhen = DateTimeOffset.Parse(
                "2025-01-01T00:00:00Z",
                CultureInfo.InvariantCulture
            ),
            GrantType = OpenIdProtocol.GrantTypes.AuthorizationCode,
            OriginalScopes = ["openid"],
            EffectiveScopes = ["openid"],
            Resources = ["https://api"],
            SubjectAuthentication = subject,
        };
        var signingCredentials = new JoseSigningCredentials(
            CreatePartialMock<SecretKey>().Object,
            CreatePartialMock<SignatureAlgorithm>().Object
        );
        var tokenContext = new SecurityTokenContext(
            tokenRequest,
            signingCredentials,
            EncryptionCredentials: null,
            TokenType: OpenIdProtocol.TokenTypes.AccessToken
        );

        var payloadClaims = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["default"] = "value",
        };
        var subjectClaims = new List<Claim> { new("department", "sales") };
        var command = new GetAccessTokenPayloadClaimsCommand(
            mockContext.Object,
            mockClient.Object,
            tokenContext,
            subjectClaims,
            payloadClaims
        );

        var runner = new ClaimShapingRunner(
            new DefaultClaimShaperCatalog(registrations),
            TimeProvider,
            new AuthenticationMetrics(MetricsProvider.GetRequiredService<IMeterFactory>()),
            NullLogger<ClaimShapingRunner>.Instance
        );
        var handler = new ShapeAccessTokenClaimsHandler(runner, MockMetadataProvider.Object);

        return (handler, command, payloadClaims, subjectClaims);
    }

    #endregion

    #region HandleAsync Tests

    [Fact]
    public async Task HandleAsync_Shaper_SeesTheDefaultClaimsAndAddsOne()
    {
        var shaper = new AddingShaper();
        var (handler, command, payloadClaims, _) = Create(
            [Register<AddingShaper>("adding", ClaimShapingStages.AccessToken)],
            services => services.AddSingleton(shaper)
        );

        await handler.HandleAsync(command, CancellationToken.None);

        Assert.True(shaper.SawDefaultClaim);
        Assert.True(shaper.SawSubjectClaim);
        Assert.Equal("yes", payloadClaims["added"]);
        var shapingEvent = Assert.IsType<ClaimShapingEvent>(shaper.Event);
        Assert.Equal(ClaimShapingStages.AccessToken, shapingEvent.Stage);
        Assert.Equal(TenantId, shapingEvent.TenantId);
        Assert.Equal(ClientId, shapingEvent.ClientId);
        Assert.Equal("subject-id", shapingEvent.SubjectId);
        Assert.Equal("urn:acr", shapingEvent.Acr);
        Assert.Equal(["pwd", "otp"], shapingEvent.AuthenticationMethods);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1735689600), shapingEvent.AuthTime);
        Assert.Equal("local", shapingEvent.IdentityProvider);
        Assert.Equal(["https://api"], shapingEvent.Resources);
    }

    [Fact]
    public async Task HandleAsync_Shaper_ReplacesAndRemovesAClaim()
    {
        var (handler, command, payloadClaims, subjectClaims) = Create(
            [Register<ReplacingShaper>("replacing", ClaimShapingStages.AccessToken)],
            services => services.AddSingleton<ReplacingShaper>()
        );

        await handler.HandleAsync(command, CancellationToken.None);

        Assert.Equal("replaced", payloadClaims["default"]);
        Assert.Empty(subjectClaims);
    }

    // A delegation token that lost its actor would read as an impersonation token. See ADR-1570.
    [Fact]
    public async Task HandleAsync_ShaperRemovesTheActorOfADelegation_FailsAndKeepsIt()
    {
        var (handler, command, payloadClaims, _) = Create(
            [Register<ActorRemovingShaper>("actor-removing", ClaimShapingStages.AccessToken)],
            services => services.AddSingleton<ActorRemovingShaper>()
        );
        var act = new Dictionary<string, object> { ["sub"] = "actor" };
        payloadClaims["act"] = act;

        var exception = await Assert.ThrowsAsync<ClaimShapingException>(async () =>
            await handler.HandleAsync(command, CancellationToken.None)
        );

        Assert.IsType<ArgumentException>(exception.InnerException);
        Assert.Same(act, payloadClaims["act"]);
    }

    [Fact]
    public async Task HandleAsync_ShaperForAnotherStage_DoesNotRun()
    {
        var shaper = new AddingShaper();
        var (handler, command, payloadClaims, _) = Create(
            [Register<AddingShaper>("adding", ClaimShapingStages.IdToken)],
            services => services.AddSingleton(shaper),
            runsShapers: false
        );

        await handler.HandleAsync(command, CancellationToken.None);

        Assert.Null(shaper.Event);
        Assert.False(payloadClaims.ContainsKey("added"));
    }

    [Fact]
    public async Task HandleAsync_NoShaperApplies_LeavesTheClaims()
    {
        var (handler, command, payloadClaims, subjectClaims) = Create(
            [Register<AddingShaper>("adding", ClaimShapingStages.IdToken)],
            services => services.AddSingleton<AddingShaper>(),
            runsShapers: false
        );

        await handler.HandleAsync(command, CancellationToken.None);

        Assert.Equal(["default"], payloadClaims.Keys);
        Assert.Single(subjectClaims);
        MockMetadataProvider.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task HandleAsync_ShaperThrows_ThrowsClaimShapingException()
    {
        var (handler, command, _, _) = Create(
            [Register<ThrowingShaper>("throwing", ClaimShapingStages.AccessToken)],
            services => services.AddSingleton<ThrowingShaper>()
        );

        var exception = await Assert.ThrowsAsync<ClaimShapingException>(async () =>
            await handler.HandleAsync(command, CancellationToken.None)
        );

        Assert.Equal("throwing", exception.ShaperName);
        Assert.Equal(ClaimShapingStages.AccessToken, exception.Stage);
        Assert.IsType<InvalidOperationException>(exception.InnerException);
    }

    [Fact]
    public async Task HandleAsync_ShaperRunsPastItsBound_Fails()
    {
        var (handler, command, _, _) = Create(
            [Register<WaitingShaper>("waiting", ClaimShapingStages.AccessToken)],
            services => services.AddSingleton<WaitingShaper>()
        );

        var task = handler.HandleAsync(command, CancellationToken.None).AsTask();
        TimeProvider.Advance(ClaimShapingRunner.ShaperTimeout + TimeSpan.FromSeconds(1));

        var exception = await Assert.ThrowsAsync<ClaimShapingException>(() => task);
        Assert.True(exception.InnerException is OperationCanceledException or TimeoutException);
    }

    [Fact]
    public async Task HandleAsync_ShaperIgnoresItsToken_FailsAtItsBound()
    {
        var (handler, command, _, _) = Create(
            [Register<IgnoringShaper>("ignoring", ClaimShapingStages.AccessToken)],
            services => services.AddSingleton<IgnoringShaper>()
        );

        var task = handler.HandleAsync(command, CancellationToken.None).AsTask();
        TimeProvider.Advance(ClaimShapingRunner.ShaperTimeout + TimeSpan.FromSeconds(1));

        var exception = await Assert.ThrowsAsync<ClaimShapingException>(() => task);
        Assert.IsType<TimeoutException>(exception.InnerException);
    }

    #endregion
}
