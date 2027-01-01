// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.Endpoints.Token.Commands;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Grants;
using NCode.Identity.OpenId.Errors;
using NCode.Mediator;

namespace NCode.Identity.OpenId.Authentication.Endpoints.Token.JwtBearer;

/// <summary>
/// Provides a default implementation of a handler for the <see cref="ValidateTokenGrantCommand{TGrant}"/> message with
/// <see cref="JwtBearerGrant"/>.
/// </summary>
/// <remarks>
/// The checks of the assertion itself are made by <see cref="DefaultJwtBearerGrantHandler"/>, which holds the validated
/// payload. This handler validates the subject the assertion names, so an end user whose account is disabled, deleted
/// or blocked, or whose connection is disabled or one the client does not allow, is refused. A refused subject makes
/// the assertion unacceptable, which RFC 7523 §3.1 answers with <c>invalid_grant</c>, so the refusal keeps its
/// description under that code.
/// </remarks>
// See ADR-1565.
internal class DefaultValidateJwtBearerGrantHandler
    : ICommandHandler<ValidateTokenGrantCommand<JwtBearerGrant>>,
        ISupportMediatorPriority
{
    /// <inheritdoc />
    public int MediatorPriority => DefaultMediatorPriorities.High;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        ValidateTokenGrantCommand<JwtBearerGrant> command,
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

        error.Code = OpenIdProtocol.ErrorCodes.InvalidGrant;
        throw error.AsException();
    }
}
