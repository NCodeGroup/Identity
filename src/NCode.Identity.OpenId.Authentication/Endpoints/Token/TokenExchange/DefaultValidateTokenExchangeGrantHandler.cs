// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.Endpoints.Token.Commands;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Grants;
using NCode.Identity.OpenId.Errors;
using NCode.Mediator;

namespace NCode.Identity.OpenId.Authentication.Endpoints.Token.TokenExchange;

/// <summary>
/// Provides a default implementation of a handler for the <see cref="ValidateTokenGrantCommand{TGrant}"/> message with
/// <see cref="TokenExchangeGrant"/>.
/// </summary>
/// <remarks>
/// The spec-mandated authorization for token exchange (confidential-client requirement, requester entitlement to the
/// presented tokens, and the subject token's <c>may_act</c> authorization of the actor) is enforced directly by
/// <see cref="DefaultTokenExchangeGrantHandler"/> because it requires the validated token payloads. This handler
/// validates the subject the exchange issues tokens for, so an end user whose account is disabled, deleted or blocked,
/// or whose connection is disabled or one the client does not allow, is refused; the actor is not validated. A refused
/// subject makes its <c>subject_token</c> unacceptable, which RFC 8693 §2.2.2 answers with <c>invalid_request</c>, so
/// the refusal keeps its description under that code. The handler is also the mediator seam where a host layers further
/// per-client exchange policy (for example, restricting the permitted delegation targets).
/// </remarks>
// See ADR-1101 and ADR-1225.
internal class DefaultValidateTokenExchangeGrantHandler
    : ICommandHandler<ValidateTokenGrantCommand<TokenExchangeGrant>>,
        ISupportMediatorPriority
{
    /// <inheritdoc />
    public int MediatorPriority => DefaultMediatorPriorities.High;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        ValidateTokenGrantCommand<TokenExchangeGrant> command,
        CancellationToken cancellationToken
    )
    {
        var (openIdContext, openIdClient, tokenRequest, grant) = command;

        var error = await TokenGrantSubjectValidation.GetErrorOrDefaultAsync(
            openIdContext,
            openIdClient,
            tokenRequest,
            grant.SubjectAuthentication,
            cancellationToken
        );
        if (error is null)
        {
            return;
        }

        error.Code = OpenIdProtocol.ErrorCodes.InvalidRequest;
        throw error.AsException();
    }
}
