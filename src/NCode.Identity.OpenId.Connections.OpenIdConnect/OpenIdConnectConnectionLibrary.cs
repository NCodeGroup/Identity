// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Registration;

namespace NCode.Identity.OpenId.Connections.OpenIdConnect;

/// <summary>
/// The marker of the oidc connection library's builder.
/// </summary>
[PublicAPI]
public readonly struct OpenIdConnectConnectionLibrary
    : IRegistrationMarker<OpenIdConnectConnectionLibrary>;
