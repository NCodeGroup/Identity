// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using NCode.Identity.OpenId.Logging;
using NCode.Identity.Settings;
using NCode.Jose.Algorithms;
using NCode.LiveCollections;

namespace NCode.Identity.OpenId.Settings;

/// <summary>
/// Provides an implementation of <see cref="ICollectionDataSource{T}"/> for a collection of <see cref="Setting"/> instances
/// that are loaded from the platform's configured settings (<see cref="OpenIdPlatformOptions.Settings"/>) and the default
/// values from <see cref="ISettingDescriptorCollectionProvider"/>.
/// </summary>
/// <remarks>
/// <para>
/// The configured settings are read through <see cref="ISettingConfigurationReader"/>, so a setting that cannot be
/// honored is never loaded. The host validates them when it starts; when a later configuration reload cannot be
/// honored, the reload is rejected with an error log and the previously loaded settings remain in force.
/// </para>
/// <para>
/// The platform is the top of the settings cascade, so the security profiles its settings select are expanded through
/// <see cref="ISecurityProfileCatalog"/> exactly as a tenant's or a client's are, and they then bind every tenant and
/// client below it. Its descriptor defaults, computed supported values and default-settings-provider values are a
/// baseline beneath its configuration, so a selected profile's default replaces them but never a configured value.
/// </para>
/// </remarks>
// See ADR-1148 (security profiles accumulate down the cascade).
internal class RootSettingsCollectionDataSource : IDisposableCollectionDataSource<Setting>
{
    private IConfigurationSection? ConfigurationSection { get; }
    private IAlgorithmCollectionProvider AlgorithmCollectionProvider { get; }
    private ISettingDescriptorCollectionProvider SettingDescriptorCollectionProvider { get; }
    private ISettingCollectionFactory SettingCollectionFactory { get; }
    private IEnumerable<IDefaultSettingsProvider> DefaultSettingsProviders { get; }
    private ISettingConfigurationReader SettingConfigurationReader { get; }
    private ISecurityProfileCatalog SecurityProfileCatalog { get; }
    private ILogger<RootSettingsCollectionDataSource> Logger { get; }

    /// <summary>
    /// Gets the source that loads the settings on the first read and again whenever the algorithms, the setting
    /// descriptors or the configured settings change.
    /// </summary>
    private IDisposableCollectionDataSource<Setting> Source { get; }

    /// <inheritdoc />
    public IEnumerable<Setting> Collection => Source.Collection;

    /// <summary>
    /// Initializes a new instance of the <see cref="RootSettingsCollectionDataSource"/> class.
    /// </summary>
    public RootSettingsCollectionDataSource(
        IOptions<OpenIdOptions> optionsAccessor,
        IAlgorithmCollectionProvider algorithmCollectionProvider,
        ISettingDescriptorCollectionProvider settingDescriptorCollectionProvider,
        ISettingCollectionFactory settingCollectionFactory,
        IEnumerable<IDefaultSettingsProvider> defaultSettingsProviders,
        ISettingConfigurationReader settingConfigurationReader,
        ISecurityProfileCatalog securityProfileCatalog,
        ICollectionDataSourceFactory collectionDataSourceFactory,
        ILogger<RootSettingsCollectionDataSource> logger
    )
    {
        ConfigurationSection = optionsAccessor.Value.Platform.Settings;
        AlgorithmCollectionProvider = algorithmCollectionProvider;
        SettingDescriptorCollectionProvider = settingDescriptorCollectionProvider;
        SettingCollectionFactory = settingCollectionFactory;
        DefaultSettingsProviders = defaultSettingsProviders;
        SettingConfigurationReader = settingConfigurationReader;
        SecurityProfileCatalog = securityProfileCatalog;
        Logger = logger;

        Source = collectionDataSourceFactory.CreateChangeToken(
            CreateSourceChangeToken,
            LoadCollection,
            HandleReloadFailure
        );

        // The first read loads the settings, so the platform holds them from the moment it is created.
        _ = Source.Collection;
    }

    /// <inheritdoc />
    public IChangeToken GetChangeToken() => Source.GetChangeToken();

    /// <inheritdoc />
    public void Dispose()
    {
        Source.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await Source.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Creates the token that signals when the algorithms, the setting descriptors or the configured settings change.
    /// </summary>
    /// <returns>The token, which the source asks for again after each signal.</returns>
    private IChangeToken CreateSourceChangeToken()
    {
        var algorithmToken = AlgorithmCollectionProvider.GetChangeToken();
        var descriptorToken = SettingDescriptorCollectionProvider.GetChangeToken();
        IChangeToken[] tokens = ConfigurationSection is { } configurationSection
            ? [algorithmToken, descriptorToken, configurationSection.GetReloadToken()]
            : [algorithmToken, descriptorToken];
        return new CompositeChangeToken(tokens);
    }

    /// <summary>
    /// Logs a reload that cannot be honored. The source keeps the last valid settings in force rather than loading part
    /// of them, and the error log is the signal.
    /// </summary>
    /// <param name="exception">The failure of the reload.</param>
    // See ADR-1139.
    private void HandleReloadFailure(Exception exception) =>
        Logger.PlatformSettingsReloadRejected(
            ConfigurationSection?.Path ?? string.Empty,
            exception.Message
        );

    /// <summary>
    /// Loads the platform's settings: the descriptor defaults, the computed supported values and the default-settings
    /// providers as the baseline, the configured settings over it, and the security profiles they select.
    /// </summary>
    /// <returns>The platform's settings.</returns>
    /// <exception cref="InvalidOperationException">The configured settings cannot be honored.</exception>
    private IEnumerable<Setting> LoadCollection()
    {
        ThrowIfConfigurationCannotBeLoaded();

        // The descriptor defaults, the computed supported values and the default-settings providers are the baseline
        // beneath the platform's configuration, so a selected security profile's default replaces them but never a
        // configured value (ADR-1148).
        var baselineSettings = SettingCollectionFactory.Create();
        LoadDefaults(baselineSettings);
        LoadSupportedAlgorithms(baselineSettings);
        LoadDefaultSettingsProviders(baselineSettings);

        var configuredSettings = SettingCollectionFactory.Create();
        LoadFromConfiguration(configuredSettings);
        AddEnabledGrantTypes(baselineSettings, configuredSettings);

        return SecurityProfileCatalog.Expand(
            configuredSettings,
            OpenIdSettingScopes.Platform,
            baselineSettings
        );
    }

    // grant_types_enabled adds its grants to the baseline grant_types_supported, so the host names only the grants it
    // adds. A configured grant_types_supported replaces the baseline and so stays the whole list (ADR-1044).
    private static void AddEnabledGrantTypes(
        ISettingCollection baselineSettings,
        ISettingCollection configuredSettings
    )
    {
        if (!configuredSettings.TryGetValue(OpenIdSettingKeys.GrantTypesEnabled, out var enabled))
            return;

        baselineSettings.TryGetValue(OpenIdSettingKeys.GrantTypesSupported, out var baseline);

        var supportedGrantTypes = SettingMerge.Union(baseline ?? [], enabled);
        baselineSettings.Set(OpenIdSettingKeys.GrantTypesSupported, supportedGrantTypes);
    }

    private void LoadDefaultSettingsProviders(ISettingCollection settings)
    {
        foreach (var provider in DefaultSettingsProviders)
        {
            provider.Configure(settings);
        }
    }

    private void LoadDefaults(ISettingCollection settings)
    {
        foreach (var descriptor in SettingDescriptorCollectionProvider.Collection)
        {
            if (descriptor.HasDefault)
            {
                var defaultSetting = descriptor.CreateDefault();
                settings.Set(defaultSetting);
            }
        }
    }

    private void LoadSupportedAlgorithms(ISettingCollection settings)
    {
        var signingAlgValuesSupported = new List<string>();
        var asymmetricSigningAlgValuesSupported = new List<string>();
        var encryptionAlgValuesSupported = new List<string>();
        var asymmetricEncryptionAlgValuesSupported = new List<string>();
        var encryptionEncValuesSupported = new List<string>();

        // Compression algorithms are never offered: the server compresses nothing it encrypts and accepts no compressed
        // JWT (RFC 8725 §3.6), so no setting names one.
        foreach (var algorithm in AlgorithmCollectionProvider.Collection)
        {
            if (!SettingAlgorithms.IsSelectable(algorithm))
                continue;

            switch (algorithm.Type)
            {
                case AlgorithmType.DigitalSignature:
                    signingAlgValuesSupported.Add(algorithm.Name);
                    // Secure-by-default: tokens that cross a trust boundary (id_token, userinfo, access_token)
                    // advertise only asymmetric signing algorithms — never symmetric HS* (RFC 9700 posture).
                    if (SettingAlgorithms.IsAsymmetricSignature(algorithm))
                    {
                        asymmetricSigningAlgValuesSupported.Add(algorithm.Name);
                    }
                    break;

                case AlgorithmType.KeyManagement:
                    encryptionAlgValuesSupported.Add(algorithm.Name);
                    // A response addressed to a client is encrypted to the client's public key, and a request object
                    // addressed to the server to the server's, so only asymmetric key management applies to them.
                    if (SettingAlgorithms.IsAsymmetricKeyManagement(algorithm))
                    {
                        asymmetricEncryptionAlgValuesSupported.Add(algorithm.Name);
                    }
                    break;

                case AlgorithmType.AuthenticatedEncryption:
                    encryptionEncValuesSupported.Add(algorithm.Name);
                    break;
            }
        }

        // Cross-trust-boundary token signing advertises asymmetric algorithms only (no HS*); configuration may narrow
        // these lists but never name a symmetric algorithm, because the settings' domain excludes them (ADR-1140).
        settings.Set(
            OpenIdSettingKeys.IdTokenSigningAlgValuesSupported,
            asymmetricSigningAlgValuesSupported
        );
        settings.Set(
            OpenIdSettingKeys.UserInfoSigningAlgValuesSupported,
            asymmetricSigningAlgValuesSupported
        );
        // A JWT introspection response is addressed to a resource server across a trust boundary (RFC 9701), and a JWT-secured
        // authorization response to a client (JARM).
        settings.Set(
            OpenIdSettingKeys.IntrospectionSigningAlgValuesSupported,
            asymmetricSigningAlgValuesSupported
        );
        settings.Set(
            OpenIdSettingKeys.AuthorizationSigningAlgValuesSupported,
            asymmetricSigningAlgValuesSupported
        );
        settings.Set(
            OpenIdSettingKeys.AccessTokenSigningAlgValuesSupported,
            asymmetricSigningAlgValuesSupported
        );
        // DPoP proofs must be signed with an asymmetric algorithm (RFC 9449); never symmetric HS*.
        settings.Set(
            OpenIdSettingKeys.DPoPSigningAlgValuesSupported,
            asymmetricSigningAlgValuesSupported
        );
        // A signed CIBA authentication request must use an asymmetric signature (CIBA Core §7.1.1).
        settings.Set(
            OpenIdSettingKeys.BackchannelAuthenticationRequestSigningAlgValuesSupported,
            asymmetricSigningAlgValuesSupported
        );
        // A request object may legitimately be signed with the client secret (OpenID Connect Core §10.1), so it keeps
        // the full set.
        settings.Set(
            OpenIdSettingKeys.RequestObjectSigningAlgValuesSupported,
            signingAlgValuesSupported
        );

        // ID tokens, UserInfo responses, JWT introspection responses, and JWT-secured authorization responses are encrypted to the client's public key, and
        // request objects to the server's, so they advertise asymmetric key management only (ADR-1155). An access token
        // may be encrypted to a resource server that holds a shared key, so it keeps the full set.
        settings.Set(
            OpenIdSettingKeys.IdTokenEncryptionAlgValuesSupported,
            asymmetricEncryptionAlgValuesSupported
        );
        settings.Set(
            OpenIdSettingKeys.UserInfoEncryptionAlgValuesSupported,
            asymmetricEncryptionAlgValuesSupported
        );
        settings.Set(
            OpenIdSettingKeys.IntrospectionEncryptionAlgValuesSupported,
            asymmetricEncryptionAlgValuesSupported
        );
        settings.Set(
            OpenIdSettingKeys.AuthorizationEncryptionAlgValuesSupported,
            asymmetricEncryptionAlgValuesSupported
        );
        settings.Set(
            OpenIdSettingKeys.AccessTokenEncryptionAlgValuesSupported,
            encryptionAlgValuesSupported
        );
        settings.Set(
            OpenIdSettingKeys.RequestObjectEncryptionAlgValuesSupported,
            asymmetricEncryptionAlgValuesSupported
        );

        settings.Set(
            OpenIdSettingKeys.IdTokenEncryptionEncValuesSupported,
            encryptionEncValuesSupported
        );
        settings.Set(
            OpenIdSettingKeys.UserInfoEncryptionEncValuesSupported,
            encryptionEncValuesSupported
        );
        settings.Set(
            OpenIdSettingKeys.IntrospectionEncryptionEncValuesSupported,
            encryptionEncValuesSupported
        );
        settings.Set(
            OpenIdSettingKeys.AuthorizationEncryptionEncValuesSupported,
            encryptionEncValuesSupported
        );
        settings.Set(
            OpenIdSettingKeys.AccessTokenEncryptionEncValuesSupported,
            encryptionEncValuesSupported
        );
        settings.Set(
            OpenIdSettingKeys.RequestObjectEncryptionEncValuesSupported,
            encryptionEncValuesSupported
        );

        settings.Set(
            OpenIdSettingKeys.TokenEndpointAuthSigningAlgValuesSupported,
            signingAlgValuesSupported
        );
    }

    /// <summary>
    /// Validates the configured settings against the platform scope, so a load that cannot honor them fails before it
    /// reads any of them and the source keeps the settings it holds.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The configured settings cannot be honored; the message joins the reader's errors.
    /// </exception>
    private void ThrowIfConfigurationCannotBeLoaded()
    {
        if (ConfigurationSection is not { } configurationSection)
            return;

        var errors = SettingConfigurationReader.Validate(
            configurationSection,
            OpenIdSettingScopes.Platform
        );
        if (errors.Count == 0)
            return;

        var details = string.Join(" ", errors);
        throw new InvalidOperationException(details);
    }

    private void LoadFromConfiguration(ISettingCollection settings)
    {
        if (ConfigurationSection is null)
            return;

        foreach (
            var setting in SettingConfigurationReader.Read(
                ConfigurationSection,
                OpenIdSettingScopes.Platform
            )
        )
        {
            settings.Set(setting);
        }
    }
}
