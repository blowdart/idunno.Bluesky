using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.AtProto.Jetstream;
using idunno.AtProto.Json;
using idunno.AtProto.Labels;
using idunno.AtProto.Repo;
using idunno.AtProto.Server;
using idunno.AtProto.Space;
using idunno.AtProto.Sync;
using idunno.Bluesky;
using idunno.Bluesky.Actor;
using idunno.Bluesky.Chat;
using idunno.Bluesky.Chat.Actor;
using idunno.Bluesky.Embed;
using idunno.Bluesky.Feed;
using idunno.Bluesky.Feed.Gates;
using idunno.Bluesky.Labeler;
using idunno.Bluesky.Labeler.Storage;
using idunno.Bluesky.Record;
using idunno.Bluesky.RichText;

using Microsoft.Extensions.DependencyInjection;

using (OfflineSpaceWritersHandler writerHandler = new())
using (HttpClient writerClient = new(writerHandler))
{
    SpaceAtUri space = new("at:space/did:web:offline.invalid/app.bsky.bookmark/test");
    AtProtoHttpResult<SpaceCredential> authorization = await AtProtoServer.AuthorizeSpaceSync(
        space: space,
        service: new Uri("https://offline.invalid"),
        httpClient: writerClient);
    if (!authorization.Succeeded)
    {
        throw new InvalidOperationException("The offline space credential was not authorized.");
    }

    using SpaceCredential credential = authorization.Result;
    AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>> writers = await AtProtoServer.ListSpaceWriters(
        space: space,
        credential: credential,
        service: new Uri("https://offline.invalid"),
        httpClient: writerClient);
    if (!writers.Succeeded || writers.Result is not SpaceWriterPage { HasUnknownUpdates: true } page ||
        page.Count != 1 || page.RawUpdates.Count != 2 ||
        page.RawUpdates[0].GetProperty("payload").GetInt32() != 42 ||
        page.RawUpdates[1].GetProperty("$type").GetString() != "com.atproto.space.defs#repoRemoved")
    {
        throw new InvalidOperationException("The offline writer page did not preserve its unknown update.");
    }
}

if (JsonSerializer.Deserialize(""" "takendown" """,
        (JsonTypeInfo<AccountStatus>)AtProtoJsonSerializerOptions.Default.GetTypeInfo(typeof(AccountStatus))) != AccountStatus.Takendown ||
    JsonSerializer.Deserialize("null",
        (JsonTypeInfo<AccountStatus?>)AtProtoJsonSerializerOptions.Default.GetTypeInfo(typeof(AccountStatus?))) is not null ||
    JsonSerializer.Deserialize(""" "future" """,
        (JsonTypeInfo<RepoStatus>)AtProtoJsonSerializerOptions.Default.GetTypeInfo(typeof(RepoStatus))) != RepoStatus.Unknown ||
    JsonSerializer.Deserialize(""" "future" """,
        (JsonTypeInfo<HostStatus>)AtProtoJsonSerializerOptions.Default.GetTypeInfo(typeof(HostStatus))) != HostStatus.Unknown)
{
    throw new InvalidOperationException("The status enum contracts were not preserved.");
}

JsonTypeInfo<SpaceRepoOp> spaceRepoOpInfo =
    (JsonTypeInfo<SpaceRepoOp>)AtProtoJsonSerializerOptions.Default.GetTypeInfo(typeof(SpaceRepoOp));
foreach (string json in new[]
{
    """{"rev":"3k4duaz5vfs2b","collection":"app.bsky.bookmark","rkey":"record","cid":null,"prev":"bafyreidefdycgbfy3oglcb6ism3eqhyp5llsrpzxjsuac2gsy4mtrtx244"}""",
    """{"rev":"3k4duaz5vfs2b","collection":"app.bsky.bookmark","rkey":"record","cid":"bafyreidefdycgbfy3oglcb6ism3eqhyp5llsrpzxjsuac2gsy4mtrtx244","prev":null}"""
})
{
    SpaceRepoOp operation = JsonSerializer.Deserialize(json, spaceRepoOpInfo) ??
        throw new InvalidOperationException("The space operation was not deserialized.");
    string serialized = JsonSerializer.Serialize(operation, spaceRepoOpInfo);
    using JsonDocument document = JsonDocument.Parse(serialized);
    if (!document.RootElement.TryGetProperty("cid", out JsonElement cid) ||
        !document.RootElement.TryGetProperty("prev", out JsonElement prev) ||
        (operation.Cid is null && cid.ValueKind != JsonValueKind.Null) ||
        (operation.Prev is null && prev.ValueKind != JsonValueKind.Null) ||
        JsonSerializer.Deserialize(serialized, spaceRepoOpInfo) is null)
    {
        throw new InvalidOperationException("The space operation did not preserve its required null CID.");
    }
}

JsonTypeInfo<RepoHostingStatus> repoStatusInfo =
    (JsonTypeInfo<RepoHostingStatus>)AtProtoJsonSerializerOptions.Default.GetTypeInfo(typeof(RepoHostingStatus));
RepoHostingStatus futureRepoStatus = JsonSerializer.Deserialize(
    """{"did":"did:plc:abcdefghijklmnopqrstuvwx","active":false,"status":"future-status"}""",
    repoStatusInfo) ?? throw new InvalidOperationException("The repository status was not deserialized.");
RepoHostingStatus? roundTrippedRepoStatus = JsonSerializer.Deserialize(JsonSerializer.Serialize(futureRepoStatus, repoStatusInfo), repoStatusInfo);
if (roundTrippedRepoStatus?.Status != RepoStatus.Unknown || roundTrippedRepoStatus.StatusValue != "future-status")
{
    throw new InvalidOperationException("The repository status wire value was not preserved.");
}

JsonTypeInfo<HostDescription> hostStatusInfo =
    (JsonTypeInfo<HostDescription>)AtProtoJsonSerializerOptions.Default.GetTypeInfo(typeof(HostDescription));
HostDescription futureHostStatus = JsonSerializer.Deserialize(
    """{"hostname":"example.test","status":"future-status"}""",
    hostStatusInfo) ?? throw new InvalidOperationException("The host status was not deserialized.");
HostDescription? roundTrippedHostStatus = JsonSerializer.Deserialize(JsonSerializer.Serialize(futureHostStatus, hostStatusInfo), hostStatusInfo);
if (roundTrippedHostStatus?.Status != HostStatus.Unknown || roundTrippedHostStatus.StatusValue != "future-status")
{
    throw new InvalidOperationException("The host status wire value was not preserved.");
}

JsonTypeInfo<HostedRepository> hostedRepoInfo =
    (JsonTypeInfo<HostedRepository>)AtProtoJsonSerializerOptions.Default.GetTypeInfo(typeof(HostedRepository));
HostedRepository futureHostedRepo = JsonSerializer.Deserialize(
    """{"did":"did:plc:abcdefghijklmnopqrstuvwx","head":"bafyreifeaujt3xylpukpmz6uzw3imishgeqatbtdbdqa5ywoj3ydznz4sm","rev":"3l2k4j5h6g7f8","status":"future-status"}""",
    hostedRepoInfo) ?? throw new InvalidOperationException("The hosted repository was not deserialized.");
HostedRepository? roundTrippedHostedRepo = JsonSerializer.Deserialize(JsonSerializer.Serialize(futureHostedRepo, hostedRepoInfo), hostedRepoInfo);
if (roundTrippedHostedRepo?.Status != RepoStatus.Unknown || roundTrippedHostedRepo.StatusValue != "future-status")
{
    throw new InvalidOperationException("The hosted repository status was not preserved.");
}

JsonTypeInfo<JetstreamAccountEvent> accountInfo =
    (JsonTypeInfo<JetstreamAccountEvent>)AtProtoJsonSerializerOptions.Default.GetTypeInfo(typeof(JetstreamAccountEvent));
JetstreamAccountEvent accountEvent = JsonSerializer.Deserialize(
    """{"did":"did:plc:abcdefghijklmnopqrstuvwx","time_us":1725911162329308,"kind":"account","account":{"did":"did:plc:abcdefghijklmnopqrstuvwx","seq":1,"active":false,"status":"future-status"}}""",
    accountInfo) ?? throw new InvalidOperationException("The Jetstream account event was not deserialized.");
JetstreamAccountEvent? roundTrippedAccount = JsonSerializer.Deserialize(JsonSerializer.Serialize(accountEvent, accountInfo), accountInfo);
if (roundTrippedAccount?.Account.Status != AccountStatus.Unknown || roundTrippedAccount.Account.StatusValue != "future-status")
{
    throw new InvalidOperationException("The Jetstream account status was not preserved.");
}

using (OfflineHttpMessageHandler spaceHandler = new())
using (HttpClient spaceClient = new(spaceHandler))
{
    AtProtoHttpResult<SpaceCredential> authorization = await AtProtoServer.AuthorizeSpaceSync(
        space: new SpaceAtUri("at:space/did:plc:smoke/app.bsky.bookmark/test"),
        service: new Uri("https://offline.invalid"),
        httpClient: spaceClient,
        notify: new SpaceNotificationRegistration(new Uri("https://offline.invalid/notify"), "smoke-secret"));
    if (authorization.Succeeded || authorization.AtErrorDetail?.Error != "NotAuthorized")
    {
        throw new InvalidOperationException("The trimmed space authorization did not preserve its request or endpoint error.");
    }
}
string labelDatabase = Path.Combine(Path.GetTempPath(), $"labeler-smoke-{Guid.NewGuid():N}.db");
try
{
    ServiceCollection labelServices = new();
    labelServices.AddSqliteLabelStorage($"Data Source={labelDatabase}");
    await using ServiceProvider labelProvider = labelServices.BuildServiceProvider();
    ILabelStore store = labelProvider.GetRequiredService<ILabelStore>();
    Did issuer = new("did:plc:smoke-labeler");
    await store.InitializeAsync(issuer);
    using LabelSigningKey signingKey = LabelSigningKey.Generate(LabelSigningCurve.P256);
    SignedLabelSnapshot signed = new(signingKey.CreateLabel(issuer, "did:plc:subject", "spam", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));
    LabelAppendReceipt receipt = await store.AppendAsync("smoke", [signed]);
    LabelStoreState published = await store.PublishAsync();
    LabelPage replay = await store.ReplayAsync(published.StreamId, 0, published.PublishedThrough);
    if (replay.Labels.Count != 1 || replay.Labels[0].Sequence != receipt.FirstSequence ||
        !signed.GetJsonBytes().SequenceEqual(replay.Labels[0].SignedLabel.GetJsonBytes()))
    {
        throw new InvalidOperationException("The trimmed label store did not preserve its signed label.");
    }
}
finally
{
    foreach (string suffix in new[] { string.Empty, "-wal", "-shm" })
    {
        File.Delete(labelDatabase + suffix);
    }
}

const string whitespacePostJson = """
    {
      "text": " ",
      "$type": "app.bsky.feed.post",
      "createdAt": "2026-10-08T15:43:06.08711400Z"
    }
    """;

JsonTypeInfo<Post> postTypeInfo = (JsonTypeInfo<Post>)BlueskyJsonSerializerOptions.Default.GetTypeInfo(typeof(Post));
JsonTypeInfo<BlueskyRecord> recordTypeInfo = (JsonTypeInfo<BlueskyRecord>)BlueskyJsonSerializerOptions.Default.GetTypeInfo(typeof(BlueskyRecord));
Post whitespacePost = JsonSerializer.Deserialize(whitespacePostJson, postTypeInfo)
    ?? throw new InvalidOperationException("The whitespace-only post was not deserialized.");
BlueskyRecord? whitespaceRecord = JsonSerializer.Deserialize(whitespacePostJson, recordTypeInfo);
using (JsonDocument serializedPost = JsonDocument.Parse(JsonSerializer.Serialize(whitespacePost, postTypeInfo)))
{
    if (whitespacePost.Text != " " || whitespaceRecord is not Post { Text: " " } ||
        serializedPost.RootElement.GetProperty("text").GetString() != " ")
    {
        throw new InvalidOperationException("The whitespace-only post text was not preserved.");
    }
}

string whitespaceEnvelopeJson = $$"""
    {
      "uri": "at://did:plc:kaxwhrcwrqdxm2ppaaczwhcn/app.bsky.feed.post/3mxesfgzw4q2r",
      "cid": "bafyreievgu2ty7qbiaaom5zhmkznsnajuzideek3lo7e65dwqlrvrxnmo4",
      "value": {{whitespacePostJson}}
    }
    """;
JsonTypeInfo<AtProtoRepositoryRecord<Post>> envelopeTypeInfo =
    (JsonTypeInfo<AtProtoRepositoryRecord<Post>>)BlueskyJsonSerializerOptions.Default.GetTypeInfo(typeof(AtProtoRepositoryRecord<Post>));
AtProtoRepositoryRecord<Post>? whitespaceEnvelope = JsonSerializer.Deserialize(whitespaceEnvelopeJson, envelopeTypeInfo);
if (whitespaceEnvelope?.Value.Text != " " || new PostBuilder(" ").ToPost().Text != " ")
{
    throw new InvalidOperationException("The whitespace-only repository record or post builder text was not preserved.");
}

const string extensionPostJson = """
    {"$type":"app.bsky.feed.post","$via":"kazahana","$example":{"$":"nested"},"\u0024":[1,null,true],
     "text":"hello","createdAt":"2026-10-13T10:24:57.970Z","langs":["ja"]}
    """;
Post extensionPost = JsonSerializer.Deserialize(extensionPostJson, postTypeInfo)
    ?? throw new InvalidOperationException("The post with unknown metadata was not deserialized.");
BlueskyRecord? extensionRecord = JsonSerializer.Deserialize(extensionPostJson, recordTypeInfo);
Post? extensionRoundTrip = JsonSerializer.Deserialize(JsonSerializer.Serialize(extensionPost, postTypeInfo), postTypeInfo);
foreach (Post? post in new[] { extensionPost, extensionRecord as Post, extensionRoundTrip })
{
    if (post?.ExtensionData?["$via"].GetString() != "kazahana" ||
        post.ExtensionData["$example"].GetProperty("$").GetString() != "nested" ||
        post.ExtensionData["$"].GetArrayLength() != 3 ||
        post.Text != "hello" || post.Langs?.Single() != "ja")
    {
        throw new InvalidOperationException("Unknown post metadata was not preserved.");
    }
}

const string ignoredPostPropertyJson = """
    {"$type":"app.bsky.feed.post","$via":"kazahana","length":42,"text":"hello","createdAt":"2026-10-13T10:24:57.970Z"}
    """;
Post ignoredPostProperty = JsonSerializer.Deserialize(ignoredPostPropertyJson, postTypeInfo)
    ?? throw new InvalidOperationException("The post with an ignored property was not deserialized.");
if (ignoredPostProperty.ExtensionData?.ContainsKey("length") is true)
{
    throw new InvalidOperationException("An ignored post property was captured as extension data.");
}

JsonSerializerOptions referenceOptions = BlueskyJsonSerializerOptions.Create(options =>
    options.ReferenceHandler = ReferenceHandler.Preserve);
JsonTypeInfo<AtProtoRepositoryRecord<Post>> referenceEnvelopeInfo =
    (JsonTypeInfo<AtProtoRepositoryRecord<Post>>)referenceOptions.GetTypeInfo(typeof(AtProtoRepositoryRecord<Post>));
string referenceEnvelopeJson = $$"""
    {
      "$id": "1",
      "uri": "at://did:plc:kaxwhrcwrqdxm2ppaaczwhcn/app.bsky.feed.post/3mxesfgzw4q2r",
      "cid": "bafyreievgu2ty7qbiaaom5zhmkznsnajuzideek3lo7e65dwqlrvrxnmo4",
      "value": {{extensionPostJson}}
    }
    """;
AtProtoRepositoryRecord<Post>? referenceEnvelope = JsonSerializer.Deserialize(referenceEnvelopeJson, referenceEnvelopeInfo);
if (referenceEnvelope?.Value.ExtensionData?["$via"].GetString() != "kazahana")
{
    throw new InvalidOperationException("Reference-preserving repository normalization lost unknown metadata.");
}

JsonOptions lateJsonOptions = new();
JsonOptions decoratedOptions = new();
decoratedOptions.JsonSerializerOptions.TypeInfoResolver =
    decoratedOptions.JsonSerializerOptions.TypeInfoResolver!.WithAddedModifier(_ => { });
using AtProtoAgent decoratedAgent = new(new Uri("https://offline.invalid"), new AtProtoAgentOptions { HttpJsonOptions = decoratedOptions });
_ = decoratedAgent.JsonOptions.JsonSerializerOptions.GetTypeInfo(typeof(StrongReference));

JsonSerializerOptions keyOptions = AtProtoJsonSerializerOptions.Create(options =>
    options.TypeInfoResolver = LateBoundSourceGenerationContext.Default);
JsonTypeInfo<SmokeKeyRecordBase> keyInfo = (JsonTypeInfo<SmokeKeyRecordBase>)keyOptions.GetTypeInfo(typeof(SmokeKeyRecordBase));
SmokeKeyRecord keyRecord = JsonSerializer.Deserialize(
    """{"$type":"smoke.keys","$via":"extension","values":{"key:first":"value"}}""", keyInfo) as SmokeKeyRecord
    ?? throw new InvalidOperationException("Custom-key record could not be decoded.");
keyRecord.RuntimeValue = new Dictionary<SmokeKey, string> { [new SmokeKey("runtime")] = "value" };
string keyJson = JsonSerializer.Serialize<SmokeKeyRecordBase>(keyRecord, keyInfo);
if (keyRecord.Values[new SmokeKey("first")] != "value" ||
    !keyJson.Contains("\"key:first\":\"value\"", StringComparison.Ordinal) ||
    !keyJson.Contains("\"key:runtime\":\"value\"", StringComparison.Ordinal))
{
    throw new InvalidOperationException("Custom dictionary-key hooks were not retained for declared and runtime-discovered dictionaries.");
}
lateJsonOptions.JsonSerializerOptions.TypeInfoResolverChain.Add(LateBoundSourceGenerationContext.Default);
JsonSerializerOptions keyValueOptions = AtProtoJsonSerializerOptions.Create(options =>
{
    options.TypeInfoResolver = LateBoundSourceGenerationContext.Default;
    options.ReferenceHandler = ReferenceHandler.Preserve;
});
JsonTypeInfo<Dictionary<SmokeKey, SmokeKey>> keyValueInfo =
    (JsonTypeInfo<Dictionary<SmokeKey, SmokeKey>>)keyValueOptions.GetTypeInfo(typeof(Dictionary<SmokeKey, SmokeKey>));
Dictionary<SmokeKey, SmokeKey> keyValues = JsonSerializer.Deserialize(
    """{"key:first":{"$type":"smoke.nested","$via":"extension","value":"first"}}""", keyValueInfo)
    ?? throw new InvalidOperationException("Custom-key dictionary values could not be decoded.");
string keyValuesJson = JsonSerializer.Serialize(keyValues, keyValueInfo);
Dictionary<SmokeKey, SmokeKey>? keyValuesRoundTrip = JsonSerializer.Deserialize(keyValuesJson, keyValueInfo);
if (keyValues[new SmokeKey("first")].Record?.ExtensionData?["$via"].GetString() != "extension" ||
    keyValuesRoundTrip?[new SmokeKey("first")].Record?.ExtensionData?["$via"].GetString() != "extension")
{
    throw new InvalidOperationException("Custom-key dictionary value forwarding lost nested metadata.");
}
JsonSerializerOptions collectionOptions = AtProtoJsonSerializerOptions.Create(options =>
    options.TypeInfoResolver = LateBoundSourceGenerationContext.Default);
SmokeCustomResolver customResolver = new();
JsonSerializerOptions customResolverOptions = AtProtoJsonSerializerOptions.Create(options =>
{
    options.TypeInfoResolver = customResolver;
    options.ReferenceHandler = ReferenceHandler.Preserve;
});
JsonTypeInfo<LateBoundNestedRecordBase> customResolverInfo =
    (JsonTypeInfo<LateBoundNestedRecordBase>)customResolverOptions.GetTypeInfo(typeof(LateBoundNestedRecordBase));
LateBoundNestedRecord customResolvedRecord = JsonSerializer.Deserialize(
    """{"$type":"smoke.nested","$via":"extension","customValue":"custom"}""", customResolverInfo) as LateBoundNestedRecord
    ?? throw new InvalidOperationException("The custom-resolved record could not be decoded.");
if (customResolvedRecord.Value != "custom" || customResolver.Callbacks != 1 ||
    customResolvedRecord.ExtensionData?["$via"].GetString() != "extension" ||
    !JsonSerializer.Serialize<LateBoundNestedRecordBase>(customResolvedRecord, customResolverInfo)
        .Contains("\"customValue\":\"custom\"", StringComparison.Ordinal))
{
    throw new InvalidOperationException("Custom resolver contract customization was not preserved.");
}
JsonSerializerOptions sharedReferenceOptions = AtProtoJsonSerializerOptions.Create(options =>
{
    options.TypeInfoResolver = LateBoundSourceGenerationContext.Default;
    options.ReferenceHandler = new SmokeReferenceHandler();
});
using JsonDocument sharedMetadata = JsonDocument.Parse("\"extension\"");
LateBoundNestedRecord sharedRecord = new()
{
    Value = "shared",
    ExtensionData = new() { ["$via"] = sharedMetadata.RootElement.Clone() }
};
SmokeRecordList sharedRecords = [sharedRecord, sharedRecord];
JsonTypeInfo<SmokeRecordList> sharedListInfo = (JsonTypeInfo<SmokeRecordList>)sharedReferenceOptions.GetTypeInfo(typeof(SmokeRecordList));
string sharedListJson = JsonSerializer.Serialize(sharedRecords, sharedListInfo);
SmokeRecordList? sharedRoundTrip = JsonSerializer.Deserialize(sharedListJson, sharedListInfo);
if (sharedRoundTrip is null || sharedRoundTrip.Count != 2 ||
    !ReferenceEquals(sharedRoundTrip[0], sharedRoundTrip[1]) ||
    sharedRoundTrip[0] is not LateBoundNestedRecord { ExtensionData: not null } sharedResult ||
    sharedResult.ExtensionData["$via"].GetString() != "extension")
{
    throw new InvalidOperationException("Reference-preserving collection normalization lost shared references or unknown metadata.");
}
JsonTypeInfo<SmokeCollectionRecordBase> collectionTypeInfo =
    (JsonTypeInfo<SmokeCollectionRecordBase>)collectionOptions.GetTypeInfo(typeof(SmokeCollectionRecordBase));
foreach (bool outerMetadata in new[] { false, true })
{
    string metadata = outerMetadata ? "\"$via\":\"outer\"," : "";
    string collectionJson = $$$$"""
        {"$type":"smoke.collections",{{{{metadata}}}}
         "records":[{"$type":"smoke.nested","$via":"list","value":"first"}],
         "dictionary":{"entry":{"$type":"smoke.nested","$via":"dictionary","value":"second"}}}
        """;
    SmokeCollectionRecord collection = JsonSerializer.Deserialize(collectionJson, collectionTypeInfo) as SmokeCollectionRecord
        ?? throw new InvalidOperationException("The derived collection container was not deserialized.");
    if (collection.Records.Single() is not LateBoundNestedRecord { Value: "first" } first ||
        first.ExtensionData?["$via"].GetString() != "list" ||
        collection.Dictionary["entry"] is not LateBoundNestedRecord { Value: "second" } second ||
        second.ExtensionData?["$via"].GetString() != "dictionary")
    {
        throw new InvalidOperationException("Derived collection metadata was not preserved.");
    }
}
JsonTypeInfo<LateBoundRecordBase> lateRecordTypeInfo =
    (JsonTypeInfo<LateBoundRecordBase>)lateJsonOptions.JsonSerializerOptions.GetTypeInfo(typeof(LateBoundRecordBase));
const string latePolymorphicJson = """
    {"$type":"smoke.container","payload":{"record":{"$type":"smoke.nested","$via":"aot","value":"nested"}}}
    """;
LateBoundRecordBase? lateRecord = JsonSerializer.Deserialize(latePolymorphicJson, lateRecordTypeInfo);
LateBoundNestedRecord? lateNested = (lateRecord as LateBoundRecord)?.Payload.Record as LateBoundNestedRecord;
if (lateNested is not { Value: "nested", ExtensionData: not null } ||
    lateNested.ExtensionData["$via"].GetString() != "aot")
{
    throw new InvalidOperationException("Late-bound polymorphic source generation or nested custom struct conversion failed.");
}

JsonSerializerOptions callerCopy = new(AtProtoJsonSerializerOptions.Default)
{
    TypeInfoResolver = LateBoundSourceGenerationContext.Default
};
using AtProtoAgent finalizedAtProtoAgent = AtProtoAgent.CreateBuilder()
    .ForService(new Uri("https://offline.invalid"))
    .ConfigureHttpJsonOptions(options => options.JsonSerializerOptions.WriteIndented = true)
    .Build();
JsonOptions configuredAgentOptions = new();
configuredAgentOptions.JsonSerializerOptions.TypeInfoResolver = LateBoundSourceGenerationContext.Default;
using AtProtoAgent customAtProtoAgent = new(new Uri("https://offline.invalid"), new AtProtoAgentOptions { HttpJsonOptions = configuredAgentOptions });
BlueskyAgentOptions configuredBlueskyOptions = new();
configuredBlueskyOptions.HttpJsonOptions!.JsonSerializerOptions.TypeInfoResolver = LateBoundSourceGenerationContext.Default;
using BlueskyAgent customBlueskyAgent = new(configuredBlueskyOptions);
BlueskyAgentOptions modifiedBlueskyOptions = new();
int postCallbackCount = 0;
JsonSerializerOptions modifiedBlueskyJsonOptions = modifiedBlueskyOptions.HttpJsonOptions!.JsonSerializerOptions;
modifiedBlueskyJsonOptions.TypeInfoResolver = modifiedBlueskyJsonOptions.TypeInfoResolver!.WithAddedModifier(info =>
{
    if (info.Type == typeof(Post))
    {
        info.OnDeserialized = _ => postCallbackCount++;
    }
});
using BlueskyAgent modifiedBlueskyAgent = new(modifiedBlueskyOptions);
JsonTypeInfo<Post> modifiedPostTypeInfo =
    (JsonTypeInfo<Post>)modifiedBlueskyAgent.JsonOptions.JsonSerializerOptions.GetTypeInfo(typeof(Post));
_ = JsonSerializer.Deserialize(
    """{"$type":"app.bsky.feed.post","text":"modified","createdAt":"2026-10-13T10:24:57.970Z"}""",
    modifiedPostTypeInfo)
    ?? throw new InvalidOperationException("The modified Bluesky source-generated Post was not deserialized.");
if (postCallbackCount != 1)
{
    throw new InvalidOperationException("The caller's modifier was not applied to the Bluesky source-generated Post.");
}
BlueskyAgentBuilder finalizedBuilder = BlueskyAgent.CreateBuilder();
finalizedBuilder.ConfigureHttpJsonOptions(options => options.JsonSerializerOptions.WriteIndented = true);
finalizedBuilder.JsonOptions!.JsonSerializerOptions.TypeInfoResolverChain.Insert(0, LateBoundSourceGenerationContext.Default);
using BlueskyAgent customBuiltBlueskyAgent = finalizedBuilder.Build();
if (configuredAgentOptions.JsonSerializerOptions.IsReadOnly || configuredBlueskyOptions.HttpJsonOptions.JsonSerializerOptions.IsReadOnly ||
    !finalizedAtProtoAgent.JsonOptions.JsonSerializerOptions.IsReadOnly)
{
    throw new InvalidOperationException("Agent finalization froze caller options or returned mutable options.");
}
foreach (JsonSerializerOptions mutableOptions in new[]
{
    AtProtoJsonSerializerOptions.Options,
    BlueskyJsonSerializerOptions.Options,
    AtProtoServer.BuildChainedTypeInfoResolverJsonSerializerOptions(callerCopy),
    AtProtoJsonSerializerOptions.Create(options => options.TypeInfoResolver = LateBoundSourceGenerationContext.Default),
    AtProtoJsonSerializerOptions.Create(options => options.TypeInfoResolverChain.Insert(0, LateBoundSourceGenerationContext.Default)),
    BlueskyJsonSerializerOptions.Create(options => options.TypeInfoResolver = LateBoundSourceGenerationContext.Default),
    BlueskyJsonSerializerOptions.Create(options => options.TypeInfoResolverChain.Insert(0, LateBoundSourceGenerationContext.Default)),
    customAtProtoAgent.JsonOptions.JsonSerializerOptions,
    customBlueskyAgent.JsonOptions.JsonSerializerOptions,
    customBuiltBlueskyAgent.JsonOptions.JsonSerializerOptions,
    sharedReferenceOptions
})
{
    if (!mutableOptions.IsReadOnly)
    {
        mutableOptions.TypeInfoResolverChain.Add(JsonTypeInfoResolver.Combine());
        mutableOptions.TypeInfoResolverChain[^1] = LateBoundSourceGenerationContext.Default;
    }
    JsonTypeInfo<LateBoundRecordBase> mutableTypeInfo =
        (JsonTypeInfo<LateBoundRecordBase>)mutableOptions.GetTypeInfo(typeof(LateBoundRecordBase));
    foreach (bool outerMetadata in new[] { false, true })
    {
        string metadata = outerMetadata ? "\"$via\":\"outer\"," : "";
        string nullJson = $$"""{"$type":"smoke.container",{{metadata}}"sentinel":null,"defaultNull":null}""";
        LateBoundRecord nullRecord = JsonSerializer.Deserialize(nullJson, mutableTypeInfo) as LateBoundRecord
            ?? throw new InvalidOperationException("The null-policy container was not deserialized.");
        if (nullRecord.Sentinel?.Value != "read-null" || nullRecord.DefaultNull is not null)
        {
            throw new InvalidOperationException("A type-attached reference converter's null read policy was bypassed.");
        }
        nullRecord.Sentinel = null;
        using (JsonDocument nullDocument = JsonDocument.Parse(JsonSerializer.Serialize<LateBoundRecordBase>(nullRecord, mutableTypeInfo)))
        {
            if (nullDocument.RootElement.GetProperty("sentinel").GetString() != "write-null" ||
                nullDocument.RootElement.GetProperty("defaultNull").ValueKind != JsonValueKind.Null)
            {
                throw new InvalidOperationException("A type-attached reference converter's null write policy was bypassed.");
            }
        }
        ExpectJsonException(
            () => _ = JsonSerializer.Deserialize($$"""{"$type":"smoke.rejectedNull",{{metadata}}"value":null}""", mutableTypeInfo),
            "The type-attached converter did not reject null on read.");
        ExpectJsonException(
            () => _ = JsonSerializer.Serialize<LateBoundRecordBase>(new LateBoundRejectedNullRecord(), mutableTypeInfo),
            "The type-attached converter did not reject null on write.");
        string propertyJson = $$$$"""
            {"$type":"smoke.container",{{{{(outerMetadata ? "\"$via\":\"outer\"," : "")}}}}
             "propertyPayload":{"record":{"$type":"smoke.nested","$via":"property","value":"struct"}},
             "reference":{"record":{"$type":"smoke.nested","$via":"reference","value":"class"}}}
            """;
        LateBoundRecord propertyRecord = JsonSerializer.Deserialize(propertyJson, mutableTypeInfo) as LateBoundRecord
            ?? throw new InvalidOperationException("The property-converted record was not deserialized.");
        string roundTripJson = JsonSerializer.Serialize<LateBoundRecordBase>(propertyRecord, mutableTypeInfo);
        using JsonDocument roundTripDocument = JsonDocument.Parse(roundTripJson);
        if (propertyRecord.PropertyPayload.Record is not LateBoundNestedRecord { Value: "struct" } propertyNested ||
            propertyNested.ExtensionData?["$via"].GetString() != "property" ||
            propertyRecord.Reference is not LateBoundNestedRecord { Value: "class" } referenceNested ||
            referenceNested.ExtensionData?["$via"].GetString() != "reference" ||
            roundTripDocument.RootElement.GetProperty("reference").GetProperty("record").GetProperty("$via").GetString() != "reference" ||
            JsonSerializer.Deserialize(roundTripJson, mutableTypeInfo) is not LateBoundRecord)
        {
            throw new InvalidOperationException("Mutable SDK options or property converter read/write forwarding failed.");
        }
    }
}

string extensionEnvelopeJson = $$"""
    {"uri":"at://did:plc:heztswuhu24kudwdaz7y4bi3/app.bsky.feed.post/3mxqswzprj42r",
     "cid":"bafyreievgu2ty7qbiaaom5zhmkznsnajuzideek3lo7e65dwqlrvrxnmo4","value":{{extensionPostJson}}}
    """;
if (JsonSerializer.Deserialize(extensionEnvelopeJson, envelopeTypeInfo)?.Value.ExtensionData?["$via"].GetString() != "kazahana")
{
    throw new InvalidOperationException("Repository envelope metadata was not preserved.");
}

string nestedFeedJson = $$"""
    {"post":{"uri":"at://did:plc:heztswuhu24kudwdaz7y4bi3/app.bsky.feed.post/3mxqswzprj42r",
     "cid":"bafyreievgu2ty7qbiaaom5zhmkznsnajuzideek3lo7e65dwqlrvrxnmo4",
     "author":{"did":"did:plc:heztswuhu24kudwdaz7y4bi3","handle":"example.test"},
     "record":{{extensionPostJson}},"indexedAt":"2026-10-13T10:24:57.970Z",
     "embed":{"$type":"app.bsky.embed.record#view","$example":"embed","record":{
       "$type":"app.bsky.embed.record#viewRecord","$via":"quote",
       "uri":"at://did:plc:heztswuhu24kudwdaz7y4bi3/app.bsky.feed.post/3mxqswzprj42r",
       "cid":"bafyreievgu2ty7qbiaaom5zhmkznsnajuzideek3lo7e65dwqlrvrxnmo4",
       "author":{"did":"did:plc:heztswuhu24kudwdaz7y4bi3","handle":"example.test"},
       "value":{{extensionPostJson}},"indexedAt":"2026-10-13T10:24:57.970Z"} } } }
    """;
JsonTypeInfo<FeedViewPost> feedTypeInfo = (JsonTypeInfo<FeedViewPost>)BlueskyJsonSerializerOptions.Default.GetTypeInfo(typeof(FeedViewPost));
FeedViewPost feed = JsonSerializer.Deserialize(nestedFeedJson, feedTypeInfo)
    ?? throw new InvalidOperationException("The nested feed was not deserialized.");
FeedViewPost? feedRoundTrip = JsonSerializer.Deserialize(JsonSerializer.Serialize(feed, feedTypeInfo), feedTypeInfo);
foreach (FeedViewPost? item in new[] { feed, feedRoundTrip })
{
    if (item?.Post.Record.ExtensionData?["$via"].GetString() != "kazahana" ||
        item.Post.Embed is not EmbeddedRecordView embedded ||
        embedded.ExtensionData?["$example"].GetString() != "embed" ||
        embedded.Record is not ViewRecord quote ||
        quote.ExtensionData?["$via"].GetString() != "quote" ||
        quote.Value is not Post quotedPost ||
        quotedPost.ExtensionData?["$via"].GetString() != "kazahana")
    {
        throw new InvalidOperationException("Nested metadata was not retained on its owning object.");
    }
}

const string extensionRuleJson = """
    {"$example":{"$":"discard"},"$":[1,null],"$type":"app.bsky.feed.threadgate#listRule",
     "list":"at://did:plc:heztswuhu24kudwdaz7y4bi3/app.bsky.graph.list/test"}
    """;
JsonTypeInfo<ThreadGateRule> ruleTypeInfo = (JsonTypeInfo<ThreadGateRule>)BlueskyJsonSerializerOptions.Default.GetTypeInfo(typeof(ThreadGateRule));
ThreadGateRule rule = JsonSerializer.Deserialize(extensionRuleJson, ruleTypeInfo)
    ?? throw new InvalidOperationException("The rule with unknown metadata was not deserialized.");
using (JsonDocument serializedRule = JsonDocument.Parse(JsonSerializer.Serialize(rule, ruleTypeInfo)))
{
    if (rule is not ListRule ||
        serializedRule.RootElement.TryGetProperty("$example", out _) ||
        serializedRule.RootElement.TryGetProperty("$", out _))
    {
        throw new InvalidOperationException("Unknown metadata without extension data was not discarded.");
    }
}

AssertOpenUnionRoundTrip<ReasonBase>(
    """{"$type":"app.bsky.feed.defs#reasonPin"}""", typeof(ReasonPin), false);
AssertOpenUnionRoundTrip<ReasonBase>(
    """{"$type":"app.example.feed#futureReason","nested":{"items":[1,null]}}""", typeof(ReasonBase), true);
AssertOpenUnionRoundTrip<ThreadGateRule>(
    """{"$type":"app.bsky.feed.threadgate#mentionRule"}""", typeof(MentionRule), false);
AssertOpenUnionRoundTrip<ThreadGateRule>(
    """{"$type":"app.example.feed#futureThreadRule","nested":{"items":[1,null]}}""", typeof(ThreadGateRule), true);
AssertOpenUnionRoundTrip<PostGateRule>(
    """{"$type":"app.bsky.feed.postgate#disableRule"}""", typeof(DisableEmbeddingRule), false);
AssertOpenUnionRoundTrip<PostGateRule>(
    """{"$type":"app.example.feed#futurePostRule","nested":{"items":[1,null]}}""", typeof(PostGateRule), true);
AssertOpenUnionRoundTrip<MemberKind>(
    """{"$type":"chat.bsky.actor.defs#directConvoMember"}""", typeof(DirectConversationMember), false);
AssertOpenUnionRoundTrip<MemberKind>(
    """{"$type":"chat.bsky.actor.defs#futureConvoMember","nested":{"items":[1,null]}}""", typeof(MemberKind), true);
AssertOpenUnionRoundTrip<ConversationKind>(
    """{"$type":"chat.bsky.convo.defs#directConvo"}""", typeof(DirectConversation), false);
AssertOpenUnionRoundTrip<ConversationKind>(
    """{"$type":"chat.bsky.convo.defs#futureConvoKind","nested":{"items":[1,null]}}""", typeof(ConversationKind), true);
AssertOpenUnionRoundTrip<SystemMessage>(
    """{"$type":"chat.bsky.convo.defs#systemMessageDataLockConvo","lockedBy":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"}}""",
    typeof(LockConversationSystemMessage), false);
AssertOpenUnionRoundTrip<SystemMessage>(
    """{"$type":"chat.bsky.convo.defs#systemMessageDataFuture","nested":{"items":[1,null]}}""", typeof(SystemMessage), true);
AssertOpenUnionRoundTrip<LogBase>(
    """{"$type":"chat.bsky.convo.defs#logCreateMessage","convoId":"","rev":"","message":{"$type":"chat.bsky.convo.defs#messageView","id":"","rev":"","text":"","sender":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"},"sentAt":"2026-10-12T00:00:00Z"}}""",
    typeof(CreateMessage), false);
AssertOpenUnionRoundTrip<LogBase>(
    """{"$type":"chat.bsky.convo.defs#logFutureEvent","convoId":"conversation","rev":"revision","nested":{"items":[1,null]}}""",
    typeof(LogBase), true);
using (HttpClient chatClient = new(new OfflineChatHandler()))
{
    Uri chatService = new("https://offline.invalid");
    AccessCredentials credentials = new(
        service: chatService,
        authenticationType: AuthenticationType.UsernamePassword,
        accessToken: "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiJkaWQ6cGxjOnNtb2tlIiwiZXhwIjo0MTAyNDQ0ODAwfQ.eA",
        refreshToken: "offline");
    AtProtoHttpResult<Logs> logResult = await BlueskyServer.GetConversationLog(
        cursor: null,
        service: chatService,
        accessCredentials: credentials,
        httpClient: chatClient);
    logResult.EnsureSucceeded();
    LogBase entry = logResult.Result.Single();
    JsonTypeInfo<LogBase> logInfo = (JsonTypeInfo<LogBase>)BlueskyJsonSerializerOptions.Default.GetTypeInfo(typeof(LogBase));
    using JsonDocument serialized = JsonDocument.Parse(JsonSerializer.Serialize(entry, logInfo));
    if (serialized.RootElement.GetProperty("$type").GetString() != "chat.bsky.convo.defs#logFutureEvent" ||
        serialized.RootElement.GetProperty("convoId").GetInt32() != 42 ||
        serialized.RootElement.TryGetProperty("rev", out _))
    {
        throw new InvalidOperationException("The unknown chat log entry did not preserve its original fields.");
    }
}
AssertOpenUnionRoundTrip<ConversationViewBase>(
    """{"$type":"chat.bsky.convo.defs#convoView","id":"","rev":"","members":[],"muted":false,"unreadCount":0}""",
    typeof(ConversationView), false);
AssertOpenUnionRoundTrip<ConversationViewBase>(
    """{"$type":"chat.bsky.convo.defs#futureConvoView","nested":{"items":[1,null]}}""", typeof(ConversationViewBase), true);

JsonSerializerOptions consumerUnionOptions = BlueskyJsonSerializerOptions.CreateReadOptions(options =>
{
    options.TypeInfoResolverChain.Insert(0, SmokeUnionContext.Default);
    options.ReferenceHandler = ReferenceHandler.Preserve;
});
JsonTypeInfo<SmokeUnionEnvelope> consumerUnionInfo =
    (JsonTypeInfo<SmokeUnionEnvelope>)consumerUnionOptions.GetTypeInfo(typeof(SmokeUnionEnvelope));
JsonTypeInfo<ThreadGateRule> consumerRuleInfo =
    (JsonTypeInfo<ThreadGateRule>)consumerUnionOptions.GetTypeInfo(typeof(ThreadGateRule));
ThreadGateRule futureRule = JsonSerializer.Deserialize(
    """{"$type":"app.example.feed#futureRule","nested":{"items":[1,null]}}""",
    consumerRuleInfo) ?? throw new InvalidOperationException("The generated consumer context lost an unknown union member.");
SmokeUnionEnvelope sharedRules = new() { First = futureRule, Second = futureRule };
SmokeUnionEnvelope? sharedUnionRoundTrip = JsonSerializer.Deserialize(JsonSerializer.Serialize(sharedRules, consumerUnionInfo), consumerUnionInfo);
if (sharedUnionRoundTrip?.First?.ExtensionData?["$type"].GetString() != "app.example.feed#futureRule" ||
    !ReferenceEquals(sharedUnionRoundTrip.First, sharedUnionRoundTrip.Second))
{
    throw new InvalidOperationException("The generated consumer context lost an unknown union member or its shared reference.");
}

JsonSerializerOptions consumerLogOptions = BlueskyJsonSerializerOptions.Create(options =>
    options.TypeInfoResolverChain.Insert(0, SmokeUnionContext.Default));
JsonTypeInfo<SkeletonReason> consumerSkeletonReasonInfo =
    (JsonTypeInfo<SkeletonReason>)consumerLogOptions.GetTypeInfo(typeof(SkeletonReason));
SkeletonReason consumerPin = JsonSerializer.Deserialize(
    """{"$type":"app.bsky.feed.defs#skeletonReasonPin"}""",
    consumerSkeletonReasonInfo) ?? throw new InvalidOperationException("The generated consumer context lost a feed skeleton reason.");
using (JsonDocument consumerPinDocument = JsonDocument.Parse(JsonSerializer.Serialize(consumerPin, consumerSkeletonReasonInfo)))
{
    if (consumerPin is not SkeletonReasonPin ||
        consumerPinDocument.RootElement.GetProperty("$type").GetString() != "app.bsky.feed.defs#skeletonReasonPin")
    {
        throw new InvalidOperationException("The generated consumer context did not round-trip a known feed skeleton reason.");
    }
}
const string consumerFutureUnionJson = """{"$type":"app.example.future#variant","nested":{"items":[1,false,null]}}""";
AssertOpenUnionRoundTrip<EmbeddedBase>(consumerFutureUnionJson, typeof(EmbeddedBase), true, options: consumerLogOptions);
AssertOpenUnionRoundTrip<EmbeddedMediaBase>(consumerFutureUnionJson, typeof(EmbeddedMediaBase), true, options: consumerLogOptions);
AssertOpenUnionRoundTrip<EmbeddedView>(consumerFutureUnionJson, typeof(EmbeddedView), true, options: consumerLogOptions);
AssertOpenUnionRoundTrip<idunno.Bluesky.Embed.View>(consumerFutureUnionJson, typeof(idunno.Bluesky.Embed.View), true, options: consumerLogOptions);
AssertOpenUnionRoundTrip<idunno.Bluesky.View>(consumerFutureUnionJson, typeof(idunno.Bluesky.View), true, options: consumerLogOptions);
AssertOpenUnionRoundTrip<PostViewBase>(consumerFutureUnionJson, typeof(PostViewBase), true, options: consumerLogOptions);
AssertOpenUnionRoundTrip<idunno.Bluesky.Graph.RelationshipType>(
    consumerFutureUnionJson, typeof(idunno.Bluesky.Graph.RelationshipType), true, options: consumerLogOptions);
AssertOpenUnionRoundTrip<idunno.Bluesky.Chat.Group.JoinLinkPreviewViewBase>(
    consumerFutureUnionJson, typeof(idunno.Bluesky.Chat.Group.JoinLinkPreviewViewBase), true, options: consumerLogOptions);
AssertOpenUnionRoundTrip<idunno.Bluesky.Unspecced.ThreadItemValue>(
    consumerFutureUnionJson, typeof(idunno.Bluesky.Unspecced.ThreadItemValue), true, options: consumerLogOptions);
AssertOpenUnionRoundTrip<idunno.Bluesky.Chat.Group.JoinLinkPreviewViewBase>(
    """{"$type":"chat.bsky.group.defs#invalidJoinLinkPreviewView","code":"example"}""",
    typeof(idunno.Bluesky.Chat.Group.InvalidJoinLinkPreviewView), false, options: consumerLogOptions);
AssertOpenUnionRoundTrip<idunno.Bluesky.Graph.RelationshipType>(
    """{"$type":"app.bsky.graph.defs#notFoundActor","actor":"did:plc:ewvi7nxzyoun6zhxrhs64oiz","notFound":true}""",
    typeof(idunno.Bluesky.Graph.NotFoundActor), false, options: consumerLogOptions);

JsonTypeInfo<idunno.AtProto.Moderation.ModerationReport> consumerReportInfo =
    (JsonTypeInfo<idunno.AtProto.Moderation.ModerationReport>)consumerLogOptions.GetTypeInfo(typeof(idunno.AtProto.Moderation.ModerationReport));
foreach ((string subjectJson, Type expectedSubjectType) in new[]
{
    ("""{"$type":"com.atproto.repo.strongRef","uri":"at://did:plc:smoke/app.bsky.feed.post/3kzmmwnqk2s2b","cid":"bafyreid27zk7lbis4zw5fz4podbvbs4fc5ivwji3dmrwa6zggnj4bnd57u"}""",
        typeof(StrongReference)),
    ("""{"$type":"com.atproto.admin.defs#repoRef","did":"did:plc:smoke"}""", typeof(idunno.AtProto.Admin.RepoReference)),
    (consumerFutureUnionJson, typeof(idunno.AtProto.Moderation.UnknownSubject))
})
{
    string reportJson = $$"""{"id":1,"reasonType":"com.atproto.moderation.defs#reasonSpam","subject":{{subjectJson}},"reportedBy":"did:plc:smoke","createdAt":"2024-01-02T03:04:05.000Z"}""";
    idunno.AtProto.Moderation.ModerationReport report = JsonSerializer.Deserialize(reportJson, consumerReportInfo)
        ?? throw new InvalidOperationException("The generated consumer context lost a moderation report.");
    if (report.Subject.GetType() != expectedSubjectType)
    {
        throw new InvalidOperationException($"The generated consumer context read a {expectedSubjectType.Name} report subject as {report.Subject.GetType().Name}.");
    }

    using JsonDocument expectedSubject = JsonDocument.Parse(subjectJson);
    using JsonDocument writtenReport = JsonDocument.Parse(JsonSerializer.Serialize(report, consumerReportInfo));
    if (!JsonElement.DeepEquals(expectedSubject.RootElement, writtenReport.RootElement.GetProperty("subject")))
    {
        throw new InvalidOperationException($"The generated consumer context did not round-trip a {expectedSubjectType.Name} report subject.");
    }
}

JsonSerializerOptions consumerSpaceOptions = AtProtoJsonSerializerOptions.Create(options =>
{
    options.TypeInfoResolverChain.Insert(0, SmokeUnionContext.Default);
    options.ReferenceHandler = ReferenceHandler.Preserve;
});
JsonTypeInfo<SmokeSpacePolicyEnvelope> consumerSpaceInfo =
    (JsonTypeInfo<SmokeSpacePolicyEnvelope>)consumerSpaceOptions.GetTypeInfo(typeof(SmokeSpacePolicyEnvelope));
foreach ((string policyJson, Type expectedPolicyType) in new[]
{
    ("""{"$type":"com.atproto.memberspace.policy","publicRead":true}""", typeof(MemberSpacePolicy)),
    ("""{"$type":"com.atproto.personalspace.policy"}""", typeof(PersonalSpacePolicy)),
    ("""{"$type":"com.example.futurespace.policy","nested":{"values":[1,null]}}""", typeof(UnknownSpacePolicy))
})
{
    SmokeSpacePolicyEnvelope? policyEnvelope = JsonSerializer.Deserialize($$"""{"policy":{{policyJson}}}""", consumerSpaceInfo);
    if (policyEnvelope?.Policy?.GetType() != expectedPolicyType)
    {
        throw new InvalidOperationException($"The generated consumer context did not read a {expectedPolicyType.Name}.");
    }

    using JsonDocument expectedPolicy = JsonDocument.Parse(policyJson);
    using JsonDocument writtenPolicy = JsonDocument.Parse(JsonSerializer.Serialize(policyEnvelope, consumerSpaceInfo));
    if (!JsonElement.DeepEquals(expectedPolicy.RootElement, writtenPolicy.RootElement.GetProperty("policy")))
    {
        throw new InvalidOperationException($"The generated consumer context did not write a {expectedPolicyType.Name} inline under reference handling: {JsonSerializer.Serialize(policyEnvelope, consumerSpaceInfo)}");
    }
}

bool policyReferenceRejected = false;
try
{
    JsonSerializer.Deserialize(
        """{"policy":{"$id":"9","$type":"com.example.futurespace.policy"}}""",
        consumerSpaceInfo);
}
catch (JsonException)
{
    policyReferenceRejected = true;
}

if (!policyReferenceRejected)
{
    throw new InvalidOperationException("The generated consumer context accepted reference metadata inside a space policy.");
}

JsonTypeInfo<SmokeSelfLabelsEnvelope> consumerSelfLabelsInfo =
    (JsonTypeInfo<SmokeSelfLabelsEnvelope>)consumerSpaceOptions.GetTypeInfo(typeof(SmokeSelfLabelsEnvelope));
foreach ((string labelsJson, bool expectedUnknown) in new[]
{
    ("""{"$type":"com.atproto.label.defs#selfLabels","values":[{"val":"porn"}]}""", false),
    ("""{"$type":"com.example.labels#future","nested":{"values":[1,null]}}""", true)
})
{
    SmokeSelfLabelsEnvelope labelsEnvelope = JsonSerializer.Deserialize($$"""{"labels":{{labelsJson}}}""", consumerSelfLabelsInfo)
        ?? throw new InvalidOperationException("The generated consumer context lost a self-labels envelope.");
    if (labelsEnvelope.Labels is null || labelsEnvelope.Labels.IsUnknownVariant != expectedUnknown)
    {
        throw new InvalidOperationException("The generated consumer context did not classify self-labels correctly.");
    }

    using JsonDocument expectedLabels = JsonDocument.Parse(labelsJson);
    using JsonDocument writtenLabels = JsonDocument.Parse(JsonSerializer.Serialize(labelsEnvelope, consumerSelfLabelsInfo));
    if (!JsonElement.DeepEquals(expectedLabels.RootElement, writtenLabels.RootElement.GetProperty("labels")))
    {
        throw new InvalidOperationException("The generated consumer context did not write self-labels inline under reference handling.");
    }
}

JsonTypeInfo<EmbeddedView> consumerRecordEmbedInfo =
    (JsonTypeInfo<EmbeddedView>)consumerLogOptions.GetTypeInfo(typeof(EmbeddedView));
string consumerRecordEmbedJson = $$"""{"$type":"app.bsky.embed.record#view","record":{{consumerFutureUnionJson}}}""";
EmbeddedRecordView consumerRecordEmbed = JsonSerializer.Deserialize(consumerRecordEmbedJson, consumerRecordEmbedInfo) as EmbeddedRecordView
    ?? throw new InvalidOperationException("The generated consumer context lost an embedded record view.");
using (JsonDocument recordEmbedDocument = JsonDocument.Parse(JsonSerializer.Serialize(consumerRecordEmbed, consumerRecordEmbedInfo)))
using (JsonDocument futureDocument = JsonDocument.Parse(consumerFutureUnionJson))
{
    if (!JsonElement.DeepEquals(futureDocument.RootElement, recordEmbedDocument.RootElement.GetProperty("record")))
    {
        throw new InvalidOperationException("The generated consumer context lost an unknown embedded record view.");
    }
}

JsonSerializerOptions consumerReferenceOptions = BlueskyJsonSerializerOptions.Create(options =>
{
    options.TypeInfoResolverChain.Insert(0, SmokeUnionContext.Default);
    options.ReferenceHandler = ReferenceHandler.Preserve;
});
JsonTypeInfo<SmokeEmbeddedReferenceEnvelope> consumerReferenceInfo =
    (JsonTypeInfo<SmokeEmbeddedReferenceEnvelope>)consumerReferenceOptions.GetTypeInfo(typeof(SmokeEmbeddedReferenceEnvelope));
JsonTypeInfo<idunno.Bluesky.View> consumerViewInfo =
    (JsonTypeInfo<idunno.Bluesky.View>)consumerReferenceOptions.GetTypeInfo(typeof(idunno.Bluesky.View));
idunno.Bluesky.View sharedView = JsonSerializer.Deserialize(consumerFutureUnionJson, consumerViewInfo)
    ?? throw new InvalidOperationException("The generated consumer context lost a shared embedded view.");
JsonTypeInfo<idunno.Bluesky.Embed.Gallery.IGalleryViewItem> consumerGalleryItemInfo =
    (JsonTypeInfo<idunno.Bluesky.Embed.Gallery.IGalleryViewItem>)consumerLogOptions.GetTypeInfo(typeof(idunno.Bluesky.Embed.Gallery.IGalleryViewItem));
idunno.Bluesky.Embed.Gallery.IGalleryViewItem unknownGalleryItem = JsonSerializer.Deserialize(
    """{"$type":"app.bsky.embed.gallery#viewFutureItem","futureProperty":{"nested":[1,false,null]}}""",
    consumerGalleryItemInfo)
    ?? throw new InvalidOperationException("The generated consumer context lost an unknown gallery item.");
idunno.Bluesky.Embed.Gallery.View sharedGallery = new()
{
    Items = [unknownGalleryItem]
};
SmokeEmbeddedReferenceEnvelope referenceInput = new()
{
    Embed = new EmbeddedRecordWithMediaView(
        new EmbeddedRecordView(sharedView),
        sharedGallery),
    Shared = sharedView,
    SharedMedia = sharedGallery
};
string referenceJson = JsonSerializer.Serialize(referenceInput, consumerReferenceInfo);
SmokeEmbeddedReferenceEnvelope? referenceRoundTrip = JsonSerializer.Deserialize(referenceJson, consumerReferenceInfo);
if (referenceRoundTrip?.Embed is not EmbeddedRecordWithMediaView referenceEmbed ||
    !ReferenceEquals(referenceEmbed.Record.Record, referenceRoundTrip.Shared) ||
    referenceEmbed.Media is not idunno.Bluesky.Embed.Gallery.View { Items.Count: 1 } ||
    !ReferenceEquals(referenceEmbed.Media, referenceRoundTrip.SharedMedia) ||
    !referenceJson.Contains("\"$ref\"", StringComparison.Ordinal))
{
    throw new InvalidOperationException("The generated consumer context did not preserve references in embedded record or gallery views.");
}

JsonTypeInfo<idunno.Bluesky.Chat.Embed.JoinLink> consumerConcreteEmbedInfo =
    (JsonTypeInfo<idunno.Bluesky.Chat.Embed.JoinLink>)consumerLogOptions.GetTypeInfo(typeof(idunno.Bluesky.Chat.Embed.JoinLink));
if (JsonSerializer.Deserialize("""{"code":"example"}""", consumerConcreteEmbedInfo)?.Code != "example")
{
    throw new InvalidOperationException("The generated consumer context required a discriminator for a concrete embed.");
}

JsonTypeInfo<LogBase> consumerLogInfo = (JsonTypeInfo<LogBase>)consumerLogOptions.GetTypeInfo(typeof(LogBase));
JsonTypeInfo<Post> consumerPostInfo = (JsonTypeInfo<Post>)consumerLogOptions.GetTypeInfo(typeof(Post));
const string consumerPostJson = """
    {"$type":"app.bsky.feed.post","text":"consumer generated","createdAt":"2026-10-12T00:00:00Z"}
    """;
Post consumerPost = JsonSerializer.Deserialize(consumerPostJson, consumerPostInfo)
    ?? throw new InvalidOperationException("The generated consumer context lost a post record.");
using (JsonDocument consumerPostDocument = JsonDocument.Parse(JsonSerializer.Serialize(consumerPost, consumerPostInfo)))
{
    if (consumerPost.Text != "consumer generated" ||
        consumerPostDocument.RootElement.GetProperty("text").GetString() != "consumer generated" ||
        consumerPostDocument.RootElement.TryGetProperty("TextForJson", out _))
    {
        throw new InvalidOperationException("The generated consumer context did not preserve the post text wire property.");
    }
}

foreach (string invalidPostJson in new[]
{
    """{"$type":"app.bsky.feed.post","createdAt":"2026-10-12T00:00:00Z"}""",
    """{"$type":"app.bsky.feed.post","text":null,"createdAt":"2026-10-12T00:00:00Z"}"""
})
{
    ExpectJsonException(
        () => _ = JsonSerializer.Deserialize(invalidPostJson, consumerPostInfo),
        "The generated consumer context accepted a post without valid required text.");
}

LogBase consumerLog = JsonSerializer.Deserialize(
    """{"$type":"chat.bsky.convo.defs#logFutureEvent","convoId":"c","rev":"r","future":true}""",
    consumerLogInfo) ?? throw new InvalidOperationException("The generated consumer context lost an unknown log entry.");
if (JsonSerializer.IsReflectionEnabledByDefault ||
    consumerLog.ConversationId != "c" || consumerLog.Revision != "r" ||
    consumerLog.ExtensionData?["$type"].GetString() != "chat.bsky.convo.defs#logFutureEvent")
{
    throw new InvalidOperationException("The generated consumer context lost an unknown log entry's fields or enabled reflection.");
}

const string consumerUser = """{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"}""";
const string consumerProfile = """{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz","handle":"bsky.app"}""";
const string consumerMessageFields = """
    ,"message":{"$type":"chat.bsky.convo.defs#messageView","id":"message","rev":"message-revision",
    "text":"hello","sender":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"},"sentAt":"2026-10-12T00:00:00Z"}
    """;
const string consumerReactionFields = """
    ,"reaction":{"value":"x","sender":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"},"createdAt":"2026-10-12T00:00:00Z"}
    """;
string consumerProfiles = $$""","relatedProfiles":[{{consumerProfile}}]""";
string consumerMember = $$""","member":{{consumerProfile}}""";

const string consumerGalleryJson = """
    {"$type":"app.bsky.embed.gallery#view","items":[
      {"$type":"app.bsky.embed.gallery#viewImage","thumbnail":"/thumb","fullsize":"/fullsize","alt":"alt",
       "aspectRatio":{"width":1,"height":1},"futureImageField":{"value":42}},
      {"$type":"app.bsky.embed.gallery#viewFutureItem","futureProperty":{"nested":[1,false,null]}}]}
    """;
JsonTypeInfo<EmbeddedView> consumerEmbedInfo =
    (JsonTypeInfo<EmbeddedView>)consumerLogOptions.GetTypeInfo(typeof(EmbeddedView));
EmbeddedView consumerGallery = JsonSerializer.Deserialize(consumerGalleryJson, consumerEmbedInfo)
    ?? throw new InvalidOperationException("The generated consumer context lost a gallery view.");
if (consumerGallery is not idunno.Bluesky.Embed.Gallery.View { Items.Count: 2 } gallery ||
    gallery.Items.First() is not idunno.Bluesky.Embed.Gallery.ViewImage { AltText: "alt" } ||
    gallery.Items.Last() is not idunno.Bluesky.Embed.Gallery.UnknownGalleryViewItem)
{
    throw new InvalidOperationException("The generated consumer context lost a gallery item.");
}

using (JsonDocument galleryDocument = JsonDocument.Parse(JsonSerializer.Serialize(consumerGallery, consumerEmbedInfo)))
{
    JsonElement[] items = [.. galleryDocument.RootElement.GetProperty("items").EnumerateArray()];
    if (items[0].GetProperty("$type").GetString() != "app.bsky.embed.gallery#viewImage" ||
        items[0].GetProperty("futureImageField").GetProperty("value").GetInt32() != 42 ||
        items[1].GetProperty("$type").GetString() != "app.bsky.embed.gallery#viewFutureItem" ||
        items[1].GetProperty("futureProperty").GetProperty("nested").GetRawText() != "[1,false,null]")
    {
        throw new InvalidOperationException("The generated consumer context lost a gallery discriminator or item field.");
    }
}

string nestedProfileLogJson = $$"""
    {"$type":"chat.bsky.convo.defs#logCreateMessage","convoId":"c","rev":"r"{{consumerMessageFields}},
     "relatedProfiles":[{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz","handle":"bsky.app",
       "viewer":{"muted":true},
       "verification":{"verifiedStatus":"valid","trustedVerifierStatus":"future-status",
         "verifications":[{"issuer":"did:plc:ewvi7nxzyoun6zhxrhs64oiz",
           "uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.graph.verification/example",
           "isValid":true,"createdAt":"2026-10-12T00:00:00Z"}]},
       "kind":{"$type":"chat.bsky.actor.defs#groupConvoMember","role":"member","addedBy":{{consumerProfile}}
       }
     }]}
    """;
CreateMessage nestedProfileLog = JsonSerializer.Deserialize(nestedProfileLogJson, consumerLogInfo) as CreateMessage
    ?? throw new InvalidOperationException("The generated consumer context lost a log with nested profile data.");
idunno.Bluesky.Chat.Actor.ProfileViewBasic nestedProfile = nestedProfileLog.RelatedProfiles.Single();
if (nestedProfile.Viewer?.Muted is not true ||
    nestedProfile.Verification is not { VerifiedStatus: VerificationStatus.Valid, TrustedVerifierStatus: VerificationStatus.Unknown } ||
    nestedProfile.Verification.Verifications.Single().IsValid is not true ||
    nestedProfile.Kind is not GroupConversationMember { Role: "member", AddedBy.Handle: not null })
{
    throw new InvalidOperationException("The generated consumer context lost nested profile values.");
}

using (JsonDocument profileDocument = JsonDocument.Parse(JsonSerializer.Serialize<LogBase>(nestedProfileLog, consumerLogInfo)))
{
    JsonElement profile = profileDocument.RootElement.GetProperty("relatedProfiles")[0];
    if (profile.GetProperty("verification").GetProperty("trustedVerifierStatus").GetString() != "future-status" ||
        profile.GetProperty("kind").GetProperty("$type").GetString() != "chat.bsky.actor.defs#groupConvoMember")
    {
        throw new InvalidOperationException("The generated consumer context lost a nested profile discriminator or status.");
    }
}

static string SystemMessageFields(string dataType, string dataFields)
{
    return $$"""
        ,"message":{"$type":"chat.bsky.convo.defs#systemMessageView","id":"message","rev":"message-revision",
        "sentAt":"2026-10-12T00:00:00Z","data":{"$type":"chat.bsky.convo.defs#{{dataType}}"{{dataFields}} } }
        """;
}

(string Discriminator, string TypeName, string Fields)[] consumerLogCases =
[
    ("logAcceptConvo", nameof(AcceptConversation), ""),
    ("logAddMember", nameof(AddMember), SystemMessageFields("systemMessageDataAddMember", $$""","member":{{consumerUser}},"role":"member","addedBy":{{consumerUser}}""") + consumerProfiles),
    ("logAddReaction", nameof(AddReaction), consumerMessageFields + consumerReactionFields + consumerProfiles),
    ("logApproveJoinRequest", nameof(ApproveJoinRequest), consumerMember),
    ("logBeginConvo", nameof(BeginConversation), ""),
    ("logCreateJoinLink", nameof(CreateJoinLink), SystemMessageFields("systemMessageDataCreateJoinLink", "")),
    ("logCreateMessage", nameof(CreateMessage), consumerMessageFields + consumerProfiles),
    ("logDeleteMessage", nameof(DeleteMessage), consumerMessageFields),
    ("logDisableJoinLink", nameof(DisableJoinLink), SystemMessageFields("systemMessageDataDisableJoinLink", "")),
    ("logEditGroup", nameof(EditGroup), SystemMessageFields("systemMessageDataEditGroup", "")),
    ("logEditJoinLink", nameof(EditJoinLink), SystemMessageFields("systemMessageDataEditJoinLink", "")),
    ("logEnableJoinLink", nameof(EnableJoinLink), SystemMessageFields("systemMessageDataEnableJoinLink", "")),
    ("logIncomingJoinRequest", nameof(IncomingJoinRequest), consumerMember),
    ("logLeaveConvo", nameof(LeaveConversation), ""),
    ("logLockConvo", nameof(LockConversation), SystemMessageFields("systemMessageDataLockConvo", $$""","lockedBy":{{consumerUser}}""") + consumerProfiles),
    ("logLockConvoPermanently", nameof(LockConversationPermanently), SystemMessageFields("systemMessageDataLockConvoPermanently", $$""","lockedBy":{{consumerUser}}""") + consumerProfiles),
    ("logMemberJoin", nameof(MemberJoin), SystemMessageFields("systemMessageDataMemberJoin", $$""","member":{{consumerUser}},"role":"member" """) + consumerProfiles),
    ("logMemberLeave", nameof(MemberLeave), SystemMessageFields("systemMessageDataMemberLeave", $$""","member":{{consumerUser}}""") + consumerProfiles),
    ("logMuteConvo", nameof(MuteConversation), ""),
    ("logOutgoingJoinRequest", nameof(OutgoingJoinRequest), ""),
    ("logReadConvo", nameof(ReadConversation), consumerMessageFields),
    ("logReadJoinRequests", nameof(ReadJoinRequests), ""),
    ("logReadMessage", "ReadMessage", consumerMessageFields),
    ("logRejectJoinRequest", nameof(RejectJoinRequest), consumerMember),
    ("logRemoveMember", nameof(RemoveMember), SystemMessageFields("systemMessageDataRemoveMember", $$""","member":{{consumerUser}},"removedBy":{{consumerUser}}""") + consumerProfiles),
    ("logRemoveReaction", nameof(RemoveReaction), consumerMessageFields + consumerReactionFields + consumerProfiles),
    ("logUnlockConvo", nameof(UnlockConversation), SystemMessageFields("systemMessageDataUnlockConvo", $$""","unlockedBy":{{consumerUser}}""") + consumerProfiles),
    ("logUnmuteConvo", nameof(UnmuteConversation), ""),
    ("logWithdrawIncomingJoinRequest", nameof(WithdrawIncomingJoinRequest), consumerMember),
    ("logWithdrawOutgoingJoinRequest", nameof(WithdrawOutgoingJoinRequest), "")
];

LogBase? knownConsumerLog = null;
foreach ((string discriminator, string typeName, string fields) in consumerLogCases)
{
    string json = $$"""
        {"$type":"chat.bsky.convo.defs#{{discriminator}}","convoId":"c","rev":"r","futureField":42{{fields}} }
        """;
    LogBase log = JsonSerializer.Deserialize(json, consumerLogInfo)
        ?? throw new InvalidOperationException($"Consumer log {discriminator} was not deserialized.");
    string serialized = JsonSerializer.Serialize(log, consumerLogInfo);
    LogBase roundTrip = JsonSerializer.Deserialize(serialized, consumerLogInfo)
        ?? throw new InvalidOperationException($"Consumer log {discriminator} did not round-trip.");
    using JsonDocument document = JsonDocument.Parse(serialized);
    if (log.GetType().Name != typeName || roundTrip.GetType().Name != typeName ||
        roundTrip.ConversationId != "c" || roundTrip.Revision != "r" ||
        roundTrip.ExtensionData?["futureField"].GetInt32() != 42 ||
        document.RootElement.GetProperty("$type").GetString() != $"chat.bsky.convo.defs#{discriminator}")
    {
        throw new InvalidOperationException($"Consumer log {discriminator} lost its type or fields.");
    }

    if (log is AcceptConversation)
    {
        knownConsumerLog = log;
    }
}

if (knownConsumerLog is null)
{
    throw new InvalidOperationException("The consumer did not deserialize a known log entry.");
}

JsonTypeInfo<SmokeLogEnvelope> consumerLogEnvelopeInfo =
    (JsonTypeInfo<SmokeLogEnvelope>)consumerUnionOptions.GetTypeInfo(typeof(SmokeLogEnvelope));
foreach (LogBase log in new[] { knownConsumerLog, consumerLog })
{
    SmokeLogEnvelope envelope = new() { First = log, Second = log };
    SmokeLogEnvelope? roundTrip = JsonSerializer.Deserialize(
        JsonSerializer.Serialize(envelope, consumerLogEnvelopeInfo), consumerLogEnvelopeInfo);
    if (roundTrip?.First?.GetType() != log.GetType() || !ReferenceEquals(roundTrip.First, roundTrip.Second))
    {
        throw new InvalidOperationException("The generated consumer context lost a shared log reference.");
    }
}

static void ConfigureCustomLexicon(JsonSerializerOptions configured)
{
    configured.TypeInfoResolverChain.Insert(0, SmokeCustomLexiconContext.Default);
    configured.ReferenceHandler = ReferenceHandler.Preserve;
}

JsonSerializerOptions customLexiconReadOptions = AtProtoJsonSerializerOptions.CreateReadOptions(ConfigureCustomLexicon);
JsonSerializerOptions customLexiconWriteOptions = AtProtoJsonSerializerOptions.CreateWriteOptions(ConfigureCustomLexicon);
JsonTypeInfo<SmokeCustomUnion> customUnionInfo =
    (JsonTypeInfo<SmokeCustomUnion>)customLexiconReadOptions.GetTypeInfo(typeof(SmokeCustomUnion));
SmokeCustomUnion customKnown = JsonSerializer.Deserialize(
    """{"$type":"example.union#known","label":"known"}""", customUnionInfo)
    ?? throw new InvalidOperationException("The custom known union variant was not decoded.");
SmokeCustomUnion customUnknown = JsonSerializer.Deserialize(
    """{"nested":{"items":[1,null]},"$type":"example.union#future"}""", customUnionInfo)
    ?? throw new InvalidOperationException("The custom unknown union variant was not decoded.");
if (customKnown is not SmokeCustomKnownUnion { Label: "known" } ||
    customUnknown.GetType() != typeof(SmokeCustomUnion) ||
    customUnknown.ExtensionData?["$type"].GetString() != "example.union#future" ||
    customUnknown.ExtensionData["nested"].GetProperty("items").GetRawText() != "[1,null]")
{
    throw new InvalidOperationException("The custom union did not retain known and unknown variants.");
}
SmokeCustomUnionEnvelope customEnvelope = new() { First = customUnknown, Second = customUnknown };
JsonTypeInfo<SmokeCustomUnionEnvelope> customEnvelopeWriteInfo =
    (JsonTypeInfo<SmokeCustomUnionEnvelope>)customLexiconWriteOptions.GetTypeInfo(typeof(SmokeCustomUnionEnvelope));
JsonTypeInfo<SmokeCustomUnionEnvelope> customEnvelopeReadInfo =
    (JsonTypeInfo<SmokeCustomUnionEnvelope>)customLexiconReadOptions.GetTypeInfo(typeof(SmokeCustomUnionEnvelope));
SmokeCustomUnionEnvelope? customRoundTrip = JsonSerializer.Deserialize(
    JsonSerializer.Serialize(customEnvelope, customEnvelopeWriteInfo), customEnvelopeReadInfo);
if (customRoundTrip?.First?.ExtensionData?["$type"].GetString() != "example.union#future" ||
    !ReferenceEquals(customRoundTrip.First, customRoundTrip.Second))
{
    throw new InvalidOperationException("The custom union lost its discriminator or shared reference.");
}

const string emptyTagPostJson = """
    {
      "$type":"app.bsky.feed.post",
      "text":"# #normal",
      "createdAt":"2026-10-08T15:43:06.08711400Z",
      "facets":[
        {"index":{"byteStart":0,"byteEnd":1},"features":[{"$type":"app.bsky.richtext.facet#tag","tag":""}]},
        {"index":{"byteStart":2,"byteEnd":9},"features":[{"$type":"app.bsky.richtext.facet#tag","tag":"normal"}]}
      ],
      "tags":["","normal"]
    }
    """;
Post emptyTagPost = JsonSerializer.Deserialize(emptyTagPostJson, postTypeInfo)
    ?? throw new InvalidOperationException("The post with an empty tag facet was not deserialized.");
Post? emptyTagRoundTrip = JsonSerializer.Deserialize(JsonSerializer.Serialize(emptyTagPost, postTypeInfo), postTypeInfo);
if (emptyTagRoundTrip?.Facets is not { Count: 2 } tagFacets ||
    tagFacets.First().Features.Single() is not TagFacetFeature { Tag: "" } ||
    tagFacets.Last().Features.Single() is not TagFacetFeature { Tag: "normal" })
{
    throw new InvalidOperationException("The empty and normal tag facets were not preserved.");
}
if (emptyTagRoundTrip.Tags is not { Count: 2 } externalTags ||
    externalTags.First() != "" ||
    externalTags.Last() != "normal")
{
    throw new InvalidOperationException("The empty top-level post tag was not preserved.");
}

const string emptyFeaturesFacetJson = """
    {"$type":"app.bsky.richtext.facet","index":{"byteStart":0,"byteEnd":0},"features":[]}
    """;
JsonTypeInfo<Facet> facetTypeInfo = (JsonTypeInfo<Facet>)BlueskyJsonSerializerOptions.Default.GetTypeInfo(typeof(Facet));
Facet emptyFeaturesFacet = JsonSerializer.Deserialize(emptyFeaturesFacetJson, facetTypeInfo)
    ?? throw new InvalidOperationException("The empty-features facet was not deserialized.");
Facet? emptyFeaturesRoundTrip = JsonSerializer.Deserialize(
    JsonSerializer.Serialize(emptyFeaturesFacet, facetTypeInfo),
    facetTypeInfo);
if (emptyFeaturesRoundTrip is null || emptyFeaturesRoundTrip.Features.Count != 0)
{
    throw new InvalidOperationException("The empty-features facet was not preserved.");
}

Uri service = new("https://offline.invalid");
using OfflineHttpMessageHandler handler = new();
OfflineHttpClientFactory httpClientFactory = new(handler);

JetstreamOptions replayOptions = new() { ReplayLiveBufferCapacity = 8192 };
using (AtProtoJetstream replay = new(options: replayOptions))
using (AtProtoJetstream factoryReplay = new(httpClientFactory, options: replayOptions))
using (AtProtoJetstream builtReplay = AtProtoJetstream.CreateBuilder()
    .SetReplayLiveBufferCapacity(8192)
    .WithHttpClientFactory(httpClientFactory)
    .Build())
{
    if (!replayOptions.ToString().Contains("ReplayLiveBufferCapacity = 8192", StringComparison.Ordinal))
    {
        throw new InvalidOperationException("The replay capacity was not retained in option diagnostics.");
    }
}

using (AtProtoAgent agent = new(service, httpClientFactory))
{
    AtProtoHttpResult<ServerDescription> describeServerResult = await agent.DescribeServer(service);
    describeServerResult.EnsureSucceeded();

    if (describeServerResult.Result.Did != "did:web:offline.invalid" ||
        describeServerResult.Result.Contact?.Email != "test@offline.invalid")
    {
        throw new InvalidOperationException("The server description was not deserialized correctly.");
    }

    AtProtoHttpResult<AtProtoRepositoryRecord> getRecordResult = await agent.GetRawRecord(
        new AtUri("at://did:plc:test/app.bsky.actor.profile/self"),
        service,
        CancellationToken.None);
    getRecordResult.EnsureSucceeded();

    if (getRecordResult.Result.Value?["displayName"]?.GetValue<string>() != "Offline Profile")
    {
        throw new InvalidOperationException("The repository record was not deserialized correctly.");
    }

    string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"sub":"did:plc:smoke","exp":4102444800}"""))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    agent.Credentials = new AccessCredentials(
        service: service,
        authenticationType: AuthenticationType.UsernamePassword,
        accessToken: $"eyJhbGciOiJub25lIn0.{payload}.",
        refreshToken: "offline-only");
    (await agent.RequestPlcOperationSignature()).EnsureSucceeded();
    AtProtoHttpResult<JsonElement?> signed = await agent.SignPlcOperation(
        token: "offline-code",
        rotationKeys: ["did:key:rotation"],
        alsoKnownAs: ["at://offline.invalid"],
        verificationMethods: new JsonObject { ["atproto"] = "did:key:repo" },
        services: []);
    signed.EnsureSucceeded();
    (await agent.SubmitPlcOperation(signed.Result.Value)).EnsureSucceeded();
}

using (BlueskyAgent agent = new(httpClientFactory))
{
    AtProtoHttpResult<ProfileViewDetailed> getProfileResult = await agent.GetProfile(
        AtIdentifier.Create("offline.invalid"));
    getProfileResult.EnsureSucceeded();

    if (getProfileResult.Result.Did != "did:plc:test" ||
        getProfileResult.Result.Handle != "offline.invalid" ||
        getProfileResult.Result.DisplayName != "Offline User")
    {
        throw new InvalidOperationException("The Bluesky profile was not deserialized correctly.");
    }
}

if (handler.RequestCount != 6)
{
    throw new InvalidOperationException($"Expected six offline requests, but received {handler.RequestCount}.");
}

#pragma warning disable CA1303 // The smoke test emits a fixed diagnostic message, not localized application UI.
Console.WriteLine("Offline public API smoke test passed.");
#pragma warning restore CA1303

// Runs an action that must fail with a JsonException, and throws failureMessage if it does not.
//
// Every expected-exception check in this file must go through this helper rather than an inline
// try/catch in the top-level program. ILLink 9.0.x and 10.0.x before the fix for
// https://github.com/dotnet/runtime/issues/131088 (dotnet/runtime#131236, backported to
// release/10.0 in dotnet/runtime#132980) scan exception handlers only once when they remove
// unreachable code. In a method where they fold a constant, such as the
// JsonSerializer.IsReflectionEnabledByDefault feature switch checked below, a try block that is
// reachable only by leaving a previous catch block is wrongly treated as unreachable. ILLink then
// deletes its catch clause and all code reachable only through it. Back-to-back inline
// "try { ...; throw; } catch (JsonException) { }" checks in the top-level program trigger this: the
// trimmed smoke crashed with an unhandled JsonException that the source plainly catches, and the
// checks that followed it were silently removed. Keeping each try/catch in its own small method gives
// it an ordinary entry point, so ILLink cannot misclassify it. See devnotes/trimming-illink-exception-handlers.md.
static void ExpectJsonException(Action action, string failureMessage)
{
    try
    {
        action();
    }
    catch (JsonException)
    {
        return;
    }

    throw new InvalidOperationException(failureMessage);
}

static void AssertOpenUnionRoundTrip<TBase>(string json, Type expectedType, bool preservePayload, JsonSerializerOptions? options = null)
    where TBase : class
{
    JsonTypeInfo<TBase> typeInfo = (JsonTypeInfo<TBase>)(options ?? BlueskyJsonSerializerOptions.Default).GetTypeInfo(typeof(TBase));
    TBase value = JsonSerializer.Deserialize(json, typeInfo)
        ?? throw new InvalidOperationException($"The {typeof(TBase).Name} union returned null.");
    if (!expectedType.IsInstanceOfType(value))
    {
        throw new InvalidOperationException($"The {typeof(TBase).Name} union returned {value.GetType()} instead of {expectedType}.");
    }

    using JsonDocument original = JsonDocument.Parse(json);
    using JsonDocument serialized = JsonDocument.Parse(JsonSerializer.Serialize(value, typeInfo));
    if (original.RootElement.GetProperty("$type").GetString() != serialized.RootElement.GetProperty("$type").GetString() ||
        (preservePayload && !JsonElement.DeepEquals(original.RootElement, serialized.RootElement)))
    {
        throw new InvalidOperationException($"The {typeof(TBase).Name} union did not preserve its discriminator or unknown payload.");
    }
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(LateBoundRecord), "smoke.container")]
[JsonDerivedType(typeof(LateBoundRejectedNullRecord), "smoke.rejectedNull")]
internal abstract class LateBoundRecordBase;

internal sealed class LateBoundRecord : LateBoundRecordBase
{
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public SmokeSentinelNullValue? Sentinel { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public SmokeDefaultNullValue? DefaultNull { get; set; }

    public LateBoundStructPayload Payload { get; set; }

    [JsonConverter(typeof(LateBoundStructPayloadConverter))]
    public LateBoundStructPayload PropertyPayload { get; set; }

    [JsonConverter(typeof(LateBoundReferenceConverter))]
    public LateBoundNestedRecordBase? Reference { get; set; }
}

internal sealed class LateBoundRejectedNullRecord : LateBoundRecordBase
{
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public SmokeRejectedNullValue? Value { get; set; }
}

[JsonConverter(typeof(SmokeSentinelNullConverter))]
internal sealed record SmokeSentinelNullValue(string Value);

[JsonConverter(typeof(SmokeDefaultNullConverter))]
internal sealed record SmokeDefaultNullValue(string Value);

[JsonConverter(typeof(SmokeRejectedNullConverter))]
internal sealed record SmokeRejectedNullValue(string Value);

internal sealed class SmokeSentinelNullConverter : JsonConverter<SmokeSentinelNullValue>
{
    public override bool HandleNull => true;

    public override SmokeSentinelNullValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.TokenType == JsonTokenType.Null ? "read-null" : reader.GetString()!);

    public override void Write(Utf8JsonWriter writer, SmokeSentinelNullValue value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value?.Value ?? "write-null");
}

internal sealed class SmokeDefaultNullConverter : JsonConverter<SmokeDefaultNullValue>
{
    public override SmokeDefaultNullValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.TokenType == JsonTokenType.Null ? throw new JsonException("Unexpected null.") : reader.GetString()!);

    public override void Write(Utf8JsonWriter writer, SmokeDefaultNullValue value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value?.Value ?? throw new JsonException("Unexpected null."));
}

internal sealed class SmokeRejectedNullConverter : JsonConverter<SmokeRejectedNullValue>
{
    public override bool HandleNull => true;

    public override SmokeRejectedNullValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.TokenType == JsonTokenType.Null ? throw new JsonException("Null is not permitted.") : reader.GetString()!);

    public override void Write(Utf8JsonWriter writer, SmokeRejectedNullValue value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value?.Value ?? throw new JsonException("Null is not permitted."));
}

internal sealed class LateBoundReferenceConverter : JsonConverter<LateBoundNestedRecordBase>
{
    public override LateBoundNestedRecordBase? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        JsonTypeInfo<LateBoundNestedRecordBase?> typeInfo =
            (JsonTypeInfo<LateBoundNestedRecordBase?>)options.GetTypeInfo(typeof(LateBoundNestedRecordBase));
        return JsonSerializer.Deserialize(document.RootElement.GetProperty("record"), typeInfo);
    }

    public override void Write(Utf8JsonWriter writer, LateBoundNestedRecordBase value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("record");
        JsonTypeInfo<LateBoundNestedRecordBase?> typeInfo =
            (JsonTypeInfo<LateBoundNestedRecordBase?>)options.GetTypeInfo(typeof(LateBoundNestedRecordBase));
        JsonSerializer.Serialize(writer, value, typeInfo);
        writer.WriteEndObject();
    }
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(LateBoundNestedRecord), "smoke.nested")]
internal abstract class LateBoundNestedRecordBase;

internal sealed class LateBoundNestedRecord : LateBoundNestedRecordBase
{
    public string Value { get; set; } = string.Empty;

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

[JsonConverter(typeof(LateBoundStructPayloadConverter))]
internal readonly record struct LateBoundStructPayload(LateBoundNestedRecordBase? Record);

internal sealed class LateBoundStructPayloadConverter : JsonConverter<LateBoundStructPayload>
{
    public override LateBoundStructPayload Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        JsonTypeInfo<LateBoundNestedRecordBase?> typeInfo =
            (JsonTypeInfo<LateBoundNestedRecordBase?>)options.GetTypeInfo(typeof(LateBoundNestedRecordBase));
        return new(JsonSerializer.Deserialize(document.RootElement.GetProperty("record"), typeInfo));
    }

    public override void Write(Utf8JsonWriter writer, LateBoundStructPayload value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("record");
        JsonTypeInfo<LateBoundNestedRecordBase?> typeInfo =
            (JsonTypeInfo<LateBoundNestedRecordBase?>)options.GetTypeInfo(typeof(LateBoundNestedRecordBase));
        JsonSerializer.Serialize(writer, value.Record, typeInfo);
        writer.WriteEndObject();
    }
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(SmokeCollectionRecord), "smoke.collections")]
internal abstract class SmokeCollectionRecordBase;

internal sealed class SmokeCollectionRecord : SmokeCollectionRecordBase
{
    public SmokeRecordList Records { get; set; } = [];

    public SmokeRecordDictionary Dictionary { get; set; } = [];
}

internal sealed class SmokeRecordList : List<LateBoundNestedRecordBase>;

internal sealed class SmokeRecordDictionary : Dictionary<string, LateBoundNestedRecordBase>;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(SmokeKeyRecord), "smoke.keys")]
internal abstract class SmokeKeyRecordBase;

internal sealed class SmokeKeyRecord : SmokeKeyRecordBase
{
    public Dictionary<SmokeKey, string> Values { get; set; } = [];

    public object? RuntimeValue { get; set; }
}

[JsonConverter(typeof(SmokeKeyConverter))]
internal sealed record SmokeKey(string Value)
{
    public LateBoundNestedRecord? Record { get; init; }
}

internal sealed class SmokeKeyConverter : JsonConverter<SmokeKey>
{
    public override SmokeKey Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.StartObject)
        {
            JsonTypeInfo<LateBoundNestedRecordBase> info =
                (JsonTypeInfo<LateBoundNestedRecordBase>)options.GetTypeInfo(typeof(LateBoundNestedRecordBase));
            LateBoundNestedRecord record = JsonSerializer.Deserialize(ref reader, info) as LateBoundNestedRecord
                ?? throw new InvalidOperationException("The nested key value could not be decoded.");
            return new(record.Value) { Record = record };
        }
        return new(reader.GetString()!);
    }

    public override void Write(Utf8JsonWriter writer, SmokeKey value, JsonSerializerOptions options)
    {
        if (value.Record is not null)
        {
            JsonTypeInfo<LateBoundNestedRecordBase> info =
                (JsonTypeInfo<LateBoundNestedRecordBase>)options.GetTypeInfo(typeof(LateBoundNestedRecordBase));
            JsonSerializer.Serialize<LateBoundNestedRecordBase>(writer, value.Record, info);
        }
        else
        {
            writer.WriteStringValue(value.Value);
        }
    }

    public override SmokeKey ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.GetString()!["key:".Length..]);

    public override void WriteAsPropertyName(Utf8JsonWriter writer, SmokeKey value, JsonSerializerOptions options) =>
        writer.WritePropertyName("key:" + value.Value);
}

internal sealed class SmokeCustomResolver : IJsonTypeInfoResolver
{
    internal int Callbacks { get; private set; }

    public JsonTypeInfo? GetTypeInfo(Type type, JsonSerializerOptions options)
    {
        JsonTypeInfo? info = ((IJsonTypeInfoResolver)LateBoundSourceGenerationContext.Default).GetTypeInfo(type, options);
        if (info is not null && (type == typeof(LateBoundNestedRecordBase) || type == typeof(LateBoundNestedRecord)))
        {
            info.OnDeserialized = _ => Callbacks++;
            if (type == typeof(LateBoundNestedRecord))
            {
                info.Properties.Single(property => property.Name == "value").Name = "customValue";
            }
        }
        return info;
    }
}

internal sealed class SmokeReferenceHandler : ReferenceHandler
{
    public override ReferenceResolver CreateResolver() => new SmokeReferenceResolver();
}

internal sealed class SmokeReferenceResolver : ReferenceResolver
{
    private readonly Dictionary<string, object> _readReferences = new(StringComparer.Ordinal);
    private readonly Dictionary<object, string> _writeReferences = new(ReferenceEqualityComparer.Instance);

    public override void AddReference(string referenceId, object value) => _readReferences.Add(referenceId, value);

    public override object ResolveReference(string referenceId) => _readReferences[referenceId];

    public override string GetReference(object value, out bool alreadyExists)
    {
        alreadyExists = _writeReferences.TryGetValue(value, out string? id);
        if (alreadyExists)
        {
            return id!;
        }
        id = (_writeReferences.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        _writeReferences.Add(value, id);
        return id;
    }
}

internal sealed class SmokeUnionEnvelope
{
    public ThreadGateRule? First { get; set; }

    public ThreadGateRule? Second { get; set; }
}

/// <summary>
/// Exercises consumer-generated reference handling for nested embedded views.
/// </summary>
internal sealed class SmokeEmbeddedReferenceEnvelope
{
    /// <summary>
    /// Gets or sets the nested embedded view under test.
    /// </summary>
    public EmbeddedView? Embed { get; set; }

    /// <summary>
    /// Gets or sets a view shared with the nested embedded record.
    /// </summary>
    public idunno.Bluesky.View? Shared { get; set; }

    /// <summary>
    /// Gets or sets a gallery view shared with the nested embedded media.
    /// </summary>
    public EmbeddedView? SharedMedia { get; set; }
}

internal sealed class SmokeLogEnvelope
{
    public LogBase? First { get; set; }

    public LogBase? Second { get; set; }
}

[JsonPolymorphic]
[JsonDerivedType(typeof(SmokeCustomKnownUnion), "example.union#known")]
internal record SmokeCustomUnion : IOpenLexiconUnion
{
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? ExtensionData { get; set; }
}

internal sealed record SmokeCustomKnownUnion : SmokeCustomUnion
{
    public string? Label { get; set; }
}

internal sealed class SmokeCustomUnionEnvelope
{
    public SmokeCustomUnion? First { get; set; }

    public SmokeCustomUnion? Second { get; set; }
}

[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SmokeCustomUnion))]
[JsonSerializable(typeof(SmokeCustomUnionEnvelope))]
internal sealed partial class SmokeCustomLexiconContext : JsonSerializerContext;

// Follows the consumer-context guidance in docs/docs/sourceGeneration.md: lexicon optional values are omitted, never written as null.
[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SmokeUnionEnvelope))]
[JsonSerializable(typeof(SmokeEmbeddedReferenceEnvelope))]
[JsonSerializable(typeof(SmokeLogEnvelope))]
[JsonSerializable(typeof(LogBase))]
[JsonSerializable(typeof(EmbeddedBase))]
[JsonSerializable(typeof(EmbeddedMediaBase))]
[JsonSerializable(typeof(EmbeddedRecordView))]
[JsonSerializable(typeof(EmbeddedRecordWithMediaView))]
[JsonSerializable(typeof(EmbeddedView))]
[JsonSerializable(typeof(PostViewBase))]
[JsonSerializable(typeof(Post))]
[JsonSerializable(typeof(idunno.Bluesky.Graph.RelationshipType))]
[JsonSerializable(typeof(idunno.Bluesky.Chat.Group.JoinLinkPreviewViewBase))]
[JsonSerializable(typeof(idunno.Bluesky.Unspecced.ThreadItemValue))]
[JsonSerializable(typeof(idunno.AtProto.Moderation.ModerationReport), TypeInfoPropertyName = "AtProtoModerationReport")]
[JsonSerializable(typeof(idunno.AtProto.Moderation.SubjectType), TypeInfoPropertyName = "AtProtoSubjectType")]
[JsonSerializable(typeof(idunno.Bluesky.Actor.ProfileViewBasic), TypeInfoPropertyName = "ActorProfileViewBasic")]
[JsonSerializable(typeof(IReadOnlyCollection<idunno.Bluesky.Actor.ProfileViewBasic>), TypeInfoPropertyName = "ActorProfileViewBasicReadOnlyCollection")]
[JsonSerializable(typeof(idunno.Bluesky.Embed.View), TypeInfoPropertyName = "EmbedView")]
[JsonSerializable(typeof(idunno.Bluesky.View), TypeInfoPropertyName = "BlueskyView")]
[JsonSerializable(typeof(idunno.Bluesky.Embed.Gallery.View), TypeInfoPropertyName = "EmbedGalleryView")]
[JsonSerializable(typeof(idunno.Bluesky.Embed.External.GalleryView), TypeInfoPropertyName = "ExternalGalleryView")]
[JsonSerializable(typeof(idunno.Bluesky.Embed.External.View), TypeInfoPropertyName = "ExternalView")]
[JsonSerializable(typeof(idunno.Bluesky.Embed.External.Source.View), TypeInfoPropertyName = "ExternalSourceView")]
[JsonSerializable(typeof(idunno.Bluesky.Chat.Group.JoinLinkView), TypeInfoPropertyName = "GroupJoinLinkView")]
[JsonSerializable(typeof(idunno.Bluesky.Actor.ViewerState), TypeInfoPropertyName = "ActorViewerState")]
[JsonSerializable(typeof(idunno.Bluesky.Chat.Actor.Declaration), TypeInfoPropertyName = "ChatActorDeclaration")]
[JsonSerializable(typeof(SmokeSpacePolicyEnvelope))]
[JsonSerializable(typeof(SpacePolicy))]
[JsonSerializable(typeof(SmokeSelfLabelsEnvelope))]
[JsonSerializable(typeof(SkeletonReason))]
internal sealed partial class SmokeUnionContext : JsonSerializerContext;

/// <summary>
/// Exercises consumer-generated serialization of the open self-labels union, whose converter must be public.
/// </summary>
internal sealed class SmokeSelfLabelsEnvelope
{
    public SelfLabels? Labels { get; set; }
}

/// <summary>
/// Exercises consumer-generated serialization of the open space policy union under reference handling.
/// </summary>
internal sealed class SmokeSpacePolicyEnvelope
{
    public SpacePolicy? Policy { get; set; }
}

[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(LateBoundRecordBase))]
[JsonSerializable(typeof(LateBoundRecord))]
[JsonSerializable(typeof(LateBoundRejectedNullRecord))]
[JsonSerializable(typeof(LateBoundStructPayload))]
[JsonSerializable(typeof(LateBoundNestedRecordBase))]
[JsonSerializable(typeof(LateBoundNestedRecord))]
[JsonSerializable(typeof(SmokeCollectionRecordBase))]
[JsonSerializable(typeof(SmokeCollectionRecord))]
[JsonSerializable(typeof(SmokeKeyRecordBase))]
[JsonSerializable(typeof(SmokeKeyRecord))]
[JsonSerializable(typeof(Dictionary<SmokeKey, SmokeKey>))]
internal sealed partial class LateBoundSourceGenerationContext : JsonSerializerContext;

internal sealed class OfflineHttpClientFactory(OfflineHttpMessageHandler handler) : IHttpClientFactory
{
    private readonly OfflineHttpMessageHandler _handler = handler;

    public HttpClient CreateClient(string _) => new(_handler, disposeHandler: false);
}

internal sealed class OfflineChatHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.RequestUri?.AbsolutePath != "/xrpc/chat.bsky.convo.getLog")
        {
            throw new InvalidOperationException($"Unexpected request URI {request.RequestUri}.");
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"logs":[{"$type":"chat.bsky.convo.defs#logFutureEvent","convoId":42}]}""",
                Encoding.UTF8,
                "application/json"),
            RequestMessage = request
        });
    }
}

internal sealed class OfflineSpaceWritersHandler : HttpMessageHandler
{
    private readonly ECDsa _issuer = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        string response;
        if (request.RequestUri?.AbsolutePath == "/xrpc/com.atproto.space.authorizeSpaceSync")
        {
            using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(cancellationToken));
            string key = body.RootElement.GetProperty("credentialKey").GetString()!;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string header = Encode("""{"alg":"ES256","kid":"#atproto","typ":"atproto-space-credential+jwt"}""");
            string payload = Encode($$$"""{"iss":"did:web:offline.invalid","sub":"at:space/did:web:offline.invalid/app.bsky.bookmark/test","iat":{{{now}}},"exp":{{{now + 300}}},"jti":"smoke","cnf":{"kid":"{{{key}}}"}}""");
            string unsigned = $"{header}.{payload}";
            byte[] signature = _issuer.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            response = $$"""{"credential":"{{unsigned}}.{{Encode(signature)}}"}""";
        }
        else if (request.RequestUri?.AbsolutePath == "/.well-known/did.json")
        {
            byte[] privateKey = _issuer.ExportPkcs8PrivateKey();
            try
            {
                using LabelSigningKey publicKey = LabelSigningKey.ImportPkcs8PrivateKey(privateKey);
                response = $$"""{"id":"did:web:offline.invalid","verificationMethod":[{"id":"did:web:offline.invalid#atproto","type":"Multikey","controller":"did:web:offline.invalid","publicKeyMultibase":"{{publicKey.ExportPublicKeyMultibase()}}"}]}""";
            }
            finally
            {
                CryptographicOperations.ZeroMemory(privateKey);
            }
        }
        else if (request.RequestUri?.AbsolutePath == "/xrpc/com.atproto.space.listWriters")
        {
            response = """{"repos":[{"$type":"com.atproto.space.defs#futureUpdate","payload":42},{"$type":"com.atproto.space.defs#repoRemoved","repo":"did:plc:writer","spaceRev":"3k4duaz5vfs2b"}]}""";
        }
        else
        {
            throw new InvalidOperationException($"Unexpected request URI {request.RequestUri}.");
        }

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(response, Encoding.UTF8, "application/json"),
            RequestMessage = request
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _issuer.Dispose();
        }

        base.Dispose(disposing);
    }

    private static string Encode(string value) => Encode(Encoding.UTF8.GetBytes(value));

    private static string Encode(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

internal sealed class OfflineHttpMessageHandler : HttpMessageHandler
{
    private const string DescribeServerResponse = """
        {
          "did": "did:web:offline.invalid",
          "availableUserDomains": ["offline.invalid"],
          "inviteCodeRequired": false,
          "phoneVerificationRequired": false,
          "links": {
            "privacyPolicy": "https://offline.invalid/privacy",
            "termsOfService": "https://offline.invalid/terms"
          },
          "contact": {
            "email": "test@offline.invalid"
          },
          "blobUploadLimit": 10000000
        }
        """;

    private const string GetRecordResponse = """
        {
          "uri": "at://did:plc:test/app.bsky.actor.profile/self",
          "cid": "bafyreievgu2ty7qbiaaom5zhmkznsnajuzideek3lo7e65dwqlrvrxnmo4",
          "value": {
            "$type": "app.bsky.actor.profile",
            "displayName": "Offline Profile",
            "description": "An offline repository record."
          }
        }
        """;

    private const string GetProfileResponse = """
        {
          "did": "did:plc:test",
          "handle": "offline.invalid",
          "displayName": "Offline User",
          "description": "An offline profile.",
          "followersCount": 1,
          "followsCount": 2,
          "postsCount": 3,
          "labels": []
        }
        """;

    public int RequestCount { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (request.RequestUri?.AbsolutePath is
            "/xrpc/com.atproto.identity.requestPlcOperationSignature" or
            "/xrpc/com.atproto.identity.signPlcOperation" or
            "/xrpc/com.atproto.identity.submitPlcOperation")
        {
            if (request.Method != HttpMethod.Post || request.Headers.Authorization?.Scheme != "Bearer")
            {
                throw new InvalidOperationException("The offline PLC request did not use authenticated POST.");
            }

            RequestCount++;
            if (request.RequestUri.AbsolutePath == "/xrpc/com.atproto.identity.signPlcOperation")
            {
                using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(cancellationToken));
                if (body.RootElement.GetProperty("token").GetString() != "offline-code" ||
                    body.RootElement.GetProperty("rotationKeys")[0].GetString() != "did:key:rotation" ||
                    body.RootElement.GetProperty("alsoKnownAs")[0].GetString() != "at://offline.invalid" ||
                    body.RootElement.GetProperty("verificationMethods").GetProperty("atproto").GetString() != "did:key:repo" ||
                    body.RootElement.GetProperty("services").ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidOperationException("The trimmed PLC signing request lost replacement fields.");
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"operation":{"sig":"offline-signature","future":{"preserve":true}}}""", Encoding.UTF8, "application/json"),
                    RequestMessage = request
                };
            }

            if (request.RequestUri.AbsolutePath == "/xrpc/com.atproto.identity.submitPlcOperation")
            {
                using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(cancellationToken));
                JsonElement signedOperation = body.RootElement.GetProperty("operation");
                if (signedOperation.GetProperty("sig").GetString() != "offline-signature" ||
                    !signedOperation.GetProperty("future").GetProperty("preserve").GetBoolean())
                {
                    throw new InvalidOperationException("The trimmed PLC submission lost signed operation fields.");
                }
            }

            return new HttpResponseMessage(HttpStatusCode.NoContent) { RequestMessage = request };
        }

        if (request.Headers.Authorization is not null)
        {
            throw new InvalidOperationException("The public API smoke test sent authentication credentials.");
        }

        RequestCount++;

        if (request.RequestUri?.AbsolutePath == "/xrpc/com.atproto.space.authorizeSpaceSync")
        {
            using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(cancellationToken));
            if (body.RootElement.GetProperty("space").GetString() != "at:space/did:plc:smoke/app.bsky.bookmark/test" ||
                body.RootElement.GetProperty("credentialKey").GetString()?.StartsWith("did:key:z", StringComparison.Ordinal) is not true ||
                body.RootElement.GetProperty("notify").GetProperty("token").GetString() != "smoke-secret")
            {
                throw new InvalidOperationException("The trimmed space authorization could not serialize its public proof key and registration.");
            }

            return new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = new StringContent("""{"error":"NotAuthorized","message":"offline smoke check"}""", Encoding.UTF8, "application/json"),
                RequestMessage = request
            };
        }

        string response = request.RequestUri?.AbsolutePath switch
        {
            "/xrpc/com.atproto.server.describeServer" => DescribeServerResponse,
            "/xrpc/com.atproto.repo.getRecord" => GetRecordResponse,
            "/xrpc/app.bsky.actor.getProfile" => GetProfileResponse,
            _ => throw new InvalidOperationException($"Unexpected request URI {request.RequestUri}.")
        };

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(response, Encoding.UTF8, "application/json"),
            RequestMessage = request
        };
    }
}
