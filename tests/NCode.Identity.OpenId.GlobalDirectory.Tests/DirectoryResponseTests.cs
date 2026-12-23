// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using NCode.Buffers;
using Xunit;

namespace NCode.Identity.OpenId.GlobalDirectory.Tests;

public class DirectoryResponseTests
{
    private const string Fallback = "The directory refused the request.";

    private static string ReadProblemDetail(string json)
    {
        var body = BufferFactory.CreateContiguousBufferWriter(isSensitive: false);
        using var response = new DirectoryResponse(HttpStatusCode.Conflict, body);
        var byteCount = SecureEncoding.UTF8.GetByteCount(json);
        var destination = body.GetSpan(byteCount);
        SecureEncoding.UTF8.GetBytes(json, destination);
        body.Advance(byteCount);
        return response.ReadProblemDetail(Fallback);
    }

    #region ReadProblemDetail Tests

    [Fact]
    public void ReadProblemDetail_WhenTheDetailIsText_ReturnsTheDetail()
    {
        var detail = ReadProblemDetail("""{"detail":"The name is taken."}""");

        Assert.Equal("The name is taken.", detail);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"detail":null}""")]
    [InlineData("""{"detail":""}""")]
    [InlineData("""{"detail":42}""")]
    [InlineData("""["detail"]""")]
    [InlineData("not-json")]
    public void ReadProblemDetail_WhenTheBodyHasNoTextDetail_ReturnsTheFallback(string json)
    {
        var detail = ReadProblemDetail(json);

        Assert.Equal(Fallback, detail);
    }

    #endregion
}
