// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Registration;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// The marker of the WebAuthn library's builder, which the registered signature algorithms require.
/// </summary>
// See ADR-1568.
[PublicAPI]
public readonly struct WebAuthnLibrary : IRegistrationMarker<WebAuthnLibrary>;
