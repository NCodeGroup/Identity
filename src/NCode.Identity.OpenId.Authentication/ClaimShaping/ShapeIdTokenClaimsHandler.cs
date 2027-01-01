// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.Tokens.Commands;
using NCode.Identity.OpenId.Principals;
using NCode.Mediator;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Runs the claim shapers of the <see cref="ClaimShapingStages.IdToken"/> stage.
/// </summary>
internal sealed class ShapeIdTokenClaimsHandler(
    ClaimShapingRunner runner,
    IPrincipalMetadataProvider metadataProvider
) : ICommandHandler<GetIdTokenPayloadClaimsCommand>, ISupportMediatorPriority
{
    /// <inheritdoc />
    public int MediatorPriority => ClaimShapingTokenHandlers.Priority;

    /// <inheritdoc />
    public ValueTask HandleAsync(
        GetIdTokenPayloadClaimsCommand command,
        CancellationToken cancellationToken
    ) =>
        ClaimShapingTokenHandlers.ShapeAsync(
            runner,
            metadataProvider,
            ClaimShapingStages.IdToken,
            command.OpenIdContext,
            command.OpenIdClient,
            command.TokenContext,
            command.SubjectClaims,
            command.PayloadClaims,
            cancellationToken
        );
}
