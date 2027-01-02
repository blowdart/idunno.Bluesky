// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

#pragma warning disable CS0618 // Verify legacy event assignments alongside new v2 event types.

using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;

using idunno.AtProto.Jetstream;
using idunno.AtProto.Jetstream.Events;

namespace idunno.AtProto.Test;

[ExcludeFromCodeCoverage]
public class JetstreamV2Tests
{
    private const string TestDid = "did:plc:g6ylltenitt4tp27bpwalh7b";
    private const string TypePrefix = "network.bsky.jetstream.subscribeEvents#";

    private static readonly Uri s_server = new("wss://jetstream.example.com");

    private static AtProtoJetstream CreateJetstream(JetstreamProtocolVersion protocolVersion = JetstreamProtocolVersion.V2, bool useCompression = false) =>
        new(uri: s_server, options: new JetstreamOptions { ProtocolVersion = protocolVersion, UseCompression = useCompression, MaxMessageSize = 1024 });

    [Fact]
    public void LegacyCommitImplicitlyConvertsToJetstreamCommitAndBack()
    {
        AtJetstreamCommit legacy = new()
        {
            Operation = JetstreamCommitOperation.Create,
            Collection = new Nsid("app.bsky.feed.post"),
            Rev = "3mpksbjhx5s26",
            RKey = new RecordKey("3mfrqvim56e25"),
            Cid = new Cid("bafyreiahoxao3topglxgvzelhwm6ldqudzmtvtljnlnyndtfvotpvgf6zm")
        };

        JetstreamCommit current = legacy;
        Assert.NotSame(legacy, current);
        Assert.Equal(legacy.Operation, current.Operation);
        Assert.Equal(legacy.Collection, current.Collection);
        Assert.Equal(legacy.Rev, current.Rev);
        Assert.Equal(legacy.RKey, current.RKey);
        Assert.Equal(legacy.Cid, current.Cid);
        Assert.Equal(legacy, current.ToAtJetstreamCommit());
        Assert.Equal(current, JetstreamCommit.FromAtJetstreamCommit(legacy));

        AtJetstreamCommit roundTrip = current;
        Assert.Equal(legacy, roundTrip);
    }

    [Fact]
    public void CommitConversionsPreserveAnExplicitCidWithoutComputingADeferredCid()
    {
        Cid cid = new("bafyreiahoxao3topglxgvzelhwm6ldqudzmtvtljnlnyndtfvotpvgf6zm");
        AtJetstreamCommit legacy = new()
        {
            Operation = JetstreamCommitOperation.Create,
            Collection = new Nsid("app.bsky.feed.post"),
            Rev = "3mpksbjhx5s26",
            RKey = new RecordKey("3mfrqvim56e25"),
            Cid = cid
        };
        legacy.SetDagCborPayload([0]);

        JetstreamCommit current = legacy;
        Assert.Same(cid, current.Cid);
        Assert.False(current.DeferredCid?.IsValueCreated);
        AtJetstreamCommit roundTrip = current;
        Assert.Same(cid, roundTrip.Cid);
        Assert.False(roundTrip.DeferredCid?.IsValueCreated);
    }

    private static string Message(string kind, string body, long sequence = 42) =>
        $$$"""
        {"$type":"message","payload":{"$type":"{{{TypePrefix}}}{{{kind}}}","did":"{{{TestDid}}}","seq":{{{sequence}}},"time":"2026-09-26T00:19:35.411026Z","witnessedAt":"2026-09-26T00:19:35.5Z"{{{body}}}}}
        """;

    [Fact]
    public void TheDefaultProtocolVersionIsV2()
    {
        Assert.Equal(JetstreamProtocolVersion.V2, new JetstreamOptions().ProtocolVersion);
        Assert.Equal(JetstreamProtocolVersion.V2, AtProtoJetstreamBuilder.Create().ProtocolVersion);
    }

    [Fact]
    public void TheDefaultStreamBufferCapacityIs1024()
    {
        Assert.Equal(1024, new JetstreamOptions().StreamBufferCapacity);
        Assert.Equal(1024, AtProtoJetstreamBuilder.Create().StreamBufferCapacity);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void StreamBufferCapacityRejectsNonPositiveValues(int capacity)
    {
        Assert.Throws<ArgumentOutOfRangeException>("value",
            () => new JetstreamOptions { StreamBufferCapacity = capacity });
        Assert.Throws<ArgumentOutOfRangeException>("value",
            () => AtProtoJetstreamBuilder.Create().StreamBufferCapacity = capacity);
        Assert.Throws<ArgumentOutOfRangeException>("streamBufferCapacity",
            () => AtProtoJetstreamBuilder.Create().SetStreamBufferCapacity(capacity));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConstructorsRetainInitOnlyStreamCapacityWhenOptionsAreCopied(bool withHttpClientFactory)
    {
        JetstreamOptions options = new() { StreamBufferCapacity = 3, ReplayLiveBufferCapacity = 7 };
        using AtProtoJetstream jetstream = withHttpClientFactory
            ? new(new RecordingHttpClientFactory(), options: options)
            : new(options: options);
        JetstreamOptions changed = options with { StreamBufferCapacity = 1 };

        Assert.Same(options, jetstream.Options);
        Assert.Equal(3, jetstream.Options.StreamBufferCapacity);
        Assert.Equal(1, changed.StreamBufferCapacity);
        Assert.Equal(7, options.ReplayLiveBufferCapacity);
        Assert.Contains("StreamBufferCapacity = 3", options.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheDefaultReplayLiveBufferCapacityIs1024()
    {
        Assert.Equal(1024, new JetstreamOptions().ReplayLiveBufferCapacity);
        Assert.Equal(1024, AtProtoJetstreamBuilder.Create().ReplayLiveBufferCapacity);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void ReplayLiveBufferCapacityRejectsNonPositiveValues(int capacity)
    {
        Assert.Throws<ArgumentOutOfRangeException>("value",
            () => new JetstreamOptions { ReplayLiveBufferCapacity = capacity });
        Assert.Throws<ArgumentOutOfRangeException>("value",
            () => AtProtoJetstreamBuilder.Create().ReplayLiveBufferCapacity = capacity);
        Assert.Throws<ArgumentOutOfRangeException>("replayLiveBufferCapacity",
            () => AtProtoJetstreamBuilder.Create().SetReplayLiveBufferCapacity(capacity));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConstructorsRetainInitOnlyReplayCapacityWhenOptionsAreCopied(bool withHttpClientFactory)
    {
        JetstreamOptions options = new() { ReplayLiveBufferCapacity = 8192 };
        using AtProtoJetstream jetstream = withHttpClientFactory
            ? new(new RecordingHttpClientFactory(), options: options)
            : new(options: options);
        JetstreamOptions changed = options with { ReplayLiveBufferCapacity = 1 };

        Assert.Same(options, jetstream.Options);
        Assert.Equal(8192, jetstream.Options.ReplayLiveBufferCapacity);
        Assert.Equal(1, changed.ReplayLiveBufferCapacity);
        Assert.Equal(new JetstreamOptions().BufferSize, options.BufferSize);
        Assert.Equal(new JetstreamOptions().MaxMessageSize, options.MaxMessageSize);
    }

    [Fact]
    public void OptionsDiagnosticsKeepConfigurationButRedactApiKey()
    {
        JetstreamOptions options = new()
        {
            ApiKey = "private-test-key",
            ProtocolVersion = JetstreamProtocolVersion.V1,
            UseCompression = false,
            BufferSize = 4096,
            MaxMessageSize = 8192,
            ReplayLiveBufferCapacity = 123
        };

        string printed = options.ToString();
        Assert.Contains("ApiKey = [redacted]", printed, StringComparison.Ordinal);
        Assert.DoesNotContain("private-test-key", printed, StringComparison.Ordinal);
        Assert.Contains("ProtocolVersion = V1", printed, StringComparison.Ordinal);
        Assert.Contains("UseCompression = False", printed, StringComparison.Ordinal);
        Assert.Contains("BufferSize = 4096", printed, StringComparison.Ordinal);
        Assert.Contains("ReplayLiveBufferCapacity = 123", printed, StringComparison.Ordinal);
        Assert.Contains("MaxMessageSize = 8192", printed, StringComparison.Ordinal);
        Assert.Contains("CloseTimeout = ", printed, StringComparison.Ordinal);
        Assert.Contains("SendTimeout = ", printed, StringComparison.Ordinal);
        Assert.Contains("MaximumConcurrentMessageParsers = ", printed, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(JetstreamProtocolVersion.V1, "wss://jetstream1.us-west.bsky.network/")]
    [InlineData(JetstreamProtocolVersion.V2, "wss://jetstream.us-west.bsky.network/")]
    public void TheBuilderDefaultServiceMatchesTheProtocolVersion(JetstreamProtocolVersion protocolVersion, string expected)
    {
        AtProtoJetstreamBuilder builder = AtProtoJetstreamBuilder.Create().UseProtocolVersion(protocolVersion);

        Assert.Equal(new Uri(expected), builder.Service);
    }

    [Fact]
    public void AnExplicitServiceIsKeptWhenTheProtocolVersionChanges()
    {
        AtProtoJetstreamBuilder builder = AtProtoJetstreamBuilder.Create()
            .ConnectTo(s_server)
            .UseProtocolVersion(JetstreamProtocolVersion.V1);

        Assert.Equal(s_server, builder.Service);
    }

    [Fact]
    public void AnUndefinedProtocolVersionIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new JetstreamOptions { ProtocolVersion = (JetstreamProtocolVersion)3 });
        Assert.Throws<ArgumentOutOfRangeException>(() => AtProtoJetstreamBuilder.Create().UseProtocolVersion((JetstreamProtocolVersion)0));
    }

    [Fact]
    public void TheBuilderAppliesTheKindFilter()
    {
        using AtProtoJetstream jetstream = AtProtoJetstreamBuilder.Create()
            .FilterTo([JetStreamEventKind.Identity, JetStreamEventKind.Sync, JetStreamEventKind.Identity])
            .Build();

        Assert.Equal([JetStreamEventKind.Identity, JetStreamEventKind.Sync], jetstream.KindFilter);
    }

    [Fact]
    public void TheBuilderRejectsAKindFilterForV1()
    {
        AtProtoJetstreamBuilder builder = AtProtoJetstreamBuilder.Create()
            .UseProtocolVersion(JetstreamProtocolVersion.V1)
            .FilterTo([JetStreamEventKind.Identity]);

        Assert.Throws<NotSupportedException>(builder.Build);
    }

    [Fact]
    public void FilteringOnAnNsidStillFiltersOnCollections()
    {
        using AtProtoJetstream jetstream = AtProtoJetstreamBuilder.Create()
            .FilterTo([new Nsid("app.bsky.feed.post")])
            .Build();

        Assert.Equal([new CollectionSelector("app.bsky.feed.post")], jetstream.CollectionFilter);
        Assert.Empty(jetstream.SpaceTypeFilter);
    }

    [Fact]
    public void TheBuilderConfiguresSpacesMode()
    {
        using AtProtoJetstream jetstream = AtProtoJetstreamBuilder.Create()
            .ConnectTo(s_server)
            .UseSpaces()
            .FilterTo([JetStreamEventKind.Commit, JetStreamEventKind.Scope])
            .FilterToSpaceTypes([new Nsid("app.bsky.bookmark")])
            .Build();

        Assert.True(jetstream.Options.UseSpaces);
        Assert.Equal([JetStreamEventKind.Commit, JetStreamEventKind.Scope], jetstream.KindFilter);
        Assert.Equal([new Nsid("app.bsky.bookmark")], jetstream.SpaceTypeFilter);
    }

    [Fact]
    public void TheBuilderCanTurnSpacesModeOff()
    {
        AtProtoJetstreamBuilder builder = AtProtoJetstreamBuilder.Create()
            .ConnectTo(s_server)
            .UseSpaces()
            .UseSpaces(false);

        Assert.False(builder.EnableSpaces);

        using AtProtoJetstream jetstream = builder.Build();

        Assert.False(jetstream.Options.UseSpaces);
    }

    [Fact]
    public void TheBuilderRejectsSpacesModeWithoutAServiceOrOnV1()
    {
        Assert.Throws<InvalidOperationException>(AtProtoJetstreamBuilder.Create().UseSpaces().Build);
        Assert.Throws<InvalidOperationException>(AtProtoJetstreamBuilder.Create()
            .ConnectTo(s_server)
            .UseProtocolVersion(JetstreamProtocolVersion.V1)
            .UseSpaces()
            .Build);
    }

    [Fact]
    public void TheBuilderRejectsSpacesFiltersOutsideSpacesMode()
    {
        Assert.Throws<NotSupportedException>(AtProtoJetstreamBuilder.Create()
            .FilterToSpaceTypes([new Nsid("app.bsky.bookmark")])
            .Build);
        Assert.Throws<InvalidOperationException>(AtProtoJetstreamBuilder.Create()
            .FilterTo([JetStreamEventKind.Scope])
            .Build);
    }

    [Fact]
    public void AKindFilterIsNotSupportedByV1()
    {
        using AtProtoJetstream jetstream = CreateJetstream(JetstreamProtocolVersion.V1);

        Assert.Throws<NotSupportedException>(() => jetstream.KindFilter = [JetStreamEventKind.Commit]);

        jetstream.KindFilter = [];

        Assert.Empty(jetstream.KindFilter);
    }

    [Theory]
    [InlineData(JetStreamEventKind.Unknown)]
    [InlineData((JetStreamEventKind)99)]
    public void AKindFilterRejectsKindsWhichCannotBeFilteredOn(JetStreamEventKind kind)
    {
        using AtProtoJetstream jetstream = CreateJetstream();

        Assert.Throws<ArgumentException>(() => jetstream.KindFilter = [kind]);
    }

    [Fact]
    public void V2FiltersAreLimitedToWhatTheServerAccepts()
    {
        using AtProtoJetstream jetstream = CreateJetstream();

        CollectionSelector[] collections = [.. Enumerable.Range(0, AtProtoJetstream.MaximumV2Collections + 1).Select(i => new CollectionSelector($"com.example.c{i}"))];

        Assert.Throws<ArgumentException>(() => jetstream.CollectionFilter = collections);

        jetstream.CollectionFilter = collections[..AtProtoJetstream.MaximumV2Collections];

        Assert.Equal(AtProtoJetstream.MaximumV2Collections, jetstream.CollectionFilter.Count);

        Assert.Throws<ArgumentException>(() => new AtProtoJetstream(
            uri: s_server,
            collections: collections));
    }

    [Fact]
    public void V1FiltersAreNotLimited()
    {
        using AtProtoJetstream jetstream = CreateJetstream(JetstreamProtocolVersion.V1);

        CollectionSelector[] collections = [.. Enumerable.Range(0, AtProtoJetstream.MaximumV2Collections + 1).Select(i => new CollectionSelector($"com.example.c{i}"))];

        jetstream.CollectionFilter = collections;

        Assert.Equal(collections.Length, jetstream.CollectionFilter.Count);
    }

    [Theory]
    [InlineData(JetstreamProtocolVersion.V1, false, 0u, "wss://jetstream.example.com/subscribe?wantedCollections=app.bsky.feed.post&wantedDids=did%3aplc%3ag6ylltenitt4tp27bpwalh7b&cursor=5&maxMessageSizeBytes=1024")]
    [InlineData(JetstreamProtocolVersion.V1, true, 0u, "wss://jetstream.example.com/subscribe?wantedCollections=app.bsky.feed.post&wantedDids=did%3aplc%3ag6ylltenitt4tp27bpwalh7b&cursor=5&compress=true&maxMessageSizeBytes=1024")]
    [InlineData(JetstreamProtocolVersion.V2, false, 0u, "wss://jetstream.example.com/xrpc/network.bsky.jetstream.subscribeEvents?collections=app.bsky.feed.post&dids=did%3aplc%3ag6ylltenitt4tp27bpwalh7b&kinds=commit&kinds=sync&cursor=5&maxMessageSizeBytes=1024")]
    [InlineData(JetstreamProtocolVersion.V2, true, 20260811u, "wss://jetstream.example.com/xrpc/network.bsky.jetstream.subscribeEvents?collections=app.bsky.feed.post&dids=did%3aplc%3ag6ylltenitt4tp27bpwalh7b&kinds=commit&kinds=sync&cursor=5&zstdDictionary=20260811&maxMessageSizeBytes=1024")]
    public void TheSubscriptionUriMatchesTheProtocolVersion(JetstreamProtocolVersion protocolVersion, bool useCompression, uint dictionaryId, string expected)
    {
        using AtProtoJetstream jetstream = CreateJetstream(protocolVersion, useCompression);

        JetStreamEventKind[] kinds = protocolVersion == JetstreamProtocolVersion.V2 ? [JetStreamEventKind.Commit, JetStreamEventKind.Sync] : [];

        Uri uri = jetstream.BuildSubscriptionUri(
            s_server,
            cursor: 5,
            collections: [new Nsid("app.bsky.feed.post")],
            dids: [new Did(TestDid)],
            kinds: kinds,
            dictionaryId: dictionaryId);

        Assert.Equal(expected, uri.AbsoluteUri, ignoreCase: true);
    }

    [Theory]
    [InlineData(JetstreamProtocolVersion.V1, "wss://jetstream.example.com/subscribe?wantedCollections=app.bsky.feed.*&maxMessageSizeBytes=1024")]
    [InlineData(JetstreamProtocolVersion.V2, "wss://jetstream.example.com/xrpc/network.bsky.jetstream.subscribeEvents?collections=app.bsky.feed.*&maxMessageSizeBytes=1024")]
    public void AWildcardCollectionReachesTheSubscriptionUri(JetstreamProtocolVersion protocolVersion, string expected)
    {
        using AtProtoJetstream jetstream = CreateJetstream(protocolVersion);

        Uri uri = jetstream.BuildSubscriptionUri(
            s_server,
            cursor: null,
            collections: [new CollectionSelector("app.bsky.feed.*")],
            dids: [],
            kinds: [],
            dictionaryId: 0);

        Assert.Equal(expected, uri.AbsoluteUri, ignoreCase: true);
    }

    [Fact]
    public void ACollectionFilterWithKindsWhichExcludeCommitsIsRejected()
    {
        using AtProtoJetstream jetstream = CreateJetstream();

        Assert.Throws<InvalidOperationException>(() => jetstream.BuildSubscriptionUri(
            s_server,
            cursor: null,
            collections: [new Nsid("app.bsky.feed.post")],
            dids: [],
            kinds: [JetStreamEventKind.Identity],
            dictionaryId: 0));
    }

    [Fact]
    public void ADictionaryIdIsReadFromItsHeader()
    {
        byte[] dictionary = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(dictionary, 0xEC30A437);
        BinaryPrimitives.WriteUInt32LittleEndian(dictionary.AsSpan(4), 20260811);

        Assert.Equal(20260811u, AtProtoJetstream.ParseDictionaryId(dictionary));
    }

    [Theory]
    [InlineData(new byte[] { 0x37, 0xA4, 0x30 })]
    [InlineData(new byte[] { 0, 0, 0, 0, 1, 0, 0, 0 })]
    [InlineData(new byte[] { 0x37, 0xA4, 0x30, 0xEC, 0, 0, 0, 0 })]
    public void AMalformedDictionaryIsRejected(byte[] dictionary)
    {
        Assert.Throws<InvalidDataException>(() => AtProtoJetstream.ParseDictionaryId(dictionary));
    }

    [Theory]
    [InlineData("wss://jetstream.example.com/xrpc/x?a=1", "https://jetstream.example.com/xrpc/x?a=1")]
    [InlineData("ws://localhost:1234/xrpc/x", "http://localhost:1234/xrpc/x")]
    public void AWebSocketUriIsConvertedToHttp(string uri, string expected)
    {
        Assert.Equal(new Uri(expected), AtProtoJetstream.ToHttpUri(new Uri(uri)));
    }

    [Fact]
    public void AV2TimestampCursorIsNeverMistakenForASequence()
    {
        using AtProtoJetstream v2 = CreateJetstream();
        using AtProtoJetstream v1 = CreateJetstream(JetstreamProtocolVersion.V1);

        DateTimeOffset recent = new(2026, 9, 26, 0, 0, 0, TimeSpan.Zero);

        Assert.Equal(recent.ToUnixTimeMilliseconds() * 1000, v2.ToCursor(recent));
        Assert.Equal(AtProtoJetstream.TimestampCursorThreshold, v2.ToCursor(DateTimeOffset.UnixEpoch.AddSeconds(1)));
        Assert.Equal(1_000_000, v1.ToCursor(DateTimeOffset.UnixEpoch.AddSeconds(1)));
    }

    [Fact]
    public void AV2CommitIsDerived()
    {
        using AtProtoJetstream jetstream = CreateJetstream();

        string json = Message(
            "commit",
            """
            ,"rev":"3lomhhw5ccf2j","operation":"create","collection":"app.bsky.feed.post","rkey":"3lomhhw4vkn2j","record":{"$type":"app.bsky.feed.post","text":"hi"},"cid":"bafyreihy7s2ofgu7o3cliqgt5qbybcv3w2rmrtvrp52e2uqgtnq4urhm3y","extra":1
            """);

        Assert.True(jetstream.TryDeriveV2Event(json, out AtJetstreamEvent? derivedEvent));

        JetstreamCommitEvent commitEvent = Assert.IsType<JetstreamCommitEvent>(derivedEvent);

        Assert.Equal(JetStreamEventKind.Commit, commitEvent.Kind);
        Assert.Equal(TestDid, commitEvent.Did?.ToString());
        Assert.Equal(42, commitEvent.Sequence);
        Assert.Equal(new DateTimeOffset(2026, 9, 26, 0, 19, 35, 500, TimeSpan.Zero), commitEvent.WitnessedAt);
        Assert.Equal((DateTimeOffset.Parse("2026-09-26T00:19:35.411026Z", CultureInfo.InvariantCulture).UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / TimeSpan.TicksPerMicrosecond, commitEvent.TimeStamp);
        Assert.Equal(JetstreamCommitOperation.Create, commitEvent.Commit.Operation);
        Assert.Equal("app.bsky.feed.post", commitEvent.Commit.Collection.ToString());
        Assert.Equal("3lomhhw4vkn2j", commitEvent.Commit.RKey.ToString());
        Assert.NotNull(commitEvent.Commit.Record);
        Assert.NotNull(commitEvent.Commit.Cid);
        Assert.NotNull(commitEvent.ExtensionData);
        Assert.True(commitEvent.ExtensionData.ContainsKey("extra"));
        Assert.False(commitEvent.ExtensionData.ContainsKey("$type"));
        Assert.Equal(42, jetstream.LastSequence);
    }

    [Fact]
    public void AV2IdentityIsDerived()
    {
        using AtProtoJetstream jetstream = CreateJetstream();

        string json = Message("identity", $$""","identity":{"did":"{{TestDid}}","handle":"example.com","seq":7,"time":"2026-09-26T00:19:35Z"}""");

        Assert.True(jetstream.TryDeriveV2Event(json, out AtJetstreamEvent? derivedEvent));

        JetstreamIdentityEvent identityEvent = Assert.IsType<JetstreamIdentityEvent>(derivedEvent);
        Assert.IsType<JetstreamIdentity>(identityEvent.Identity);

        Assert.Equal("example.com", identityEvent.Identity.Handle?.ToString());
        Assert.Equal(42, identityEvent.Sequence);
    }

    [Fact]
    public void OnlyIdentityEventsInvalidateTheDidHandleResolver()
    {
        RecordingDidHandleResolver resolver = new();
        using AtProtoJetstream jetstream = new(uri: s_server, options: new JetstreamOptions { DidHandleResolver = resolver });

        Assert.True(jetstream.TryDeriveV2Event(
            Message("account", $$""","account":{"active":true,"did":"{{TestDid}}","seq":7,"time":"2026-09-26T00:19:35Z"}"""),
            out AtJetstreamEvent? accountEvent));
        jetstream.InvalidateHandle(accountEvent!);
        Assert.Empty(resolver.Invalidated);

        Assert.True(jetstream.TryDeriveV2Event(
            Message("identity", $$""","identity":{"did":"{{TestDid}}","handle":"example.com","seq":8,"time":"2026-09-26T00:19:35Z"}""", sequence: 43),
            out AtJetstreamEvent? identityEvent));
        jetstream.InvalidateHandle(identityEvent!);
        Assert.Equal([new Did(TestDid)], resolver.Invalidated);
    }

    [Fact]
    public void TheBuilderPassesTheDidHandleResolverToTheJetstream()
    {
        RecordingDidHandleResolver resolver = new();
        using AtProtoJetstream jetstream = AtProtoJetstreamBuilder.Create().WithDidHandleResolver(resolver).Build();

        Assert.Same(resolver, jetstream.Options.DidHandleResolver);
        Assert.Contains("DidHandleResolver = ", jetstream.Options.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AV2AccountIsDerived()
    {
        using AtProtoJetstream jetstream = CreateJetstream();

        string json = Message("account", $$""","account":{"did":"{{TestDid}}","active":false,"status":"deactivated","seq":7,"time":"2026-09-26T00:19:35Z"}""");

        Assert.True(jetstream.TryDeriveV2Event(json, out AtJetstreamEvent? derivedEvent));

        JetstreamAccountEvent accountEvent = Assert.IsType<JetstreamAccountEvent>(derivedEvent);

        Assert.False(accountEvent.Account.Active);
        Assert.IsType<JetstreamAccount>(accountEvent.Account);
    }

    [Fact]
    public void AV2SyncIsDerived()
    {
        using AtProtoJetstream jetstream = CreateJetstream();

        string json = Message("sync", $$""","sync":{"did":"{{TestDid}}","rev":"3lomhhw5ccf2j","blocks":{"$bytes":"AQID"},"seq":7,"time":"2026-09-26T00:19:35Z"}""");

        Assert.True(jetstream.TryDeriveV2Event(json, out AtJetstreamEvent? derivedEvent));

        JetstreamSyncEvent syncEvent = Assert.IsType<JetstreamSyncEvent>(derivedEvent);

        Assert.Equal(JetStreamEventKind.Sync, syncEvent.Kind);
        Assert.Equal(TestDid, syncEvent.Sync.Did.ToString());
        Assert.IsType<JetstreamSync>(syncEvent.Sync);
        Assert.Equal("3lomhhw5ccf2j", syncEvent.Sync.Rev);
        Assert.Equal(7, syncEvent.Sync.Sequence);
        Assert.NotNull(syncEvent.Sync.Blocks);
    }

    [Theory]
    // Jetstream encodes $bytes with Go's base64.RawStdEncoding, which omits the '=' padding, and the AT Protocol
    // data model makes the padding optional, so both forms must be accepted.
    [InlineData("AQIDBAU")]
    [InlineData("AQIDBAU=")]
    public void AV2SyncWithUnpaddedBlocksIsDerived(string blocks)
    {
        using AtProtoJetstream jetstream = CreateJetstream();

        string json = Message("sync", $$""","sync":{"did":"{{TestDid}}","rev":"3lomhhw5ccf2j","blocks":{"$bytes":"{{blocks}}"},"seq":7,"time":"2026-09-26T00:19:35Z"}""");

        Assert.True(jetstream.TryDeriveV2Event(json, out AtJetstreamEvent? derivedEvent));

        JetstreamSyncEvent syncEvent = Assert.IsType<JetstreamSyncEvent>(derivedEvent);

        Assert.NotNull(syncEvent.Sync.Blocks);
        Assert.Equal<byte[]>([0x01, 0x02, 0x03, 0x04, 0x05], syncEvent.Sync.Blocks.ToBytes());
    }

    [Theory]
    [InlineData("commit")]
    [InlineData("identity")]
    [InlineData("account")]
    [InlineData("sync")]
    public void AV2EventMissingItsPayloadDoesNotDerive(string kind)
    {
        using AtProtoJetstream jetstream = CreateJetstream();

        Assert.True(jetstream.TryDeriveV2Event(Message(kind, string.Empty), out AtJetstreamEvent? derivedEvent));
        Assert.Null(derivedEvent);
    }

    [Fact]
    public void CapturedSpacesFramesAreDerived()
    {
        using Stream fixture = typeof(JetstreamV2Tests).Assembly.GetManifestResourceStream(
            "idunno.AtProto.Test.Fixtures.JetstreamSpacesFrames.json")
            ?? throw new InvalidOperationException("The captured jetstream-spaces fixture is missing.");
        using JsonDocument capture = JsonDocument.Parse(fixture);
        using AtProtoJetstream jetstream = CreateSpacesJetstream();

        List<AtJetstreamEvent> events = [];
        foreach (JsonElement frame in capture.RootElement.GetProperty("frames").EnumerateArray())
        {
            Assert.True(jetstream.TryDeriveV2Event(frame.GetString()!, out AtJetstreamEvent? derivedEvent));
            events.Add(derivedEvent!);
        }

        Assert.Equal(
            [JetStreamEventKind.Sync, JetStreamEventKind.Commit, JetStreamEventKind.Sync, JetStreamEventKind.Commit,
             JetStreamEventKind.Commit, JetStreamEventKind.Commit, JetStreamEventKind.Scope, JetStreamEventKind.Scope],
            events.Select(e => e.Kind));
        Assert.Equal([1L, 2, 3, 4, 5, 6, 7, 8], events.Select(e => e.Sequence));

        SpaceAtUri space = new("at:space/did:plc:iqt2nd7dycl2upg6qrh2oqkq/com.example.board/3n5za3qu7dmwr");
        Did alice = new("did:plc:iqt2nd7dycl2upg6qrh2oqkq");

        JetstreamSyncEvent sync = Assert.IsType<JetstreamSyncEvent>(events[0]);
        Assert.Equal(space, sync.Space);
        Assert.Equal(alice, sync.Sync.Did);
        Assert.Equal("3n5za3qwf2k26", sync.Sync.Rev);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 3, 12, 47, TimeSpan.Zero).AddTicks(5223029), sync.Sync.TimeStamp);

        JetstreamCommitEvent create = Assert.IsType<JetstreamCommitEvent>(events[1]);
        Assert.Equal(space, create.Space);
        Assert.Equal(alice, create.Did);
        Assert.Equal(JetstreamCommitOperation.Create, create.Commit.Operation);
        Assert.Equal(new Nsid("com.example.note"), create.Commit.Collection);
        Assert.Equal(new RecordKey("3n5za3qvvj2wr"), create.Commit.RKey);
        Assert.NotNull(create.Commit.Cid);
        Assert.Equal("alice: written before sync", create.Commit.Record!.Value.GetProperty("text").GetString());

        JetstreamCommitEvent delete = Assert.IsType<JetstreamCommitEvent>(events[5]);
        Assert.Equal(JetstreamCommitOperation.Delete, delete.Commit.Operation);
        Assert.Null(delete.Commit.Cid);
        Assert.Null(delete.Commit.Record);

        foreach (JetstreamScopeEvent scope in events.Skip(6).Cast<JetstreamScopeEvent>())
        {
            Assert.Equal(space, scope.Space);
            Assert.Equal(JetstreamScopeOperation.RepoRemoved, scope.Operation);
            Assert.Equal("catalogueWithdrawn", scope.Cause);
            Assert.NotNull(scope.Did);
            Assert.NotNull(scope.LastKnownRev);
        }
    }
    private const string SpaceUri = "at:space/did:plc:owner/app.bsky.bookmark/self";

    private static AtProtoJetstream CreateSpacesJetstream() =>
        new(uri: s_server, options: new JetstreamOptions { UseSpaces = true, UseCompression = false, MaxMessageSize = 1024 });

    private static string ScopeMessage(string? did, string body) =>
        $$$"""
        {"$type":"message","payload":{"$type":"{{{TypePrefix}}}scope",{{{(did is null ? "" : $"\"did\":\"{did}\",")}}}"seq":42,"time":"2026-09-26T00:19:35.411026Z","witnessedAt":"2026-09-26T00:19:35.5Z"{{{body}}}}}
        """;

    [Fact]
    public void AV2RepoRemovalScopeEventIsDerived()
    {
        using AtProtoJetstream jetstream = CreateSpacesJetstream();

        string json = ScopeMessage(TestDid, $$""","space":"{{SpaceUri}}","operation":"repoRemoved","cause":"removed","lastKnownRev":"3lomhhw5ccf2j","extra":1""");

        Assert.True(jetstream.TryDeriveV2Event(json, out AtJetstreamEvent? derivedEvent));

        JetstreamScopeEvent scopeEvent = Assert.IsType<JetstreamScopeEvent>(derivedEvent);
        Assert.Equal(JetStreamEventKind.Scope, scopeEvent.Kind);
        Assert.Equal(TestDid, scopeEvent.Did?.Value);
        Assert.Equal(new SpaceAtUri(SpaceUri), scopeEvent.Space);
        Assert.Equal(JetstreamScopeOperation.RepoRemoved, scopeEvent.Operation);
        Assert.Equal("removed", scopeEvent.Cause);
        Assert.Equal("3lomhhw5ccf2j", scopeEvent.LastKnownRev);
        Assert.NotNull(scopeEvent.ExtensionData);
        Assert.True(scopeEvent.ExtensionData.ContainsKey("extra"));
        Assert.False(scopeEvent.ExtensionData.ContainsKey("space"));
        Assert.False(scopeEvent.ExtensionData.ContainsKey("operation"));
    }

    [Theory]
    [InlineData("spaceDeleted", JetstreamScopeOperation.SpaceDeleted, false)]
    [InlineData("spaceArchived", JetstreamScopeOperation.Unknown, false)]
    [InlineData("spaceArchived", JetstreamScopeOperation.Unknown, true)]
    public void AV2ScopeEventWithoutARequiredAuthorIsDerived(string operation, JetstreamScopeOperation expected, bool withAuthor)
    {
        using AtProtoJetstream jetstream = CreateSpacesJetstream();

        string json = ScopeMessage(withAuthor ? TestDid : null, $$""","space":"{{SpaceUri}}","operation":"{{operation}}" """);

        Assert.True(jetstream.TryDeriveV2Event(json, out AtJetstreamEvent? derivedEvent));

        JetstreamScopeEvent scopeEvent = Assert.IsType<JetstreamScopeEvent>(derivedEvent);
        Assert.Equal(expected, scopeEvent.Operation);
        Assert.Equal(withAuthor ? TestDid : null, scopeEvent.Did?.Value);
        Assert.Null(scopeEvent.Cause);
        Assert.Null(scopeEvent.LastKnownRev);
    }

    [Theory]
    [InlineData(null, "repoRemoved", SpaceUri)]
    [InlineData(TestDid, "spaceDeleted", SpaceUri)]
    [InlineData(null, "spaceDeleted", null)]
    [InlineData(null, "spaceDeleted", "not a space")]
    [InlineData(null, "spaceDeleted", SpaceUri + "/did:plc:member/app.bsky.feed.post/rkey")]
    public void AMalformedV2ScopeEventIsRejected(string? did, string operation, string? space)
    {
        using AtProtoJetstream jetstream = CreateSpacesJetstream();

        string spaceProperty = space is null ? "" : $$""","space":"{{space}}" """;
        string json = ScopeMessage(did, $$"""{{spaceProperty}},"operation":"{{operation}}" """);

        Assert.Throws<JsonException>(() => jetstream.TryDeriveV2Event(json, out _));
    }

    [Theory]
    [InlineData("commit", ""","rev":"3lomhhw5ccf2j","operation":"delete","collection":"app.bsky.feed.post","rkey":"3lomhhw4vkn2j" """)]
    [InlineData("identity", ""","identity":{"did":"did:plc:g6ylltenitt4tp27bpwalh7b","seq":7,"time":"2026-09-26T00:19:35Z"}""")]
    [InlineData("account", ""","account":{"did":"did:plc:g6ylltenitt4tp27bpwalh7b","active":true,"seq":7,"time":"2026-09-26T00:19:35Z"}""")]
    [InlineData("sync", ""","sync":{"did":"did:plc:g6ylltenitt4tp27bpwalh7b","rev":"3lomhhw5ccf2j","blocks":{"$bytes":"AQID"},"seq":7,"time":"2026-09-26T00:19:35Z"}""")]
    public void AV2EventOtherThanScopeWithoutADidIsRejected(string kind, string body)
    {
        using AtProtoJetstream jetstream = CreateJetstream();

        string json = Message(kind, body).Replace($"\"did\":\"{TestDid}\",\"seq\"", "\"seq\"", StringComparison.Ordinal);

        Assert.Throws<JsonException>(() => jetstream.TryDeriveV2Event(json, out _));
    }

    [Theory]
    [InlineData("commit", ""","rev":"3lomhhw5ccf2j","operation":"delete","collection":"app.bsky.feed.post","rkey":"3lomhhw4vkn2j" """)]
    [InlineData("sync", ""","sync":{"did":"did:plc:g6ylltenitt4tp27bpwalh7b","rev":"3lomhhw5ccf2j","blocks":{"$bytes":"AQID"},"seq":7,"time":"2026-09-26T00:19:35Z"}""")]
    public void AV2SpaceIsParsedStrictly(string kind, string body)
    {
        using AtProtoJetstream jetstream = CreateSpacesJetstream();

        Assert.True(jetstream.TryDeriveV2Event(Message(kind, body + $$""","space":"{{SpaceUri}}" """), out AtJetstreamEvent? derivedEvent));
        SpaceAtUri? space = derivedEvent switch
        {
            JetstreamCommitEvent commit => commit.Space,
            JetstreamSyncEvent sync => sync.Space,
            _ => throw new InvalidOperationException("Unexpected event type.")
        };
        Assert.Equal(new SpaceAtUri(SpaceUri), space);
        Assert.False(derivedEvent.ExtensionData?.ContainsKey("space"));

        Assert.Throws<JsonException>(() => jetstream.TryDeriveV2Event(Message(kind, body + ""","space":"not a space" """, sequence: 43), out _));
    }

    [Fact]
    public void SpacesModeNeedsAV2JetstreamAndAnExplicitUri()
    {
        Assert.Throws<ArgumentException>("options", () => new AtProtoJetstream(
            uri: s_server,
            options: new JetstreamOptions { UseSpaces = true, ProtocolVersion = JetstreamProtocolVersion.V1 }));
        Assert.Throws<ArgumentException>("uri", () => new AtProtoJetstream(
            options: new JetstreamOptions { UseSpaces = true }));
    }

    [Fact]
    public void ScopeEventsCanOnlyBeFilteredOnInSpacesMode()
    {
        using AtProtoJetstream jetstream = CreateJetstream();
        using AtProtoJetstream spaces = CreateSpacesJetstream();

        Assert.Throws<ArgumentException>(() => jetstream.KindFilter = [JetStreamEventKind.Scope]);

        spaces.KindFilter = [JetStreamEventKind.Scope];

        Assert.Equal([JetStreamEventKind.Scope], spaces.KindFilter);
    }

    [Fact]
    public void ASpaceTypeFilterNeedsSpacesModeAndIsLimited()
    {
        using AtProtoJetstream jetstream = CreateJetstream();
        using AtProtoJetstream spaces = CreateSpacesJetstream();
        Nsid[] spaceTypes = [.. Enumerable.Range(0, AtProtoJetstream.MaximumSpaceTypes + 1).Select(i => new Nsid($"com.example.s{i}"))];

        Assert.Throws<NotSupportedException>(() => jetstream.SpaceTypeFilter = [new Nsid("app.bsky.bookmark")]);
        jetstream.SpaceTypeFilter = [];
        Assert.Throws<ArgumentException>(() => spaces.SpaceTypeFilter = spaceTypes);

        spaces.SpaceTypeFilter = spaceTypes[..AtProtoJetstream.MaximumSpaceTypes];

        Assert.Equal(AtProtoJetstream.MaximumSpaceTypes, spaces.SpaceTypeFilter.Count);
    }

    [Fact]
    public void TheSpacesSubscriptionUriUsesTheSpacesNamespaceAndSpaceTypes()
    {
        using AtProtoJetstream jetstream = CreateSpacesJetstream();

        Uri uri = jetstream.BuildSubscriptionUri(
            s_server,
            cursor: 5,
            collections: [],
            dids: [],
            kinds: [JetStreamEventKind.Commit, JetStreamEventKind.Scope],
            dictionaryId: 0,
            spaceTypes: [new Nsid("app.bsky.bookmark"), new Nsid("com.example.group")]);

        Assert.Equal(
            "wss://jetstream.example.com/xrpc/network.bsky.jetstream.spaces.subscribeEvents?kinds=commit&kinds=scope&spaceTypes=app.bsky.bookmark&spaceTypes=com.example.group&cursor=5&maxMessageSizeBytes=1024",
            uri.AbsoluteUri,
            ignoreCase: true);
    }

    [Fact]
    public void AnUnknownV2KindIsRaisedAsUnknown()
    {
        using AtProtoJetstream jetstream = CreateJetstream();

        Assert.True(jetstream.TryDeriveV2Event(Message("labels", ""","labels":[]"""), out AtJetstreamEvent? derivedEvent));

        Assert.NotNull(derivedEvent);
        Assert.Equal(typeof(JetstreamEvent), derivedEvent.GetType());
        Assert.Equal(JetStreamEventKind.Unknown, derivedEvent.Kind);
        Assert.Equal(42, derivedEvent.Sequence);
        Assert.NotNull(derivedEvent.ExtensionData);
        Assert.Equal(TypePrefix + "labels", derivedEvent.ExtensionData["$type"].GetString());
        Assert.True(derivedEvent.ExtensionData.ContainsKey("labels"));
    }

    [Fact]
    public void AnInfoMessageIsRaisedAsInfo()
    {
        using AtProtoJetstream jetstream = CreateJetstream();

        InfoReceivedEventArgs? received = null;
        jetstream.InfoReceived += (sender, e) => received = e;

        string json = $$$"""{"$type":"message","payload":{"$type":"{{{TypePrefix}}}info","name":"OutdatedCursor","message":"cursor clamped"}}""";

        Assert.False(jetstream.TryDeriveV2Event(json, out AtJetstreamEvent? derivedEvent));

        Assert.Null(derivedEvent);
        Assert.NotNull(received);
        Assert.Equal("OutdatedCursor", received.Name);
        Assert.Equal("cursor clamped", received.Message);
        Assert.Null(jetstream.LastSequence);
    }

    [Fact]
    public void AnErrorFrameIsRaisedAsAFault()
    {
        using AtProtoJetstream jetstream = CreateJetstream();

        FaultRaisedEventArgs? received = null;
        jetstream.FaultRaised += (sender, e) => received = e;

        Assert.False(jetstream.TryDeriveV2Event("""{"$type":"error","error":"ConsumerTooSlow","message":"too slow"}""", out AtJetstreamEvent? derivedEvent));

        Assert.Null(derivedEvent);
        Assert.NotNull(received);
        Assert.Equal("ConsumerTooSlow", received.Error);
        Assert.Equal("ConsumerTooSlow: too slow", received.Fault);
    }

    [Theory]
    [InlineData("""{"$type":"other"}""")]
    [InlineData("""{"$type":"message"}""")]
    [InlineData("""{"$type":"message","payload":1}""")]
    [InlineData("""{"did":"did:plc:g6ylltenitt4tp27bpwalh7b","time_us":1,"kind":"identity"}""")]
    public void AFrameWhichIsNotAV2EventDoesNotDerive(string json)
    {
        using AtProtoJetstream jetstream = CreateJetstream();

        Assert.True(jetstream.TryDeriveV2Event(json, out AtJetstreamEvent? derivedEvent));
        Assert.Null(derivedEvent);
    }

    [Fact]
    public void LastSequenceOnlyMovesForwards()
    {
        using AtProtoJetstream jetstream = CreateJetstream();

        Assert.Null(jetstream.LastSequence);

        jetstream.TryDeriveV2Event(Message("labels", string.Empty, sequence: 10), out _);
        jetstream.TryDeriveV2Event(Message("labels", string.Empty, sequence: 5), out _);

        Assert.Equal(10, jetstream.LastSequence);
    }
}
