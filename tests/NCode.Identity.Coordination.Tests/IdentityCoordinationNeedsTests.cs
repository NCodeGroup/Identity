// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Coordination;
using Xunit;

namespace NCode.Identity.Coordination.Tests;

public sealed class IdentityCoordinationNeedsTests
{
    #region All Tests

    [Fact]
    public void All_Always_ListsEachNeedOnce()
    {
        var features = IdentityCoordinationNeeds.All.Select(need => need.Feature).ToList();

        Assert.Equal(features.Count, features.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("identity.second-factor-enrollment", features);
        Assert.Contains("identity.session-proof", features);
    }

    [Fact]
    public void All_Always_KeepsAnEnrollmentAndASessionProofInRecords()
    {
        Assert.Equal(Primitives.Record, IdentityCoordinationNeeds.SecondFactorEnrollment.Primitive);
        Assert.Equal(Primitives.Record, IdentityCoordinationNeeds.SessionProof.Primitive);
    }

    #endregion
}
