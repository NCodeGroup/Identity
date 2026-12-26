// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.LocalDev.Coordination;

namespace NCode.Identity.OpenId.LocalDev.Tests.Coordination;

public class LocalCoordinationTests
{
    #region ConnectionName Tests

    [Fact]
    public void ConnectionName_Always_IsTheConnectionStringTheProviderReads()
    {
        Assert.Equal("coordination", LocalCoordination.ConnectionName);
    }

    #endregion

    #region HostSettings Tests

    [Fact]
    public void HostSettings_WhenValid_BindsTheRespProvider()
    {
        var settings = LocalCoordination.HostSettings("api");

        Assert.Equal("resp", settings["Coordination__Provider"]);
    }

    [Fact]
    public void HostSettings_WhenValid_NamesTheNode()
    {
        var settings = LocalCoordination.HostSettings("conformanceapi");

        Assert.Equal("conformanceapi", settings["Coordination__Host__NodeId"]);
    }

    [Fact]
    public void HostSettings_WhenValid_SetsOnlyTheProviderAndTheNode()
    {
        var settings = LocalCoordination.HostSettings("console");

        Assert.Equal(2, settings.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void HostSettings_WhenNodeIdIsBlank_Throws(string nodeId)
    {
        Assert.Throws<ArgumentException>(() => LocalCoordination.HostSettings(nodeId));
    }

    [Fact]
    public void HostSettings_WhenNodeIdIsNull_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => LocalCoordination.HostSettings(null!));
    }

    #endregion
}
