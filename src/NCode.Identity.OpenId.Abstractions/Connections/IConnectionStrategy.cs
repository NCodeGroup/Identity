// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using JetBrains.Annotations;
using NCode.Identity.Settings;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// A kind of connection, such as <c>local</c>, that a tenant's connections select through their strategy name.
/// </summary>
/// <remarks>
/// This is a strategy collection: implementations are registered in DI and resolved by <see cref="Name"/> through
/// <see cref="IConnectionStrategyCatalog"/>. The vocabulary is open, so a consumer or sibling package adds a strategy
/// by registering one rather than by editing the library.
/// </remarks>
// See ADR-1535 and ADR-1150.
[PublicAPI]
public interface IConnectionStrategy
{
    /// <summary>
    /// Gets the name of the strategy, which is the value a connection stores as its strategy. Names are compared
    /// ordinally.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Gets the sign-in method that connections of the strategy offer. The vocabulary is open;
    /// <see cref="ConnectionSignInMethods.Password"/> means the server verifies a password, so the interactive form and
    /// the password grant serve the connection.
    /// </summary>
    string SignInMethod { get; }

    /// <summary>
    /// Gets the names of the options members that a connection's credential belongs to, such as <c>issuer</c> and
    /// <c>client_id</c>: together they name the registration at the provider that issued the credential. A promotion
    /// between tenants keeps the target's values of these members, so a credential is never presented for another
    /// registration. An empty collection means that the strategy presents no credential, so a connection of it holds
    /// none.
    /// </summary>
    // See ADR-1563.
    IReadOnlyCollection<string> CredentialOptions { get; }

    /// <summary>
    /// Gets the name of the options member that identifies the provider a connection's shared secret is sent to, such
    /// as <c>issuer</c>, or <see langword="null"/> when the options name no provider. The member cannot change while
    /// the connection holds a shared secret, because the secret goes only to the provider that issued it. A strategy
    /// that presents a credential lists this member in its <see cref="CredentialOptions"/>.
    /// </summary>
    // See ADR-1563.
    string? IssuerOption { get; }

    /// <summary>
    /// Validates the options document of a connection of the strategy, which is closed: a member that the strategy does
    /// not know is refused, so a credential such as <c>client_secret</c> is never stored in the options.
    /// </summary>
    /// <param name="options">The options document, a JSON object.</param>
    /// <param name="tenantSettings">The effective settings of the tenant that owns the connection, which the options
    /// can depend on, such as the claim types a mapping cannot produce.</param>
    /// <returns>A description of why the options are invalid, or <see langword="null"/> when they are valid. A
    /// description starts with the options member it names and a colon and a space, such as
    /// <c>issuer: must be an https URL.</c>, so a form can show it on that member's field.</returns>
    string? ValidateOptions(JsonElement options, IReadOnlySettingCollection tenantSettings);

    /// <summary>
    /// Validates a change of the options document of an existing connection of the strategy, so that a change that
    /// would move the connection's dependents out of reach is refused. It is called after <see cref="ValidateOptions"/>
    /// accepts the proposed options.
    /// </summary>
    /// <param name="current">The options document the connection has, a JSON object.</param>
    /// <param name="proposed">The options document the connection would have, a JSON object.</param>
    /// <param name="hasDependents">Whether the connection holds federated identities or local accounts, as the
    /// registered <see cref="IConnectionDependentSource"/>s report.</param>
    /// <returns>A description of why the change is refused, or <see langword="null"/> when it is allowed.</returns>
    string? ValidateOptionsChange(JsonElement current, JsonElement proposed, bool hasDependents);
}
