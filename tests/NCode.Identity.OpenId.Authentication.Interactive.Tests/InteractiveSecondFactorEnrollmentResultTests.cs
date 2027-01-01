// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Xunit;

namespace NCode.Identity.OpenId.Authentication.Interactive.Tests;

public sealed class InteractiveSecondFactorEnrollmentResultTests
{
    #region Pending Tests

    [Fact]
    public void Pending_Always_CarriesTheHandleAlone()
    {
        var result = InteractiveSecondFactorEnrollmentResult.Pending("enrollment-1");

        Assert.True(result.IsAccepted);
        Assert.Equal("enrollment-1", result.EnrollmentId);
        Assert.Null(result.CredentialId);
        Assert.Null(result.Error);
    }

    [Fact]
    public void Pending_EmptyHandle_Throws()
    {
        Assert.Throws<ArgumentException>(() =>
            InteractiveSecondFactorEnrollmentResult.Pending(string.Empty)
        );
    }

    #endregion

    #region Enrolled Tests

    [Fact]
    public void Enrolled_Always_CarriesTheCredentialAlone()
    {
        var result = InteractiveSecondFactorEnrollmentResult.Enrolled("credential-1");

        Assert.True(result.IsAccepted);
        Assert.Null(result.EnrollmentId);
        Assert.Equal("credential-1", result.CredentialId);
        Assert.Null(result.Error);
    }

    [Fact]
    public void Enrolled_EmptyIdentifier_Throws()
    {
        Assert.Throws<ArgumentException>(() =>
            InteractiveSecondFactorEnrollmentResult.Enrolled(string.Empty)
        );
    }

    #endregion

    #region Refused Tests

    [Fact]
    public void Refused_Always_CarriesTheErrorAlone()
    {
        var result = InteractiveSecondFactorEnrollmentResult.Refused(
            InteractiveSecondFactorErrors.InvalidCode
        );

        Assert.False(result.IsAccepted);
        Assert.Null(result.EnrollmentId);
        Assert.Null(result.CredentialId);
        Assert.Equal("invalid_code", result.Error);
    }

    [Fact]
    public void Refused_EmptyError_Throws()
    {
        Assert.Throws<ArgumentException>(() =>
            InteractiveSecondFactorEnrollmentResult.Refused(string.Empty)
        );
    }

    #endregion
}
