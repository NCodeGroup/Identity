// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Moq;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Endpoints.Authorization;
using NCode.Identity.OpenId.Authentication.Endpoints.Authorization.Commands;
using NCode.Identity.OpenId.Authentication.Endpoints.Authorization.Messages;
using NCode.Identity.OpenId.Authentication.Endpoints.Authorization.Results;
using NCode.Identity.OpenId.Authentication.Endpoints.Continue;
using NCode.Identity.OpenId.Authentication.Endpoints.PushedAuthorization;
using NCode.Identity.OpenId.Authentication.Logging;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Environments;
using NCode.Identity.OpenId.Errors;
using NCode.Identity.OpenId.Exceptions;
using NCode.Identity.OpenId.Messages;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Secrets.Persistence.Protection;
using NCode.Mediator;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Endpoints.Authorization;

public class DefaultAuthorizationRequestProcessorTests : BaseTests
{
    private const string State = "state-1";
    private const string PushedRequestUri =
        OpenIdProtocol.PushedAuthorizationRequestUriPrefix + "par-reference";

    private Mock<OpenIdContext> MockContext { get; }
    private Mock<IMediator> MockMediator { get; }
    private Mock<OpenIdEnvironment> MockEnvironment { get; }
    private Mock<OpenIdClient> MockClient { get; }
    private Mock<IAuthorizationRequest> MockAuthorizationRequest { get; }
    private Mock<IPushedAuthorizationRequestService> MockPushedAuthorizationRequestService { get; }
    private AuthorizationResponseDelivery Delivery { get; }
    private FakeLogger<DefaultAuthorizationRequestProcessor> Logger { get; } = new();

    public DefaultAuthorizationRequestProcessorTests()
    {
        MockContext = CreateStrictMock<OpenIdContext>();
        MockMediator = CreateStrictMock<IMediator>();
        MockEnvironment = CreateStrictMock<OpenIdEnvironment>();
        MockClient = CreateStrictMock<OpenIdClient>();
        MockAuthorizationRequest = CreateStrictMock<IAuthorizationRequest>();
        MockPushedAuthorizationRequestService =
            CreateStrictMock<IPushedAuthorizationRequestService>();
        Delivery = new AuthorizationResponseDelivery(
            "https://rp.example/callback",
            new QueryAuthorizationResponseModeHandler(),
            State
        );
    }

    private DefaultAuthorizationRequestProcessor CreateProcessor(
        params IOpenIdExceptionTranslator[] translators
    ) =>
        new(
            CreateStrictMock<IContinueService>().Object,
            MockPushedAuthorizationRequestService.Object,
            translators,
            Logger
        );

    private void SetupMediatorThrows(Exception exception)
    {
        MockContext.SetupGet(x => x.Mediator).Returns(MockMediator.Object).Verifiable();
        MockMediator
            .Setup(x =>
                x.SendAsync(
                    It.IsAny<ValidateAuthorizationRequestCommand>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Throws(exception)
            .Verifiable();
    }

    // The request expanded from a pushed request passes validation, its end user is signed in and authorized, and no
    // consent is required, so the processor reaches the point of authorization.
    private void SetupAuthorizedPushedRequest()
    {
        var ticket = new SubjectAuthentication(
            "scheme",
            new AuthenticationProperties(),
            new ClaimsPrincipal(),
            "subject-1"
        );
        MockContext.SetupGet(x => x.Mediator).Returns(MockMediator.Object).Verifiable();
        MockMediator
            .Setup(x =>
                x.SendAsync(
                    It.IsAny<ValidateAuthorizationRequestCommand>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockMediator
            .Setup(x =>
                x.SendAsync<AuthenticateCommand, AuthenticateSubjectDisposition>(
                    It.IsAny<AuthenticateCommand>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new AuthenticateSubjectDisposition(ticket))
            .Verifiable();
        MockMediator
            .Setup(x =>
                x.SendAsync<AuthorizeCommand, AuthorizeDisposition>(
                    It.IsAny<AuthorizeCommand>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new AuthorizeDisposition())
            .Verifiable();
        MockAuthorizationRequest
            .SetupGet(x => x.PushedRequestUri)
            .Returns(PushedRequestUri)
            .Verifiable();
    }

    private DefaultOpenIdError CreateError(string code) => new(MockEnvironment.Object, code);

    #region ProcessRequestAsync Tests

    [Fact]
    public async Task ProcessRequestAsync_WhenTranslatorAnswersForException_DeliversTranslatedErrorWithState()
    {
        var thrown = new OwnerRootKeyUnavailableException(SecretOwner.ForTenant("acme"));
        SetupMediatorThrows(thrown);
        MockContext.SetupGet(x => x.Environment).Returns(MockEnvironment.Object).Verifiable();

        var translated = CreateError(OpenIdProtocol.ErrorCodes.TemporarilyUnavailable);
        IOpenIdError? translatedError = translated;

        var mockTranslator = CreateStrictMock<IOpenIdExceptionTranslator>();
        mockTranslator
            .Setup(x => x.TryTranslate(MockEnvironment.Object, thrown, out translatedError))
            .Returns(true)
            .Verifiable();

        var processor = CreateProcessor(mockTranslator.Object);

        var disposition = await processor.ProcessRequestAsync(
            MockContext.Object,
            MockClient.Object,
            MockAuthorizationRequest.Object,
            Delivery,
            CancellationToken.None
        );

        var result = Assert.IsType<AuthorizationResult>(disposition.HttpResult);
        var error = Assert.IsAssignableFrom<IOpenIdError>(result.Error);
        Assert.Same(translated, error);
        Assert.Equal(OpenIdProtocol.ErrorCodes.TemporarilyUnavailable, error.Code);
        Assert.Equal(State, error.State);
        Assert.Same(Delivery, result.Delivery);
    }

    [Fact]
    public async Task ProcessRequestAsync_WhenTranslatedErrorHasStatusCode_DeliversErrorWithoutStatusCode()
    {
        var thrown = new OwnerRootKeyUnavailableException(SecretOwner.ForTenant("acme"));
        SetupMediatorThrows(thrown);
        MockContext.SetupGet(x => x.Environment).Returns(MockEnvironment.Object).Verifiable();

        var translated = CreateError(OpenIdProtocol.ErrorCodes.TemporarilyUnavailable);
        translated.StatusCode = 503;
        IOpenIdError? translatedError = translated;

        var mockTranslator = CreateStrictMock<IOpenIdExceptionTranslator>();
        mockTranslator
            .Setup(x => x.TryTranslate(MockEnvironment.Object, thrown, out translatedError))
            .Returns(true)
            .Verifiable();

        var processor = CreateProcessor(mockTranslator.Object);

        var disposition = await processor.ProcessRequestAsync(
            MockContext.Object,
            MockClient.Object,
            MockAuthorizationRequest.Object,
            Delivery,
            CancellationToken.None
        );

        var result = Assert.IsType<AuthorizationResult>(disposition.HttpResult);
        var error = Assert.IsAssignableFrom<IOpenIdError>(result.Error);
        Assert.Same(translated, error);
        Assert.Null(error.StatusCode);
        Assert.Equal(State, error.State);
    }

    [Fact]
    public async Task ProcessRequestAsync_WhenNoTranslatorAnswersForException_DeliversServerErrorWithState()
    {
        var thrown = new InvalidOperationException("failure");
        SetupMediatorThrows(thrown);
        MockContext.SetupGet(x => x.Environment).Returns(MockEnvironment.Object).Verifiable();

        var created = CreateError(OpenIdProtocol.ErrorCodes.ServerError);
        var mockErrorFactory = CreateStrictMock<IOpenIdErrorFactory>();
        mockErrorFactory
            .Setup(x => x.Create(OpenIdProtocol.ErrorCodes.ServerError))
            .Returns(created)
            .Verifiable();
        MockContext.SetupGet(x => x.ErrorFactory).Returns(mockErrorFactory.Object).Verifiable();

        var mockTranslator = CreateStrictMock<IOpenIdExceptionTranslator>();
        var unansweredError = default(IOpenIdError);
        mockTranslator
            .Setup(x => x.TryTranslate(MockEnvironment.Object, thrown, out unansweredError))
            .Returns(false)
            .Verifiable();

        var processor = CreateProcessor(mockTranslator.Object);

        var disposition = await processor.ProcessRequestAsync(
            MockContext.Object,
            MockClient.Object,
            MockAuthorizationRequest.Object,
            Delivery,
            CancellationToken.None
        );

        var result = Assert.IsType<AuthorizationResult>(disposition.HttpResult);
        var error = Assert.IsAssignableFrom<IOpenIdError>(result.Error);
        Assert.Same(created, error);
        Assert.Equal(OpenIdProtocol.ErrorCodes.ServerError, error.Code);
        Assert.Equal(State, error.State);
        Assert.Same(thrown, error.Exception);
    }

    [Fact]
    public async Task ProcessRequestAsync_WhenPushedRequestWasAlreadyUsed_DeliversInvalidRequestUriWithState()
    {
        SetupAuthorizedPushedRequest();
        MockPushedAuthorizationRequestService
            .Setup(x =>
                x.CompleteAsync(MockContext.Object, PushedRequestUri, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(false)
            .Verifiable();

        var created = CreateError(OpenIdProtocol.ErrorCodes.InvalidRequestUri);
        var mockErrorFactory = CreateStrictMock<IOpenIdErrorFactory>();
        mockErrorFactory
            .Setup(x => x.Create(OpenIdProtocol.ErrorCodes.InvalidRequestUri))
            .Returns(created)
            .Verifiable();
        MockContext.SetupGet(x => x.ErrorFactory).Returns(mockErrorFactory.Object).Verifiable();

        var mockTenant = CreateStrictMock<OpenIdTenant>();
        mockTenant.SetupGet(x => x.TenantId).Returns("tenant-1").Verifiable();
        MockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        MockClient.SetupGet(x => x.ClientId).Returns("client-1").Verifiable();

        var processor = CreateProcessor();

        var disposition = await processor.ProcessRequestAsync(
            MockContext.Object,
            MockClient.Object,
            MockAuthorizationRequest.Object,
            Delivery,
            CancellationToken.None
        );

        var result = Assert.IsType<AuthorizationResult>(disposition.HttpResult);
        var error = Assert.IsAssignableFrom<IOpenIdError>(result.Error);
        Assert.Same(created, error);
        Assert.Equal(OpenIdProtocol.ErrorCodes.InvalidRequestUri, error.Code);
        Assert.Equal(State, error.State);
        Assert.Null(result.Ticket);
        Assert.Same(Delivery, result.Delivery);
        MockMediator.Verify(
            x =>
                x.SendAsync<CreateAuthorizationTicketCommand, IAuthorizationTicket>(
                    It.IsAny<CreateAuthorizationTicketCommand>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(EventIds.PushedAuthorizationRequestReused, record.Id.Id);
        Assert.Equal(LogLevel.Warning, record.Level);
        Assert.Contains(
            record.StructuredState ?? [],
            x => x is { Key: "ClientId", Value: "client-1" }
        );
        Assert.Contains(
            record.StructuredState ?? [],
            x => x is { Key: "TenantId", Value: "tenant-1" }
        );
    }

    [Fact]
    public async Task ProcessRequestAsync_WhenPushedRequestIsUnused_DeliversTheAuthorizationTicket()
    {
        SetupAuthorizedPushedRequest();
        MockPushedAuthorizationRequestService
            .Setup(x =>
                x.CompleteAsync(MockContext.Object, PushedRequestUri, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true)
            .Verifiable();

        var ticket = CreateStrictMock<IAuthorizationTicket>().Object;
        MockMediator
            .Setup(x =>
                x.SendAsync<CreateAuthorizationTicketCommand, IAuthorizationTicket>(
                    It.IsAny<CreateAuthorizationTicketCommand>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(ticket)
            .Verifiable();

        var processor = CreateProcessor();

        var disposition = await processor.ProcessRequestAsync(
            MockContext.Object,
            MockClient.Object,
            MockAuthorizationRequest.Object,
            Delivery,
            CancellationToken.None
        );

        var result = Assert.IsType<AuthorizationResult>(disposition.HttpResult);
        Assert.Same(ticket, result.Ticket);
        Assert.Null(result.Error);
        Assert.Empty(Logger.Collector.GetSnapshot());
        Assert.Same(Delivery, result.Delivery);
    }

    #endregion
}
