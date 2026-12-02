// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Cryptography;

using Microsoft.Extensions.Logging;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>
/// A read-only, forward-only stream that hashes space blob bytes as they are read and, when the underlying stream
/// reaches its end, checks them against the requested raw-codec SHA-256 CID.
/// </summary>
/// <remarks>
/// <para>Bytes are passed to the caller as they arrive, before the CID can be checked. Verification happens only when a
/// read returns end of stream; a mismatch throws <see cref="SpaceRepoVerificationException"/> from that read, and every
/// later read throws again so a failed stream can never appear to end cleanly. Disposing the stream before the end
/// leaves its bytes unverified.</para>
/// </remarks>
internal sealed class SpaceBlobVerifyingStream : Stream
{
    // The multicodec identifier for raw binary content.
    private const ulong RawCodec = 0x55;

    // The multihash identifier for SHA-256.
    private const byte Sha256MultihashCode = 0x12;

    private const string MismatchMessage = "The blob bytes do not match the requested CID.";

    private readonly Stream _inner;
    private readonly byte[] _expectedDigest;
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private ILogger? _logger;
    private VerificationState _state;
    private bool _disposed;

    /// <summary>Creates a stream that verifies <paramref name="inner"/> against <paramref name="cid"/> and takes ownership of it.</summary>
    /// <param name="inner">The unverified blob stream, which is disposed with this stream.</param>
    /// <param name="cid">The raw-codec SHA-256 CID the bytes must match.</param>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="cid"/> is not a CIDv1 raw-codec SHA-256 identifier.</exception>
    internal SpaceBlobVerifyingStream(Stream inner, Cid cid)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(cid);
        ThrowIfNotBlobCid(cid);

        _inner = inner;
        _expectedDigest = [.. cid.Hash.Skip(2)];
    }

    /// <summary>The verification progress of the stream.</summary>
    private enum VerificationState
    {
        /// <summary>The end of the stream has not been reached.</summary>
        Reading,

        /// <summary>The bytes matched the CID.</summary>
        Verified,

        /// <summary>The bytes did not match the CID.</summary>
        Failed
    }

    /// <summary>Gets a value indicating whether every byte has been read and matched the requested CID.</summary>
    internal bool IsVerified => _state == VerificationState.Verified;

    /// <inheritdoc/>
    public override bool CanRead => !_disposed;

    /// <inheritdoc/>
    public override bool CanSeek => false;

    /// <inheritdoc/>
    public override bool CanWrite => false;

    /// <inheritdoc/>
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc/>
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>
    /// Throws if <paramref name="cid"/> is not the form the AT Protocol requires for blobs: CIDv1, raw codec, SHA-256.
    /// </summary>
    /// <param name="cid">The CID to check.</param>
    /// <exception cref="ArgumentException"><paramref name="cid"/> is not a blob CID.</exception>
    internal static void ThrowIfNotBlobCid(Cid cid)
    {
        if (cid.Version != 1 ||
            cid.Codec != RawCodec ||
            cid.Hash.Count != 2 + SHA256.HashSizeInBytes ||
            cid.Hash[0] != Sha256MultihashCode ||
            cid.Hash[1] != SHA256.HashSizeInBytes)
        {
            throw new ArgumentException("A blob CID must be a CIDv1 raw-codec SHA-256 identifier.", nameof(cid));
        }
    }

    /// <summary>Sets the logger that receives a warning if verification fails.</summary>
    /// <param name="logger">The logger.</param>
    internal void SetLogger(ILogger logger) => _logger = logger;

    /// <inheritdoc/>
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc/>
    public override int Read(Span<byte> buffer)
    {
        if (BeginRead(buffer.Length))
        {
            return 0;
        }

        int read = _inner.Read(buffer);
        return EndRead(buffer[..read], buffer.Length);
    }

    /// <inheritdoc/>
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <inheritdoc/>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (BeginRead(buffer.Length))
        {
            return 0;
        }

        int read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        return EndRead(buffer.Span[..read], buffer.Length);
    }

    /// <inheritdoc/>
    public override void Flush()
    {
        // A read-only stream has nothing to flush.
    }

    /// <inheritdoc/>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _inner.Dispose();
            _hash.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc/>
    public override async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            await _inner.DisposeAsync().ConfigureAwait(false);
            _hash.Dispose();
        }

        await base.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>Checks state before a read and reports whether the read should return end of stream without reading.</summary>
    /// <param name="requested">The number of bytes requested.</param>
    /// <returns><see langword="true"/> if the read must return zero without touching the underlying stream.</returns>
    /// <exception cref="ObjectDisposedException">The stream has been disposed.</exception>
    /// <exception cref="SpaceRepoVerificationException">The bytes already failed verification.</exception>
    private bool BeginRead(int requested)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return _state switch
        {
            VerificationState.Failed => throw new SpaceRepoVerificationException(MismatchMessage),
            VerificationState.Verified => true,
            _ => requested == 0
        };
    }

    /// <summary>Hashes the bytes read and, at end of stream, verifies the complete blob.</summary>
    /// <param name="read">The bytes returned by the underlying stream.</param>
    /// <param name="requested">The number of bytes requested, which distinguishes end of stream from an empty read.</param>
    /// <returns>The number of bytes read.</returns>
    /// <exception cref="SpaceRepoVerificationException">The complete blob does not match the CID.</exception>
    private int EndRead(ReadOnlySpan<byte> read, int requested)
    {
        if (!read.IsEmpty)
        {
            _hash.AppendData(read);
            return read.Length;
        }

        if (requested == 0)
        {
            return 0;
        }

        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        _hash.GetHashAndReset(digest);
        if (digest.SequenceEqual(_expectedDigest))
        {
            _state = VerificationState.Verified;
            return 0;
        }

        _state = VerificationState.Failed;
        SpaceRepoVerificationException exception = new(MismatchMessage);
        SpaceMetrics.Default.RecordVerificationFailure(SpaceOperation.GetBlob, exception, _logger);
        throw exception;
    }
}
