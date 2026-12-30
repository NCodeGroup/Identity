// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.AspNetCore.Builder;

namespace NCode.Identity.Bff.Antiforgery;

/// <summary>
/// Provides the ability to add the backend-for-frontend (BFF) middleware to the request pipeline.
/// </summary>
[PublicAPI]
public static class BffApplicationBuilderExtensions
{
    /// <param name="app">The application builder.</param>
    extension(IApplicationBuilder app)
    {
        /// <summary>
        /// Adds the BFF middleware, which applies the anti-forgery and Fetch Metadata checks, judges the
        /// <see cref="BffRateLimits.Surface"/> rate-limit surface of the endpoints that name it and answers session
        /// store and access token failures with problem responses. The limit of a request's address is judged before
        /// the checks and before the session is read, so every request counts, whatever refuses it later. The limit of
        /// the signed-in user is judged for an API, a page, a hub and <c>/bff/user</c>, once the checks passed and the
        /// session is resolved, before authorization.
        /// </summary>
        /// <remarks>
        /// Call it in this order: CORS, <c>UseBff()</c>, <c>UseAuthentication()</c>, <c>UseAuthorization()</c>. It
        /// throws when <c>UseAuthentication()</c> ran before it. Call a middleware that re-executes a failed request,
        /// such as <c>UseExceptionHandler(path)</c> or <c>UseStatusCodePagesWithReExecute(path)</c>, before
        /// <c>UseBff()</c>, so the error page's endpoint is checked, limited and authenticated as its own mark says.
        /// </remarks>
        /// <returns>The same builder, so that calls can be chained.</returns>
        public IApplicationBuilder UseBff()
        {
            ArgumentNullException.ThrowIfNull(app);

            app.UseMiddleware<BffMiddleware>();
            return app;
        }
    }
}
