// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.Management.Endpoints.Connections;

public sealed class ConnectionDependentSourcesTests : IDisposable
{
    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);
    private Mock<IStoreManager> MockStoreManager { get; }
    private Mock<IConnectionDependentSource> MockFirstSource { get; }
    private Mock<IConnectionDependentSource> MockSecondSource { get; }
    private PersistedConnection Connection { get; } = new PersistedConnectionBuilder().Build();

    public ConnectionDependentSourcesTests()
    {
        MockStoreManager = MockRepository.Create<IStoreManager>();
        MockFirstSource = MockRepository.Create<IConnectionDependentSource>();
        MockSecondSource = MockRepository.Create<IConnectionDependentSource>();
    }

    public void Dispose() => MockRepository.Verify();

    private void SetupSource(Mock<IConnectionDependentSource> mockSource, bool hasDependents) =>
        mockSource
            .Setup(x =>
                x.HasDependentsAsync(MockStoreManager.Object, Connection, CancellationToken.None)
            )
            .ReturnsAsync(hasDependents)
            .Verifiable();

    #region HasDependentsAsync Tests

    [Fact]
    public async Task HasDependentsAsync_WhenNoSourceReportsDependents_ReturnsFalse()
    {
        SetupSource(MockFirstSource, false);
        SetupSource(MockSecondSource, false);
        var sources = new ConnectionDependentSources([
            MockFirstSource.Object,
            MockSecondSource.Object,
        ]);

        var result = await sources.HasDependentsAsync(
            MockStoreManager.Object,
            Connection,
            CancellationToken.None
        );

        Assert.False(result);
    }

    [Fact]
    public async Task HasDependentsAsync_WhenASourceReportsDependents_ReturnsTrueWithoutAskingTheRest()
    {
        SetupSource(MockFirstSource, true);
        var sources = new ConnectionDependentSources([
            MockFirstSource.Object,
            MockSecondSource.Object,
        ]);

        var result = await sources.HasDependentsAsync(
            MockStoreManager.Object,
            Connection,
            CancellationToken.None
        );

        Assert.True(result);
    }

    [Fact]
    public async Task HasDependentsAsync_WhenThereAreNoSources_ReturnsFalse()
    {
        var sources = new ConnectionDependentSources([]);

        var result = await sources.HasDependentsAsync(
            MockStoreManager.Object,
            Connection,
            CancellationToken.None
        );

        Assert.False(result);
    }

    #endregion
}
