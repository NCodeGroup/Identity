// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Cose;
using NCode.Cose.Algorithms;
using NCode.Identity.WebAuthn.Algorithms;
using NCode.Jose;
using NCode.Registration;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// Provides extension methods for <see cref="IServiceBuilder{T}"/> to register the WebAuthn library.
/// </summary>
// See ADR-1568.
[PublicAPI]
public static class DefaultRegistration
{
    /// <param name="builder">The <see cref="IServiceBuilder{T}"/> for the JOSE library to add services to.</param>
    extension(IServiceBuilder<JoseLibrary> builder)
    {
        /// <summary>
        /// Registers the WebAuthn library: the COSE library with the RS256 algorithm, the ceremonies that create the
        /// options of a passkey's registration and sign-in and verify their responses, and the signature algorithms
        /// they accept.
        /// </summary>
        /// <returns>The <see cref="IServiceBuilder{T}"/> for the WebAuthn library so that calls can be
        /// chained.</returns>
        // See ADR-1568.
        [PublicAPI]
        public IServiceBuilder<WebAuthnLibrary> AddWebAuthnLibrary()
        {
            ArgumentNullException.ThrowIfNull(builder);

            // AddCoseLibrary() registers no COSE algorithm -257, and the key converter refuses a COSE_Key whose
            // algorithm isn't registered, so RS256 is registered here. See ADR-1568.
            builder.AddCoseLibrary().AddCoseAlgorithm(CoseAlgorithms.Rs256);

            var services = builder.ServiceCollection;
            services.TryAddSingleton<IWebAuthnCeremonies, DefaultWebAuthnCeremonies>();

            foreach (var algorithm in WebAuthnAlgorithms.CreateDefaults())
            {
                services.TryAddEnumerableInstance<IWebAuthnSignatureAlgorithm>(algorithm);
            }

            return services.NewBuilder<WebAuthnLibrary>();
        }
    }
}
