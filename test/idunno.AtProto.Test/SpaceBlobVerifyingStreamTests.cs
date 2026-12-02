// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Cryptography;

using idunno.AtProto.Space;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace idunno.AtProto.Test;

public class SpaceBlobVerifyingStreamTests
{
    private static readonly byte[] s_blob = [.. Enumerable.Range(0, 1000).Select(value => (byte)value)];
    private static readonly Cid s_blobCid = new(1, 0x55, [0x12, 0x20, .. SHA256.HashData(s_blob)]);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MatchingBytesAreVerifiedOnlyAtEndOfStream(bool asynchronous)
    {
        await using SpaceBlobVerifyingStream stream = new(new MemoryStream(s_blob), s_blobCid);
        byte[] buffer = new byte[7];
        using MemoryStream received = new();

        int read;
        do
        {
            read = asynchronous
                ? await stream.ReadAsync(buffer, TestContext.Current.CancellationToken)
                : stream.Read(buffer, 0, buffer.Length);
            Assert.True(read == 0 || !stream.IsVerified);
            received.Write(buffer, 0, read);
        }
        while (read > 0);

        Assert.True(stream.IsVerified);
        Assert.Equal(s_blob, received.ToArray());
        Assert.Equal(0, stream.Read(buffer, 0, buffer.Length));
    }

    [Fact]
    public void EmptyReadsDoNotEndVerification()
    {
        using SpaceBlobVerifyingStream stream = new(new MemoryStream(s_blob), s_blobCid);

        Assert.Equal(0, stream.Read([], 0, 0));

        Assert.False(stream.IsVerified);
        using MemoryStream received = new();
        stream.CopyTo(received);
        Assert.True(stream.IsVerified);
    }

    [Theory]
    [InlineData("altered")]
    [InlineData("truncated")]
    [InlineData("extended")]
    public async Task MismatchedBytesThrowAtEndOfStreamAndOnEveryLaterRead(string mutation)
    {
        byte[] served = mutation switch
        {
            "altered" => [.. s_blob[..^1], (byte)(s_blob[^1] ^ 0xFF)],
            "truncated" => s_blob[..^1],
            _ => [.. s_blob, 0]
        };
        using FakeLoggerProvider provider = new();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(provider));
        await using SpaceBlobVerifyingStream stream = new(new MemoryStream(served), s_blobCid);
        stream.SetLogger(loggerFactory.CreateLogger(nameof(SpaceBlobVerifyingStreamTests)));

        SpaceRepoVerificationException exception = await Assert.ThrowsAsync<SpaceRepoVerificationException>(
            () => stream.CopyToAsync(Stream.Null, TestContext.Current.CancellationToken));

        Assert.Equal("InvalidSpaceRepo", exception.Code);
        Assert.False(stream.IsVerified);
        Assert.Throws<SpaceRepoVerificationException>(() => stream.Read(new byte[1], 0, 1));
        await Assert.ThrowsAsync<SpaceRepoVerificationException>(
            () => stream.ReadAsync(new byte[1], TestContext.Current.CancellationToken).AsTask());
        FakeLogRecord log = Assert.Single(provider.Collector.GetSnapshot());
        Assert.Equal(3020, log.Id.Id);
        Assert.Contains("InvalidSpaceRepo", log.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DisposingBeforeTheEndLeavesTheBlobUnverifiedAndDisposesTheInnerStream()
    {
        MemoryStream inner = new(s_blob);
        SpaceBlobVerifyingStream stream = new(inner, s_blobCid);
        Assert.Equal(10, stream.Read(new byte[10], 0, 10));

        stream.Dispose();

        Assert.False(stream.IsVerified);
        Assert.False(inner.CanRead);
        Assert.Throws<ObjectDisposedException>(() => stream.Read(new byte[1], 0, 1));
    }

    [Fact]
    public void NonBlobCidsAreRejected()
    {
        Cid dagCbor = Cid.FromDagCbor([0xA0]);
        Cid version0 = new(0, 0x55, [0x12, 0x20, .. SHA256.HashData(s_blob)]);
        Cid sha512 = new(1, 0x55, [0x13, 0x40, .. SHA512.HashData(s_blob)]);

        Assert.Throws<ArgumentException>(() => SpaceBlobVerifyingStream.ThrowIfNotBlobCid(dagCbor));
        Assert.Throws<ArgumentException>(() => SpaceBlobVerifyingStream.ThrowIfNotBlobCid(version0));
        Assert.Throws<ArgumentException>(() => SpaceBlobVerifyingStream.ThrowIfNotBlobCid(sha512));
        SpaceBlobVerifyingStream.ThrowIfNotBlobCid(s_blobCid);
    }
}

