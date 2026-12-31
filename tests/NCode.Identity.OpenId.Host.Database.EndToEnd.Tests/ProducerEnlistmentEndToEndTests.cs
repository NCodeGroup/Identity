// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.Cryptography;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Authentication.Persistence;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Environments;
using NCode.Identity.OpenId.Errors;
using NCode.Identity.OpenId.Host.Database.EndToEnd.Tests.Infrastructure;
using NCode.Identity.OpenId.Messages;
using NCode.Identity.OpenId.Messages.Parameters;
using NCode.Identity.OpenId.Persistence.EntityFramework;
using NCode.Identity.OpenId.Persistence.EntityFramework.Core;
using NCode.Identity.OpenId.Persistence.EntityFramework.Dispatch;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.OpenId.Platform;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Persistence.Stores;
using NCode.Mediator;
using NCode.PropertyBag;
using Npgsql;
using Xunit;

namespace NCode.Identity.OpenId.Host.Database.EndToEnd.Tests;

/// <summary>
/// Proves on a real Postgres database that the jobs a grant change enlists commit with the change or not at all: the
/// real persisted-grant service, store manager and outbox dispatcher leave a <c>DispatchJobs</c> row when the change
/// commits, and none when a concurrent write rolls the change back.
/// </summary>
// See ADR-1558.
[Collection(PostgresCollection.Name)]
public sealed class ProducerEnlistmentEndToEndTests(PostgresFixture fixture)
{
    private const string GrantType = "e2e_grant";
    private const string PendingStatus = "pending";
    private const string DeniedStatus = "denied";

    // The attempts that DefaultPersistedGrantService makes before a concurrency conflict reaches the caller.
    private const int MaxSaveAttempts = 3;

    #region UpdatePayloadAsync Tests

    [Fact]
    public async Task UpdatePayloadAsync_WhenTheDenialCommits_LeavesOneJobRow()
    {
        await using var harness = CreateHarness();
        var grantId = await AddGrantAsync(harness, CancellationToken.None);

        var changed = await harness.Service.UpdatePayloadAsync<E2ePayload>(
            harness.Context,
            grantId,
            stored =>
                stored.Payload.Status == PendingStatus ? Deny(stored.Payload, harness.Kind) : null,
            CancellationToken.None
        );

        Assert.True(changed);
        Assert.Equal(DeniedStatus, await ReadStatusAsync(harness, grantId, CancellationToken.None));
        Assert.Equal(1, await CountJobsAsync(harness.Kind, CancellationToken.None));
    }

    [Fact]
    public async Task UpdatePayloadAsync_WhenEveryAttemptLosesARace_LeavesNoJobRow()
    {
        await using var harness = CreateHarness();
        var grantId = await AddGrantAsync(harness, CancellationToken.None);
        var calls = 0;

        await Assert.ThrowsAsync<StoreConcurrencyException>(async () =>
            await harness.Service.UpdatePayloadAsync<E2ePayload>(
                harness.Context,
                grantId,
                async (stored, cancellationToken) =>
                {
                    calls++;
                    await ChangeConcurrentlyAsync(harness, grantId, cancellationToken);
                    return Deny(stored.Payload, harness.Kind);
                },
                CancellationToken.None
            )
        );

        Assert.Equal(MaxSaveAttempts, calls);
        Assert.Equal(
            PendingStatus,
            await ReadStatusAsync(harness, grantId, CancellationToken.None)
        );
        Assert.Equal(0, await CountJobsAsync(harness.Kind, CancellationToken.None));
    }

    [Fact]
    public async Task UpdatePayloadAsync_WhenOnlyTheFirstAttemptLosesARace_LeavesOneJobRow()
    {
        await using var harness = CreateHarness();
        var grantId = await AddGrantAsync(harness, CancellationToken.None);
        var calls = 0;

        var changed = await harness.Service.UpdatePayloadAsync<E2ePayload>(
            harness.Context,
            grantId,
            async (stored, cancellationToken) =>
            {
                if (++calls == 1)
                    await ChangeConcurrentlyAsync(harness, grantId, cancellationToken);

                return Deny(stored.Payload, harness.Kind);
            },
            CancellationToken.None
        );

        Assert.True(changed);
        Assert.Equal(2, calls);
        Assert.Equal(DeniedStatus, await ReadStatusAsync(harness, grantId, CancellationToken.None));
        Assert.Equal(1, await CountJobsAsync(harness.Kind, CancellationToken.None));
    }

    #endregion

    #region RevokeSessionOnceAsync Tests

    [Fact]
    public async Task RevokeSessionOnceAsync_WhenTheRevocationCommits_LeavesOneJobRow()
    {
        await using var harness = CreateHarness();
        var grantId = await AddGrantAsync(harness, CancellationToken.None);

        var revoked = await harness.Service.RevokeSessionOnceAsync<E2ePayload>(
            harness.Context,
            grantId,
            DateTimeOffset.UtcNow,
            (_, _) => ValueTask.FromResult(CreateJobs(harness.Kind)),
            CancellationToken.None
        );

        Assert.NotNull(revoked);
        Assert.Equal(1, await CountJobsAsync(harness.Kind, CancellationToken.None));
    }

    [Fact]
    public async Task RevokeSessionOnceAsync_WhenEveryAttemptLosesARace_LeavesNoJobRow()
    {
        await using var harness = CreateHarness();
        var grantId = await AddGrantAsync(harness, CancellationToken.None);
        var calls = 0;

        await Assert.ThrowsAsync<StoreConcurrencyException>(async () =>
            await harness.Service.RevokeSessionOnceAsync<E2ePayload>(
                harness.Context,
                grantId,
                DateTimeOffset.UtcNow,
                async (_, cancellationToken) =>
                {
                    calls++;
                    await ChangeConcurrentlyAsync(harness, grantId, cancellationToken);
                    return CreateJobs(harness.Kind);
                },
                CancellationToken.None
            )
        );

        Assert.Equal(MaxSaveAttempts, calls);
        Assert.Equal(0, await CountJobsAsync(harness.Kind, CancellationToken.None));
    }

    #endregion

    private static PersistedGrantUpdate<E2ePayload>? Deny(E2ePayload stored, string kind) =>
        new PersistedGrantUpdate<E2ePayload>
        {
            Payload = stored with { Status = DeniedStatus },
            Jobs = CreateJobs(kind),
        };

    private static IReadOnlyList<IDispatchJob> CreateJobs(string kind) =>
        [new E2eJob($"denied-{kind}")];

    // A write from another unit of work after the grant was read, which changes its concurrency token.
    private static async ValueTask ChangeConcurrentlyAsync(
        Harness harness,
        PersistedGrantId grantId,
        CancellationToken cancellationToken
    ) =>
        await harness.Service.UpdateExpirationAsync(
            harness.Context,
            grantId,
            DateTimeOffset.UtcNow.AddHours(Random.Shared.Next(2, 1000)),
            cancellationToken
        );

    private async ValueTask<PersistedGrantId> AddGrantAsync(
        Harness harness,
        CancellationToken cancellationToken
    )
    {
        var tenantId = await SeedTenantAsync(cancellationToken);
        var grantId = harness.Service.CreateGrantId(
            tenantId,
            GrantType,
            Guid.NewGuid().ToString("N")
        );
        var grant = new PersistedGrant<E2ePayload>
        {
            TenantId = tenantId,
            ClientId = null,
            SubjectId = "e2e-subject",
            SessionId = null,
            Payload = new E2ePayload(PendingStatus),
        };

        await harness.Service.AddAsync(
            harness.Context,
            grantId,
            grant,
            DateTimeOffset.UtcNow,
            TimeSpan.FromHours(1),
            cancellationToken
        );
        return grantId;
    }

    private static async ValueTask<string?> ReadStatusAsync(
        Harness harness,
        PersistedGrantId grantId,
        CancellationToken cancellationToken
    )
    {
        var grant = await harness.Service.GetOrDefaultAsync<E2ePayload>(
            harness.Context,
            grantId,
            cancellationToken
        );
        return grant?.Payload.Status;
    }

    // A grant belongs to a tenant, so the tenant and its team are inserted as the schema owner.
    private async ValueTask<string> SeedTenantAsync(CancellationToken cancellationToken)
    {
        var tenantId = $"e2e-{Guid.NewGuid():N}";
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO "Teams" (
                "Id", "TeamId", "NormalizedTeamId", "Path", "ConcurrencyToken", "SettingsConcurrencyToken",
                "IsDisabled", "DisplayName", "SettingsJson", "RootKeysJson", "DirectorySequence")
            VALUES (
                @teamRowId, @name, @name, @name, 'c', 'c', false, @name, '{}',
                '{"$ver":1,"$payload":{"rootKeys":{}}}', 0);

            INSERT INTO "Tenants" (
                "Id", "TenantId", "NormalizedTenantId", "ConcurrencyToken", "SettingsConcurrencyToken",
                "SecretsConcurrencyToken", "IsDisabled", "DisplayName", "SettingsJson", "TeamId", "KeyCustody")
            VALUES (@tenantRowId, @name, @name, 'c', 'c', 'c', false, @name, '{}', @teamRowId, 'held');
            """,
            connection
        );
        command.Parameters.AddWithValue("teamRowId", Guid.CreateVersion7());
        command.Parameters.AddWithValue("tenantRowId", Guid.CreateVersion7());
        command.Parameters.AddWithValue("name", tenantId);
        await command.ExecuteNonQueryAsync(cancellationToken);
        return tenantId;
    }

    private async ValueTask<long> CountJobsAsync(string kind, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """SELECT count(*) FROM "DispatchJobs" WHERE "Kind" = @kind""",
            connection
        );
        command.Parameters.AddWithValue("kind", kind);
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private Harness CreateHarness()
    {
        var kind = $"e2e-{Guid.NewGuid():N}";
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.AddSingleton<IDataProtectionProvider>(
            new EphemeralDataProtectionProvider()
        );
        serviceCollection.AddSingleton<IAmbientTenantAccessor, UnscopedTenantAccessor>();
        serviceCollection.AddDbContextFactory<OpenIdDbContext>(
            (serviceProvider, dbOptions) =>
            {
                var accessor = serviceProvider.GetRequiredService<IAmbientTenantAccessor>();
                dbOptions.UseOpenIdNpgsql(fixture.RuntimeConnectionString, accessor);
            }
        );
        serviceCollection
            .AddEntityFrameworkCorePersistence<OpenIdDbContext>()
            .AddDispatchEntityFramework();
        serviceCollection.AddCryptographyLibrary();
        serviceCollection.AddSingleton<IDispatchPayloadProtector, PlainPayloadProtector>();
        serviceCollection.AddSingleton<IDispatchJobOwnerContext, NoTenantOwnerContext>();
        serviceCollection.AddDispatchServices().AddOutboxJobDispatcher();
        serviceCollection.AddDispatchJobHandler<E2eJob, NoopHandler>(kind);
        var serviceProvider = serviceCollection.BuildServiceProvider();

        var service = new DefaultPersistedGrantService(
            TimeProvider.System,
            serviceProvider.GetRequiredService<ICryptoService>(),
            serviceProvider.GetRequiredService<IStoreManagerFactory>(),
            new PlainGrantPayloadProtector(),
            serviceProvider.GetRequiredService<IJobDispatcher>()
        );

        return new Harness(kind, serviceProvider, service, new E2eContext());
    }

    private sealed class Harness(
        string kind,
        ServiceProvider serviceProvider,
        DefaultPersistedGrantService service,
        OpenIdContext context
    ) : IAsyncDisposable
    {
        public string Kind { get; } = kind;
        public DefaultPersistedGrantService Service { get; } = service;
        public OpenIdContext Context { get; } = context;

        public ValueTask DisposeAsync() => serviceProvider.DisposeAsync();
    }

    private sealed record E2ePayload(string Status);

    private sealed record E2eJob(string Name) : IDispatchJob;

    private sealed class NoopHandler : IDispatchJobHandler<E2eJob>
    {
        public ValueTask HandleAsync(
            E2eJob job,
            DispatchContext context,
            CancellationToken cancellationToken
        ) => ValueTask.CompletedTask;
    }

    private sealed class PlainGrantPayloadProtector : IGrantPayloadProtector
    {
        public ValueTask<string> ProtectAsync<TPayload>(
            string tenantId,
            string hashedKey,
            TPayload payload,
            JsonSerializerOptions jsonOptions,
            CancellationToken cancellationToken
        ) => ValueTask.FromResult(JsonSerializer.Serialize(payload, jsonOptions));

        public ValueTask<GrantPayload<TPayload>?> UnprotectOrDefaultAsync<TPayload>(
            string tenantId,
            string grantType,
            string hashedKey,
            string protectedPayload,
            JsonSerializerOptions jsonOptions,
            CancellationToken cancellationToken
        )
        {
            var value = JsonSerializer.Deserialize<TPayload>(protectedPayload, jsonOptions);
            return ValueTask.FromResult<GrantPayload<TPayload>?>(
                new GrantPayload<TPayload>(value!)
            );
        }
    }

    private sealed class PlainPayloadProtector : IDispatchPayloadProtector
    {
        public ValueTask<string> ProtectAsync(
            string? tenantId,
            Guid jobId,
            JsonElement payload,
            CancellationToken cancellationToken
        ) => ValueTask.FromResult(payload.GetRawText());

        public ValueTask<JsonElement> UnprotectAsync(
            string? tenantId,
            Guid jobId,
            string protectedPayload,
            CancellationToken cancellationToken
        ) => ValueTask.FromResult(JsonSerializer.Deserialize<JsonElement>(protectedPayload));
    }

    private sealed class NoTenantOwnerContext : IDispatchJobOwnerContext
    {
        public string? CurrentTenantId => null;

        public IDisposable BeginScope(string? tenantId) => new NoopScope();
    }

    private sealed class UnscopedTenantAccessor : IAmbientTenantAccessor
    {
        public bool IsScoped => false;

        public string? TenantId => null;

        public bool IsUnscoped => true;

        public string? UnscopedReason => "end-to-end producer enlistment test";

        public IDisposable BeginScope(string tenantId) => new NoopScope();

        public IDisposable BeginUnscoped(string reason) => new NoopScope();
    }

    private sealed class NoopScope : IDisposable
    {
        public void Dispose() { }
    }

    // The persisted-grant service reads only the JSON options of the context's environment.
    private sealed class E2eContext : OpenIdContext
    {
        public override OpenIdEnvironment Environment { get; } = new E2eEnvironment();

        public override HttpContext Http => throw new NotSupportedException();

        public override OpenIdPlatform Platform => throw new NotSupportedException();

        public override OpenIdTenant Tenant => throw new NotSupportedException();

        public override IMediator Mediator => throw new NotSupportedException();

        public override IPropertyBag PropertyBag => throw new NotSupportedException();

        public override string EndpointName => throw new NotSupportedException();

        protected override ValueTask DisposeAsyncCore() => ValueTask.CompletedTask;
    }

    private sealed class E2eEnvironment : OpenIdEnvironment
    {
        public override JsonSerializerOptions JsonSerializerOptions { get; } = new();

        public override IDataProtector DataProtector => throw new NotSupportedException();

        public override IDataProtector EphemeralDataProtector => throw new NotSupportedException();

        public override IKnownParameterCollection KnownParameters =>
            throw new NotSupportedException();

        public override IOpenIdErrorFactory ErrorFactory => throw new NotSupportedException();

        public override IPropertyBag PropertyBag => throw new NotSupportedException();

        public override string? GetSubjectId(
            ClaimsPrincipal subject,
            IReadOnlyCollection<string> subjectClaimTypes
        ) => throw new NotSupportedException();

        public override ClaimsPrincipal NormalizeSubjectId(
            ClaimsPrincipal subject,
            string subjectId,
            IReadOnlyCollection<string> subjectClaimTypes
        ) => throw new NotSupportedException();

        public override ClaimsIdentity GetSubjectIdentity(ClaimsPrincipal subject) =>
            throw new NotSupportedException();

        public override ParameterDescriptor GetParameterDescriptor(string parameterName) =>
            throw new NotSupportedException();

        public override IOpenIdError CreateError(string errorCode) =>
            throw new NotSupportedException();

        public override IOpenIdMessage CreateMessage(
            string typeDiscriminator,
            IEnumerable<IParameter> parameters
        ) => throw new NotSupportedException();
    }
}
