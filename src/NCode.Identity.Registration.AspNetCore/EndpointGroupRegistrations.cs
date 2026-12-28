// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;

namespace NCode.Identity.Registration.AspNetCore;

/// <summary>
/// Finds the endpoint groups a service collection registers, so each group type is registered once under its parent:
/// two instances of one group type would map the same routes twice.
/// </summary>
internal static class EndpointGroupRegistrations
{
    /// <summary>
    /// Returns whether <paramref name="serviceCollection"/> registers a group of exactly the type
    /// <typeparamref name="T"/> under the group named <paramref name="parentName"/>, or as a root group when
    /// <paramref name="parentName"/> is <see langword="null"/>.
    /// </summary>
    /// <typeparam name="T">The type of the group.</typeparam>
    /// <param name="serviceCollection">The service collection to search.</param>
    /// <param name="parentName">The name of the parent group, or <see langword="null"/> for a root group.</param>
    /// <returns><see langword="true"/> when such a group is registered; otherwise, <see langword="false"/>.</returns>
    public static bool IsRegistered<T>(IServiceCollection serviceCollection, string? parentName)
        where T : class, IEndpointGroup =>
        serviceCollection.Any(descriptor => IsGroupOfType<T>(descriptor, parentName));

    /// <summary>
    /// Returns whether <paramref name="descriptor"/> registers a group of exactly the type <typeparamref name="T"/>, as
    /// an instance keyed under the group named <paramref name="parentName"/>, or as an unkeyed root group instance when
    /// <paramref name="parentName"/> is <see langword="null"/>. A group of a type derived from <typeparamref name="T"/>
    /// doesn't match.
    /// </summary>
    /// <typeparam name="T">The type of the group.</typeparam>
    /// <param name="descriptor">The service descriptor to test.</param>
    /// <param name="parentName">The name of the parent group, or <see langword="null"/> for a root group.</param>
    /// <returns><see langword="true"/> when <paramref name="descriptor"/> registers an <see cref="IEndpointGroup"/>
    /// instance whose type is exactly <typeparamref name="T"/> at that place in the tree; otherwise,
    /// <see langword="false"/>.</returns>
    private static bool IsGroupOfType<T>(ServiceDescriptor descriptor, string? parentName)
        where T : class, IEndpointGroup
    {
        if (descriptor.ServiceType != typeof(IEndpointGroup))
            return false;

        // A keyed descriptor throws on ImplementationInstance, so each kind reads its own instance.
        if (parentName is null)
            return !descriptor.IsKeyedService
                && descriptor.ImplementationInstance?.GetType() == typeof(T);

        return descriptor.IsKeyedService
            && Equals(descriptor.ServiceKey, parentName)
            && descriptor.KeyedImplementationInstance?.GetType() == typeof(T);
    }
}
