// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Secrets.KeyWrapping;

/// <summary>
/// Contains the names of the key wrappers that hold their own key and that the library ships, as reported by
/// <see cref="IKeyWrapper.Name"/>. The name is an open string: a key management service's wrapper is named by its
/// NCode.Secrets name, such as <c>aws-kms</c>, and a secret protection configuration selects its root key wrapper by
/// any registered name.
/// </summary>
// See ADR-1260.
[PublicAPI]
public static class KeyWrapperNames
{
    /// <summary>
    /// Contains the name of the key wrapper that keeps a random key encryption key in memory for the lifetime of the
    /// process.
    /// </summary>
    public const string Ephemeral = "ephemeral";

    /// <summary>
    /// Contains the name of the key wrapper that reads the key encryption key from a local file.
    /// </summary>
    public const string Local = "local";
}
