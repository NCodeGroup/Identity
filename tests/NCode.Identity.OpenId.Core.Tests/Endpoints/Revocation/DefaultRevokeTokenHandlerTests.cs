// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Moq;
using NCode.Identity.OpenId.Authentication.Auditing;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Endpoints.Revocation.Commands;
using NCode.Identity.OpenId.Authentication.Endpoints.Revocation.Handlers;
using NCode.Identity.OpenId.Authentication.Endpoints.Revocation.Messages;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Grants;
using NCode.Identity.OpenId.Authentication.Persistence;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Errors;
using NCode.Identity.OpenId.Exceptions;
using NCode.Identity.OpenId.Messages;
using NCode.Identity.OpenId.Tenants;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Endpoints.Revocation;

public class DefaultRevokeTokenHandlerTests : BaseTests
{
    private const string TenantId = "tenant-1";
    private const string ClientId = "client-1";
    private const string Token = "refresh-token-value";

    private Mock<IPersistedGrantService> MockPersistedGrantService { get; }
    private Mock<IAuditEventRecorder> MockAuditEventRecorder { get; }
    private DefaultRevokeTokenHandler Handler { get; }

    public DefaultRevokeTokenHandlerTests()
    {
        MockPersistedGrantService = CreateStrictMock<IPersistedGrantService>();
        MockAuditEventRecorder = CreateStrictMock<IAuditEventRecorder>();
        Handler = new DefaultRevokeTokenHandler(
            MockPersistedGrantService.Object,
            MockAuditEventRecorder.Object,
            TimeProvider.System
        );
    }

    #region Scaffolding

    // A missing token is refused through the error factory; a present one is looked up in the tenant, and only a grant
    // that is found is compared with the client.
    private (RevokeTokenCommand command, Mock<ITokenRevocationRequest> request) CreateScaffold(
        string? token,
        bool findsGrant = true
    )
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        var mockClient = CreateStrictMock<OpenIdClient>();
        var mockRequest = CreateStrictMock<ITokenRevocationRequest>();

        mockRequest.SetupGet(x => x.Token).Returns(token).Verifiable();
        if (token is null)
        {
            var mockErrorFactory = CreateLooseMock<IOpenIdErrorFactory>();
            var mockError = CreateLooseMock<IOpenIdError>();
            mockContext.SetupGet(x => x.ErrorFactory).Returns(mockErrorFactory.Object).Verifiable();
            mockErrorFactory.Setup(x => x.Create(It.IsAny<string>())).Returns(mockError.Object);
        }
        else
        {
            var mockTenant = CreateStrictMock<OpenIdTenant>();
            mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
            mockTenant.SetupGet(x => x.TenantId).Returns(TenantId).Verifiable();
            if (findsGrant)
            {
                mockClient.SetupGet(x => x.ClientId).Returns(ClientId).Verifiable();
            }
        }

        var command = new RevokeTokenCommand(
            mockContext.Object,
            mockClient.Object,
            mockRequest.Object
        );

        return (command, mockRequest);
    }

    private void SetupCreateGrantId() =>
        MockPersistedGrantService
            .Setup(x =>
                x.CreateGrantId(TenantId, OpenIdConstants.PersistedGrantTypes.RefreshToken, Token)
            )
            .Returns(
                new PersistedGrantId
                {
                    TenantId = TenantId,
                    GrantType = OpenIdConstants.PersistedGrantTypes.RefreshToken,
                    HashedKey = Token,
                }
            )
            .Verifiable();

    private void SetupGetGrant(PersistedGrant<RefreshTokenGrant>? grant) =>
        MockPersistedGrantService
            .Setup(x =>
                x.GetOrDefaultAsync<RefreshTokenGrant>(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<PersistedGrantId>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(grant)
            .Verifiable();

    private static PersistedGrant<RefreshTokenGrant> CreateGrant(string clientId) =>
        new()
        {
            Status = PersistedGrantStatus.Active,
            TenantId = TenantId,
            ClientId = clientId,
            SubjectId = null,
            SessionId = null,
            Payload = new RefreshTokenGrant(clientId, [], [], null, default, default),
        };

    #endregion

    [Fact]
    public async Task HandleAsync_WhenTokenMissing_ThrowsOpenIdException()
    {
        var (command, _) = CreateScaffold(token: null);

        await Assert.ThrowsAsync<OpenIdException>(async () =>
            await Handler.HandleAsync(command, CancellationToken.None)
        );
    }

    [Fact]
    public async Task HandleAsync_WhenOwnRefreshToken_RevokesIt()
    {
        var (command, _) = CreateScaffold(Token);
        SetupCreateGrantId();
        SetupGetGrant(CreateGrant(ClientId));
        MockPersistedGrantService
            .Setup(x =>
                x.SetRevokedOnceAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<PersistedGrantId>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true)
            .Verifiable();
        MockAuditEventRecorder
            .Setup(x =>
                x.RecordTokenRevokedAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<OpenIdClient>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await Handler.HandleAsync(command, CancellationToken.None);
    }

    [Fact]
    public async Task HandleAsync_WhenTheRefreshTokenHasALineage_RevokesTheLineage()
    {
        var (command, _) = CreateScaffold(Token);
        SetupCreateGrantId();
        SetupGetGrant(CreateGrant(ClientId) with { RefreshTokenLineageId = "lineage-1" });

        // No SetRevokedOnceAsync setup: the strict mock fails if only the presented grant is revoked.
        MockPersistedGrantService
            .Setup(x =>
                x.RevokeByRefreshTokenLineageAsync(
                    It.IsAny<OpenIdContext>(),
                    "lineage-1",
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(new ValueTask<long>(2L))
            .Verifiable();
        MockAuditEventRecorder
            .Setup(x =>
                x.RecordTokenRevokedAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<OpenIdClient>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await Handler.HandleAsync(command, CancellationToken.None);
    }

    [Fact]
    public async Task HandleAsync_WhenTokenUnknown_DoesNotRevoke()
    {
        var (command, _) = CreateScaffold(Token, findsGrant: false);
        SetupCreateGrantId();
        SetupGetGrant(grant: null);

        // No SetRevokedOnceAsync setup: the strict mock fails if revocation is attempted.
        await Handler.HandleAsync(command, CancellationToken.None);
    }

    [Fact]
    public async Task HandleAsync_WhenTokenBelongsToAnotherClient_DoesNotRevoke()
    {
        var (command, _) = CreateScaffold(Token);
        SetupCreateGrantId();
        SetupGetGrant(CreateGrant("other-client"));

        await Handler.HandleAsync(command, CancellationToken.None);
    }
}
