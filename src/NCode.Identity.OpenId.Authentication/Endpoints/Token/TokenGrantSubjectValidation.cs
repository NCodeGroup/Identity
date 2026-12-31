// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Errors;
using NCode.Identity.OpenId.Messages;
using NCode.Identity.Registration.AspNetCore;

namespace NCode.Identity.OpenId.Authentication.Endpoints.Token;

/// <summary>
/// Validates the subject a token grant issues tokens for.
/// </summary>
// See ADR-1225.
internal static class TokenGrantSubjectValidation
{
    /// <summary>
    /// Validates the subject a token grant issues tokens for, and gets the refusal as an error with the HTTP status
    /// code 400.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> associated with the current request.</param>
    /// <param name="openIdClient">The <see cref="OpenIdClient"/> the token request is for.</param>
    /// <param name="openIdRequest">The <see cref="IOpenIdRequest"/> being processed.</param>
    /// <param name="subjectAuthentication">The <see cref="SubjectAuthentication"/> identifying the end-user to
    /// validate.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> to observe.</param>
    /// <returns>The <see cref="IOpenIdError"/> that refuses the subject, or <see langword="null"/> when it is
    /// valid.</returns>
    public static async ValueTask<IOpenIdError?> GetErrorOrDefaultAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        IOpenIdRequest openIdRequest,
        SubjectAuthentication subjectAuthentication,
        CancellationToken cancellationToken
    )
    {
        var mediator = openIdContext.Mediator;
        var operationDisposition = new OperationDisposition<IOpenIdError>();

        var validateCommand = new ValidateSubjectAuthenticationCommand(
            openIdContext,
            openIdClient,
            openIdRequest,
            subjectAuthentication,
            operationDisposition,
            // A token grant validates the subject against a later clock than its authentication, so the authentication
            // age, which the authorization request enforced, is not checked again.
            EnforceAuthenticationAge: false
        );
        await mediator.SendAsync(validateCommand, cancellationToken);

        return operationDisposition.HasError
            ? operationDisposition.Error.WithStatusCode(StatusCodes.Status400BadRequest)
            : null;
    }

    /// <summary>
    /// Validates the subject a token grant issues tokens for, and throws the refusal as an error response with the HTTP
    /// status code 400.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> associated with the current request.</param>
    /// <param name="openIdClient">The <see cref="OpenIdClient"/> the token request is for.</param>
    /// <param name="openIdRequest">The <see cref="IOpenIdRequest"/> being processed.</param>
    /// <param name="subjectAuthentication">The <see cref="SubjectAuthentication"/> identifying the end-user to
    /// validate.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> to observe.</param>
    public static async ValueTask ValidateAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        IOpenIdRequest openIdRequest,
        SubjectAuthentication subjectAuthentication,
        CancellationToken cancellationToken
    )
    {
        var error = await GetErrorOrDefaultAsync(
            openIdContext,
            openIdClient,
            openIdRequest,
            subjectAuthentication,
            cancellationToken
        );
        if (error is not null)
        {
            throw error.AsException();
        }
    }
}
