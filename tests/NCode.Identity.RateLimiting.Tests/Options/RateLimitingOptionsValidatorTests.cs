// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Moq;
using NCode.Identity.RateLimiting.Options;
using Xunit;

namespace NCode.Identity.RateLimiting.Tests.Options;

public sealed class RateLimitingOptionsValidatorTests : BaseTests
{
    private Mock<IRateLimitDescriptorCatalog> MockDescriptors { get; }

    private RateLimitingOptionsValidator Validator { get; }

    public RateLimitingOptionsValidatorTests()
    {
        MockDescriptors = CreateStrictMock<IRateLimitDescriptorCatalog>();
        Validator = new RateLimitingOptionsValidator(MockDescriptors.Object);
    }

    #region Validate Tests

    [Fact]
    public void Validate_WhenNoLimitIsSet_Succeeds()
    {
        var result = Validator.Validate(null, new RateLimitingOptions());

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_WhenEachLimitNamesARegisteredDescriptorAndIsAtLeastOne_Succeeds()
    {
        MockDescriptors.Setup(x => x.Contains("limit")).Returns(true).Verifiable();
        var options = new RateLimitingOptions { Limits = { ["limit"] = 1 } };

        var result = Validator.Validate(null, options);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_WhenALimitNamesNoRegisteredDescriptor_FailsNamingItsKey()
    {
        MockDescriptors.Setup(x => x.Contains("misspelled")).Returns(false).Verifiable();
        var options = new RateLimitingOptions { Limits = { ["misspelled"] = 10 } };

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        var failure = Assert.Single(result.Failures!);
        Assert.Contains("'RateLimiting:Limits:misspelled'", failure, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_WhenALimitIsBelowOne_FailsNamingItsKey(int limit)
    {
        MockDescriptors.Setup(x => x.Contains("limit")).Returns(true).Verifiable();
        var options = new RateLimitingOptions { Limits = { ["limit"] = limit } };

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        var failure = Assert.Single(result.Failures!);
        Assert.Contains("'RateLimiting:Limits:limit'", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_WhenTheOptionsAreNull_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => Validator.Validate(null, null!));
    }

    #endregion
}
