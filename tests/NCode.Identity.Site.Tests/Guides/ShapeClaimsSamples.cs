// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using NCode.Identity.OpenId.Authentication.ClaimShaping;
using NCode.Identity.OpenId.Principals;
using NCode.Identity.Server;

namespace NCode.Identity.Site.Guides;

public class ShapeClaimsSamples
{
    // begin-snippet: ShapeClaimsShaper
    public sealed class TeamShaper : IClaimShaper
    {
        public async ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        )
        {
            if (context.Event.SubjectId is null)
                return;

            var metadata = await context.Event.GetMetadataAsync(cancellationToken);
            if (
                metadata is { SystemMetadata: { ValueKind: JsonValueKind.Object } system }
                && system.TryGetProperty("team", out var team)
                && team.ValueKind == JsonValueKind.String
                && team.GetString() is { } value
            )
                context.Api.Set("team", value);
            else
                context.Api.Remove("team");
        }
    }

    // end-snippet

    // begin-snippet: ShapeClaimsFlatten
    public sealed class ProfileShaper : IClaimShaper
    {
        public async ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        )
        {
            var metadata = await context.Event.GetMetadataAsync(cancellationToken);
            if (metadata is null)
                return;

            // a bag that breaks the rules is refused whole, so nothing is added
            context.Api.FlattenNamespaced(
                "https://claims.example.com/",
                metadata.Value.SystemMetadata
            );
        }
    }

    // end-snippet

    private sealed class BadgeShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        )
        {
            context.Api.Add("badge", "gold");
            return ValueTask.CompletedTask;
        }
    }

    private static ClaimShapingEvent CreateEvent(string json)
    {
        var bag = JsonElement.Parse(json);
        return new ClaimShapingEvent(
            ClaimShapingStages.AccessToken,
            "tenant",
            "client",
            "authorization_code",
            ["openid"],
            [],
            null,
            "subject",
            null,
            [],
            null,
            null,
            _ =>
                ValueTask.FromResult<PrincipalMetadata?>(
                    new PrincipalMetadata(JsonElement.Parse("{}"), bag)
                )
        );
    }

    [Fact]
    public void ShapeClaimsRegisterSample_Runs()
    {
        var builder = WebApplication.CreateBuilder();
        var identityServer = builder.Services.AddIdentityServer();

        // begin-snippet: ShapeClaimsRegister
        identityServer.OpenIdAuthenticationLibraryBuilder.AddClaimShaper<TeamShaper>(
            "team",
            ClaimShapingStages.AccessToken,
            ClaimShapingStages.IdToken
        );
        // end-snippet

        var registration = Assert.Single(
            builder.Services.Where(x => x.ServiceType == typeof(ClaimShaperRegistration)),
            x => x.ImplementationInstance is ClaimShaperRegistration { Name: "team" }
        );
        var team = Assert.IsType<ClaimShaperRegistration>(
            registration.ImplementationInstance
        );
        Assert.Equal<IEnumerable<string>>(
            [ClaimShapingStages.AccessToken, ClaimShapingStages.IdToken],
            team.Stages
        );
        Assert.Equal(typeof(TeamShaper), team.ShaperType);
    }

    [Fact]
    public async Task ShapeClaimsTestSample_Runs()
    {
        // begin-snippet: ShapeClaimsTest
        var payload = new Dictionary<string, object>();
        var context = new ClaimShapingContext(
            CreateEvent("""{"team":"red"}"""),
            ClaimShapingApiFactory.Create(payload)
        );

        await new TeamShaper().ShapeAsync(context, CancellationToken.None);

        Assert.Equal("red", payload["team"]);
        // end-snippet
    }

    [Fact]
    public async Task ShapeClaimsFlattenSample_Runs()
    {
        var payload = new Dictionary<string, object>();

        var context = new ClaimShapingContext(
            CreateEvent("""{"plan":"pro"}"""),
            ClaimShapingApiFactory.Create(payload)
        );

        await new ProfileShaper().ShapeAsync(context, CancellationToken.None);

        Assert.Equal("pro", payload["https://claims.example.com/plan"]);
    }

    [Fact]
    public void ShapeClaimsOrderSample_Runs()
    {
        var builder = WebApplication.CreateBuilder();
        var identityServer = builder.Services.AddIdentityServer();

        // begin-snippet: ShapeClaimsOrder
        identityServer.OpenIdAuthenticationLibraryBuilder.AddClaimShaper<BadgeShaper>(
            "badge",
            options =>
            {
                options.Stages.Add(ClaimShapingStages.AccessToken);
                options.After.Add("team");
            }
        );
        // end-snippet

        var registration = Assert.Single(
            builder.Services,
            x =>
                x.ServiceType == typeof(ClaimShaperRegistration)
                && x.ImplementationInstance is ClaimShaperRegistration { Name: "badge" }
        );
        var badge = Assert.IsType<ClaimShaperRegistration>(
            registration.ImplementationInstance
        );
        Assert.Equal<IEnumerable<string>>(["team"], badge.After);
        Assert.Equal<IEnumerable<string>>([ClaimShapingStages.AccessToken], badge.Stages);
    }
}
