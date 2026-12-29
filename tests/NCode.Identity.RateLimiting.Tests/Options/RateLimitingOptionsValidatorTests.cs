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
    public void Validate_WhenALimitNamesNoRegisteredDescriptor_FailsNamingItsKeyAndTheSortedRegisteredNames()
    {
        MockDescriptors.Setup(x => x.Contains("api_adress")).Returns(false).Verifiable();
        MockDescriptors
            .Setup(x => x.Names)
            .Returns(new HashSet<string>(StringComparer.Ordinal) { "api_principal", "api_address" })
            .Verifiable();
        var options = new RateLimitingOptions { Limits = { ["api_adress"] = 10 } };

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        var failure = Assert.Single(result.Failures!);
        Assert.Equal(
            "'RateLimiting:Limits:api_adress' names no registered rate limit; the registered rate limits are api_address, api_principal.",
            failure
        );
    }

    [Fact]
    public void Validate_WhenALimitIsSetAndNoDescriptorIsRegistered_FailsSayingNoneIsRegistered()
    {
        MockDescriptors.Setup(x => x.Contains("misspelled")).Returns(false).Verifiable();
        MockDescriptors
            .Setup(x => x.Names)
            .Returns(new HashSet<string>(StringComparer.Ordinal))
            .Verifiable();
        var options = new RateLimitingOptions { Limits = { ["misspelled"] = 10 } };

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        var failure = Assert.Single(result.Failures!);
        Assert.Equal(
            "'RateLimiting:Limits:misspelled' names no registered rate limit; no rate limit is registered.",
            failure
        );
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
