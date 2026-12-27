// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Coordination;
using NCode.Identity.Bff.Sessions;
using Xunit;

namespace NCode.Identity.Bff.Tests.Sessions;

public class BffKeyspaceTests : BaseTests
{
    #region Create Tests

    [Fact]
    public void Create_AppendsTheBffSegmentToTheHostKeyspace()
    {
        var options = new CoordinationHostOptions { Cluster = "bff-test" };
        options.KeyspaceSegments.Add("eu");
        var expected = new Keyspace("bff-test", "eu", "bff");

        var keyspace = BffKeyspace.Create(options);

        Assert.Equal(expected, keyspace);
    }

    #endregion
}
