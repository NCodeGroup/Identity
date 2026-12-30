// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.Dispatch.InProcess;

namespace NCode.Identity.Dispatch;

/// <summary>
/// The closed <see cref="IDispatchJobHandler{TJob}"/> service type of a job type and the delegate that invokes it.
/// </summary>
/// <param name="ServiceType">The closed <see cref="IDispatchJobHandler{TJob}"/> service type to resolve.</param>
/// <param name="Invoker">The delegate that invokes a resolved handler.</param>
// See ADR-1558.
internal sealed record DispatchJobHandlerBinding(Type ServiceType, JobHandlerInvoker Invoker);
