// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.OpenId.Contexts;
using NCode.Mediator;

namespace NCode.Identity.OpenId.Authentication.SecondFactors;

/// <summary>
/// Represents a mediator command that announces a committed removal of second factors of a local account by an
/// administrator, so the account's holder can be told. The removal is announced through the mediator, which every
/// registered handler receives, so a package that references no mail or interactive package announces it and any
/// package can act on it. Send it after the removal commits.
/// </summary>
/// <param name="OpenIdContext">The <see cref="Contexts.OpenIdContext"/> of the tenant that holds the account.</param>
/// <param name="LocalAccountId">The identifier of the local account whose second factors were removed.</param>
/// <param name="Email">The address of the account, or <see langword="null"/> when it has none.</param>
/// <param name="Kinds">The kind of each second factor that was removed, in the order they were removed.</param>
// See ADR-1566.
[PublicAPI]
public readonly record struct LocalAccountSecondFactorsRemovedCommand(
    OpenIdContext OpenIdContext,
    string LocalAccountId,
    string? Email,
    IReadOnlyList<string> Kinds
) : ICommand;
