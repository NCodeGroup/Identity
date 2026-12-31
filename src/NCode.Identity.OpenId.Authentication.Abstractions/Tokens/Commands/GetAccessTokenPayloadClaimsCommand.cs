// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using JetBrains.Annotations;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Tokens.Models;
using NCode.Identity.OpenId.Contexts;
using NCode.Mediator;

namespace NCode.Identity.OpenId.Authentication.Tokens.Commands;

/// <summary>
/// Represents a mediator command that contributes claims to the JWT payload (body) of an access token being issued.
/// Each registered handler adds entries to the shared <paramref name="PayloadClaims"/> dictionary.
/// </summary>
/// <param name="OpenIdContext">The <see cref="OpenIdContext"/> associated with the current request.</param>
/// <param name="OpenIdClient">The <see cref="OpenIdClient"/> the access token is issued to.</param>
/// <param name="TokenContext">The <see cref="SecurityTokenContext"/> describing the access token being
/// generated.</param>
/// <param name="SubjectClaims">The subject claims the stage's subject commands collected, so a handler that runs after
/// them, such as the claim-shaping driver, reads every claim of the token.</param>
/// <param name="PayloadClaims">The mutable claim set each handler contributes payload claims to.</param>
[PublicAPI]
public readonly record struct GetAccessTokenPayloadClaimsCommand(
    OpenIdContext OpenIdContext,
    OpenIdClient OpenIdClient,
    SecurityTokenContext TokenContext,
    ICollection<Claim> SubjectClaims,
    IDictionary<string, object> PayloadClaims
) : ICommand;
