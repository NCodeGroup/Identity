// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.IO.Compression;
using Xunit;

namespace NCode.Identity.Mail.Abstractions.Tests;

public class StreamMailContentTests : BaseTests
{
    private static byte[] Bytes { get; } = [1, 2, 3, 4, 5, 6, 7, 8];

    private static MemoryStream CreateSeekableStream() => new(Bytes);

    private static async ValueTask<DeflateStream> CreateNonSeekableStreamAsync(
        CancellationToken cancellationToken = default
    )
    {
        var compressed = new MemoryStream();
        await using (
            var deflate = new DeflateStream(compressed, CompressionMode.Compress, leaveOpen: true)
        )
            await deflate.WriteAsync(Bytes, cancellationToken);

        compressed.Position = 0;
        return new DeflateStream(compressed, CompressionMode.Decompress);
    }

    private static async ValueTask<byte[]> ReadAllAsync(
        Stream stream,
        CancellationToken cancellationToken
    )
    {
        await using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, cancellationToken);
        return copy.ToArray();
    }

    #region Constructor Tests

    [Fact]
    public async Task Constructor_WithAMediaTypeAndACharset_SetsBoth()
    {
        await using var content = new StreamMailContent(
            CreateSeekableStream(),
            "text/plain",
            "utf-8"
        );

        Assert.Equal("text/plain", content.MediaType);
        Assert.Equal("utf-8", content.Charset);
        Assert.Null(content.TransferEncoding);
    }

    [Theory]
    [InlineData("")]
    [InlineData("text")]
    [InlineData("/plain")]
    [InlineData("text/")]
    [InlineData("text/plain/extra")]
    [InlineData("text/pla;in")]
    [InlineData("text/plain; charset=utf-8")]
    [InlineData("text/pl\r\nain")]
    [InlineData("text/pla\u007Fin")]
    public async Task Constructor_WithAMalformedMediaType_Throws(string mediaType)
    {
        await using var stream = CreateSeekableStream();

        Assert.Throws<ArgumentException>(() => new StreamMailContent(stream, mediaType));
    }

    #endregion

    #region IsReusable Tests

    [Fact]
    public async Task IsReusable_WithASeekableStream_ReturnsTrue()
    {
        await using var content = new StreamMailContent(
            CreateSeekableStream(),
            "application/octet-stream"
        );

        Assert.True(content.IsReusable);
    }

    [Fact]
    public async Task IsReusable_WithANonSeekableStream_ReturnsFalse()
    {
        await using var content = new StreamMailContent(
            await CreateNonSeekableStreamAsync(),
            "application/octet-stream"
        );

        Assert.False(content.IsReusable);
    }

    #endregion

    #region ReadAsStreamAsync Tests

    [Fact]
    public async Task ReadAsStreamAsync_WithASeekableStream_RewindsOnEachRead()
    {
        await using var content = new StreamMailContent(
            CreateSeekableStream(),
            "application/octet-stream"
        );

        var first = await content.ReadAsStreamAsync(CancellationToken.None);
        var firstBytes = await ReadAllAsync(first, CancellationToken.None);
        var second = await content.ReadAsStreamAsync(CancellationToken.None);
        var secondBytes = await ReadAllAsync(second, CancellationToken.None);

        Assert.Equal(Bytes, firstBytes);
        Assert.Equal(Bytes, secondBytes);
    }

    [Fact]
    public async Task ReadAsStreamAsync_WithANonSeekableStreamTwice_Throws()
    {
        await using var content = new StreamMailContent(
            await CreateNonSeekableStreamAsync(),
            "application/octet-stream"
        );

        var stream = await content.ReadAsStreamAsync(CancellationToken.None);
        var bytes = await ReadAllAsync(stream, CancellationToken.None);

        Assert.Equal(Bytes, bytes);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await content.ReadAsStreamAsync(CancellationToken.None)
        );
    }

    [Fact]
    public async Task ReadAsStreamAsync_AfterDisposal_Throws()
    {
        var content = new StreamMailContent(CreateSeekableStream(), "application/octet-stream");
        await content.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
            await content.ReadAsStreamAsync(CancellationToken.None)
        );
    }

    #endregion

    #region LoadIntoBufferAsync Tests

    [Fact]
    public async Task LoadIntoBufferAsync_WithANonSeekableStream_ReadsTheSameBytesTwice()
    {
        await using var content = new StreamMailContent(
            await CreateNonSeekableStreamAsync(),
            "application/octet-stream"
        );

        await content.LoadIntoBufferAsync(CancellationToken.None);
        var first = await content.ReadAsStreamAsync(CancellationToken.None);
        var firstBytes = await ReadAllAsync(first, CancellationToken.None);
        var second = await content.ReadAsStreamAsync(CancellationToken.None);
        var secondBytes = await ReadAllAsync(second, CancellationToken.None);

        Assert.Equal(Bytes, firstBytes);
        Assert.Equal(Bytes, secondBytes);
    }

    [Fact]
    public async Task LoadIntoBufferAsync_Twice_BuffersOnce()
    {
        await using var content = new StreamMailContent(
            await CreateNonSeekableStreamAsync(),
            "application/octet-stream"
        );

        await content.LoadIntoBufferAsync(CancellationToken.None);
        var first = await content.ReadAsStreamAsync(CancellationToken.None);
        await content.LoadIntoBufferAsync(CancellationToken.None);
        var second = await content.ReadAsStreamAsync(CancellationToken.None);

        Assert.Same(first, second);
    }

    [Fact]
    public async Task LoadIntoBufferAsync_WithASeekableStream_LeavesTheStreamAsTheSource()
    {
        await using var stream = CreateSeekableStream();
        await using var content = new StreamMailContent(stream, "application/octet-stream");

        await content.LoadIntoBufferAsync(CancellationToken.None);
        var read = await content.ReadAsStreamAsync(CancellationToken.None);

        Assert.Same(stream, read);
    }

    [Fact]
    public async Task LoadIntoBufferAsync_WithANonSeekableStreamThatWasRead_Throws()
    {
        await using var content = new StreamMailContent(
            await CreateNonSeekableStreamAsync(),
            "application/octet-stream"
        );
        await content.ReadAsStreamAsync(CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await content.LoadIntoBufferAsync(CancellationToken.None)
        );
    }

    #endregion

    #region Dispose Tests

    [Fact]
    public void Dispose_Always_DisposesTheStream()
    {
        var stream = CreateSeekableStream();
        var content = new StreamMailContent(stream, "application/octet-stream");

        // The test checks the synchronous Dispose() itself (ADR-1555).
#pragma warning disable NCID0007
        content.Dispose();
        content.Dispose();
#pragma warning restore NCID0007

        Assert.False(stream.CanRead);
    }

    [Fact]
    public async Task DisposeAsync_Always_DisposesTheStream()
    {
        var stream = CreateSeekableStream();
        var content = new StreamMailContent(stream, "application/octet-stream");

        await content.DisposeAsync();
        await content.DisposeAsync();

        Assert.False(stream.CanRead);
    }

    [Fact]
    public async Task DisposeAsync_AfterLoadingIntoABuffer_DisposesTheBuffer()
    {
        var content = new StreamMailContent(
            await CreateNonSeekableStreamAsync(),
            "application/octet-stream"
        );
        await content.LoadIntoBufferAsync(CancellationToken.None);
        var buffer = await content.ReadAsStreamAsync(CancellationToken.None);

        await content.DisposeAsync();

        Assert.False(buffer.CanRead);
    }

    #endregion
}
