// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.Metrics;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Identity.OpenId.Authentication.ClaimShaping;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Endpoints.UserInfo.Commands;
using NCode.Identity.OpenId.Authentication.Metrics;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Principals;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.ClaimShaping;

public class ClaimShapingUserInfoHandlerTests : BaseTests, IAsyncLifetime
{
    private const string TenantId = "tenant-1";
    private const string ClientId = "client-1";

    private Mock<IPrincipalMetadataProvider> MockMetadataProvider { get; }
    private FakeTimeProvider TimeProvider { get; } = new();
    private ServiceProvider MetricsProvider { get; } =
        new ServiceCollection().AddMetrics().BuildServiceProvider();

    public ClaimShapingUserInfoHandlerTests()
    {
        MockMetadataProvider = CreateStrictMock<IPrincipalMetadataProvider>();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await MetricsProvider.DisposeAsync();
    }

    #region Scaffolding

    private sealed class EditingShaper : IClaimShaper
    {
        public ClaimShapingEvent? Event { get; private set; }

        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        )
        {
            Event = context.Event;
            context.Api.Add("added", "yes");
            context.Api.Set("name", "replaced");
            context.Api.Remove("email");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SetSubShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        )
        {
            context.Api.Set("sub", "other");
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

    private static ClaimShaperRegistration Register<TShaper>(string name) =>
        new()
        {
            Name = name,
            Stages = [ClaimShapingStages.UserInfo],
            ShaperType = typeof(TShaper),
        };

    private (
        ClaimShapingUserInfoHandler handler,
        GetUserInfoClaimsCommand command,
        Dictionary<string, object> claims
    ) Create(ClaimShaperRegistration registration, Action<IServiceCollection> configureServices)
    {
        var services = new ServiceCollection();
        configureServices(services);
        var provider = services.BuildServiceProvider();
        DefaultHttpContext http = new() { RequestServices = provider };

        var mockContext = CreateStrictMock<OpenIdContext>();
        var mockClient = CreateStrictMock<OpenIdClient>();
        var mockTenant = CreateStrictMock<OpenIdTenant>();

        mockContext.SetupGet(x => x.Http).Returns(http).Verifiable();
        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        mockTenant.SetupGet(x => x.TenantId).Returns(TenantId).Verifiable();
        mockClient.SetupGet(x => x.ClientId).Returns(ClientId).Verifiable();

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
        identity.AddClaim(new Claim("scope", "openid profile"));
        identity.AddClaim(new Claim("acr", "urn:acr"));
        identity.AddClaim(new Claim("amr", "pwd"));
        var subject = new SubjectAuthentication(
            "scheme",
            new AuthenticationProperties(),
            new ClaimsPrincipal(identity),
            "subject-id"
        );

        var claims = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["sub"] = "subject-id",
            ["name"] = "Ada",
            ["email"] = "ada@example.com",
        };
        var command = new GetUserInfoClaimsCommand(
            mockContext.Object,
            mockClient.Object,
            subject,
            claims
        );

        var runner = new ClaimShapingRunner(
            new DefaultClaimShaperCatalog([registration]),
            TimeProvider,
            new AuthenticationMetrics(MetricsProvider.GetRequiredService<IMeterFactory>()),
            NullLogger<ClaimShapingRunner>.Instance
        );
        var handler = new ClaimShapingUserInfoHandler(runner, MockMetadataProvider.Object);

        return (handler, command, claims);
    }

    #endregion

    #region HandleAsync Tests

    [Fact]
    public async Task HandleAsync_Shaper_AddsReplacesAndRemovesAClaim()
    {
        var shaper = new EditingShaper();
        var (handler, command, claims) = Create(
            Register<EditingShaper>("editing"),
            services => services.AddSingleton(shaper)
        );

        await handler.HandleAsync(command, CancellationToken.None);

        Assert.Equal("yes", claims["added"]);
        Assert.Equal("replaced", claims["name"]);
        Assert.False(claims.ContainsKey("email"));
        var shapingEvent = Assert.IsType<ClaimShapingEvent>(shaper.Event);
        Assert.Equal(ClaimShapingStages.UserInfo, shapingEvent.Stage);
        Assert.Equal(TenantId, shapingEvent.TenantId);
        Assert.Equal(ClientId, shapingEvent.ClientId);
        Assert.Null(shapingEvent.GrantType);
        Assert.Equal(["openid", "profile"], shapingEvent.EffectiveScopes);
        Assert.Equal("subject-id", shapingEvent.SubjectId);
        Assert.Equal("urn:acr", shapingEvent.Acr);
        Assert.Equal(["pwd"], shapingEvent.AuthenticationMethods);
    }

    [Fact]
    public async Task HandleAsync_SetSub_Throws()
    {
        var (handler, command, claims) = Create(
            Register<SetSubShaper>("set-sub"),
            services => services.AddSingleton<SetSubShaper>()
        );

        var exception = await Assert.ThrowsAsync<ClaimShapingException>(async () =>
            await handler.HandleAsync(command, CancellationToken.None)
        );

        Assert.Equal(ClaimShapingStages.UserInfo, exception.Stage);
        Assert.IsType<ArgumentException>(exception.InnerException);
        Assert.Equal("subject-id", claims["sub"]);
    }

    [Fact]
    public async Task HandleAsync_ShaperThrows_Fails()
    {
        var (handler, command, _) = Create(
            Register<ThrowingShaper>("throwing"),
            services => services.AddSingleton<ThrowingShaper>()
        );

        var exception = await Assert.ThrowsAsync<ClaimShapingException>(async () =>
            await handler.HandleAsync(command, CancellationToken.None)
        );

        Assert.Equal("throwing", exception.ShaperName);
        Assert.IsType<InvalidOperationException>(exception.InnerException);
    }

    #endregion
}
