// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.Tokens.Commands;
using NCode.Identity.OpenId.Principals;
using NCode.Mediator;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Runs the claim shapers of the <see cref="ClaimShapingStages.AccessToken"/> stage.
/// </summary>
internal sealed class ShapeAccessTokenClaimsHandler(
    ClaimShapingRunner runner,
    IPrincipalMetadataProvider metadataProvider
) : ICommandHandler<GetAccessTokenPayloadClaimsCommand>, ISupportMediatorPriority
{
    /// <inheritdoc />
    public int MediatorPriority => ClaimShapingTokenHandlers.Priority;

    /// <inheritdoc />
    public ValueTask HandleAsync(
        GetAccessTokenPayloadClaimsCommand command,
        CancellationToken cancellationToken
    ) =>
        ClaimShapingTokenHandlers.ShapeAsync(
            runner,
            metadataProvider,
            ClaimShapingStages.AccessToken,
            command.OpenIdContext,
            command.OpenIdClient,
            command.TokenContext,
            command.SubjectClaims,
            command.PayloadClaims,
            cancellationToken
        );
}
