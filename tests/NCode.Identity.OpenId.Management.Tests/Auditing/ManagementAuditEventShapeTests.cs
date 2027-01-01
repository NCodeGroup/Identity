// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Text.Json;
using NCode.Identity.Events.Audit;

namespace NCode.Identity.OpenId.Management.Auditing;

public sealed class ManagementAuditEventShapeTests
{
    #region GrantRevokedAuditEvent Tests

    [Fact]
    public void EventName_WhenAGrantIsRevoked_IsGrantRevoked()
    {
        var auditEvent = CreateGrantRevokedEvent("refresh_token");

        Assert.Equal(ManagementAuditEventNames.GrantRevoked, auditEvent.EventName);
    }

    [Fact]
    public void EventCategory_WhenAGrantIsRevoked_IsManagement()
    {
        var auditEvent = CreateGrantRevokedEvent("refresh_token");

        Assert.Equal(AuditEventCategories.Management, auditEvent.EventCategory);
    }

    [Fact]
    public void Resources_WhenAGrantIsRevoked_IsEmpty()
    {
        var auditEvent = CreateGrantRevokedEvent("refresh_token");

        Assert.Empty(auditEvent.Resources);
    }

    [Fact]
    public void Serialize_WhenTheGrantTypeIsKnown_WritesTheGrantTypeAsTheDetails()
    {
        var auditEvent = CreateGrantRevokedEvent("refresh_token");

        var record = ParseRecord(auditEvent);

        Assert.Equal(
            """{"grant_type":"refresh_token"}""",
            record.GetProperty("details").GetRawText()
        );
    }

    [Fact]
    public void Serialize_WhenTheGrantTypeIsUnknown_WritesEmptyDetails()
    {
        var auditEvent = CreateGrantRevokedEvent(null);

        var record = ParseRecord(auditEvent);

        Assert.Equal("{}", record.GetProperty("details").GetRawText());
    }

    #endregion

    #region GrantsRevokedBulkAuditEvent Tests

    [Fact]
    public void EventName_WhenGrantsAreRevokedInBulk_IsGrantsRevokedBulk()
    {
        var auditEvent = CreateGrantsRevokedBulkEvent("sid-1");

        Assert.Equal(ManagementAuditEventNames.GrantsRevokedBulk, auditEvent.EventName);
    }

    [Fact]
    public void EventCategory_WhenGrantsAreRevokedInBulk_IsManagement()
    {
        var auditEvent = CreateGrantsRevokedBulkEvent("sid-1");

        Assert.Equal(AuditEventCategories.Management, auditEvent.EventCategory);
    }

    [Fact]
    public void Resources_WhenTheRevocationIsFilteredBySession_ListsTheSession()
    {
        var auditEvent = CreateGrantsRevokedBulkEvent("sid-1");

        var resource = Assert.Single(auditEvent.Resources);

        Assert.Equal(new AuditResource(AuditResourceTypes.Session, "sid-1"), resource);
    }

    [Fact]
    public void Resources_WhenTheRevocationIsNotFilteredBySession_IsEmpty()
    {
        var auditEvent = CreateGrantsRevokedBulkEvent(null);

        Assert.Empty(auditEvent.Resources);
    }

    [Fact]
    public void Serialize_WhenGrantsAreRevokedInBulk_WritesTheRevokedCountAsTheDetails()
    {
        var auditEvent = CreateGrantsRevokedBulkEvent("sid-1");

        var record = ParseRecord(auditEvent);

        Assert.Equal("""{"revoked_count":3}""", record.GetProperty("details").GetRawText());
    }

    #endregion

    #region SessionsRevokedAuditEvent Tests

    [Fact]
    public void EventName_WhenSessionsAreRevoked_IsSessionsRevoked()
    {
        var auditEvent = CreateSessionsRevokedEvent("sid-1");

        Assert.Equal(ManagementAuditEventNames.SessionsRevoked, auditEvent.EventName);
    }

    [Fact]
    public void EventCategory_WhenSessionsAreRevoked_IsManagement()
    {
        var auditEvent = CreateSessionsRevokedEvent("sid-1");

        Assert.Equal(AuditEventCategories.Management, auditEvent.EventCategory);
    }

    [Fact]
    public void Resources_WhenASingleSessionIsRevoked_ListsTheSession()
    {
        var auditEvent = CreateSessionsRevokedEvent("sid-1");

        var resource = Assert.Single(auditEvent.Resources);

        Assert.Equal(new AuditResource(AuditResourceTypes.Session, "sid-1"), resource);
    }

    [Fact]
    public void Resources_WhenTheRevocationIsSubjectWide_IsEmpty()
    {
        var auditEvent = CreateSessionsRevokedEvent(null);

        Assert.Empty(auditEvent.Resources);
    }

    [Fact]
    public void Serialize_WhenSessionsAreRevoked_WritesTheRevokedCountAsTheDetails()
    {
        var auditEvent = CreateSessionsRevokedEvent("sid-1");

        var record = ParseRecord(auditEvent);

        Assert.Equal("""{"revoked_count":2}""", record.GetProperty("details").GetRawText());
    }

    #endregion

    #region ClientSecretChangedAuditEvent Tests

    [Fact]
    public void Resources_WhenAClientSecretChanges_ListsTheSecretThenTheClient()
    {
        var auditEvent = CreateClientSecretChangedEvent("client-1");

        Assert.Equal(
            [
                new AuditResource(ManagementResourceTypes.ClientSecret, "secret-1"),
                new AuditResource(ManagementResourceTypes.Client, "client-1"),
            ],
            auditEvent.Resources
        );
    }

    [Fact]
    public void Resources_WhenAClientSecretChangesWithoutAClient_ListsOnlyTheSecret()
    {
        var auditEvent = CreateClientSecretChangedEvent(null);

        var resource = Assert.Single(auditEvent.Resources);

        Assert.Equal(new AuditResource(ManagementResourceTypes.ClientSecret, "secret-1"), resource);
    }

    #endregion

    #region TeamChangedAuditEvent Tests

    [Fact]
    public void Resources_WhenATeamChanges_ListsTheTeam()
    {
        var auditEvent = new TeamChangedAuditEvent
        {
            EventId = Guid.NewGuid(),
            EventTime = DateTimeOffset.UnixEpoch,
            EventSource = AuditEventSources.Management,
            Outcome = AuditOutcome.Success,
            ResourceId = "team-1",
            ChangeType = ResourceChangeTypes.Created,
        };

        var resource = Assert.Single(auditEvent.Resources);

        Assert.Equal(new AuditResource(ManagementResourceTypes.Team, "team-1"), resource);
        Assert.Equal("team.created", auditEvent.EventName);
    }

    #endregion

    #region TenantChangedAuditEvent Tests

    [Fact]
    public void Resources_WhenATenantChanges_ListsTheTenantThenItsTeam()
    {
        var auditEvent = new TenantChangedAuditEvent
        {
            EventId = Guid.NewGuid(),
            EventTime = DateTimeOffset.UnixEpoch,
            EventSource = AuditEventSources.Management,
            Outcome = AuditOutcome.Success,
            TeamId = "team-1",
            ResourceId = "tenant-1",
            ChangeType = ResourceChangeTypes.Created,
        };

        Assert.Equal(
            [
                new AuditResource(ManagementResourceTypes.Tenant, "tenant-1"),
                new AuditResource(ManagementResourceTypes.Team, "team-1"),
            ],
            auditEvent.Resources
        );
    }

    #endregion

    #region TenantSecretChangedAuditEvent Tests

    [Fact]
    public void Resources_WhenATenantSecretChanges_ListsTheSecretThenTheTenant()
    {
        var auditEvent = CreateTenantSecretChangedEvent("tenant-1");

        Assert.Equal(
            [
                new AuditResource(ManagementResourceTypes.TenantSecret, "secret-1"),
                new AuditResource(ManagementResourceTypes.Tenant, "tenant-1"),
            ],
            auditEvent.Resources
        );
    }

    [Fact]
    public void Resources_WhenATenantSecretChangesWithoutATenant_ListsOnlyTheSecret()
    {
        var auditEvent = CreateTenantSecretChangedEvent(null);

        var resource = Assert.Single(auditEvent.Resources);

        Assert.Equal(new AuditResource(ManagementResourceTypes.TenantSecret, "secret-1"), resource);
    }

    #endregion

    #region ResourceServerScopeChangedAuditEvent Tests

    [Fact]
    public void Resources_WhenAScopeChanges_ListsTheScopeThenTheResourceServer()
    {
        var auditEvent = CreateResourceServerScopeChangedEvent();

        Assert.Equal(
            [
                new AuditResource(ManagementResourceTypes.ResourceServerScope, "orders.read"),
                new AuditResource(ManagementResourceTypes.ResourceServer, "resource-server-1"),
            ],
            auditEvent.Resources
        );
    }

    #endregion

    #region ResourceServerSecretChangedAuditEvent Tests

    [Fact]
    public void Resources_WhenAResourceServerSecretChanges_ListsTheSecretThenTheResourceServer()
    {
        var auditEvent = CreateResourceServerSecretChangedEvent();

        Assert.Equal(
            [
                new AuditResource(ManagementResourceTypes.ResourceServerSecret, "secret-1"),
                new AuditResource(ManagementResourceTypes.ResourceServer, "resource-server-1"),
            ],
            auditEvent.Resources
        );
    }

    #endregion

    #region ConnectionSecretChangedAuditEvent Tests

    [Fact]
    public void Resources_WhenAConnectionSecretChanges_ListsTheSecretThenTheConnection()
    {
        var auditEvent = CreateConnectionSecretChangedEvent();

        Assert.Equal(
            [
                new AuditResource(ManagementResourceTypes.ConnectionSecret, "secret-1"),
                new AuditResource(ManagementResourceTypes.Connection, "connection-1"),
            ],
            auditEvent.Resources
        );
    }

    #endregion

    #region RoleAssignmentChangedAuditEvent Tests

    [Fact]
    public void Resources_WhenARoleAssignmentChanges_ListsTheAssignmentThenItsNode()
    {
        var auditEvent = CreateRoleAssignmentChangedEvent();

        Assert.Equal(
            [
                new AuditResource(ManagementResourceTypes.RoleAssignment, "assignment-1"),
                new AuditResource(ManagementResourceTypes.Team, "team-1"),
            ],
            auditEvent.Resources
        );
    }

    [Fact]
    public void EventName_WhenCreated_IsRoleAssignmentCreated()
    {
        var auditEvent = CreateRoleAssignmentChangedEvent();

        Assert.Equal("role_assignment.created", auditEvent.EventName);
    }

    #endregion

    #region Helpers

    private static JsonElement ParseRecord(IAuditEvent auditEvent)
    {
        var output = new ArrayBufferWriter<byte>();
        AuditRecordWriter.Write(auditEvent, ref output);
        return JsonElement.Parse(output.WrittenSpan);
    }

    private static ClientSecretChangedAuditEvent CreateClientSecretChangedEvent(string? clientId) =>
        new()
        {
            EventId = Guid.NewGuid(),
            EventTime = DateTimeOffset.UnixEpoch,
            EventSource = AuditEventSources.Management,
            Outcome = AuditOutcome.Success,
            ClientId = clientId,
            ResourceId = "secret-1",
            ChangeType = ResourceChangeTypes.Created,
        };

    private static TenantSecretChangedAuditEvent CreateTenantSecretChangedEvent(string? tenantId) =>
        new()
        {
            EventId = Guid.NewGuid(),
            EventTime = DateTimeOffset.UnixEpoch,
            EventSource = AuditEventSources.Management,
            Outcome = AuditOutcome.Success,
            TenantId = tenantId,
            ResourceId = "secret-1",
            ChangeType = ResourceChangeTypes.Created,
        };

    private static ResourceServerScopeChangedAuditEvent CreateResourceServerScopeChangedEvent() =>
        new()
        {
            EventId = Guid.NewGuid(),
            EventTime = DateTimeOffset.UnixEpoch,
            EventSource = AuditEventSources.Management,
            Outcome = AuditOutcome.Success,
            ResourceServerId = "resource-server-1",
            ResourceId = "orders.read",
            ChangeType = ResourceChangeTypes.Created,
        };

    private static ResourceServerSecretChangedAuditEvent CreateResourceServerSecretChangedEvent() =>
        new()
        {
            EventId = Guid.NewGuid(),
            EventTime = DateTimeOffset.UnixEpoch,
            EventSource = AuditEventSources.Management,
            Outcome = AuditOutcome.Success,
            ResourceServerId = "resource-server-1",
            ResourceId = "secret-1",
            ChangeType = ResourceChangeTypes.Created,
        };

    private static ConnectionSecretChangedAuditEvent CreateConnectionSecretChangedEvent() =>
        new()
        {
            EventId = Guid.NewGuid(),
            EventTime = DateTimeOffset.UnixEpoch,
            EventSource = AuditEventSources.Management,
            Outcome = AuditOutcome.Success,
            ConnectionId = "connection-1",
            ResourceId = "secret-1",
            ChangeType = ResourceChangeTypes.Created,
        };

    private static RoleAssignmentChangedAuditEvent CreateRoleAssignmentChangedEvent() =>
        new()
        {
            EventId = Guid.NewGuid(),
            EventTime = DateTimeOffset.UnixEpoch,
            EventSource = AuditEventSources.Management,
            Outcome = AuditOutcome.Success,
            NodeType = ManagementResourceTypes.Team,
            NodeId = "team-1",
            ResourceId = "assignment-1",
            ChangeType = ResourceChangeTypes.Created,
        };

    private static GrantRevokedAuditEvent CreateGrantRevokedEvent(string? grantType) =>
        new()
        {
            EventId = Guid.NewGuid(),
            EventTime = DateTimeOffset.UnixEpoch,
            EventSource = AuditEventSources.Management,
            Outcome = AuditOutcome.Success,
            GrantType = grantType,
        };

    private static GrantsRevokedBulkAuditEvent CreateGrantsRevokedBulkEvent(string? sessionId) =>
        new()
        {
            EventId = Guid.NewGuid(),
            EventTime = DateTimeOffset.UnixEpoch,
            EventSource = AuditEventSources.Management,
            Outcome = AuditOutcome.Success,
            SessionId = sessionId,
            RevokedCount = 3,
        };

    private static SessionsRevokedAuditEvent CreateSessionsRevokedEvent(string? sessionId) =>
        new()
        {
            EventId = Guid.NewGuid(),
            EventTime = DateTimeOffset.UnixEpoch,
            EventSource = AuditEventSources.Management,
            Outcome = AuditOutcome.Success,
            SessionId = sessionId,
            RevokedCount = 2,
        };

    #endregion
}
