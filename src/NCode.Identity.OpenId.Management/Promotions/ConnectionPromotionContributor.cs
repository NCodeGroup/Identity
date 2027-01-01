// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;
using NCode.Identity.Cryptography;
using NCode.Identity.Events.Audit;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Management.Auditing;
using NCode.Identity.OpenId.Management.Contracts.Connections;
using NCode.Identity.OpenId.Management.Contracts.Tenants;
using NCode.Identity.OpenId.Management.Endpoints.Connections;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Settings;

namespace NCode.Identity.OpenId.Management.Promotions;

/// <summary>
/// Provides an implementation of <see cref="ITenantPromotionContributor"/> that promotes the source tenant's
/// connections. A connection is matched by its name, compared case-insensitively, and a created one gets an identifier
/// that the target tenant mints. A promotion names a connection by its name in its changes, errors and environment
/// settings, because the identifier of a created connection exists only once the promotion applies. No credential is
/// promoted: the target keeps its own registration at the provider. A promotion never turns on a connection that needs
/// a credential it does not hold, and never turns off, for want of a credential, one that the target already enabled.
/// </summary>
// See ADR-1535 and ADR-1563.
internal class ConnectionPromotionContributor(
    IPromotedSettingsComposer promotedSettingsComposer,
    ISettingSerializer settingSerializer,
    IConnectionStrategyCatalog strategyCatalog,
    IEffectiveSettingsResolver effectiveSettingsResolver,
    ICryptoService cryptoService,
    IEnumerable<IConnectionDependentSource> dependentSources
) : ITenantPromotionContributor
{
    /// <summary>
    /// Determines whether a connection holds federated identities or local accounts, as the registered
    /// <see cref="IConnectionDependentSource"/>s report.
    /// </summary>
    /// <param name="storeManager">The store manager of the connection's tenant.</param>
    /// <param name="connection">The connection.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns><see langword="true"/> when any source reports a dependent.</returns>
    private async ValueTask<bool> HasDependentsAsync(
        IStoreManager storeManager,
        PersistedConnection connection,
        CancellationToken cancellationToken
    )
    {
        foreach (var source in DependentSources)
        {
            if (await source.HasDependentsAsync(storeManager, connection, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Applies a promotion to the target tenant's existing connection and records its audit event.
    /// </summary>
    /// <param name="context">The promotion context that supplies the store manager and collects audit events.</param>
    /// <param name="promotion">The promotion of the connection.</param>
    /// <param name="target">The target tenant's connection to update.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when the connection is updated.</returns>
    private async ValueTask UpdateAsync(
        TenantPromotionContext context,
        ConnectionPromotion promotion,
        PersistedConnection target,
        CancellationToken cancellationToken
    )
    {
        var store = context.StoreManager.GetStore<IConnectionStore>();
        var source = promotion.Source;

        if (IsConnectionChanged(source, promotion.Options, promotion.IsEnabled, target))
        {
            target.DisplayName = source.DisplayName;
            target.IsEnabled = promotion.IsEnabled;
            target.Options = promotion.Options;
            await store.UpdateAsync(target, cancellationToken);
        }

        if (promotion.IsSettingsChanged)
        {
            target.Settings.Value = promotion.Settings.Document;
            await store.UpdateSettingsAsync(target.Settings, cancellationToken);
        }

        var hasDependents = await HasDependentsAsync(
            context.StoreManager,
            target,
            cancellationToken
        );
        AddAuditEvent(context, target, hasDependents, ResourceChangeTypes.Updated);
    }

    /// <summary>
    /// Determines whether the promoted connection differs from the target's in display name, enabled state or options.
    /// </summary>
    /// <param name="source">The source tenant's connection.</param>
    /// <param name="options">The options the connection holds once promoted.</param>
    /// <param name="isEnabled">Whether the connection is enabled once promoted.</param>
    /// <param name="target">The target tenant's connection.</param>
    /// <returns><see langword="true"/> when the target needs updating; otherwise, <see langword="false"/>.</returns>
    private static bool IsConnectionChanged(
        TenantConfigurationConnection source,
        JsonElement options,
        bool isEnabled,
        PersistedConnection target
    ) =>
        !string.Equals(target.DisplayName, source.DisplayName, StringComparison.Ordinal)
        || target.IsEnabled != isEnabled
        || !JsonElement.DeepEquals(target.Options, options);

    /// <summary>
    /// Composes the options a promoted connection holds: the source's, with the target's value of each member that a
    /// credential belongs to, or without the member when the target lacks it. The target's credential therefore stays
    /// with the registration that issued it.
    /// </summary>
    /// <param name="source">The source connection's options.</param>
    /// <param name="target">The target connection's options, or <see langword="null"/> when the promotion creates the
    /// connection, which takes the source's options whole.</param>
    /// <param name="credentialOptions">The names of the members that a credential belongs to.</param>
    /// <returns>The composed options.</returns>
    // See ADR-1563.
    private static JsonElement ComposeOptions(
        JsonElement source,
        JsonElement? target,
        IReadOnlyCollection<string> credentialOptions
    )
    {
        if (
            target is not { ValueKind: JsonValueKind.Object } targetOptions
            || source.ValueKind != JsonValueKind.Object
            || credentialOptions.Count == 0
        )
        {
            return source;
        }

        var composed = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in source.EnumerateObject())
        {
            composed[property.Name] = property.Value;
        }

        foreach (var name in credentialOptions)
        {
            composed.Remove(name);
            if (targetOptions.TryGetProperty(name, out var value))
            {
                composed[name] = value;
            }
        }

        return JsonSerializer.SerializeToElement(composed);
    }

    /// <summary>
    /// Adds the audit event of a connection change to the promotion context.
    /// </summary>
    /// <param name="context">The promotion context that collects audit events.</param>
    /// <param name="connection">The connection that changed.</param>
    /// <param name="hasDependents">Whether the connection holds federated identities or local accounts.</param>
    /// <param name="changeType">The kind of change, a <see cref="ResourceChangeTypes"/> value.</param>
    private static void AddAuditEvent(
        TenantPromotionContext context,
        PersistedConnection connection,
        bool hasDependents,
        string changeType
    )
    {
        var resource = ToResource(connection, hasDependents);
        var resourceValues = JsonSerializer.SerializeToElement(resource, JsonSerializerOptions.Web);
        var auditEvent = new ConnectionChangedAuditEvent
        {
            EventSource = AuditEventSources.Management,
            TenantId = context.TargetTenant.TenantId,
            ResourceId = connection.ConnectionId,
            ChangeType = changeType,
            ResourceValues = resourceValues,
            Outcome = AuditOutcome.Success,
        };
        context.AddAuditEvent(auditEvent);
    }

    /// <summary>
    /// Maps a persisted connection to its management resource.
    /// </summary>
    /// <param name="connection">The connection to map.</param>
    /// <param name="hasDependents">Whether the connection holds federated identities or local accounts.</param>
    /// <returns>The resource that the audit event records.</returns>
    private static ConnectionResource ToResource(
        PersistedConnection connection,
        bool hasDependents
    ) =>
        new()
        {
            TenantId = connection.TenantId,
            ConnectionId = connection.ConnectionId,
            ConcurrencyToken = connection.ConcurrencyToken,
            Name = connection.Name,
            DisplayName = connection.DisplayName,
            Strategy = connection.Strategy,
            IsSystem = connection.IsSystem,
            IsEnabled = connection.IsEnabled,
            Options = connection.Options,
            HasDependents = hasDependents,
        };

    /// <summary>
    /// Adds an error for each invalid or duplicate content value of a source connection.
    /// </summary>
    /// <param name="source">The source tenant's connection.</param>
    /// <param name="seenNames">The names of the connections already checked, which this call adds to.</param>
    /// <param name="errors">The list that receives the errors.</param>
    private static void AddContentErrors(
        TenantConfigurationConnection source,
        HashSet<string> seenNames,
        List<string> errors
    )
    {
        var nameError = ConnectionContentRules.GetNameErrorOrDefault(source.Name);
        if (nameError is not null)
        {
            errors.Add($"The connection '{source.Name}' is invalid: {nameError}");
        }

        var displayNameError = ConnectionContentRules.GetDisplayNameErrorOrDefault(
            source.DisplayName
        );
        if (displayNameError is not null)
        {
            errors.Add($"The connection '{source.Name}' is invalid: {displayNameError}");
        }

        if (!seenNames.Add(source.Name))
        {
            errors.Add(
                $"The source tenant lists the connection name '{source.Name}' more than once, and a name is unique within a tenant."
            );
        }
    }

    private IPromotedSettingsComposer PromotedSettingsComposer { get; } = promotedSettingsComposer;

    private ISettingSerializer SettingSerializer { get; } = settingSerializer;

    private IConnectionStrategyCatalog StrategyCatalog { get; } = strategyCatalog;

    private IEffectiveSettingsResolver EffectiveSettingsResolver { get; } =
        effectiveSettingsResolver;

    private ICryptoService CryptoService { get; } = cryptoService;

    private ImmutableArray<IConnectionDependentSource> DependentSources { get; } =
    [.. dependentSources];

    /// <inheritdoc />
    public int Order => TenantPromotionOrders.Connections;

    /// <inheritdoc />
    public async ValueTask PlanAsync(
        TenantPromotionContext context,
        CancellationToken cancellationToken
    )
    {
        var computation = await ComputeAsync(context, cancellationToken);

        foreach (var promotion in computation.Promotions)
        {
            var name = promotion.Source.Name;

            foreach (var detail in promotion.Errors)
            {
                var errorResource = new TenantPromotionErrorResource
                {
                    ResourceType = ManagementResourceTypes.Connection,
                    ResourceId = name,
                    Detail = detail,
                };
                context.AddError(errorResource);
            }

            var changeResource = new TenantPromotionChangeResource
            {
                ResourceType = ManagementResourceTypes.Connection,
                ResourceId = name,
                Action = promotion.Action,
            };
            context.AddChange(changeResource);

            foreach (var settingName in promotion.Settings.UnsetSettingNames)
            {
                var unsetNote = new TenantPromotionNoteResource
                {
                    ResourceType = ManagementResourceTypes.Connection,
                    ResourceId = name,
                    Code = TenantPromotionNoteCodes.EnvironmentSettingUnset,
                    Detail =
                        $"The source connection sets '{settingName}', which belongs to its environment, and the promoted settings do not.",
                    SettingName = settingName,
                };
                context.AddNote(unsetNote);
            }

            if (promotion.IsCredentialRequired)
            {
                var credentialNote = new TenantPromotionNoteResource
                {
                    ResourceType = ManagementResourceTypes.Connection,
                    ResourceId = name,
                    Code = TenantPromotionNoteCodes.CredentialRequired,
                    Detail =
                        "The connection presents a credential to its provider, and the target tenant holds none for it, so the target needs its own registration at the provider and its credential before the connection is enabled.",
                };
                context.AddNote(credentialNote);
            }

            if (
                promotion.Action == TenantPromotionActions.Updated
                && promotion.IsSettingsChanged
                && promotion.Target is { } target
            )
            {
                var changedLimits = SettingSerializer.GetChangedLimits(
                    target.Settings.Value,
                    promotion.Settings.Document
                );
                context.AddChangedLimits(context.TargetTenantNode, changedLimits);
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask ApplyAsync(
        TenantPromotionContext context,
        CancellationToken cancellationToken
    )
    {
        var computation = await ComputeAsync(context, cancellationToken);

        foreach (var promotion in computation.Promotions)
        {
            if (promotion.Action == TenantPromotionActions.Unchanged)
            {
                continue;
            }

            using var scope = context.BeginTargetScope();

            if (promotion.Target is null)
            {
                await CreateAsync(context, promotion, cancellationToken);
            }
            else
            {
                await UpdateAsync(context, promotion, promotion.Target, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Creates a connection in the target tenant from a promotion and records its audit event.
    /// </summary>
    /// <param name="context">The promotion context that supplies the store manager and collects audit events.</param>
    /// <param name="promotion">The promotion of the connection.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when the connection is added.</returns>
    private async ValueTask CreateAsync(
        TenantPromotionContext context,
        ConnectionPromotion promotion,
        CancellationToken cancellationToken
    )
    {
        var store = context.StoreManager.GetStore<IConnectionStore>();
        var tenantId = context.TargetTenant.TenantId;
        var source = promotion.Source;
        var connectionId = CryptoService.GenerateResourceId();

        var connection = new PersistedConnection
        {
            TenantId = tenantId,
            ConnectionId = connectionId,
            ConcurrencyToken = string.Empty,
            Name = source.Name,
            Strategy = source.Strategy,
            DisplayName = source.DisplayName,
            IsSystem = false,
            IsEnabled = promotion.IsEnabled,
            Options = promotion.Options,
            Settings = new PersistedConnectionSettings
            {
                TenantId = tenantId,
                ConnectionId = connectionId,
                Value = promotion.Settings.Document,
            },
            Secrets = new PersistedConnectionSecrets
            {
                TenantId = tenantId,
                ConnectionId = connectionId,
                Value = [],
            },
        };

        await store.AddAsync(connection, cancellationToken);

        AddAuditEvent(context, connection, false, ResourceChangeTypes.Created);
    }

    /// <summary>
    /// Computes the promotion of every source connection against the target tenant's connections.
    /// </summary>
    /// <param name="context">The promotion context that supplies the source configuration and the target scope.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The action, settings and errors of each connection's promotion.</returns>
    private async ValueTask<ConnectionPromotionComputation> ComputeAsync(
        TenantPromotionContext context,
        CancellationToken cancellationToken
    )
    {
        var store = context.StoreManager.GetStore<IConnectionStore>();
        var computation = new ConnectionPromotionComputation();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (context.Source.Connections.Count == 0)
        {
            return computation;
        }

        var (tenantSettings, tenantSettingsError) = await ResolveTenantSettingsAsync(
            context,
            cancellationToken
        );

        foreach (var source in context.Source.Connections)
        {
            using var scope = context.BeginTargetScope();

            var target = await store.GetByNameOrDefaultAsync(source.Name, cancellationToken);

            var errors = new List<string>();
            AddContentErrors(source, seenNames, errors);

            var strategy = GetStrategyOrDefault(source, target, errors);
            var credentialOptions = strategy?.CredentialOptions ?? [];
            var options = ComposeOptions(source.Options, target?.Options, credentialOptions);
            if (tenantSettings is null)
            {
                errors.Add(tenantSettingsError);
            }
            else if (strategy is not null)
            {
                var hasDependents =
                    target is not null
                    && await HasDependentsAsync(context.StoreManager, target, cancellationToken);
                AddOptionsErrors(
                    source,
                    target,
                    strategy,
                    options,
                    tenantSettings,
                    hasDependents,
                    errors
                );
            }

            // A connection the target signs users in through already stays enabled; none is enabled without the
            // credential it needs, so promoting again before the operator completes it changes nothing (ADR-1563).
            var isCredentialRequired =
                credentialOptions.Count > 0 && (target is null || target.Secrets.Value.Count == 0);
            var isEnabled =
                source.IsEnabled && (!isCredentialRequired || target is { IsEnabled: true });

            var environmentSettings = context.GetEnvironmentSettingsOrDefault(
                ManagementResourceTypes.Connection,
                source.Name
            );
            var promoted = PromotedSettingsComposer.Compose(
                source.Settings,
                target?.Settings.Value,
                environmentSettings
            );

            foreach (var settingName in promoted.RefusedSettingNames)
            {
                errors.Add(
                    $"The setting '{settingName}' is not bound to the environment, so the request cannot supply it."
                );
            }

            var settingErrors = SettingSerializer.ValidateSettings(
                promoted.Document,
                OpenIdSettingScopes.Connection,
                context.JsonSerializerOptions
            );
            foreach (var settingError in settingErrors)
            {
                errors.Add(settingError.Message);
            }

            var isSettingsChanged =
                target is not null
                && !JsonElement.DeepEquals(promoted.Document, target.Settings.Value);

            string action;
            if (target is null)
            {
                action = TenantPromotionActions.Created;
            }
            else if (IsConnectionChanged(source, options, isEnabled, target) || isSettingsChanged)
            {
                action = TenantPromotionActions.Updated;
            }
            else
            {
                action = TenantPromotionActions.Unchanged;
            }

            var connectionPromotion = new ConnectionPromotion
            {
                Source = source,
                Target = target,
                Settings = promoted,
                Action = action,
                Errors = errors,
                IsSettingsChanged = isSettingsChanged,
                Options = options,
                IsEnabled = isEnabled,
                IsCredentialRequired = isCredentialRequired,
            };
            computation.Promotions.Add(connectionPromotion);
        }

        return computation;
    }

    /// <summary>
    /// Resolves the effective settings the target tenant has once promoted, which the strategies judge the promoted
    /// options against.
    /// </summary>
    /// <param name="context">The promotion context that supplies the target tenant and its promoted settings.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The settings, or <see langword="null"/> with the error that says why they cannot be resolved.</returns>
    private async ValueTask<(
        IReadOnlySettingCollection? Settings,
        string Error
    )> ResolveTenantSettingsAsync(
        TenantPromotionContext context,
        CancellationToken cancellationToken
    )
    {
        var teamSettings = await EffectiveSettingsResolver.ResolveTeamAsync(
            context.TargetTenant.TeamId,
            cancellationToken
        );

        try
        {
            var tenantSettings = EffectiveSettingsResolver.Resolve(
                teamSettings,
                OpenIdSettingScopes.Tenant,
                context.TargetTenantSettings
            );
            return (tenantSettings, string.Empty);
        }
        catch (JsonException exception)
        {
            var error =
                $"The promoted tenant settings cannot be resolved, so the connection's options cannot be checked: {exception.Message}";
            return (null, error);
        }
    }

    /// <summary>
    /// Gets the registered strategy of a source connection, or adds the error that keeps it from being promoted: the
    /// target's connection uses another strategy, or the strategy is not registered.
    /// </summary>
    /// <param name="source">The source tenant's connection.</param>
    /// <param name="target">The target tenant's connection of the same name, or <see langword="null"/>.</param>
    /// <param name="errors">The list that receives the error.</param>
    /// <returns>The strategy, or <see langword="null"/> when an error was added.</returns>
    private IConnectionStrategy? GetStrategyOrDefault(
        TenantConfigurationConnection source,
        PersistedConnection? target,
        List<string> errors
    )
    {
        if (
            target is not null
            && !string.Equals(target.Strategy, source.Strategy, StringComparison.Ordinal)
        )
        {
            errors.Add(
                $"The target tenant's connection '{source.Name}' uses the strategy '{target.Strategy}', not '{source.Strategy}', and a connection's strategy cannot change."
            );
            return null;
        }

        if (!StrategyCatalog.TryGetStrategy(source.Strategy, out var strategy))
        {
            errors.Add(
                $"The strategy '{source.Strategy}' of the connection '{source.Name}' is not registered in the target."
            );
            return null;
        }

        return strategy;
    }

    /// <summary>
    /// Adds an error when a strategy refuses the options a connection would hold once promoted, or their change from
    /// the target's.
    /// </summary>
    /// <param name="source">The source tenant's connection.</param>
    /// <param name="target">The target tenant's connection of the same name, or <see langword="null"/>.</param>
    /// <param name="strategy">The strategy of the connection.</param>
    /// <param name="options">The options the connection would hold once promoted.</param>
    /// <param name="tenantSettings">The effective settings the target tenant has once promoted.</param>
    /// <param name="hasDependents">Whether the target's connection holds federated identities or local
    /// accounts.</param>
    /// <param name="errors">The list that receives the errors.</param>
    private static void AddOptionsErrors(
        TenantConfigurationConnection source,
        PersistedConnection? target,
        IConnectionStrategy strategy,
        JsonElement options,
        IReadOnlySettingCollection tenantSettings,
        bool hasDependents,
        List<string> errors
    )
    {
        var optionsError = strategy.ValidateOptions(options, tenantSettings);
        if (optionsError is not null)
        {
            errors.Add(
                $"The options of the connection '{source.Name}' are invalid: {optionsError}"
            );
            return;
        }

        if (target is null)
        {
            return;
        }

        var changeError = strategy.ValidateOptionsChange(target.Options, options, hasDependents);
        if (changeError is not null)
        {
            errors.Add(
                $"The options of the connection '{source.Name}' cannot change: {changeError}"
            );
        }
    }
}
