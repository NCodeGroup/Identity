// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Xunit;

namespace NCode.Identity.OpenId.Connections.OpenIdConnect.Tests;

public class OpenIdConnectConnectionLibraryTests : BaseTests
{
    #region Marker Tests

    [Fact]
    public void Marker_WhenCreated_IsSealed()
    {
        Assert.True(typeof(OpenIdConnectConnectionLibrary).IsSealed);
    }

    #endregion
}
