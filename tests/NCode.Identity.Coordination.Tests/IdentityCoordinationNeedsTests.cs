// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Coordination;
using Xunit;

namespace NCode.Identity.Coordination.Tests;

public sealed class IdentityCoordinationNeedsTests
{
    #region All Property Tests

    [Fact]
    public void All_Always_ListsEachNeedOnce()
    {
        var features = IdentityCoordinationNeeds.All.Select(need => need.Feature).ToList();

        Assert.Equal(features.Count, features.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("identity.second-factor-enrollment", features);
        Assert.Contains("identity.session-proof", features);
    }

    #endregion

    #region SecondFactorEnrollment Property Tests

    [Fact]
    public void SecondFactorEnrollment_Always_IsARecord()
    {
        Assert.Equal(Primitives.Record, IdentityCoordinationNeeds.SecondFactorEnrollment.Primitive);
    }

    #endregion

    #region SessionProof Property Tests

    [Fact]
    public void SessionProof_Always_IsARecord()
    {
        Assert.Equal(Primitives.Record, IdentityCoordinationNeeds.SessionProof.Primitive);
    }

    #endregion
}
