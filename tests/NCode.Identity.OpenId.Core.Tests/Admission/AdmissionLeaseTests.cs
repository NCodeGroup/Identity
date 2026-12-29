// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Moq;
using NCode.Identity.OpenId.Authentication.Admission;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Admission;

public sealed class AdmissionLeaseTests : BaseTests
{
    #region Dispose Tests

    [Fact]
    public void Dispose_WhenDisposedTwice_ExitsOnce()
    {
        var mockGate = CreateStrictMock<IRequestAdmissionGate>();
        mockGate.Setup(x => x.Exit()).Verifiable();
        var lease = new AdmissionLease(mockGate.Object);

        lease.Dispose();
        lease.Dispose();

        mockGate.Verify(x => x.Exit(), Times.Once);
    }

    #endregion
}
