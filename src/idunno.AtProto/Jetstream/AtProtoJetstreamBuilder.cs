// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace idunno.AtProto.Jetstream;

/// <summary>
/// A builder to configure and create an instance of <see cref="AtProtoJetstream"/>.
/// </summary>
public sealed class AtProtoJetstreamBuilder
{
    private TimeProvider _timeProvider = System.TimeProvider.System;

    /// <summary>
    /// Gets or sets the optional API key for HTTP archive access.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Creates a new instance of <see cref="AtProtoJetstreamBuilder"/>.
    /// </summary>
    internal AtProtoJetstreamBuilder()
    {
    }

    /// <summary>
    /// Gets or sets the service the agent will initially connect to.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when the value being set is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>If no service has been set this is a Bluesky jetstream server which speaks the <see cref="ProtocolVersion"/> selected.</para>
    /// </remarks>
    public Uri Service
    {
        get => field ?? (ProtocolVersion == JetstreamProtocolVersion.V1 ? AtProtoJetstream.s_defaultV1Uri : AtProtoJetstream.s_defaultV2Uri);

        set
        {
            ArgumentNullException.ThrowIfNull(value);

            field = value;
            _serviceSet = true;
        }
    }

    // Spaces mode has no default service, so Build needs to know whether one was chosen.
    private bool _serviceSet;

    /// <summary>
    /// Gets or sets the version of the jetstream protocol to connect with. Defaults to <see cref="JetstreamProtocolVersion.V2"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the value being set is not a defined <see cref="JetstreamProtocolVersion"/>.</exception>
    public JetstreamProtocolVersion ProtocolVersion
    {
        get;

        set
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            field = value;
        }
    } = JetstreamProtocolVersion.V2;

    /// <summary>
    /// Gets or sets the <see cref="ILoggerFactory"/> to use when creating loggers.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when the value being set is <see langword="null"/>.</exception>
    public ILoggerFactory LoggerFactory
    {
        get;

        set
        {
            ArgumentNullException.ThrowIfNull(value);

            field = value;
        }
    } = NullLoggerFactory.Instance;

    /// <summary>
    /// Gets or sets the <see cref="IMeterFactory"/> to use when creating meters.
    /// </summary>
    public IMeterFactory? MeterFactory { get; set; }

    /// <summary>
    /// Gets or sets the <see cref="IDidHandleResolver"/>, if any, whose cached handle for a DID is invalidated when an <c>#identity</c> event is received.
    /// </summary>
    public IDidHandleResolver? DidHandleResolver { get; set; }

    /// <summary>
    /// Gets or sets a flag indicating whether compression should be used with the stream. Defaults to <see langword="true"/>.
    /// </summary>
    public bool EnableCompression { get; set; } = true;

    /// <summary>
    /// Gets or sets a flag indicating whether to connect to the private endpoints of a <c>jetstream-spaces</c> sidecar. Defaults to <see langword="false"/>.
    /// </summary>
    /// <remarks><para>See <see cref="JetstreamOptions.UseSpaces"/>.</para></remarks>
    public bool EnableSpaces { get; set; }

    /// <summary>
    /// Gets or sets the compression dictionary used by zst decompression when <see cref="EnableCompression"/> is <see langword="true"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when the value being set is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>Copied on the way in and on the way out, so a caller which holds on to the array it supplied cannot change
    /// what the decompressor reads after the jetstream has been built.</para>
    /// </remarks>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "zst expects a dictionary.")]
    [SuppressMessage("Major Code Smell", "S2365:Properties should not make collection or array copies", Justification = "The copies are what stop a caller changing the dictionary whilst native code is reading it.")]
    public byte[] CompressionDictionary
    {
        get => (byte[])field.Clone();

        set
        {
            ArgumentNullException.ThrowIfNull(value);

            field = (byte[])value.Clone();
        }
    } = Resource.zstDictionary;

    /// <summary>
    /// Gets or sets the size, in bytes, of each block read from the web socket.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the value being set is equal to, or less than, zero.</exception>
    /// <remarks>
    /// <para>This is the size of the buffer a single read fills, not a limit on anything. Use <see cref="MaximumTotalMessageSize"/>
    /// to limit how large a message may be.</para>
    /// </remarks>
    public int ReadBufferSize
    {
        get;

        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);

            field = value;
        }
    } = 8096;

    /// <summary>
    /// Gets or sets the maximum number of decoded events queued by live async enumeration.
    /// </summary>
    /// <value>A positive event count. The default is 1,024.</value>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than or equal to zero.</exception>
    /// <remarks>
    /// <para>Copied by <see cref="Build"/> to <see cref="JetstreamOptions.StreamBufferCapacity"/>.
    /// Counts events, not bytes, and does not configure replay. A full queue asynchronously pauses receiving.</para>
    /// </remarks>
    public int StreamBufferCapacity
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = 1024;

    /// <summary>
    /// Gets or sets the maximum number of decoded events buffered by the live portion of replay.
    /// </summary>
    /// <value>A positive event count. The default is 1,024.</value>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than or equal to zero.</exception>
    /// <remarks>
    /// <para>This includes live-cursor catch-up, not archive download blocks or WebSocket bytes.
    /// The value is copied by <see cref="Build"/>; later builder changes do not affect an existing client.
    /// Each replay live channel captures its capacity when created.</para>
    /// <para>Larger buffers use more memory and do not fix sustained slow consumption.
    /// Overflow retains the existing draining and recovery behavior.</para>
    /// </remarks>
    public int ReplayLiveBufferCapacity
    {
        get;

        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);

            field = value;
        }
    } = 1024;

    /// <summary>
    /// Gets or sets the maximum total size of a message the jetstream will accept. Messages exceeding this limit are rejected.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the value being set is equal to, or less than, zero.</exception>
    /// <remarks>
    /// <para>This is also the size sent to the server, which will not send a message larger than it.</para>
    /// </remarks>
    public int MaximumTotalMessageSize
    {
        get;

        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);

            field = value;
        }
    } = WebSocketExtensions.DefaultMaxMessageSize;

    /// <summary>
    /// Gets or sets the maximum number of messages the jetstream will parse at once.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the value being set is equal to, or less than, zero.</exception>
    /// <remarks>
    /// <para>Once this many messages are being parsed the jetstream stops reading from the web socket until one of them
    /// finishes, which is what applies back pressure to a server sending faster than the parsing keeps up with.</para>
    /// </remarks>
    public int MaximumConcurrentMessageParsers
    {
        get;

        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);

            field = value;
        }
    } = 64;

    /// <summary>
    /// Gets or sets how long to wait for a server to answer a close handshake before the connection is aborted instead.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the value being set is equal to, or less than, zero.</exception>
    public TimeSpan CloseTimeout
    {
        get;

        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);

            field = value;
        }
    } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets or sets how long a single write to the web socket may take before it is abandoned.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the value being set is equal to, or less than, zero.</exception>
    public TimeSpan SendTimeout
    {
        get;

        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);

            field = value;
        }
    } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets or sets any <see cref="AtProto.WebSocketOptions"/> to set on the underlying client WebSocket.
    /// </summary>
    public WebSocketOptions? WebSocketOptions { get; set; }

    /// <summary>
    /// Gets or sets a custom <see cref="TaskFactory"/> to use for background message parsing.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when the value being set is <see langword="null"/>.</exception>
    public TaskFactory TaskFactory
    {
        get;

        set
        {
            ArgumentNullException.ThrowIfNull(value);

            field = value;
        }
    } = new TaskFactory(TaskScheduler.Default);

    /// <summary>
    /// Gets or sets any <see cref="Did"/>s to limit commit events to.
    /// </summary>
    [SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "This is meant to be settable.")]
    public ICollection<Did>? DidsToFilterOn { get; set; }

    /// <summary>
    /// Gets or sets the collections, or namespaces ending in <c>.*</c>, to limit commit events to.
    /// </summary>
    [SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "This is meant to be settable.")]
    public ICollection<CollectionSelector>? CollectionsToFilterOn { get; set; }

    /// <summary>
    /// Gets or sets the kinds of event to limit events to.
    /// </summary>
    /// <remarks>
    /// <para>Filtering on event kinds is only supported by <see cref="JetstreamProtocolVersion.V2"/>.</para>
    /// </remarks>
    [SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "This is meant to be settable.")]
    public ICollection<JetStreamEventKind>? KindsToFilterOn { get; set; }

    /// <summary>
    /// Gets or sets the exact space types to limit events to.
    /// </summary>
    /// <remarks>
    /// <para>Only supported when <see cref="EnableSpaces"/> is <see langword="true"/>. See <see cref="AtProtoJetstream.SpaceTypeFilter"/>.</para>
    /// </remarks>
    [SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "This is meant to be settable.")]
    public ICollection<Nsid>? SpaceTypesToFilterOn { get; set; }

    /// <summary>
    /// Gets or sets the <see cref="IHttpClientFactory"/> to use when creating <see cref="HttpClient"/>s.
    /// </summary>
    /// <remarks>
    /// <para>If an <see cref="IHttpClientFactory"/> is set then <see cref="HttpClientOptions"/> will be ignored.</para>
    /// </remarks>
    public IHttpClientFactory? HttpClientFactory { get; set; }

    /// <summary>
    /// Gets or sets the <see cref="AtProto.HttpClientOptions"/> for the jetstream.
    /// </summary>
    public HttpClientOptions? HttpClientOptions { get; set; }

    /// <summary>
    /// Creates a new <see cref="AtProtoJetstreamBuilder"/>.
    /// </summary>
    /// <returns>A new <see cref="AtProtoJetstreamBuilder"/></returns>
    public static AtProtoJetstreamBuilder Create() => new();

    /// <summary>
    /// Sets the jetstream URI the <see cref="AtProtoJetstream"/> instance will connect to.
    /// </summary>
    /// <param name="service">The <see cref="Uri"/> of the service to initially connect to.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="service"/> is <see langword="null"/></exception>
    public AtProtoJetstreamBuilder ConnectTo(Uri service)
    {
        ArgumentNullException.ThrowIfNull(service);

        Service = service;
        return this;
    }

    /// <summary>
    /// Sets the API key for snapshot and replay archive downloads.
    /// </summary>
    /// <param name="apiKey">The raw API key, without a Bearer prefix.</param>
    /// <returns>The same builder for chaining.</returns>
    /// <exception cref="ArgumentException">The key is empty or white space.</exception>
    public AtProtoJetstreamBuilder WithApiKey(string apiKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        ApiKey = apiKey;
        return this;
    }

    /// <summary>
    /// Sets the version of the jetstream protocol the <see cref="AtProtoJetstream"/> instance will connect with.
    /// </summary>
    /// <param name="protocolVersion">The version of the jetstream protocol to connect with.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="protocolVersion"/> is not a defined <see cref="JetstreamProtocolVersion"/>.</exception>
    /// <remarks>
    /// <para>If <see cref="ConnectTo(Uri)"/> has not been called the service connected to is a Bluesky jetstream server which speaks <paramref name="protocolVersion"/>.</para>
    /// </remarks>
    public AtProtoJetstreamBuilder UseProtocolVersion(JetstreamProtocolVersion protocolVersion)
    {
        if (!Enum.IsDefined(protocolVersion))
        {
            throw new ArgumentOutOfRangeException(nameof(protocolVersion));
        }

        ProtocolVersion = protocolVersion;
        return this;
    }

    /// <summary>
    /// Sets the <see cref="ILoggerFactory"/> to use when creating loggers.
    /// </summary>
    /// <param name="logger">The <see cref="ILoggerFactory"/> to use when creating loggers.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="logger"/> is <see langword="null"/></exception>
    public AtProtoJetstreamBuilder WithLoggerFactory(ILoggerFactory logger)
    {
        ArgumentNullException.ThrowIfNull(logger);

        LoggerFactory = logger;
        return this;
    }

    /// <summary>
    /// Sets the <see cref="IMeterFactory"/> to use when creating meters.
    /// </summary>
    /// <param name="meterFactory">The <see cref="IMeterFactory"/> to use when creating loggers.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="meterFactory"/> is <see langword="null"/></exception>
    public AtProtoJetstreamBuilder WithMeterFactory(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);

        MeterFactory = meterFactory;
        return this;
    }

    /// <summary>
    /// Sets the <see cref="IDidHandleResolver"/> whose cached handle for a DID is invalidated when an <c>#identity</c> event is received.
    /// </summary>
    /// <param name="didHandleResolver">The <see cref="IDidHandleResolver"/> to invalidate handles in.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="didHandleResolver"/> is <see langword="null"/>.</exception>
    public AtProtoJetstreamBuilder WithDidHandleResolver(IDidHandleResolver didHandleResolver)
    {
        ArgumentNullException.ThrowIfNull(didHandleResolver);

        DidHandleResolver = didHandleResolver;

        return this;
    }

    /// <summary>
    /// Sets the <see cref="TimeProvider"/> used by the jetstream for time-sensitive operations.
    /// </summary>
    /// <param name="timeProvider">A time provider.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="timeProvider"/> is <see langword="null"/>.</exception>
    public AtProtoJetstreamBuilder WithTimeProvider(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        _timeProvider = timeProvider;

        return this;
    }

    /// <summary>
    /// Configures the <see cref="AtProtoJetstream"/> to use compression
    /// </summary>
    /// <param name="useCompression">A flag indication whether compression should be enabled or not.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    public AtProtoJetstreamBuilder UseCompression(bool useCompression)
    {
        EnableCompression = useCompression;

        return this;
    }

    /// <summary>
    /// Sets the compression dictionary to use when <see cref="EnableCompression"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="compressionDictionary">A byte[] containing a custom zst dictionary.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="compressionDictionary"/> is <see langword="null"/>.</exception>
    public AtProtoJetstreamBuilder WithCompressionDictionary(byte[] compressionDictionary)
    {
        ArgumentNullException.ThrowIfNull(compressionDictionary);

        CompressionDictionary = compressionDictionary;

        return this;
    }

    /// <summary>
    /// Configures a custom <see cref="TaskFactory"/> to use for background message parsing.
    /// </summary>
    /// <param name="taskFactory">A custom <see cref="TaskFactory"/> to use for background message parsing.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="taskFactory"/> is <see langword="null"/>.</exception>
    public AtProtoJetstreamBuilder WithTaskFactory(TaskFactory taskFactory)
    {
        ArgumentNullException.ThrowIfNull(taskFactory);

        TaskFactory = taskFactory;

        return this;
    }

    /// <summary>
    /// Configures the size, in bytes, of each block the <see cref="AtProtoJetstream"/> reads from the web socket.
    /// </summary>
    /// <param name="readBufferSize">The size, in bytes, of each block read from the web socket.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="readBufferSize"/> is equal to, or less than, zero.</exception>
    /// <remarks>
    /// <para>
    ///   This is the size of the buffer a single read fills, not a limit on anything. A message larger than this is read in several
    ///   blocks and reassembled, so setting it does not bound how much a message can allocate. Use <see cref="SetMaximumTotalMessageSize(int)"/>
    ///   for that.
    /// </para>
    /// </remarks>
    public AtProtoJetstreamBuilder SetReadBufferSize(int readBufferSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(readBufferSize);

        ReadBufferSize = readBufferSize;

        return this;
    }

    /// <summary>
    /// Configures the maximum number of decoded events queued by live async enumeration.
    /// </summary>
    /// <param name="streamBufferCapacity">A positive capacity in decoded events, not bytes.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="streamBufferCapacity"/> is less than or equal to zero.</exception>
    /// <remarks>
    /// <para>Copied by <see cref="Build"/> to <see cref="JetstreamOptions.StreamBufferCapacity"/>.
    /// Does not resize active queues or configure replay. Larger buffers absorb bursts at increased memory cost,
    /// but cannot guarantee that a slow consumer keeps up with server retention or avoids server timeouts.</para>
    /// </remarks>
    public AtProtoJetstreamBuilder SetStreamBufferCapacity(int streamBufferCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(streamBufferCapacity);
        StreamBufferCapacity = streamBufferCapacity;

        return this;
    }

    /// <summary>
    /// Configures the maximum number of decoded events buffered by the live portion of replay.
    /// </summary>
    /// <param name="replayLiveBufferCapacity">A positive capacity in decoded events, not bytes.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="replayLiveBufferCapacity"/> is less than or equal to zero.</exception>
    /// <remarks>
    /// <para>The capacity includes live-cursor catch-up, not archive download blocks.
    /// It is copied by <see cref="Build"/> and captured when each replay live channel is created.
    /// Larger buffers use more memory; overflow still drains queued events and recovers from consumed progress.</para>
    /// </remarks>
    public AtProtoJetstreamBuilder SetReplayLiveBufferCapacity(int replayLiveBufferCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(replayLiveBufferCapacity);

        ReplayLiveBufferCapacity = replayLiveBufferCapacity;

        return this;
    }

    /// <summary>
    /// Configures the maximum total size of a message the <see cref="AtProtoJetstream"/> will accept.
    /// </summary>
    /// <param name="maximumTotalMessageSize">The maximum total size, in bytes, of a message the jetstream will accept.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="maximumTotalMessageSize"/> is equal to, or less than, zero.</exception>
    /// <remarks>
    /// <para>
    ///   Messages larger than this are rejected rather than reassembled, so this is the ceiling on how much memory a single message can consume,
    ///   whereas <see cref="SetReadBufferSize(int)"/> configures the size of each chunk read from the socket.
    /// </para>
    /// </remarks>
    public AtProtoJetstreamBuilder SetMaximumTotalMessageSize(int maximumTotalMessageSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumTotalMessageSize);

        MaximumTotalMessageSize = maximumTotalMessageSize;

        return this;
    }

    /// <summary>
    /// Configures the maximum number of messages the <see cref="AtProtoJetstream"/> will parse at once.
    /// </summary>
    /// <param name="maximumConcurrentMessageParsers">The maximum number of messages to parse at once.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="maximumConcurrentMessageParsers"/> is equal to, or less than, zero.</exception>
    /// <remarks>
    /// <para>
    ///   Messages are parsed away from the loop which reads them, so this bounds how many of them may be in flight at once, whereas
    ///   <see cref="SetMaximumTotalMessageSize(int)"/> bounds how large any one of them may be. Once the limit is reached the jetstream
    ///   stops reading from the web socket until a parse finishes.
    /// </para>
    /// </remarks>
    public AtProtoJetstreamBuilder SetMaximumConcurrentMessageParsers(int maximumConcurrentMessageParsers)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumConcurrentMessageParsers);

        MaximumConcurrentMessageParsers = maximumConcurrentMessageParsers;

        return this;
    }

    /// <summary>
    /// Configures how long the <see cref="AtProtoJetstream"/> waits for a server to answer a close handshake.
    /// </summary>
    /// <param name="closeTimeout">How long to wait for a server to answer a close handshake before aborting the connection instead.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="closeTimeout"/> is equal to, or less than, zero.</exception>
    public AtProtoJetstreamBuilder SetCloseTimeout(TimeSpan closeTimeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(closeTimeout, TimeSpan.Zero);

        CloseTimeout = closeTimeout;

        return this;
    }

    /// <summary>
    /// Configures how long a single write to the web socket may take before the <see cref="AtProtoJetstream"/> abandons it.
    /// </summary>
    /// <param name="sendTimeout">How long a single write to the web socket may take before it is abandoned.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="sendTimeout"/> is equal to, or less than, zero.</exception>
    public AtProtoJetstreamBuilder SetSendTimeout(TimeSpan sendTimeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(sendTimeout, TimeSpan.Zero);

        SendTimeout = sendTimeout;

        return this;
    }

    /// <summary>
    /// Sets the <see cref="AtProto.WebSocketOptions"/> to apply to the underlying client WebSocket.
    /// </summary>
    /// <param name="webSocketOptions">The <see cref="AtProto.WebSocketOptions"/> to apply to the underlying client WebSocket.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="webSocketOptions"/> is <see langword="null"/>.</exception>
    public AtProtoJetstreamBuilder WithWebSocketOptions(WebSocketOptions webSocketOptions)
    {
        ArgumentNullException.ThrowIfNull(webSocketOptions);

        WebSocketOptions = webSocketOptions;

        return this;
    }

    /// <summary>
    /// Configures a filter for commit events to only raise events for the specified <paramref name="dids"/>.
    /// </summary>
    /// <param name="dids">The <see cref="Did"/>s to filter on.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="dids"/> is <see langword="null"/>.</exception>
    /// <remarks><para>Can be combined with <see cref="FilterTo(CollectionSelector[])"/>.</para></remarks>
    public AtProtoJetstreamBuilder FilterTo(Did[] dids)
    {
        ArgumentNullException.ThrowIfNull(dids);

        DidsToFilterOn = dids;

        return this;
    }

    /// <summary>
    /// Configures a filter for commit events to only raise events for the specified <paramref name="collections"/>.
    /// </summary>
    /// <param name="collections">The collections, or namespaces ending in <c>.*</c>, to filter on.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="collections"/> is <see langword="null"/>.</exception>
    /// <remarks><para>Can be combined with <see cref="FilterTo(Did[])"/>.</para></remarks>
    public AtProtoJetstreamBuilder FilterTo(CollectionSelector[] collections)
    {
        ArgumentNullException.ThrowIfNull(collections);

        CollectionsToFilterOn = collections;

        return this;
    }

    /// <summary>
    /// Configures a filter to only raise events of the specified <paramref name="kinds"/>.
    /// </summary>
    /// <param name="kinds">The <see cref="JetStreamEventKind"/>s to filter on.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="kinds"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>Filtering on event kinds is only supported by <see cref="JetstreamProtocolVersion.V2"/>.</para>
    /// <para>A collection filter only applies to commit events, so combining one with kinds which do not include
    /// <see cref="JetStreamEventKind.Commit"/> is rejected when connecting.</para>
    /// </remarks>
    public AtProtoJetstreamBuilder FilterTo(JetStreamEventKind[] kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);

        KindsToFilterOn = kinds;

        return this;
    }

    /// <summary>
    /// Configures a filter to only raise events for spaces of the specified <paramref name="spaceTypes"/>.
    /// </summary>
    /// <param name="spaceTypes">The exact space type NSIDs to filter on.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="spaceTypes"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>Filtering on space types is only supported in Spaces mode; see <see cref="UseSpaces"/>. Account and identity
    /// events which are not scoped to a space are always raised.</para>
    /// <para>This is not an overload of <c>FilterTo</c> because <see cref="Nsid"/> converts implicitly to <see cref="CollectionSelector"/>,
    /// so an overload would change the meaning of existing calls which filter on collections.</para>
    /// </remarks>
    public AtProtoJetstreamBuilder FilterToSpaceTypes(Nsid[] spaceTypes)
    {
        ArgumentNullException.ThrowIfNull(spaceTypes);

        SpaceTypesToFilterOn = spaceTypes;

        return this;
    }

    /// <summary>
    /// Configures whether the <see cref="AtProtoJetstream"/> connects to the private endpoints of a <c>jetstream-spaces</c> sidecar.
    /// </summary>
    /// <param name="useSpaces">A flag indicating whether to connect to a <c>jetstream-spaces</c> sidecar. Defaults to <see langword="true"/>.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <remarks>
    /// <para>Requires <see cref="JetstreamProtocolVersion.V2"/>, and the sidecar's URI to be set with <see cref="ConnectTo(Uri)"/>.
    /// See <see cref="JetstreamOptions.UseSpaces"/>.</para>
    /// </remarks>
    public AtProtoJetstreamBuilder UseSpaces(bool useSpaces = true)
    {
        EnableSpaces = useSpaces;

        return this;
    }

    /// <summary>
    /// Sets the <see cref="IHttpClientFactory"/> to use when creating <see cref="HttpClient"/>s.
    /// </summary>
    /// <param name="httpClientFactory">The <see cref="IHttpClientFactory"/> to use.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="httpClientFactory"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>If an <see cref="IHttpClientFactory"/> is set then <see cref="HttpClientOptions"/> will be ignored.</para>
    /// <para>
    ///   The factory has to have been configured with
    ///   <see cref="ServiceCollectionExtensions.AddAtProtoHttpClient(Microsoft.Extensions.DependencyInjection.IServiceCollection)"/>. Any other
    ///   registration produces a client without the SSRF protections a jetstream would otherwise apply for itself.
    /// </para>
    /// </remarks>
    public AtProtoJetstreamBuilder WithHttpClientFactory(IHttpClientFactory httpClientFactory)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);

        HttpClientFactory = httpClientFactory;

        return this;
    }

    /// <summary>
    /// Sets the <see cref="AtProto.HttpClientOptions"/> the jetstream will use when making HTTP requests.
    /// </summary>
    /// <param name="configure">An action to configure the <see cref="AtProto.HttpClientOptions"/> the jetstream will use when making HTTP requests.</param>
    /// <returns>The same instance of <see cref="AtProtoJetstreamBuilder"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="configure"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// Setting <see cref="HttpClientOptions.CheckCertificateRevocationList"/> to <see langword="false" /> can introduce security vulnerabilities. Only set this value to
    /// <see langword="false"/> if you are using a debugging proxy which does not support CRLs.
    /// </para>
    /// </remarks>
    public AtProtoJetstreamBuilder ConfigureHttpClientOptions(Action<HttpClientOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        HttpClientOptions configuredOptions = new();
        configure(configuredOptions);

        HttpClientOptions = configuredOptions;

        return this;
    }

    /// <summary>
    /// Builds a new instance of <see cref="AtProtoJetstream"/>.
    /// </summary>
    /// <returns>A configured <see cref="AtProtoJetstream"/>.</returns>
    /// <exception cref="ArgumentException">Thrown when the filters are larger than <see cref="ProtocolVersion"/> allows.</exception>
    /// <exception cref="InvalidOperationException">Thrown when <see cref="KindsToFilterOn"/> contains a kind which cannot be filtered on, or when <see cref="EnableSpaces"/> is <see langword="true"/> without a version 2 protocol and a service set with <see cref="ConnectTo(Uri)"/>.</exception>
    /// <exception cref="NotSupportedException">Thrown when <see cref="KindsToFilterOn"/> is not empty and <see cref="ProtocolVersion"/> is <see cref="JetstreamProtocolVersion.V1"/>, or <see cref="SpaceTypesToFilterOn"/> is not empty and <see cref="EnableSpaces"/> is <see langword="false"/>.</exception>
    public AtProtoJetstream Build()
    {
        // Checked before the jetstream is created, so an invalid filter does not leave a jetstream behind to dispose.
        if (EnableSpaces && (ProtocolVersion != JetstreamProtocolVersion.V2 || !_serviceSet))
        {
            throw new InvalidOperationException("Spaces mode needs a version 2 jetstream and the URI of a jetstream-spaces sidecar.");
        }

        if (SpaceTypesToFilterOn is { Count: > 0 })
        {
            if (!EnableSpaces)
            {
                throw new NotSupportedException("Filtering by space type needs Spaces mode.");
            }

            AtProtoJetstream.ValidateSpaceTypes([.. SpaceTypesToFilterOn], nameof(SpaceTypesToFilterOn));
        }

        if (KindsToFilterOn is not null && KindsToFilterOn.Count > 0)
        {
            if (ProtocolVersion == JetstreamProtocolVersion.V1)
            {
                throw new NotSupportedException("Filtering by event kind needs a version 2 jetstream.");
            }

            if (KindsToFilterOn.Any(kind => kind == JetStreamEventKind.Unknown || !Enum.IsDefined(kind)) ||
                (!EnableSpaces && KindsToFilterOn.Contains(JetStreamEventKind.Scope)))
            {
                throw new InvalidOperationException($"{nameof(KindsToFilterOn)} can only contain known event kinds, and only contain scope events in Spaces mode.");
            }
        }

        JetstreamOptions options = new()
        {
            ApiKey = ApiKey,
            ProtocolVersion = ProtocolVersion,
            UseSpaces = EnableSpaces,
            LoggerFactory = LoggerFactory,
            MeterFactory = MeterFactory,
            UseCompression = EnableCompression,
            Dictionary = CompressionDictionary,
            BufferSize = ReadBufferSize,
            StreamBufferCapacity = StreamBufferCapacity,
            ReplayLiveBufferCapacity = ReplayLiveBufferCapacity,
            MaxMessageSize = MaximumTotalMessageSize,
            TaskFactory = TaskFactory,
            CloseTimeout = CloseTimeout,
            SendTimeout = SendTimeout,
            MaximumConcurrentMessageParsers = MaximumConcurrentMessageParsers,
            DidHandleResolver = DidHandleResolver,
            TimeProvider = _timeProvider,
        };

        AtProtoJetstream jetstream;

        if (HttpClientFactory is null)
        {
            jetstream = new AtProtoJetstream(
                uri: Service,
                options: options,
                webSocketOptions: WebSocketOptions,
                httpClientOptions: HttpClientOptions,
                collections: CollectionsToFilterOn,
                dids: DidsToFilterOn);
        }
        else
        {
            jetstream = new AtProtoJetstream(
                httpClientFactory: HttpClientFactory,
                uri: Service,
                options: options,
                webSocketOptions: WebSocketOptions,
                collections: CollectionsToFilterOn,
                dids: DidsToFilterOn);
        }

        if (KindsToFilterOn is not null && KindsToFilterOn.Count > 0)
        {
            jetstream.KindFilter = [.. KindsToFilterOn];
        }

        if (SpaceTypesToFilterOn is { Count: > 0 })
        {
            jetstream.SpaceTypeFilter = [.. SpaceTypesToFilterOn];
        }

        return jetstream;
    }
}
