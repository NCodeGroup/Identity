// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Options;
using NCode.Coordination;
using NCode.Identity.OpenId.Coordination;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Coordination;

public sealed class ChangeNotificationTopicsTests
{
    #region ForTopic Tests

    [Fact]
    public void ForTopic_KeysTheTopicBeneathTheHostKeyspace()
    {
        var hostOptions = new CoordinationHostOptions { Cluster = "openid" };
        hostOptions.KeyspaceSegments.Add("eu");
        var options = Options.Create(hostOptions);
        var topics = new ChangeNotificationTopics(options);
        var keyspace = new Keyspace("openid", "eu");
        var expected = keyspace.CreateKey("change-notification", "tenant-changed");

        var key = topics.ForTopic("tenant-changed");

        Assert.Equal(expected, key);
    }

    #endregion
}
