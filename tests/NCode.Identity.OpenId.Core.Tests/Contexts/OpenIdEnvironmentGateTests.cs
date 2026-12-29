// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Environments;
using NCode.Identity.OpenId.Exceptions;
using NCode.Identity.OpenId.Messages;
using NCode.Identity.OpenId.Results;
using NCode.Mediator;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Contexts;

public sealed class OpenIdEnvironmentGateTests : BaseTests, IAsyncLifetime
{
    private Mock<IOpenIdContextFactory> MockContextFactory { get; }
    private Mock<IOpenIdEnvironmentProvider> MockEnvironmentProvider { get; }
    private Mock<IOpenIdExceptionTranslator> MockTranslator { get; }
    private Mock<IMediator> MockMediator { get; }
    private ServiceProvider RequestServices { get; }
    private DefaultHttpContext HttpContext { get; }
    private OpenIdEnvironmentGate Gate { get; }

    public OpenIdEnvironmentGateTests()
    {
        MockContextFactory = CreateStrictMock<IOpenIdContextFactory>();
        MockEnvironmentProvider = CreateStrictMock<IOpenIdEnvironmentProvider>();
        MockTranslator = CreateStrictMock<IOpenIdExceptionTranslator>();
        MockMediator = CreateStrictMock<IMediator>();

        RequestServices = new ServiceCollection()
            .AddSingleton(MockMediator.Object)
            .BuildServiceProvider();
        HttpContext = new DefaultHttpContext { RequestServices = RequestServices };

        Gate = new OpenIdEnvironmentGate(
            MockContextFactory.Object,
            MockEnvironmentProvider.Object,
            [MockTranslator.Object]
        );
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await RequestServices.DisposeAsync();
    }

    #region Scaffolding

    private void SetupContextFailure(Exception exception) =>
        MockContextFactory
            .Setup(x =>
                x.CreateForRequestAsync(HttpContext, MockMediator.Object, CancellationToken.None)
            )
            .ThrowsAsync(exception)
            .Verifiable();

    #endregion

    #region InvokeAsync Tests

    [Fact]
    public async Task InvokeAsync_WhenTheContextIsCreated_LetsTheEndpointRun()
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        MockContextFactory
            .Setup(x =>
                x.CreateForRequestAsync(HttpContext, MockMediator.Object, CancellationToken.None)
            )
            .ReturnsAsync(mockContext.Object)
            .Verifiable();

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task InvokeAsync_WhenTheTenantCannotBeResolved_ReturnsTheMappedResult()
    {
        var notFound = TypedResults.NotFound();
        SetupContextFailure(new HttpResultException(notFound));

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.Same(notFound, result);
    }

    [Fact]
    public async Task InvokeAsync_WhenATranslatorAnswersTheExceptionThatCreatesTheContext_ReturnsTheError()
    {
        var exception = new InvalidOperationException("The root key is unavailable.");
        var mockEnvironment = CreateStrictMock<OpenIdEnvironment>();
        IOpenIdError? error = new DefaultOpenIdError(
            mockEnvironment.Object,
            OpenIdProtocol.ErrorCodes.TemporarilyUnavailable
        );
        SetupContextFailure(exception);
        MockEnvironmentProvider.Setup(x => x.Get()).Returns(mockEnvironment.Object).Verifiable();
        MockTranslator
            .Setup(x => x.TryTranslate(mockEnvironment.Object, exception, out error))
            .Returns(true)
            .Verifiable();

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        var openIdResult = Assert.IsAssignableFrom<IOpenIdResult>(result);
        Assert.Same(error, openIdResult.Response);
    }

    [Fact]
    public async Task InvokeAsync_WhenNoTranslatorAnswersTheExceptionThatCreatesTheContext_Propagates()
    {
        var exception = new InvalidOperationException("The context cannot be created.");
        var mockEnvironment = CreateStrictMock<OpenIdEnvironment>();
        IOpenIdError? error = null;
        SetupContextFailure(exception);
        MockEnvironmentProvider.Setup(x => x.Get()).Returns(mockEnvironment.Object).Verifiable();
        MockTranslator
            .Setup(x => x.TryTranslate(mockEnvironment.Object, exception, out error))
            .Returns(false)
            .Verifiable();

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Gate.InvokeAsync(HttpContext, CancellationToken.None)
        );

        Assert.Same(exception, thrown);
    }

    [Fact]
    public async Task InvokeAsync_WhenTheRequestIsCanceled_PropagatesWithoutTranslating()
    {
        var exception = new OperationCanceledException();
        SetupContextFailure(exception);

        var thrown = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await Gate.InvokeAsync(HttpContext, CancellationToken.None)
        );

        Assert.Same(exception, thrown);
    }

    #endregion
}
