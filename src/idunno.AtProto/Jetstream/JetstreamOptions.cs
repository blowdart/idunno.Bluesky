// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json.Serialization;

using Microsoft.Extensions.Logging;

namespace idunno.AtProto.Jetstream;

/// <summary>
/// Configures options for an instance of <see cref="AtProtoJetstream"/>.
/// </summary>
public record JetstreamOptions
{
    /// <summary>
    /// Gets the optional API key used only for HTTP archive access, never for the live WebSocket.
    /// </summary>
    /// <exception cref="ArgumentException">The key is empty or white space.</exception>
    [JsonIgnore]
    public string? ApiKey
    {
        get;

        init
        {
            if (value is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(value);
            }

            field = value;
        }
    }

    /// <summary>
    /// Prints configuration without disclosing the archive API key.
    /// </summary>
    /// <param name="builder">The destination for the printable properties.</param>
    /// <returns><see langword="true"/> when properties were printed.</returns>
    /// <exception cref="ArgumentNullException">The destination is <see langword="null"/>.</exception>
    protected virtual bool PrintMembers(StringBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Append("ApiKey = [redacted], LoggerFactory = ").Append(LoggerFactory)
            .Append(", MeterFactory = ").Append(MeterFactory)
            .Append(", TimeProvider = ").Append(TimeProvider)
            .Append(", ProtocolVersion = ").Append(ProtocolVersion)
            .Append(", UseSpaces = ").Append(UseSpaces)
            .Append(", UseCompression = ").Append(UseCompression)
            .Append(", Dictionary = ").Append(Dictionary)
            .Append(", TaskFactory = ").Append(TaskFactory)
            .Append(", BufferSize = ").Append(BufferSize)
            .Append(", StreamBufferCapacity = ").Append(StreamBufferCapacity)
            .Append(", ReplayLiveBufferCapacity = ").Append(ReplayLiveBufferCapacity)
            .Append(", MaxMessageSize = ").Append(MaxMessageSize)
            .Append(", CloseTimeout = ").Append(CloseTimeout)
            .Append(", SendTimeout = ").Append(SendTimeout)
            .Append(", ArchiveReadTimeout = ").Append(ArchiveReadTimeout)
            .Append(", MaximumConcurrentMessageParsers = ").Append(MaximumConcurrentMessageParsers)
            .Append(", DidHandleResolver = ").Append(DidHandleResolver);
        return true;
    }

    /// <summary>
    /// Gets the <see cref="IDidHandleResolver"/>, if any, whose cached handle for a DID is invalidated when an <c>#identity</c> event is received.
    /// </summary>
    /// <value>A DID handle resolver, or <see langword="null"/> to not invalidate any handles. The default is <see langword="null"/>.</value>
    /// <remarks>
    /// <para>The resolver is not disposed by the jetstream. Events from a jetstream's archive also invalidate handles.</para>
    /// <para>A malicious server can send an <c>#identity</c> event before each event for a DID so its handle is never cached.</para>
    /// </remarks>
    public IDidHandleResolver? DidHandleResolver { get; init; }

    /// <summary>
    /// Gets or sets the <see cref="ILoggerFactory"/>, if any, to use when creating loggers.
    /// </summary>
    public ILoggerFactory? LoggerFactory { get; set; }

    /// <summary>
    /// Gets or sets the <see cref="IMeterFactory"/>, if any, to use when creating meters.
    /// </summary>
    public IMeterFactory? MeterFactory { get; set; }

    /// <summary>
    /// Gets the provider used for Jetstream time reads and timed waits.
    /// </summary>
    /// <value>The time provider. The default is <see cref="TimeProvider.System"/>.</value>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    ///   The provider times reconnection, receive failure and archive retry delays, archive read timeouts, and the
    ///   <see cref="CloseTimeout"/> and <see cref="SendTimeout"/> deadlines for close handshakes, close replies and
    ///   options update messages. The synchronous wait for an in-flight connection attempt during disposal is bounded by
    ///   <see cref="CloseTimeout"/> using the system clock, so disposal cannot block on a provider which never advances.
    /// </para>
    /// </remarks>
    public TimeProvider TimeProvider
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = TimeProvider.System;

    /// <summary>
    /// Gets the version of the jetstream protocol to use. Defaults to <see cref="JetstreamProtocolVersion.V2"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is not a defined <see cref="JetstreamProtocolVersion"/>.</exception>
    /// <remarks>
    /// <para>The version decides the endpoint connected to, the parameters the filters and cursor are sent in, and the
    /// shape of the messages the server sends, so it has to match the server being connected to.</para>
    /// </remarks>
    public JetstreamProtocolVersion ProtocolVersion
    {
        get;

        init
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown jetstream protocol version.");
            }

            field = value;
        }
    } = JetstreamProtocolVersion.V2;

    /// <summary>
    /// Gets a flag indicating whether to connect to the private endpoints of a <c>jetstream-spaces</c> sidecar. Defaults to <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// <para>When set the live stream, compression dictionary and archive use the <c>network.bsky.jetstream.spaces</c>
    /// endpoints, the archive is read without an API key, <see cref="AtProtoJetstream.SpaceTypeFilter"/> and
    /// <see cref="JetStreamEventKind.Scope"/> filters can be used, and archive segments can use format version 2.
    /// Requires <see cref="JetstreamProtocolVersion.V2"/> and an explicit service URI, because there is no public Spaces service.</para>
    /// <para>The sidecar's event and archive endpoints serve the private data of the spaces it manages without any
    /// authentication, so only connect to a sidecar over a trusted network.</para>
    /// </remarks>
    public bool UseSpaces { get; init; }

    /// <summary>
    /// Gets a flag indicating whether the underlying WebSocket should use compression. Defaults to <see langword="true"/>.
    /// </summary>
    /// <remarks>
    /// <para>With <see cref="JetstreamProtocolVersion.V1"/> messages are decompressed with <see cref="Dictionary"/>.
    /// With <see cref="JetstreamProtocolVersion.V2"/> the server's current dictionary is downloaded from it when
    /// connecting, and downloaded again if the server has since replaced it.</para>
    /// </remarks>
    public bool UseCompression { get; init; } = true;

    /// <summary>
    /// Gets the dictionary to use for zst decompression with <see cref="JetstreamProtocolVersion.V1"/>.
    /// </summary>
    /// <remarks>
    /// <para>Not used with <see cref="JetstreamProtocolVersion.V2"/>, which downloads the dictionary from the server.</para>
    /// <para>Copied on the way in and on the way out. The dictionary is handed to native code each time a message is
    /// decompressed, so a caller which held on to the array it supplied could otherwise change what that code reads
    /// whilst it is reading it.</para>
    /// </remarks>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "Used as an array by zst")]
    [SuppressMessage("Major Code Smell", "S2365:Properties should not make collection or array copies", Justification = "The copies are what stop a caller changing the dictionary whilst native code is reading it.")]
    public byte[]? Dictionary
    {
        get => field is null ? null : (byte[])field.Clone();

        init => field = value is null ? null : (byte[])value.Clone();
    } = Resource.zstDictionary;

    /// <summary>
    /// Gets the TaskFactory to use when creating new tasks.
    /// </summary>
    public TaskFactory TaskFactory { get; init; } = new TaskFactory(TaskScheduler.Default);

    /// <summary>
    /// Gets the size, in bytes, of each block read from the web socket. Defaults to 8096 bytes (8 KB).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is less than or equal to zero.</exception>
    /// <remarks>
    /// <para>
    ///   This is the size of the buffer a single read fills, not a limit on anything. A message larger than this is read in
    ///   several blocks and reassembled. The limit on how large a message may be is <see cref="MaxMessageSize"/>.
    /// </para>
    /// </remarks>
    public int BufferSize
    {
        get;

        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);

            field = value;
        }
    } = 8096;

    /// <summary>
    /// Gets the maximum number of decoded events queued by live async enumeration.
    /// </summary>
    /// <value>A positive event count. The default is 1,024.</value>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than or equal to zero.</exception>
    /// <remarks>
    /// <para>Applies only to <see cref="AtProtoJetstream.StreamAsync"/> and excludes the event already yielded.
    /// A full queue asynchronously pauses receiving. The capacity is captured when the queue is created;
    /// an active queue cannot be resized. <see cref="ReplayLiveBufferCapacity"/> configures replay separately.
    /// Unlike <see cref="BufferSize"/> and <see cref="MaxMessageSize"/>, this counts events, not bytes.</para>
    /// <para>A larger queue absorbs temporary bursts at increased, variable memory cost. Backpressure prevents
    /// local queue overflow, but cannot guarantee a permanently slow consumer keeps up with server retention
    /// or avoids server-side timeouts. Persist durable checkpoints after processing events.</para>
    /// </remarks>
    public int StreamBufferCapacity
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = 1024;

    /// <summary>
    /// Gets the maximum number of decoded events buffered by the live portion of replay.
    /// </summary>
    /// <value>A positive event count. The default is 1,024.</value>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than or equal to zero.</exception>
    /// <remarks>
    /// <para>This includes live-cursor catch-up, not archive download blocks, and is independent of
    /// <see cref="BufferSize"/> and <see cref="MaxMessageSize"/>, which count bytes.
    /// <see cref="StreamBufferCapacity"/> configures live async enumeration separately.</para>
    /// <para>The capacity is captured when each replay live channel is created and cannot resize that channel.
    /// This property is init-only; creating a copy with a different capacity does not change an existing client
    /// or its later replay enumerations. Supply the copy to a new client to use the new capacity.</para>
    /// <para>A larger buffer can absorb bursts or temporary consumer pauses, but cannot fix sustained consumption
    /// slower than incoming traffic. Events have variable memory cost; this count is not a fixed memory budget.
    /// Overflow still drains queued events and recovers from consumed progress without silently dropping events.
    /// Buffering is not durable storage: persist effects before complete checkpoints and tolerate repeated delivery.</para>
    /// </remarks>
    public int ReplayLiveBufferCapacity
    {
        get;

        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);

            field = value;
        }
    } = 1024;

    /// <summary>
    /// Gets the maximum total message size, in bytes. Messages exceeding this limit will be rejected. Defaults to 1 MB.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is less than or equal to zero.</exception>
    /// <remarks>
    /// <para>
    ///   The limit applies to the message itself, so when <see cref="UseCompression"/> is <see langword="true"/> it bounds the
    ///   decompressed message rather than the compressed frame it arrived in. A compressed frame can declare, and expand to, far
    ///   more than it occupies on the wire, so bounding only what was received would place no limit on what is allocated.
    /// </para>
    /// <para>
    ///   It is also sent to the server, which will not send a message larger than this.
    /// </para>
    /// </remarks>
    public int MaxMessageSize
    {
        get;

        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);

            field = value;
        }
    } = WebSocketExtensions.DefaultMaxMessageSize;

    /// <summary>
    /// Gets how long to wait for a server to answer a close handshake before the connection is aborted instead. Defaults to 30 seconds.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is less than or equal to zero.</exception>
    /// <remarks>
    /// <para>
    ///   A graceful close is only complete once the server has replied to it, so without a deadline a server which never replies
    ///   holds the caller of <see cref="AtProtoJetstream.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus, string, CancellationToken)"/>
    ///   for as long as it cares to.
    /// </para>
    /// </remarks>
    public TimeSpan CloseTimeout
    {
        get;

        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);

            field = value;
        }
    } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets how long a single write to the web socket may take before it is abandoned. Defaults to 30 seconds.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is less than or equal to zero.</exception>
    /// <remarks>
    /// <para>
    ///   Writes to a web socket are serialised, because only one may be outstanding at a time. A write to a peer which has
    ///   stopped reading never completes by itself, so without a deadline it holds every later write behind it, including the
    ///   reply which completes a close handshake the server started.
    /// </para>
    /// </remarks>
    public TimeSpan SendTimeout
    {
        get;

        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);

            field = value;
        }
    } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets how long an archive response body may make no progress during a single read. Defaults to 30 seconds.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The timeout is less than or equal to zero or exceeds the timer's maximum duration.</exception>
    /// <remarks><para>This timeout applies to each network read, not to quota pacing or a server's
    /// <c>Retry-After</c> delay. A stalled read is retried from the last byte received within the bounded
    /// archive download resume limit.</para></remarks>
    public TimeSpan ArchiveReadTimeout
    {
        get;

        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, TimeSpan.FromMilliseconds(uint.MaxValue - 1));

            field = value;
        }
    } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets the maximum number of messages which may be parsed at once. Defaults to 64.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is less than or equal to zero.</exception>
    /// <remarks>
    /// <para>
    ///   Messages are parsed away from the loop which reads them, so without a bound a server which sends faster than the parsing
    ///   keeps up with has every message it sends queued behind the ones still being parsed, and nothing stops that queue growing.
    ///   <see cref="MaxMessageSize"/> limits how large a single message may be, not how many of them may be in flight.
    /// </para>
    /// <para>
    ///   Once this many messages are being parsed the jetstream stops reading from the web socket until one of them finishes,
    ///   which is what lets the transport apply back pressure to the server.
    /// </para>
    /// </remarks>
    public int MaximumConcurrentMessageParsers
    {
        get;

        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);

            field = value;
        }
    } = 64;
}
