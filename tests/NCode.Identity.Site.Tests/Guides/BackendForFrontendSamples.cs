// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Builder;
using NCode.Coordination;
using NCode.Identity.Bff.Server;
using NCode.Identity.Coordination;
using NCode.Registration;

namespace NCode.Identity.Site.Guides;

public class BackendForFrontendSamples
{
    [Fact]
    public void BackendForFrontendComposeSample_Runs()
    {
        // begin-snippet: BackendForFrontendCompose
        var builder = WebApplication.CreateBuilder();

        builder.Services.AddIdentityBff(builder.Configuration);
        builder.Services.AddIdentityCoordination(builder.Configuration, "my-bff");
        // end-snippet

        Assert.Contains(
            builder.Services,
            x => x.ServiceType == typeof(IRegistrationMarker<IdentityBff>)
        );
        Assert.Contains(builder.Services, x => x.ServiceType == typeof(ILeaseService));
    }
}
