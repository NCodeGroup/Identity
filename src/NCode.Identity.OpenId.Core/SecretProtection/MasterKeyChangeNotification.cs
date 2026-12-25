// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.SecretProtection;

/// <summary>
/// Names the change notification that announces a change to the master keys of an owner. The message is the owner in
/// the form that <c>SecretOwner.ToString()</c> writes and <c>SecretOwner.TryParse</c> reads; it carries no key
/// material.
/// </summary>
// See ADR-1407.
[PublicAPI]
public static class MasterKeyChangeNotification
{
    /// <summary>
    /// The topic on which a replica announces that the master keys of an owner changed, so that every replica reads
    /// them again.
    /// </summary>
    public const string TopicName = "master-key-changed";
}
