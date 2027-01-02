// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Buffers;
using System.Text;
using System.Text.Json;

using idunno.AtProto.Space;

namespace idunno.AtProto.Jetstream.Spaces;

/// <summary>
/// A request from a <c>jetstream-spaces</c> sidecar for authorization to read a space.
/// </summary>
/// <remarks>
/// <para>Passed to <see cref="IJetstreamSpacesAppBackend.Authorize(JetstreamSpacesAuthorizationRequest, CancellationToken)"/>.
/// Respond at most once, with <see cref="RespondAsync(SpaceDelegationToken, string, string?)"/>, or refuse by returning a
/// <see cref="JetstreamSpacesAuthorizationRefusal"/> from the backend.</para>
/// </remarks>
public sealed class JetstreamSpacesAuthorizationRequest
{
    private const int Open = 0;
    private const int Responding = 1;
    private const int Responded = 2;
    private const int Closed = 3;

    private readonly Func<ReadOnlyMemory<byte>, CancellationToken, Task> _writeResult;
    private readonly CancellationToken _cancellationToken;
    private static readonly UTF8Encoding s_strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private int _state = Open;

    /// <summary>
    /// Creates a new instance of <see cref="JetstreamSpacesAuthorizationRequest"/>.
    /// </summary>
    /// <param name="space">The space the sidecar wants to read.</param>
    /// <param name="excludeGrantIds">The grants the sidecar has already tried.</param>
    /// <param name="writeResult">Writes the encoded result object, returning once it has been written.</param>
    /// <param name="cancellationToken">The request's cancellation token.</param>
    internal JetstreamSpacesAuthorizationRequest(
        SpaceAtUri space,
        IReadOnlyList<string> excludeGrantIds,
        Func<ReadOnlyMemory<byte>, CancellationToken, Task> writeResult,
        CancellationToken cancellationToken)
    {
        Space = space;
        ExcludeGrantIds = excludeGrantIds;
        _writeResult = writeResult;
        _cancellationToken = cancellationToken;
    }

    /// <summary>
    /// Gets the space the sidecar wants to read.
    /// </summary>
    public SpaceAtUri Space { get; }

    /// <summary>
    /// Gets the identifiers of grants the sidecar has already tried for this attempt, which must not be used.
    /// </summary>
    /// <remarks>
    /// <para>Exclusions apply only to this request. Never permanently disable a grant because it appears here.</para>
    /// </remarks>
    public IReadOnlyList<string> ExcludeGrantIds { get; }

    /// <summary>
    /// Gets a flag indicating whether a response has been written.
    /// </summary>
    internal bool HasResponded => Volatile.Read(ref _state) == Responded;

    /// <summary>
    /// Gets a flag indicating whether a response has been started, whether or not it was written.
    /// </summary>
    internal bool HasStartedResponse => Volatile.Read(ref _state) is Responding or Responded;

    /// <summary>
    /// Authorizes the sidecar to read <see cref="Space"/>, sending it a delegation and the grant it was issued under.
    /// </summary>
    /// <param name="delegationToken">A fresh delegation for <see cref="Space"/>, which is consumed.</param>
    /// <param name="grantId">
    /// The identifier of the grant the delegation was issued under. Keep it stable across token refresh, and replace it after new consent.
    /// </param>
    /// <param name="clientAttestation">
    /// A fresh attestation for the space's authority if the application is a confidential OAuth client, otherwise <see langword="null"/>.
    /// </param>
    /// <returns>A task that completes once the response has been written.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="delegationToken"/> or <paramref name="grantId"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="delegationToken"/> is for another space or is larger than 8192 bytes, when <paramref name="grantId"/>
    /// is empty or longer than 256 Unicode code points, or when <paramref name="clientAttestation"/> is empty or larger than 8192 bytes.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a response has already been sent, the request has finished, or <paramref name="delegationToken"/> has expired or already been used.
    /// </exception>
    /// <exception cref="ObjectDisposedException">Thrown when <paramref name="delegationToken"/> has been disposed.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the request's deadline passes or the connection closes.</exception>
    /// <exception cref="System.Net.WebSockets.WebSocketException">Thrown when the response could not be written.</exception>
    /// <remarks>
    /// <para>Call this whilst holding whatever guard protects the checks that the space is in the catalogue and a grant covers
    /// reading it, and keep holding it until this method returns. It only returns once the response has been written.</para>
    /// <para>The delegation is consumed only once the arguments have been checked. If the response cannot be written, the
    /// delegation is lost; do not retry with another. The sidecar will ask again.</para>
    /// </remarks>
    public async Task RespondAsync(SpaceDelegationToken delegationToken, string grantId, string? clientAttestation = null)
    {
        ArgumentNullException.ThrowIfNull(delegationToken);
        ValidateGrantId(grantId);
        ValidateClientAttestation(clientAttestation);

        if (delegationToken.Space != Space)
        {
            throw new ArgumentException("The delegation token is for another space.", nameof(delegationToken));
        }

        switch (Interlocked.CompareExchange(ref _state, Responding, Open))
        {
            case Open:
                break;
            case Closed:
                throw new InvalidOperationException("The request has finished.");
            default:
                throw new InvalidOperationException("A response has already been sent.");
        }

        byte[] result;
        bool prepared = false;
        try
        {
            _cancellationToken.ThrowIfCancellationRequested();
            string token = delegationToken.Consume(Space);
            int tokenSize = GetStrictUtf8ByteCount(token);
            if (tokenSize is <= 0 or > JetstreamSpacesProtocol.MaximumProofSize)
            {
                throw new ArgumentException("The delegation token must be nonempty and no larger than 8192 bytes.", nameof(delegationToken));
            }

            result = EncodeResult(Space, token, grantId, clientAttestation);
            prepared = true;
        }
        finally
        {
            if (!prepared)
            {
                // Nothing was sent, so the application may respond again, or refuse.
                Volatile.Write(ref _state, Open);
            }
        }

        // From here the delegation has been consumed, so a failed write cannot be retried.
        bool written = false;
        try
        {
            await _writeResult(result, _cancellationToken).ConfigureAwait(false);
            written = true;
        }
        finally
        {
            Array.Clear(result);
            Volatile.Write(ref _state, written ? Responded : Closed);
        }
    }

    /// <summary>
    /// Stops any further response. Returns <see langword="true"/> if no response was started, so the caller must send an error.
    /// </summary>
    /// <returns><see langword="true"/> if no response was started.</returns>
    internal bool Close()
    {
        while (true)
        {
            int state = Volatile.Read(ref _state);
            if (state is Responded or Closed)
            {
                return false;
            }

            if (state == Responding)
            {
                // A response is being written, which will finish with the request's cancellation.
                return false;
            }

            if (Interlocked.CompareExchange(ref _state, Closed, Open) == Open)
            {
                return true;
            }
        }
    }

    /// <summary>
    /// Encodes an authorization result object.
    /// </summary>
    /// <param name="space">The space.</param>
    /// <param name="delegationToken">The delegation.</param>
    /// <param name="grantId">The grant identifier.</param>
    /// <param name="clientAttestation">The client attestation, if any.</param>
    /// <returns>The encoded object.</returns>
    /// <exception cref="ArgumentException">Thrown when the encoded object is larger than 64 KiB.</exception>
    internal static byte[] EncodeResult(SpaceAtUri space, string delegationToken, string grantId, string? clientAttestation)
    {
        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("space", space.ToString());
            writer.WriteString("delegationToken", delegationToken);
            writer.WriteString("grantId", grantId);
            if (clientAttestation is not null)
            {
                writer.WriteString("clientAttestation", clientAttestation);
            }

            writer.WriteEndObject();
        }

        byte[] encoded = buffer.WrittenSpan.ToArray();
        buffer.Clear();
        if (encoded.Length > JetstreamSpacesProtocol.MaximumAuthorizationResultSize)
        {
            Array.Clear(encoded);
            throw new ArgumentException("The encoded authorization is larger than 64 KiB.");
        }

        return encoded;
    }

    /// <summary>
    /// Checks a grant identifier is nonempty valid text of at most 256 Unicode code points.
    /// </summary>
    /// <param name="grantId">The grant identifier.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="grantId"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="grantId"/> is empty, too long, or has an unpaired surrogate.</exception>
    private static void ValidateGrantId(string grantId)
    {
        ArgumentException.ThrowIfNullOrEmpty(grantId);

        if (GetStrictUtf8ByteCount(grantId) < 0 || grantId.EnumerateRunes().Count() > JetstreamSpacesProtocol.MaximumGrantIdLength)
        {
            throw new ArgumentException("The grant identifier must be valid text of at most 256 Unicode code points.", nameof(grantId));
        }
    }

    /// <summary>
    /// Checks a client attestation, if there is one, is nonempty valid text of at most 8192 UTF-8 bytes.
    /// </summary>
    /// <param name="clientAttestation">The attestation.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="clientAttestation"/> is empty, too large, or has an unpaired surrogate.</exception>
    private static void ValidateClientAttestation(string? clientAttestation)
    {
        if (clientAttestation is null)
        {
            return;
        }

        int size = GetStrictUtf8ByteCount(clientAttestation);
        if (size is <= 0 or > JetstreamSpacesProtocol.MaximumProofSize)
        {
            throw new ArgumentException("The client attestation must be nonempty valid text of at most 8192 bytes.", nameof(clientAttestation));
        }
    }

    /// <summary>
    /// Gets the UTF-8 size of a string, or -1 if it has an unpaired surrogate and so cannot be encoded without replacement.
    /// </summary>
    /// <param name="value">The string.</param>
    /// <returns>The size in bytes, or -1.</returns>
    internal static int GetStrictUtf8ByteCount(string value)
    {
        try
        {
            return s_strictUtf8.GetByteCount(value);
        }
        catch (EncoderFallbackException)
        {
            return -1;
        }
    }
}
