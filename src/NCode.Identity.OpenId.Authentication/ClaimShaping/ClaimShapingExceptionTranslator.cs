// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using NCode.Identity.OpenId.Environments;
using NCode.Identity.OpenId.Errors;
using NCode.Identity.OpenId.Exceptions;
using NCode.Identity.OpenId.Messages;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Translates a <see cref="ClaimShapingException"/> into the <c>server_error</c> an endpoint answers with
/// <c>500 Internal Server Error</c>.
/// </summary>
// See ADR-1570.
internal sealed class ClaimShapingExceptionTranslator : IOpenIdExceptionTranslator
{
    /// <inheritdoc />
    public bool TryTranslate(
        OpenIdEnvironment openIdEnvironment,
        Exception exception,
        [NotNullWhen(true)] out IOpenIdError? error
    )
    {
        if (exception is not ClaimShapingException)
        {
            error = null;
            return false;
        }

        error = openIdEnvironment
            .CreateError(OpenIdProtocol.ErrorCodes.ServerError)
            .WithDescription("A claim shaper failed.")
            .WithStatusCode(StatusCodes.Status500InternalServerError)
            .WithException(exception);
        return true;
    }
}
