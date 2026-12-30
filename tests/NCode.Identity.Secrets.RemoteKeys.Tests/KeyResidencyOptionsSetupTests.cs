// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.Secrets.Options;
using NCode.Secrets.AwsKms.Options;
using NCode.Secrets.GoogleCloudKms.Options;
using Xunit;

namespace NCode.Identity.Secrets.RemoteKeys;

public sealed class KeyResidencyOptionsSetupTests
{
    private static KeyResidencyOptionsSetup CreateSetup(params string[] cloudRegions)
    {
        var residencyOptions = new KeyResidencyOptions { CloudRegions = [.. cloudRegions] };
        var residencyOptionsAccessor = Microsoft.Extensions.Options.Options.Create(
            residencyOptions
        );
        return new KeyResidencyOptionsSetup(residencyOptionsAccessor);
    }

    #region PostConfigure Tests

    [Fact]
    public void PostConfigure_AwsKmsOptionsWithCloudRegions_ReplacesTheAllowedRegions()
    {
        var options = new AwsKmsRemoteKeyProviderOptions { AllowedRegions = ["eu-west-1"] };
        var setup = CreateSetup("us-east-1", "us-west-2");

        setup.PostConfigure(name: null, options);

        Assert.Equal(["us-east-1", "us-west-2"], options.AllowedRegions);
    }

    [Fact]
    public void PostConfigure_AwsKmsOptionsWithoutCloudRegions_LeavesTheAllowedRegions()
    {
        var options = new AwsKmsRemoteKeyProviderOptions { AllowedRegions = ["eu-west-1"] };
        var setup = CreateSetup();

        setup.PostConfigure(name: null, options);

        Assert.Equal(["eu-west-1"], options.AllowedRegions);
    }

    [Fact]
    public void PostConfigure_GoogleCloudKmsOptionsWithCloudRegions_ReplacesTheAllowedLocations()
    {
        var options = new GoogleCloudKmsRemoteKeyProviderOptions
        {
            AllowedLocations = ["europe-west1"],
        };
        var setup = CreateSetup("us-east1", "us-west1");

        setup.PostConfigure(name: null, options);

        Assert.Equal(["us-east1", "us-west1"], options.AllowedLocations);
    }

    [Fact]
    public void PostConfigure_GoogleCloudKmsOptionsWithoutCloudRegions_LeavesTheAllowedLocations()
    {
        var options = new GoogleCloudKmsRemoteKeyProviderOptions
        {
            AllowedLocations = ["europe-west1"],
        };
        var setup = CreateSetup();

        setup.PostConfigure(name: null, options);

        Assert.Equal(["europe-west1"], options.AllowedLocations);
    }

    [Fact]
    public void PostConfigure_NullAwsKmsOptions_Throws()
    {
        var setup = CreateSetup("us-east-1");

        var exception = Assert.Throws<ArgumentNullException>(() =>
            setup.PostConfigure(name: null, (AwsKmsRemoteKeyProviderOptions)null!)
        );

        Assert.Equal("options", exception.ParamName);
    }

    [Fact]
    public void PostConfigure_NullGoogleCloudKmsOptions_Throws()
    {
        var setup = CreateSetup("us-east1");

        var exception = Assert.Throws<ArgumentNullException>(() =>
            setup.PostConfigure(name: null, (GoogleCloudKmsRemoteKeyProviderOptions)null!)
        );

        Assert.Equal("options", exception.ParamName);
    }

    #endregion
}
