// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Claims;
using System.Text.Json;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.Settings;

namespace NCode.Identity.OpenId.Integration.Tests.Infrastructure;

/// <summary>
/// An <see cref="IRedirectConnectionStrategy"/> that stands for a provider which signs users in on its own pages: it
/// sends the browser to <see cref="AuthorizeEndpoint"/> with the state, keeps the state, and completes with the subject
/// the callback's <c>sub</c> parameter names, or fails when the callback carries <c>error</c>. It asserts a <c>name</c>
/// and a claim of the server-owned type <see cref="ConnectionClaimTypes.Connection"/>, which the server never copies.
/// The host registers it twice, as <see cref="StrategyName"/> accepting a form post and as
/// <see cref="GetOnlyStrategyName"/> accepting none. A callback whose <c>sub</c> is <see cref="ThrowingSubject"/> makes
/// it throw an <see cref="InvalidOperationException"/>.
/// </summary>
/// <param name="name">The name the strategy registers under.</param>
/// <param name="acceptsFormPost">Whether the callback accepts a form post.</param>
public sealed class TestRedirectConnectionStrategy(string name, bool acceptsFormPost)
    : IRedirectConnectionStrategy
{
    /// <summary>
    /// The name of the strategy that accepts a form post.
    /// </summary>
    public const string StrategyName = "test-redirect";

    /// <summary>
    /// The name of the strategy that accepts no form post.
    /// </summary>
    public const string GetOnlyStrategyName = "test-redirect-get";

    /// <summary>
    /// The address the strategy sends the browser to.
    /// </summary>
    public const string AuthorizeEndpoint = "https://upstream.example/authorize";

    /// <summary>
    /// The name the provider asserts for every user.
    /// </summary>
    public const string UpstreamName = "Upstream User";

    /// <summary>
    /// The connection the provider claims, which the server never copies.
    /// </summary>
    public const string ForgedConnectionId = "cid-forged-by-the-provider";

    /// <summary>
    /// The subject whose callback makes the strategy throw, as a connection that cannot complete a sign-in does.
    /// </summary>
    public const string ThrowingSubject = "subject-that-throws";

    private const string KeptStateMember = "state";

    /// <inheritdoc />
    public string Name => name;

    /// <inheritdoc />
    public string SignInMethod => ConnectionSignInMethods.Redirect;

    /// <inheritdoc />
    public IReadOnlyCollection<string> CredentialOptions { get; } = [];

    /// <inheritdoc />
    public string? IssuerOption => null;

    /// <inheritdoc />
    public string StateParameterName => "state";

    /// <inheritdoc />
    public bool AcceptsFormPost => acceptsFormPost;

    /// <inheritdoc />
    public string? ValidateOptions(
        JsonElement options,
        IReadOnlySettingCollection tenantSettings
    ) => options.ValueKind == JsonValueKind.Object ? null : "The options are not an object.";

    /// <inheritdoc />
    public string? ValidateOptionsChange(
        JsonElement current,
        JsonElement proposed,
        bool hasDependents
    ) => null;

    /// <inheritdoc />
    public ValueTask<RedirectSignInStart> BeginAsync(
        RedirectSignInBeginContext context,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(context);

        var keptState = JsonSerializer.SerializeToElement(
            new Dictionary<string, string> { [KeptStateMember] = context.State }
        );
        var start = new RedirectSignInStart
        {
            RedirectUri = $"{AuthorizeEndpoint}?state={Uri.EscapeDataString(context.State)}",
            KeptState = keptState,
        };
        return ValueTask.FromResult(start);
    }

    /// <inheritdoc />
    public ValueTask<RedirectSignInResult> CompleteAsync(
        RedirectSignInCompleteContext context,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(context);

        var parameters = context.Parameters;
        if (parameters.ContainsKey("error"))
        {
            var providerError = RedirectSignInResult.Fail(
                RedirectSignInFailureReasons.ProviderError
            );
            return ValueTask.FromResult(providerError);
        }

        var keptState = context.KeptState.GetProperty(KeptStateMember).GetString();
        if (
            parameters.TryGetValue("sub", out var requested)
            && string.Equals(requested, ThrowingSubject, StringComparison.Ordinal)
        )
        {
            throw new InvalidOperationException("The connection cannot complete the sign-in.");
        }

        if (
            !parameters.TryGetValue(StateParameterName, out var state)
            || !string.Equals(state, keptState, StringComparison.Ordinal)
            || !parameters.TryGetValue("sub", out var subject)
            || string.IsNullOrEmpty(subject)
        )
        {
            var invalidResponse = RedirectSignInResult.Fail(
                RedirectSignInFailureReasons.InvalidResponse
            );
            return ValueTask.FromResult(invalidResponse);
        }

        var identity = new UpstreamIdentity
        {
            Subject = subject,
            Issuer = "https://upstream.example",
            Claims =
            [
                new Claim("name", UpstreamName),
                new Claim(ConnectionClaimTypes.Connection, ForgedConnectionId),
            ],
            ClaimMapping = new ConnectionClaimMapping(),
            DefaultClaims = new Dictionary<string, ImmutableArray<string>>
            {
                ["name"] = ["name"],
                [ConnectionClaimTypes.Connection] = [ConnectionClaimTypes.Connection],
            },
        };
        return ValueTask.FromResult(RedirectSignInResult.Success(identity));
    }
}
