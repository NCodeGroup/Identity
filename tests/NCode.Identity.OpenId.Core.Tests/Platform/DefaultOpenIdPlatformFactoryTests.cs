// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.ExceptionServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using NCode.Identity.OpenId.Environments;
using NCode.Identity.OpenId.Logging;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Platform;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Settings;
using NCode.Jose.Json;
using NCode.LiveCollections;
using NCode.LiveCollections.PeriodicPolling;
using NCode.PropertyBag;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Platform;

public class DefaultOpenIdPlatformFactoryTests : BaseTests
{
    private static TimeSpan Interval { get; } = TimeSpan.FromMinutes(7.0);

    #region Constructor Tests

    [Fact]
    public void Constructor_DoesNotReadTheOptions()
    {
        var mockOptionsAccessor = CreateStrictMock<IOptions<OpenIdOptions>>();

        var factory = new DefaultOpenIdPlatformFactory(
            mockOptionsAccessor.Object,
            CreateStrictMock<IServiceProvider>().Object,
            CreateStrictMock<IStoreManagerFactory>().Object,
            CreateStrictMock<ICollectionDataSourceFactory>().Object,
            CreateStrictMock<IReadOnlySettingCollectionProviderFactory>().Object,
            CreateStrictMock<ISecurityProfileCatalog>().Object,
            CreateLooseMock<ILogger<DefaultOpenIdPlatformFactory>>().Object
        );

        Assert.NotNull(factory);
    }

    #endregion

    #region CreateAsync Tests

    [Fact]
    public async Task CreateAsync_WhenTheMergedProviderCannotBeCreated_DisposesBothSettingsDataSources()
    {
        var mockEnvironment = CreateStrictMock<OpenIdEnvironment>();
        mockEnvironment.Setup(x => x.PropertyBag).Returns(new PropertyBagDictionary()).Verifiable();

        var mockRootDataSource = CreateStrictMock<IDisposableCollectionDataSource<Setting>>();
        mockRootDataSource
            .Setup(x => x.DisposeAsync())
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var mockPlatformDataSource = CreateStrictMock<IRefreshableCollectionDataSource<Setting>>();
        mockPlatformDataSource
            .Setup(x => x.DisposeAsync())
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var mockProviderFactory = CreateStrictMock<IReadOnlySettingCollectionProviderFactory>();
        mockProviderFactory
            .Setup(x => x.Create(It.IsAny<IEnumerable<ICollectionDataSource<Setting>>>(), true))
            .Throws(new InvalidOperationException("merge"))
            .Verifiable();

        var factory = new TestablePlatformFactory(
            this,
            mockProviderFactory.Object,
            mockRootDataSource.Object,
            mockPlatformDataSource.Object
        );

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            factory.CreateAsync(mockEnvironment.Object, CancellationToken.None).AsTask()
        );
    }

    private async ValueTask<(
        PropertyBagKey<string> MarkerKey,
        ConcurrentPropertyBagDictionary EnvBag,
        TestablePlatformFactory Factory,
        OpenIdPlatform Created,
        OpenIdPlatform Result,
        Mock<IRefreshableCollectionDataSource<Setting>> DataSource
    )> CreatePlatformAsync(CancellationToken cancellationToken)
    {
        var markerKey = new PropertyBagKey<string>("Marker");
        var envBag = new ConcurrentPropertyBagDictionary();
        envBag.SetValue(markerKey, "environment");

        var mockEnvironment = CreateStrictMock<OpenIdEnvironment>();
        mockEnvironment.Setup(x => x.PropertyBag).Returns(envBag).Verifiable();

        var mockRootDataSource = CreateStrictMock<IDisposableCollectionDataSource<Setting>>();

        var platformSettingsDataSource = CreateStrictMock<
            IRefreshableCollectionDataSource<Setting>
        >();
        platformSettingsDataSource
            .Setup(x => x.DisposeAsync())
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var mockProviderFactory = CreateStrictMock<IReadOnlySettingCollectionProviderFactory>();
        mockProviderFactory
            .Setup(x =>
                x.Create(It.IsAny<IEnumerable<ICollectionDataSource<Setting>>>(), It.IsAny<bool>())
            )
            .Returns(CreateStrictMock<IReadOnlySettingCollectionProvider>().Object)
            .Verifiable();

        var createdPlatform = CreateStrictMock<OpenIdPlatform>().Object;
        var factory = new TestablePlatformFactory(
            this,
            mockProviderFactory.Object,
            mockRootDataSource.Object,
            platformSettingsDataSource.Object,
            createdPlatform
        );

        var result = await factory.CreateAsync(mockEnvironment.Object, cancellationToken);

        return (markerKey, envBag, factory, createdPlatform, result, platformSettingsDataSource);
    }

    [Fact]
    public async Task CreateAsync_WhenCreated_RunsItsCallsOnAChildOfTheEnvironmentsBag()
    {
        var (_, envBag, factory, createdPlatform, result, platformSettingsDataSource) =
            await CreatePlatformAsync(CancellationToken.None);

        Assert.Same(createdPlatform, result);
        Assert.Equal(3, factory.OperationPropertyBags.Count);
        Assert.All(
            factory.OperationPropertyBags,
            bag => Assert.Same(envBag, Assert.IsType<LayeredPropertyBag>(bag).Parent)
        );

        await platformSettingsDataSource.Object.DisposeAsync();
    }

    [Fact]
    public async Task CreateAsync_WhenCreated_GivesThePlatformACloneOfTheEnvironmentsBag()
    {
        var (markerKey, envBag, factory, _, _, platformSettingsDataSource) =
            await CreatePlatformAsync(CancellationToken.None);

        var platformBag = Assert.IsType<ConcurrentPropertyBagDictionary>(
            factory.PlatformPropertyBag
        );
        Assert.NotSame(envBag, platformBag);
        Assert.Equal("environment", platformBag.GetValue(markerKey));

        await platformSettingsDataSource.Object.DisposeAsync();
    }

    #endregion

    #region CreatePlatformSettingsDataSourceAsync Tests

    private sealed class PollingCapture
    {
        public object? State { get; set; }
        public TimeSpan Interval { get; set; }
        public Delegate? Refresh { get; set; }
        public HandleExceptionCallback? HandleException { get; set; }
    }

    private (
        DefaultOpenIdPlatformFactory Factory,
        Mock<ISecurityProfileCatalog> Catalog,
        Mock<IStoreManagerFactory> StoreManagerFactory,
        Mock<ILogger<DefaultOpenIdPlatformFactory>> Logger,
        Mock<IRefreshableCollectionDataSource<Setting>> DataSource,
        PollingCapture Capture
    ) CreatePollingFactory()
    {
        var capture = new PollingCapture();
        var dataSource = CreateStrictMock<IRefreshableCollectionDataSource<Setting>>();
        var dataSourceFactory = CreateStrictMock<ICollectionDataSourceFactory>();
        dataSourceFactory
            .Setup(x =>
                x.CreatePeriodicPolling<Setting, It.IsAnyType>(
                    It.IsAny<It.IsAnyType>(),
                    It.IsAny<IReadOnlyCollection<Setting>>(),
                    It.IsAny<TimeSpan>(),
                    It.IsAny<RefreshCollectionCallback<Setting, It.IsAnyType>>(),
                    It.IsAny<HandleExceptionCallback?>()
                )
            )
            .Callback(
                new InvocationAction(invocation =>
                {
                    capture.State = invocation.Arguments[0];
                    capture.Interval = Assert.IsType<TimeSpan>(invocation.Arguments[2]);
                    capture.Refresh = Assert.IsAssignableFrom<Delegate>(invocation.Arguments[3]);
                    capture.HandleException = invocation.Arguments[4] as HandleExceptionCallback;
                })
            )
            .Returns(dataSource.Object)
            .Verifiable();

        var catalog = CreateStrictMock<ISecurityProfileCatalog>();
        var storeManagerFactory = CreateStrictMock<IStoreManagerFactory>();
        var logger = CreateLooseMock<ILogger<DefaultOpenIdPlatformFactory>>();
        var factory = new DefaultOpenIdPlatformFactory(
            Options.Create(
                new OpenIdOptions { Platform = { SettingsPeriodicRefreshInterval = Interval } }
            ),
            CreateStrictMock<IServiceProvider>().Object,
            storeManagerFactory.Object,
            dataSourceFactory.Object,
            CreateStrictMock<IReadOnlySettingCollectionProviderFactory>().Object,
            catalog.Object,
            logger.Object
        );
        return (factory, catalog, storeManagerFactory, logger, dataSource, capture);
    }

    private Mock<OpenIdEnvironment> CreateEnvironment()
    {
        var mockEnvironment = CreateStrictMock<OpenIdEnvironment>();
        mockEnvironment
            .Setup(x => x.JsonSerializerOptions)
            .Returns(new JsonSerializerOptions())
            .Verifiable();
        return mockEnvironment;
    }

    private static async ValueTask<RefreshCollectionResult<Setting>> InvokeRefreshAsync(
        PollingCapture capture,
        CancellationToken cancellationToken
    )
    {
        var refresh = Assert.IsAssignableFrom<Delegate>(capture.Refresh);
        var pending = refresh.DynamicInvoke(capture.State, new List<Setting>(), cancellationToken);
        return await Assert.IsType<ValueTask<RefreshCollectionResult<Setting>>>(pending);
    }

    [Fact]
    public async Task CreatePlatformSettingsDataSourceAsync_WhenCalled_PollsTheExpandedSettingsAtTheConfiguredInterval()
    {
        var (factory, catalog, _, _, dataSource, capture) = CreatePollingFactory();
        var platform = CreatePlatform();
        IReadOnlyCollection<Setting> expanded = [];
        catalog
            .Setup(x =>
                x.Expand(
                    It.Is<JsonElement>(v => JsonElement.DeepEquals(v, platform.Settings.Value)),
                    OpenIdSettingScopes.Platform,
                    It.IsAny<JsonSerializerOptions>()
                )
            )
            .Returns(expanded)
            .Verifiable();
        var mockEnvironment = CreateEnvironment();

        var result = await factory.CreatePlatformSettingsDataSourceAsync(
            mockEnvironment.Object,
            platform,
            new PropertyBagDictionary(),
            CancellationToken.None
        );

        Assert.Same(dataSource.Object, result);
        Assert.Equal(Interval, capture.Interval);
        Assert.NotNull(capture.HandleException);
    }

    [Fact]
    public async Task Refresh_WhenTheSettingsAreUnchanged_ReturnsUnchanged()
    {
        var (factory, catalog, storeManagerFactory, _, _, capture) = CreatePollingFactory();
        var platform = CreatePlatform();
        catalog
            .Setup(x =>
                x.Expand(
                    It.IsAny<JsonElement>(),
                    OpenIdSettingScopes.Platform,
                    It.IsAny<JsonSerializerOptions>()
                )
            )
            .Returns([])
            .Verifiable();
        var (storeManager, store) = CreateStoreManager();
        store
            .Setup(x => x.GetSettingsOrDefaultAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(platform.Settings)
            .Verifiable();
        SetupStoreManagers(storeManagerFactory, storeManager);
        await factory.CreatePlatformSettingsDataSourceAsync(
            CreateEnvironment().Object,
            platform,
            new PropertyBagDictionary(),
            CancellationToken.None
        );

        var result = await InvokeRefreshAsync(capture, CancellationToken.None);

        Assert.True(result.IsUnchanged);
    }

    [Fact]
    public async Task Refresh_WhenThePlatformHasNoSettingsRow_ReturnsUnchanged()
    {
        var (factory, catalog, storeManagerFactory, _, _, capture) = CreatePollingFactory();
        var platform = CreatePlatform();
        catalog
            .Setup(x =>
                x.Expand(
                    It.IsAny<JsonElement>(),
                    OpenIdSettingScopes.Platform,
                    It.IsAny<JsonSerializerOptions>()
                )
            )
            .Returns([])
            .Verifiable();
        var (storeManager, store) = CreateStoreManager();
        store
            .Setup(x => x.GetSettingsOrDefaultAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((PersistedPlatformSettings?)null)
            .Verifiable();
        SetupStoreManagers(storeManagerFactory, storeManager);
        await factory.CreatePlatformSettingsDataSourceAsync(
            CreateEnvironment().Object,
            platform,
            new PropertyBagDictionary(),
            CancellationToken.None
        );

        var result = await InvokeRefreshAsync(capture, CancellationToken.None);

        Assert.True(result.IsUnchanged);
    }

    [Fact]
    public async Task Refresh_WhenTheSettingsChanged_ReturnsTheExpandedSettingsAndKeepsTheNewRow()
    {
        var (factory, catalog, storeManagerFactory, _, _, capture) = CreatePollingFactory();
        var platform = CreatePlatform();
        var changed = new PersistedPlatformSettings
        {
            ConcurrencyToken = "newer-token",
            Value = JsonElements.EmptyObject,
        };
        IReadOnlyCollection<Setting> initial = [];
        IReadOnlyCollection<Setting> expanded = [];
        catalog
            .SetupSequence(x =>
                x.Expand(
                    It.IsAny<JsonElement>(),
                    OpenIdSettingScopes.Platform,
                    It.IsAny<JsonSerializerOptions>()
                )
            )
            .Returns(initial)
            .Returns(expanded);
        var (storeManager, store) = CreateStoreManager();
        store
            .Setup(x => x.GetSettingsOrDefaultAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(changed)
            .Verifiable();
        SetupStoreManagers(storeManagerFactory, storeManager);
        await factory.CreatePlatformSettingsDataSourceAsync(
            CreateEnvironment().Object,
            platform,
            new PropertyBagDictionary(),
            CancellationToken.None
        );

        var result = await InvokeRefreshAsync(capture, CancellationToken.None);

        Assert.True(result.IsChanged);
        Assert.Same(expanded, result.NewCollection);
        Assert.Same(changed, platform.Settings);
    }

    [Fact]
    public async Task HandleException_WhenARefreshOnTheTimerFails_LogsAndLetsPollingGoOn()
    {
        var (factory, catalog, _, logger, _, capture) = CreatePollingFactory();
        catalog
            .Setup(x =>
                x.Expand(
                    It.IsAny<JsonElement>(),
                    OpenIdSettingScopes.Platform,
                    It.IsAny<JsonSerializerOptions>()
                )
            )
            .Returns([])
            .Verifiable();
        logger.Setup(x => x.IsEnabled(LogLevel.Warning)).Returns(true);
        await factory.CreatePlatformSettingsDataSourceAsync(
            CreateEnvironment().Object,
            CreatePlatform(),
            new PropertyBagDictionary(),
            CancellationToken.None
        );
        var failure = new InvalidOperationException("store down");

        var handler = Assert.IsType<HandleExceptionCallback>(capture.HandleException);
        await handler(ExceptionDispatchInfo.Capture(failure), CancellationToken.None);

        logger.Verify(
            x =>
                x.Log(
                    LogLevel.Warning,
                    It.Is<EventId>(id => id.Id == EventIds.PlatformSettingsRefreshFailed),
                    It.IsAny<It.IsAnyType>(),
                    failure,
                    It.IsAny<Func<It.IsAnyType, Exception?, string>>()
                ),
            Times.Once
        );
    }

    #endregion
    #region GetPersistedPlatformAsync Tests

    private (
        DefaultOpenIdPlatformFactory Factory,
        Mock<IStoreManagerFactory> MockFactory
    ) CreateStoreFactory()
    {
        var mockStoreManagerFactory = CreateStrictMock<IStoreManagerFactory>();
        var factory = new DefaultOpenIdPlatformFactory(
            Options.Create(new OpenIdOptions()),
            CreateStrictMock<IServiceProvider>().Object,
            mockStoreManagerFactory.Object,
            CreateStrictMock<ICollectionDataSourceFactory>().Object,
            CreateStrictMock<IReadOnlySettingCollectionProviderFactory>().Object,
            CreateStrictMock<ISecurityProfileCatalog>().Object,
            CreateLooseMock<ILogger<DefaultOpenIdPlatformFactory>>().Object
        );
        return (factory, mockStoreManagerFactory);
    }

    private (Mock<IStoreManager> StoreManager, Mock<IPlatformStore> Store) CreateStoreManager()
    {
        var mockStoreManager = CreateStrictMock<IStoreManager>();
        var mockStore = CreateStrictMock<IPlatformStore>();
        mockStoreManager
            .Setup(x => x.GetStore<IPlatformStore>())
            .Returns(mockStore.Object)
            .Verifiable();
        mockStoreManager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask).Verifiable();
        return (mockStoreManager, mockStore);
    }

    private static PersistedPlatform CreatePlatform() =>
        new()
        {
            ConcurrencyToken = "token",
            Settings = new PersistedPlatformSettings
            {
                ConcurrencyToken = "settings-token",
                Value = JsonElements.EmptyObject,
            },
        };

    private static void SetupStoreManagers(
        Mock<IStoreManagerFactory> mockStoreManagerFactory,
        params Mock<IStoreManager>[] storeManagers
    )
    {
        var calls = 0;
        mockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => storeManagers[calls++].Object)
            .Verifiable(Times.Exactly(storeManagers.Length));
    }

    [Fact]
    public async Task GetPersistedPlatformAsync_WhenARowExists_ReturnsItWithoutWriting()
    {
        var (factory, mockFactory) = CreateStoreFactory();
        var (mockStoreManager, mockStore) = CreateStoreManager();
        var existing = CreatePlatform();
        mockStore
            .Setup(x => x.GetOrDefaultAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing)
            .Verifiable();
        SetupStoreManagers(mockFactory, mockStoreManager);

        var result = await factory.GetPersistedPlatformAsync(
            new PropertyBagDictionary(),
            CancellationToken.None
        );

        Assert.Same(existing, result);
    }

    [Fact]
    public async Task GetPersistedPlatformAsync_WhenNoRowExists_AddsAndSaves()
    {
        var (factory, mockFactory) = CreateStoreFactory();
        var (mockStoreManager, mockStore) = CreateStoreManager();
        PersistedPlatform? added = null;
        mockStore
            .Setup(x => x.GetOrDefaultAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((PersistedPlatform?)null)
            .Verifiable();
        mockStore
            .Setup(x => x.AddAsync(It.IsAny<PersistedPlatform>(), It.IsAny<CancellationToken>()))
            .Callback((PersistedPlatform item, CancellationToken _) => added = item)
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        mockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        SetupStoreManagers(mockFactory, mockStoreManager);

        var result = await factory.GetPersistedPlatformAsync(
            new PropertyBagDictionary(),
            CancellationToken.None
        );

        Assert.NotNull(added);
        Assert.Same(added, result);
    }

    [Fact]
    public async Task GetPersistedPlatformAsync_WhenSaveFailsAndAnotherReplicaInserted_ReturnsTheirRow()
    {
        var (factory, mockFactory) = CreateStoreFactory();
        var (firstManager, firstStore) = CreateStoreManager();
        var (secondManager, secondStore) = CreateStoreManager();
        var theirs = CreatePlatform();
        firstStore
            .Setup(x => x.GetOrDefaultAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((PersistedPlatform?)null)
            .Verifiable();
        firstStore
            .Setup(x => x.AddAsync(It.IsAny<PersistedPlatform>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        firstManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(() => ValueTask.FromException(new InvalidOperationException("duplicate key")))
            .Verifiable();
        secondStore
            .Setup(x => x.GetOrDefaultAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(theirs)
            .Verifiable();
        SetupStoreManagers(mockFactory, firstManager, secondManager);

        var result = await factory.GetPersistedPlatformAsync(
            new PropertyBagDictionary(),
            CancellationToken.None
        );

        Assert.Same(theirs, result);
    }

    [Fact]
    public async Task GetPersistedPlatformAsync_WhenSaveFailsAndNoRowExists_Rethrows()
    {
        var (factory, mockFactory) = CreateStoreFactory();
        var (firstManager, firstStore) = CreateStoreManager();
        var (secondManager, secondStore) = CreateStoreManager();
        var failure = new InvalidOperationException("disk full");
        firstStore
            .Setup(x => x.GetOrDefaultAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((PersistedPlatform?)null)
            .Verifiable();
        firstStore
            .Setup(x => x.AddAsync(It.IsAny<PersistedPlatform>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        firstManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(() => ValueTask.FromException(failure))
            .Verifiable();
        secondStore
            .Setup(x => x.GetOrDefaultAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((PersistedPlatform?)null)
            .Verifiable();
        SetupStoreManagers(mockFactory, firstManager, secondManager);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await factory.GetPersistedPlatformAsync(
                new PropertyBagDictionary(),
                CancellationToken.None
            )
        );

        Assert.Same(failure, thrown);
    }

    [Fact]
    public async Task GetPersistedPlatformAsync_WhenSaveIsCancelled_Rethrows()
    {
        var (factory, mockFactory) = CreateStoreFactory();
        var (mockStoreManager, mockStore) = CreateStoreManager();
        mockStore
            .Setup(x => x.GetOrDefaultAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((PersistedPlatform?)null)
            .Verifiable();
        mockStore
            .Setup(x => x.AddAsync(It.IsAny<PersistedPlatform>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        mockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(() => ValueTask.FromException(new OperationCanceledException()))
            .Verifiable();
        SetupStoreManagers(mockFactory, mockStoreManager);

        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await factory.GetPersistedPlatformAsync(
                new PropertyBagDictionary(),
                CancellationToken.None
            )
        );
    }

    #endregion

    #region CreateEmptyPersistedPlatform Tests

    [Fact]
    public void CreateEmptyPersistedPlatform_WhenCalled_HasEmptyObjectSettings()
    {
        var (factory, _) = CreateStoreFactory();

        var platform = factory.CreateEmptyPersistedPlatform();

        Assert.True(JsonElement.DeepEquals(JsonElements.EmptyObject, platform.Settings.Value));
    }

    #endregion

    private sealed class TestablePlatformFactory(
        DefaultOpenIdPlatformFactoryTests tests,
        IReadOnlySettingCollectionProviderFactory settingCollectionProviderFactory,
        IDisposableCollectionDataSource<Setting> rootSettingsDataSource,
        IRefreshableCollectionDataSource<Setting> platformSettingsDataSource,
        OpenIdPlatform? createdPlatform = null
    )
        : DefaultOpenIdPlatformFactory(
            Options.Create(new OpenIdOptions()),
            tests.CreateStrictMock<IServiceProvider>().Object,
            tests.CreateStrictMock<IStoreManagerFactory>().Object,
            tests.CreateStrictMock<ICollectionDataSourceFactory>().Object,
            settingCollectionProviderFactory,
            tests.CreateStrictMock<ISecurityProfileCatalog>().Object,
            tests.CreateLooseMock<ILogger<DefaultOpenIdPlatformFactory>>().Object
        )
    {
        public List<IPropertyBag> OperationPropertyBags { get; } = [];

        public IPropertyBag? PlatformPropertyBag { get; private set; }

        protected internal override OpenIdPlatform Create(
            IReadOnlySettingCollectionProvider configuredSettingsProvider,
            IReadOnlySettingCollectionProvider settingsProvider,
            Func<CancellationToken, ValueTask> refreshSettingsAsync,
            IPropertyBag propertyBag
        )
        {
            PlatformPropertyBag = propertyBag;
            return createdPlatform ?? throw new InvalidOperationException();
        }

        protected internal override ValueTask<PersistedPlatform> GetPersistedPlatformAsync(
            IPropertyBag propertyBag,
            CancellationToken cancellationToken
        )
        {
            OperationPropertyBags.Add(propertyBag);
            return ValueTask.FromResult(CreateEmptyPersistedPlatform());
        }

        protected internal override ValueTask<
            IDisposableCollectionDataSource<Setting>
        > CreateRootSettingsDataSourceAsync(
            IPropertyBag propertyBag,
            CancellationToken cancellationToken
        )
        {
            OperationPropertyBags.Add(propertyBag);
            return ValueTask.FromResult(rootSettingsDataSource);
        }

        protected internal override ValueTask<
            IRefreshableCollectionDataSource<Setting>
        > CreatePlatformSettingsDataSourceAsync(
            OpenIdEnvironment openIdEnvironment,
            PersistedPlatform persistedPlatform,
            IPropertyBag propertyBag,
            CancellationToken cancellationToken
        )
        {
            OperationPropertyBags.Add(propertyBag);
            return ValueTask.FromResult(platformSettingsDataSource);
        }
    }
}
