// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Represents one signal that jobs may be due, which a drainer takes as a reason to look for them before its poll
/// interval has passed.
/// </summary>
// See ADR-1558.
[PublicAPI]
public readonly record struct DispatchWake;
