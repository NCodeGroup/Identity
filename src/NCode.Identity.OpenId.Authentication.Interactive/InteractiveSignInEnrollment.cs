// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// A pending enrollment of a sign-in, or the response that refuses the request that names none.
/// </summary>
internal sealed class InteractiveSignInEnrollment
{
    /// <summary>
    /// Initializes a new instance of the <see cref="InteractiveSignInEnrollment"/> class.
    /// </summary>
    /// <param name="enroller">The enroller of the kind the request names.</param>
    /// <param name="enrollmentContext">The context the enroller is called with.</param>
    /// <param name="returnUrl">The return URL the end user continues to once the sign-in completes.</param>
    /// <param name="languageTag">The language tag the pending sign-in carries, or <see langword="null"/>.</param>
    public InteractiveSignInEnrollment(
        IInteractiveSecondFactorEnroller enroller,
        InteractiveSecondFactorEnrollmentContext enrollmentContext,
        string returnUrl,
        string? languageTag
    )
    {
        Enroller = enroller;
        EnrollmentContext = enrollmentContext;
        ReturnUrl = returnUrl;
        LanguageTag = languageTag;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="InteractiveSignInEnrollment"/> class for a request that names no
    /// pending enrollment.
    /// </summary>
    /// <param name="refusal">The response that refuses the request.</param>
    public InteractiveSignInEnrollment(IResult refusal)
    {
        Refusal = refusal;
        ReturnUrl = string.Empty;
    }

    /// <summary>
    /// Gets a value indicating whether the request names a pending enrollment.
    /// </summary>
    [MemberNotNullWhen(true, nameof(Enroller), nameof(EnrollmentContext))]
    [MemberNotNullWhen(false, nameof(Refusal))]
    public bool IsPending => Refusal is null;

    /// <summary>
    /// Gets the enroller of the kind the request names.
    /// </summary>
    public IInteractiveSecondFactorEnroller? Enroller { get; }

    /// <summary>
    /// Gets the context the enroller is called with.
    /// </summary>
    public InteractiveSecondFactorEnrollmentContext? EnrollmentContext { get; }

    /// <summary>
    /// Gets the return URL the end user continues to once the sign-in completes.
    /// </summary>
    public string ReturnUrl { get; }

    /// <summary>
    /// Gets the language tag the pending sign-in carries.
    /// </summary>
    public string? LanguageTag { get; }

    /// <summary>
    /// Gets the response that refuses the request, or <see langword="null"/> when the request names a pending
    /// enrollment.
    /// </summary>
    public IResult? Refusal { get; }
}
