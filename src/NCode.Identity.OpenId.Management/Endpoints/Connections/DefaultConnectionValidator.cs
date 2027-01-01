// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Management.Endpoints.Clients;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Settings;

namespace NCode.Identity.OpenId.Management.Endpoints.Connections;

/// <summary>
/// Provides the default implementation of <see cref="IConnectionValidator"/>.
/// </summary>
internal sealed class DefaultConnectionValidator(
    IConnectionStrategyCatalog strategyCatalog,
    IClientSettingsEvaluator settingsEvaluator
) : IConnectionValidator
{
    private const string StrategyNotRegisteredDetail = "The connection strategy is not registered.";

    /// <summary>
    /// Creates the <c>400 Bad Request</c> error with the specified detail.
    /// </summary>
    /// <param name="detail">The explanation the caller reads.</param>
    /// <returns>The error to return to the caller.</returns>
    private static ManagementError BadRequest(string detail) =>
        new() { StatusCode = StatusCodes.Status400BadRequest, Detail = detail };

    /// <summary>
    /// Creates the <c>404 Not Found</c> error of a connection whose tenant does not exist.
    /// </summary>
    /// <returns>The error to return to the caller.</returns>
    private static ManagementError TenantNotFound() =>
        new()
        {
            StatusCode = StatusCodes.Status404NotFound,
            Detail = "The resource does not exist.",
        };

    /// <inheritdoc />
    public async ValueTask<ManagementError?> ValidateCreateAsync(
        PersistedConnection connection,
        IStoreManager storeManager,
        CancellationToken cancellationToken
    )
    {
        var nameError = ConnectionContentRules.GetNameErrorOrDefault(connection.Name);
        if (nameError is not null)
        {
            return BadRequest(nameError);
        }

        var tenantSettings = await settingsEvaluator.MergeTenantSettingsAsync(
            connection.TenantId,
            storeManager,
            cancellationToken
        );
        if (tenantSettings is null)
        {
            return TenantNotFound();
        }

        if (!TryValidateContent(connection, tenantSettings, out _, out var contentError))
        {
            return contentError;
        }

        var store = storeManager.GetStore<IConnectionStore>();
        var existing = await store.GetByNameOrDefaultAsync(connection.Name, cancellationToken);
        if (existing is not null)
        {
            return new ManagementError
            {
                StatusCode = StatusCodes.Status409Conflict,
                Detail = "A connection with the specified name already exists.",
            };
        }

        return null;
    }

    /// <inheritdoc />
    public async ValueTask<ManagementError?> ValidateUpdateAsync(
        PersistedConnection connection,
        JsonElement previousOptions,
        IStoreManager storeManager,
        CancellationToken cancellationToken
    )
    {
        var tenantSettings = await settingsEvaluator.MergeTenantSettingsAsync(
            connection.TenantId,
            storeManager,
            cancellationToken
        );
        return tenantSettings is null
            ? TenantNotFound()
            : ValidateUpdate(connection, previousOptions, tenantSettings);
    }

    /// <summary>
    /// Validates an updated connection's content and the change from its previous options.
    /// </summary>
    /// <param name="connection">The connection with its updated values.</param>
    /// <param name="previousOptions">The options the connection had before the update.</param>
    /// <param name="tenantSettings">The effective settings of the connection's tenant.</param>
    /// <returns>The first error found, or <see langword="null"/> when the update is valid.</returns>
    private ManagementError? ValidateUpdate(
        PersistedConnection connection,
        JsonElement previousOptions,
        IReadOnlySettingCollection tenantSettings
    )
    {
        if (!TryValidateContent(connection, tenantSettings, out var strategy, out var error))
        {
            return error;
        }

        var changeError = strategy.ValidateOptionsChange(previousOptions, connection.Options);
        return changeError is null ? null : BadRequest(changeError);
    }

    /// <summary>
    /// Validates the strategy, options and display name of a connection.
    /// </summary>
    /// <param name="connection">The connection to validate.</param>
    /// <param name="tenantSettings">The effective settings of the connection's tenant, which its strategy judges the
    /// options against.</param>
    /// <param name="strategy">The connection's strategy when the content is valid.</param>
    /// <param name="error">The first error found when the content is not valid.</param>
    /// <returns><see langword="true"/> when the content is valid; otherwise, <see langword="false"/>.</returns>
    private bool TryValidateContent(
        PersistedConnection connection,
        IReadOnlySettingCollection tenantSettings,
        [NotNullWhen(true)] out IConnectionStrategy? strategy,
        [NotNullWhen(false)] out ManagementError? error
    )
    {
        if (!strategyCatalog.TryGetStrategy(connection.Strategy, out strategy))
        {
            error = BadRequest(StrategyNotRegisteredDetail);
            return false;
        }

        var optionsError = strategy.ValidateOptions(connection.Options, tenantSettings);
        if (optionsError is not null)
        {
            error = BadRequest(optionsError);
            return false;
        }

        var displayNameError = ConnectionContentRules.GetDisplayNameErrorOrDefault(
            connection.DisplayName
        );
        if (displayNameError is not null)
        {
            error = BadRequest(displayNameError);
            return false;
        }

        error = null;
        return true;
    }
}
