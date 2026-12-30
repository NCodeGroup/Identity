// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using Moq;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Endpoints.EndSession.Commands;
using NCode.Identity.OpenId.Authentication.Endpoints.EndSession.Handlers;
using NCode.Identity.OpenId.Authentication.Endpoints.EndSession.Messages;
using NCode.Identity.OpenId.Authentication.Endpoints.EndSession.Models;
using NCode.Identity.OpenId.Authentication.Logging;
using NCode.Identity.OpenId.Authentication.Sessions;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Settings;
using NCode.Mediator;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Endpoints.EndSession;

public class DefaultEndSessionHandlerTests : BaseTests
{
    private const string SubjectId = "subject-1";
    private const string SessionId = "sid-1";
    private const string ClientId = "client-1";
    private const string RedirectUri = "https://rp.example/after-logout";
    private const string LoginScheme = "op-login";
    private const string ClientLoginScheme = "client-login";

    private Mock<IOpenIdClientResolver> MockClientResolver { get; }
    private Mock<IRedirectUriKindCatalog> MockRedirectUriKindCatalog { get; }
    private Mock<IFrontChannelLogoutService> MockFrontChannelLogoutService { get; }
    private Mock<ISessionStateService> MockSessionStateService { get; }
    private Mock<ISessionService> MockSessionService { get; }
    private FakeLogger<DefaultEndSessionHandler> Logger { get; } = new();
    private DefaultEndSessionHandler Handler { get; }

    public DefaultEndSessionHandlerTests()
    {
        MockClientResolver = CreateStrictMock<IOpenIdClientResolver>();
        MockRedirectUriKindCatalog = CreateStrictMock<IRedirectUriKindCatalog>();
        MockFrontChannelLogoutService = CreateStrictMock<IFrontChannelLogoutService>();
        MockSessionStateService = CreateStrictMock<ISessionStateService>();
        MockSessionService = CreateStrictMock<ISessionService>();
        Handler = new DefaultEndSessionHandler(
            MockClientResolver.Object,
            MockRedirectUriKindCatalog.Object,
            MockFrontChannelLogoutService.Object,
            MockSessionStateService.Object,
            MockSessionService.Object,
            Logger
        );
    }

    #region Scaffolding

    private sealed record Scaffold(
        EndSessionCommand Command,
        Mock<OpenIdContext> Context,
        Mock<IMediator> Mediator,
        Mock<IAuthenticationService> AuthenticationService
    );

    private Scaffold CreateScaffold(
        EndSessionSubject subject,
        string? postLogoutRedirectUri,
        string? state
    )
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        var mockMediator = CreateStrictMock<IMediator>();
        var mockRequest = CreateStrictMock<IEndSessionRequest>();
        var mockAuthService = CreateStrictMock<IAuthenticationService>();

        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton(mockAuthService.Object);
        var httpContext = new DefaultHttpContext
        {
            RequestServices = serviceCollection.BuildServiceProvider(),
        };

        var namesALogin = subject.SubjectId is not null || subject.SessionId is not null;

        mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        mockContext.SetupGet(x => x.Http).Returns(httpContext).Verifiable();

        var mockTenant = CreateStrictMock<OpenIdTenant>();
        var mockSettingsProvider = CreateStrictMock<IReadOnlySettingCollectionProvider>();
        var mockSettings = CreateStrictMock<IReadOnlySettingCollection>();
        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        mockTenant
            .SetupGet(x => x.SettingsProvider)
            .Returns(mockSettingsProvider.Object)
            .Verifiable();
        mockSettingsProvider.SetupGet(x => x.Collection).Returns(mockSettings.Object).Verifiable();
        if (namesALogin)
        {
            mockSettings
                .Setup(x => x.GetValue(OpenIdSettingKeys.SessionManagementSupported))
                .Returns(false)
                .Verifiable();
        }

        mockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.FrontChannelLogoutSupported))
            .Returns(false)
            .Verifiable();

        mockRequest
            .SetupGet(x => x.PostLogoutRedirectUri)
            .Returns(postLogoutRedirectUri)
            .Verifiable();
        mockRequest.SetupGet(x => x.State).Returns(state).Verifiable();

        if (subject.SessionId is { Length: > 0 } sessionId)
        {
            MockSessionService
                .Setup(x =>
                    x.RevokeAsync(
                        It.IsAny<OpenIdContext>(),
                        sessionId,
                        SessionTerminationReasons.Logout,
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(true)
                .Verifiable();
        }
        else if (subject.SubjectId is { Length: > 0 } subjectId)
        {
            MockSessionService
                .Setup(x =>
                    x.RevokeAllAsync(
                        It.IsAny<OpenIdContext>(),
                        subjectId,
                        SessionTerminationReasons.Logout,
                        It.Is<IReadOnlyCollection<string>>(ids =>
                            ids.SequenceEqual(subject.ParticipatingClientIds)
                        ),
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(0)
                .Verifiable();
        }
        else
        {
            mockMediator
                .Setup(x =>
                    x.SendAsync(
                        It.IsAny<OnSessionTerminatedCommand>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .Returns(ValueTask.CompletedTask)
                .Verifiable();
        }

        if (namesALogin)
        {
            foreach (var loginScheme in subject.LoginSchemes)
            {
                mockAuthService
                    .Setup(x =>
                        x.SignOutAsync(
                            It.IsAny<HttpContext>(),
                            loginScheme,
                            It.IsAny<AuthenticationProperties?>()
                        )
                    )
                    .Returns(Task.CompletedTask)
                    .Verifiable();
            }
        }

        var command = new EndSessionCommand(mockContext.Object, mockRequest.Object, subject);
        return new Scaffold(command, mockContext, mockMediator, mockAuthService);
    }

    private void SetupResolvedClientWithAllowedUris(IReadOnlyCollection<string> allowedUris)
    {
        var mockClient = CreateStrictMock<OpenIdClient>();
        var mockSettings = CreateStrictMock<IReadOnlySettingCollection>();

        MockClientResolver
            .Setup(x =>
                x.ResolveClientOrDefaultAsync(
                    It.IsAny<OpenIdContext>(),
                    ClientId,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(mockClient.Object)
            .Verifiable();
        mockClient.SetupGet(x => x.Settings).Returns(mockSettings.Object).Verifiable();
        IReadOnlyCollection<string>? configuredUris = allowedUris;
        mockSettings
            .Setup(x => x.TryGetValue(OpenIdSettingKeys.PostLogoutRedirectUris, out configuredUris))
            .Returns(true)
            .Verifiable();
    }

    private void SetupKind(string redirectUri, bool permitted)
    {
        MockRedirectUriKindCatalog
            .Setup(x => x.IsPermitted(It.IsAny<IReadOnlySettingCollection>(), redirectUri))
            .Returns(permitted)
            .Verifiable();
    }

    private static EndSessionSubject CreateSubject(string? clientId) =>
        new(SubjectId, SessionId, clientId, [ClientId], RequiresConfirmation: false, [LoginScheme]);

    private List<int> LogEventIds =>
        Logger.Collector.GetSnapshot().Select(record => record.Id.Id).ToList();

    #endregion

    #region HandleAsync Tests

    [Fact]
    public async Task HandleAsync_WhenTheLogoutNamesNoSession_TerminatesEverySessionOfTheSubjectAndNotifiesTheNamedClients()
    {
        var scaffold = CreateScaffold(
            new EndSessionSubject(
                SubjectId,
                null,
                ClientId,
                [ClientId],
                RequiresConfirmation: false,
                [LoginScheme]
            ),
            postLogoutRedirectUri: null,
            state: null
        );

        var disposition = await Handler.HandleAsync(scaffold.Command, CancellationToken.None);

        Assert.Null(disposition.RedirectUri);
    }

    [Fact]
    public async Task HandleAsync_WhenTheLogoutNamesNoSubjectOrSession_LeavesTheLoginCookie()
    {
        var scaffold = CreateScaffold(
            new EndSessionSubject(
                null,
                null,
                ClientId,
                [],
                RequiresConfirmation: false,
                [LoginScheme]
            ),
            postLogoutRedirectUri: null,
            state: null
        );

        var disposition = await Handler.HandleAsync(scaffold.Command, CancellationToken.None);

        Assert.Null(disposition.RedirectUri);
        scaffold.AuthenticationService.Verify(
            x =>
                x.SignOutAsync(
                    It.IsAny<HttpContext>(),
                    It.IsAny<string?>(),
                    It.IsAny<AuthenticationProperties?>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task HandleAsync_WhenNoPostLogoutRedirectUri_RunsPipelineAndReturnsNullRedirect()
    {
        var scaffold = CreateScaffold(
            CreateSubject(ClientId),
            postLogoutRedirectUri: null,
            state: null
        );

        var disposition = await Handler.HandleAsync(scaffold.Command, CancellationToken.None);

        Assert.Null(disposition.RedirectUri);
    }

    [Fact]
    public async Task HandleAsync_WhenTheSubjectNamesSeveralLoginSchemes_SignsOutOfEach()
    {
        // The scaffold sets up one verifiable sign-out per scheme, so the repository's verification fails unless the
        // handler clears the login from every one of them.
        var scaffold = CreateScaffold(
            new EndSessionSubject(
                SubjectId,
                SessionId,
                ClientId,
                [ClientId],
                RequiresConfirmation: false,
                [LoginScheme, ClientLoginScheme]
            ),
            postLogoutRedirectUri: null,
            state: null
        );

        var disposition = await Handler.HandleAsync(scaffold.Command, CancellationToken.None);

        Assert.Null(disposition.RedirectUri);
    }

    [Fact]
    public async Task HandleAsync_WhenRedirectUriProvidedButSubjectClientIdNull_ReturnsNullRedirect()
    {
        var scaffold = CreateScaffold(
            CreateSubject(clientId: null),
            postLogoutRedirectUri: RedirectUri,
            state: null
        );

        var disposition = await Handler.HandleAsync(scaffold.Command, CancellationToken.None);

        Assert.Null(disposition.RedirectUri);
    }

    [Fact]
    public async Task HandleAsync_WhenClientNotResolved_ReturnsNullRedirect()
    {
        var scaffold = CreateScaffold(
            CreateSubject(ClientId),
            postLogoutRedirectUri: RedirectUri,
            state: null
        );
        MockClientResolver
            .Setup(x =>
                x.ResolveClientOrDefaultAsync(
                    It.IsAny<OpenIdContext>(),
                    ClientId,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync((OpenIdClient?)null)
            .Verifiable();

        var disposition = await Handler.HandleAsync(scaffold.Command, CancellationToken.None);

        Assert.Null(disposition.RedirectUri);
    }

    [Fact]
    public async Task HandleAsync_WhenRedirectUriNotAllowed_ReturnsNullRedirect()
    {
        var scaffold = CreateScaffold(
            CreateSubject(ClientId),
            postLogoutRedirectUri: RedirectUri,
            state: null
        );
        SetupResolvedClientWithAllowedUris(["https://other.example/logout"]);

        var disposition = await Handler.HandleAsync(scaffold.Command, CancellationToken.None);

        Assert.Null(disposition.RedirectUri);
        Assert.Contains(EventIds.EndSessionPostLogoutRedirectUriRejected, LogEventIds);
        Assert.DoesNotContain(EventIds.EndSessionPostLogoutRedirectUriKindRejected, LogEventIds);
    }

    [Fact]
    public async Task HandleAsync_WhenRedirectUriAllowed_ReturnsRedirect()
    {
        var scaffold = CreateScaffold(
            CreateSubject(ClientId),
            postLogoutRedirectUri: RedirectUri,
            state: null
        );
        SetupResolvedClientWithAllowedUris([RedirectUri]);
        SetupKind(RedirectUri, true);

        var disposition = await Handler.HandleAsync(scaffold.Command, CancellationToken.None);

        Assert.Equal(RedirectUri, disposition.RedirectUri);
    }

    [Fact]
    public async Task HandleAsync_WhenTheRedirectUriKindIsNotPermitted_ReturnsNullRedirect()
    {
        var scaffold = CreateScaffold(
            CreateSubject(ClientId),
            postLogoutRedirectUri: RedirectUri,
            state: null
        );
        SetupResolvedClientWithAllowedUris([RedirectUri]);
        SetupKind(RedirectUri, false);

        var disposition = await Handler.HandleAsync(scaffold.Command, CancellationToken.None);

        Assert.Null(disposition.RedirectUri);
        Assert.Contains(EventIds.EndSessionPostLogoutRedirectUriKindRejected, LogEventIds);
        Assert.DoesNotContain(EventIds.EndSessionPostLogoutRedirectUriRejected, LogEventIds);
    }

    [Fact]
    public async Task HandleAsync_WhenRedirectUriAllowedWithState_AppendsStateQuery()
    {
        var scaffold = CreateScaffold(
            CreateSubject(ClientId),
            postLogoutRedirectUri: RedirectUri,
            state: "abc 123"
        );
        SetupResolvedClientWithAllowedUris([RedirectUri]);
        SetupKind(RedirectUri, true);

        var disposition = await Handler.HandleAsync(scaffold.Command, CancellationToken.None);

        Assert.Equal($"{RedirectUri}?state=abc%20123", disposition.RedirectUri);
    }

    [Fact]
    public async Task HandleAsync_WhenRedirectUriHasQueryAndState_AppendsStateWithAmpersand()
    {
        const string uriWithQuery = "https://rp.example/after-logout?foo=bar";
        var scaffold = CreateScaffold(
            CreateSubject(ClientId),
            postLogoutRedirectUri: uriWithQuery,
            state: "xyz"
        );

        var mockClient = CreateStrictMock<OpenIdClient>();
        var mockSettings = CreateStrictMock<IReadOnlySettingCollection>();
        IReadOnlyCollection<string>? allowed = [uriWithQuery];
        MockClientResolver
            .Setup(x =>
                x.ResolveClientOrDefaultAsync(
                    It.IsAny<OpenIdContext>(),
                    ClientId,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(mockClient.Object)
            .Verifiable();
        mockClient.SetupGet(x => x.Settings).Returns(mockSettings.Object).Verifiable();
        mockSettings
            .Setup(x => x.TryGetValue(OpenIdSettingKeys.PostLogoutRedirectUris, out allowed))
            .Returns(true)
            .Verifiable();
        SetupKind(uriWithQuery, true);

        var disposition = await Handler.HandleAsync(scaffold.Command, CancellationToken.None);

        Assert.Equal($"{uriWithQuery}&state=xyz", disposition.RedirectUri);
    }

    #endregion
}
