// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Messages.Parameters;
using NCode.LiveCollections;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Messages.Parameters;

public class DefaultCommonParameterDataSourceTests : BaseTests
{
    private DefaultCommonParameterDataSource DataSource { get; }

    public DefaultCommonParameterDataSourceTests()
    {
        DataSource = new DefaultCommonParameterDataSource();
    }

    [Fact]
    public void GetChangeToken_Called_ReturnsNullChangeToken()
    {
        var result = DataSource.GetChangeToken();
        Assert.Same(NullChangeToken.Singleton, result);
    }

    [Fact]
    public void Collection_Accessed_Returns57Parameters()
    {
        var results = DataSource.Collection;
        Assert.Equal(57, results.Count());
    }
}
