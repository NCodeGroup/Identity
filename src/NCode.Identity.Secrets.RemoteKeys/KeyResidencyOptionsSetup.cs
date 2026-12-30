// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Options;
using NCode.Identity.Secrets.Options;
using NCode.Secrets.AwsKms.Options;
using NCode.Secrets.GoogleCloudKms.Options;

namespace NCode.Identity.Secrets.RemoteKeys;

/// <summary>
/// Limits the remote key providers of AWS KMS and Google Cloud KMS to the cloud regions that
/// <see cref="KeyResidencyOptions.CloudRegions"/> names, by replacing
/// <see cref="AwsKmsRemoteKeyProviderOptions.AllowedRegions"/> and
/// <see cref="GoogleCloudKmsRemoteKeyProviderOptions.AllowedLocations"/> with them. When it names no region, each list
/// stays as configured. The key wrappers check residency in NCode.Identity's adapter instead.
/// </summary>
/// <param name="keyResidencyOptionsAccessor">The options that name the cloud regions of the deployment's keys.</param>
// See ADR-1235 and ADR-1542.
internal sealed class KeyResidencyOptionsSetup(
    IOptions<KeyResidencyOptions> keyResidencyOptionsAccessor
)
    : IPostConfigureOptions<AwsKmsRemoteKeyProviderOptions>,
        IPostConfigureOptions<GoogleCloudKmsRemoteKeyProviderOptions>
{
    /// <summary>
    /// Gets the options that name the cloud regions of the deployment's keys.
    /// </summary>
    private IOptions<KeyResidencyOptions> KeyResidencyOptionsAccessor { get; } =
        keyResidencyOptionsAccessor;

    /// <inheritdoc />
    public void PostConfigure(string? name, AwsKmsRemoteKeyProviderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (KeyResidencyOptionsAccessor.Value.CloudRegions is { Count: > 0 } cloudRegions)
            options.AllowedRegions = [.. cloudRegions];
    }

    /// <inheritdoc />
    public void PostConfigure(string? name, GoogleCloudKmsRemoteKeyProviderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (KeyResidencyOptionsAccessor.Value.CloudRegions is { Count: > 0 } cloudRegions)
            options.AllowedLocations = [.. cloudRegions];
    }
}
