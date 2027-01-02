using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading.Channels;

using idunno.AtProto;
using idunno.AtProto.Jetstream;
using idunno.AtProto.Jetstream.Archive;
using idunno.AtProto.Jetstream.Events;
using idunno.AtProto.Jetstream.Spaces;
using idunno.AtProto.Repo;
using idunno.AtProto.Space;

using SidecarProto;

// Runs a Jetstream for Spaces scenario against the harness started by .artifacts/Start-SpacesJetstreamHarness.ps1, using the
// SDK's JetstreamSpacesAppClient, AtProtoJetstream in Spaces mode, and AtProtoServer.GetJetstreamSpacesStatus. It runs inside
// the harness's network namespace, so every service is reached on localhost; the ports come from the harness's environment.
Uri pds = new($"http://localhost:{Port("PDS_PORT", 2583)}");
Uri plc = new($"http://localhost:{Port("PLC_PORT", 2582)}");
Uri sidecar = new($"http://127.0.0.1:{Port("SIDECAR_PORT", 3002)}");

// AtProtoJetstream takes the WebSocket form of the same root, and derives the archive's HTTP endpoints from it.
Uri sidecarEvents = new($"ws://127.0.0.1:{Port("SIDECAR_PORT", 3002)}");
Nsid spaceType = new("com.example.board");
Nsid collection = new("com.example.note");
TimeSpan stepTimeout = TimeSpan.FromSeconds(90);
const string grantId = "alice-password-session";

using CancellationTokenSource shutdown = new(TimeSpan.FromMinutes(5));
CancellationToken cancellationToken = shutdown.Token;

JsonObject accounts = JsonNode.Parse(await File.ReadAllTextAsync("/shared/accounts.json", cancellationToken))!.AsObject();
string brokerSecret = await File.ReadAllTextAsync("/run/secrets/broker", cancellationToken);

using AtProtoAgent alice = await LoginAsync(accounts["alice"]!.AsObject());
using AtProtoAgent bob = await LoginAsync(accounts["bob"]!.AsObject());

JsonSerializerOptions jsonOptions = AtProtoJsonSerializerOptions.Create(
    options => options.TypeInfoResolverChain.Insert(0, NoteJsonContext.Default));

// 1. Alice creates a member-policy space and admits Bob as a writer.
AtProtoHttpResult<SpaceAtUri> created = await alice.CreateSpace(
    spaceType: spaceType,
    policy: new MemberSpacePolicy(),
    skey: TimestampIdentifier.Next(),
    cancellationToken: cancellationToken);
Require(created.Succeeded, $"createSpace: {created.StatusCode} {created.AtErrorDetail?.Error} {created.AtErrorDetail?.Message}");
SpaceAtUri space = created.Result!;
Log.Write("app", $"created space {space}");

AtProtoHttpResult<EmptyResponse> members = await alice.PutSpaceMembers(
    space,
    [new SpaceMember { Did = DidOf(bob), Read = true, Write = true }],
    cancellationToken: cancellationToken);
Require(members.Succeeded, $"putMembers: {members.StatusCode} {members.AtErrorDetail?.Error} {members.AtErrorDetail?.Message}");
Log.Write("app", "added bob as a read/write member");

// 2. Both authors write before the sidecar knows about the space, so these must arrive via import/backfill.
RecordKey aliceBackfill = await WriteNoteAsync(alice, "alice: written before sync");
RecordKey bobBackfill = await WriteNoteAsync(bob, "bob: written before sync");

// 3. Commit the space to the catalogue, then connect the control client. The sidecar cannot bootstrap, and refuses event
//    subscribers, until it has read the catalogue over this connection.
using ScenarioBackend backend = new(alice, grantId);
await backend.AddAsync(space, cancellationToken);

using ScenarioLogging logging = new();
JetstreamSpacesAppClientOptions controlOptions = new() { LoggerFactory = logging.Factory };

JetstreamSpacesAppClient control = new(sidecar, brokerSecret, backend, controlOptions);
Task controlRun = control.RunAsync(cancellationToken);
await WaitUntilAsync(() => control.IsConnected, "the control connection");
Log.Write("control", "connected to /app");
await NotifyAsync(control, space);

// 4. Subscribe to every event the sidecar has, from the start of its live window.
Channel<JetstreamEvent> events = Channel.CreateUnbounded<JetstreamEvent>();
using AtProtoJetstream jetstream = new(
    LoopbackHttpClientFactory.Instance,
    uri: sidecarEvents,
    options: new JetstreamOptions { UseSpaces = true });
jetstream.RecordReceived += (_, e) =>
{
    if (e.ParsedEvent is JetstreamEvent parsed)
    {
        events.Writer.TryWrite(parsed);
    }
};
jetstream.FaultRaised += (_, e) => Log.Write("events", $"fault: {e.Fault}");
await ConnectEventsAsync(jetstream);

List<JetstreamEvent> seen = [];

await WaitForCommitAsync(DidOf(alice), aliceBackfill, JetstreamCommitOperation.Create, "backfill import of Alice's record");
await WaitForCommitAsync(DidOf(bob), bobBackfill, JetstreamCommitOperation.Create, "backfill import of Bob's record");

// 5. Live updates: these rely on the authority's notifySpaceUpdate callback reaching the sidecar.
RecordKey aliceLive = await WriteNoteAsync(alice, "alice: written after sync started");
await WaitForCommitAsync(DidOf(alice), aliceLive, JetstreamCommitOperation.Create, "live create from Alice");

AtProtoHttpResult<DeleteResult> deleted = await bob.DeleteSpaceRecord(space, collection, bobBackfill, cancellationToken: cancellationToken);
Require(deleted.Succeeded, $"deleteRecord: {deleted.StatusCode} {deleted.AtErrorDetail?.Error}");
Log.Write("app", $"bob deleted {bobBackfill}");
await WaitForCommitAsync(DidOf(bob), bobBackfill, JetstreamCommitOperation.Delete, "live delete from Bob");

// 6. The sidecar's status: one archive, the space complete and authorized.
using HttpClient statusClient = LoopbackHttpClientFactory.Instance.CreateClient(string.Empty);
AtProtoHttpResult<JetstreamSpacesStatus> status = await AtProtoServer.GetJetstreamSpacesStatus(
    sidecar,
    statusClient,
    cancellationToken: cancellationToken);
Require(status.Succeeded, $"getStatus: {status.StatusCode} {status.AtErrorDetail?.Error}");

// The raw body, for capturing test fixtures.
Log.Write("status-json", await statusClient.GetStringAsync(new Uri(sidecar, "/xrpc/network.bsky.jetstream.spaces.getStatus"), cancellationToken));
JetstreamSpacesStatus sidecarStatus = status.Result!;
Log.Write(
    "status",
    $"archive {sidecarStatus.ArchiveId}, phase {sidecarStatus.Phase}, {sidecarStatus.CompletedSpaces}/{sidecarStatus.KnownSpaces} space(s) complete, cursor {sidecarStatus.Cursor}");
Require(!string.IsNullOrEmpty(sidecarStatus.ArchiveId), "getStatus has no archive identifier");
Require(sidecarStatus.CompletedSpaces >= 1, "getStatus reports no completed spaces");
JetstreamSpacesSourceStatus source = sidecarStatus.Sources.SingleOrDefault(s => s.Space == space) ??
    throw new InvalidOperationException($"FAIL: getStatus has no source for {space}");
Log.Write("status", $"source {source.Space}: complete {source.Complete}, authorization {source.Authorization} ({source.AuthorizationValue})");
Require(source.Complete, "the space's source is not complete");

// 7. Replay through the archive, which must end by joining the live stream with Alice's live create.
await ReplayAsync();

// 8. Withdraw the space. The sidecar applies a withdrawal at its next full reconciliation, which a new control connection
//    schedules, and emits a repoRemoved scope event for each author.
await backend.RemoveAsync(space, cancellationToken);
await control.DisposeAsync();
await StoppedAsync(controlRun);
Log.Write("app", $"withdrew {space}; reconnecting the control client");

JetstreamSpacesAppClient reconnected = new(sidecar, brokerSecret, backend, controlOptions);
Task reconnectedRun = reconnected.RunAsync(cancellationToken);
await WaitUntilAsync(() => reconnected.IsConnected, "the second control connection");

await WaitForScopeAsync(DidOf(alice), "withdrawal of Alice from the space");
await WaitForScopeAsync(DidOf(bob), "withdrawal of Bob from the space");

await reconnected.DisposeAsync();
await StoppedAsync(reconnectedRun);

Log.Write("result", $"PASS: {seen.Count} events received, {backend.DelegationsIssued} delegation(s) issued, catalogue read {backend.CatalogueReads} time(s)");
return 0;

async Task NotifyAsync(JetstreamSpacesAppClient client, SpaceAtUri target)
{
    // Retry Unavailable with a growing delay and an overall deadline; any other error is permanent.
    DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(60);
    TimeSpan delay = TimeSpan.FromMilliseconds(250);
    while (true)
    {
        JetstreamSpacesAppError? error = await client.NotifySpaceAvailable(target, cancellationToken);
        Log.Write("control", $"notifySpaceAvailable -> {error?.ToString() ?? "accepted"}");
        if (error is null)
        {
            return;
        }

        Require(error == JetstreamSpacesAppError.Unavailable && DateTimeOffset.UtcNow < deadline, $"notifySpaceAvailable: {error}");
        await Task.Delay(delay * (0.5 + (Random.Shared.NextDouble() / 2)), cancellationToken);
        delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, TimeSpan.FromSeconds(5).Ticks));
    }
}

async Task ConnectEventsAsync(AtProtoJetstream stream)
{
    // The sidecar refuses subscribers until it has bootstrapped from the catalogue.
    DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(60);
    using HttpClient httpClient = LoopbackHttpClientFactory.Instance.CreateClient(string.Empty);
    while (true)
    {
        try
        {
            await stream.ConnectAsync(uri: sidecarEvents, cursor: 0, httpClient: httpClient, cancellationToken: cancellationToken);
            Log.Write("events", "connected to subscribeEvents?cursor=0");
            return;
        }
        catch (Exception exception) when (exception is JetstreamConnectionException or System.Net.WebSockets.WebSocketException or HttpRequestException && DateTimeOffset.UtcNow < deadline)
        {
            Log.Write("events", $"not ready ({exception.Message}); retrying");
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }
    }
}

async Task ReplayAsync()
{
    Log.Write("replay", "replaying from the archive");
    using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    timeout.CancelAfter(stepTimeout);

    using AtProtoJetstream replayer = new(
        LoopbackHttpClientFactory.Instance,
        uri: sidecarEvents,
        options: new JetstreamOptions { UseSpaces = true });

    int replayed = 0;
    bool sawBackfill = false;
    try
    {
        await foreach (JetstreamEvent replayedEvent in replayer.ReplayAsync(new SnapshotRequest { SpaceTypes = [spaceType] }, cancellationToken: timeout.Token))
        {
            replayed++;
            Log.Write("replay", Describe(replayedEvent));
            if (replayedEvent is JetstreamCommitEvent { Commit: { } commit } && commit.RKey == aliceBackfill)
            {
                sawBackfill = true;
            }

            if (replayedEvent is JetstreamCommitEvent { Commit: { } live } && live.RKey == aliceLive)
            {
                break;
            }
        }
    }
    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
    {
        throw new TimeoutException($"FAIL: timed out replaying; {replayed} event(s) replayed.");
    }

    Require(sawBackfill, "the replay did not include Alice's backfilled record");
    Log.Write("ok", $"replay of {replayed} event(s) through to the live create");
}

static int Port(string name, int defaultPort) =>
    int.TryParse(Environment.GetEnvironmentVariable(name), out int port) ? port : defaultPort;

async Task<AtProtoAgent> LoginAsync(JsonObject account)
{
    // Development only: the SDK's default SSRF-protected handler refuses loopback, and this stack lives on localhost.
    AtProtoAgent agent = new(
        pds,
        LoopbackHttpClientFactory.Instance,
        new AtProtoAgentOptions { PlcDirectoryServer = plc });

    AtProtoHttpResult<bool> login = await agent.Login(
        identifier: account["did"]!.GetValue<string>(),
        password: account["password"]!.GetValue<string>(),
        service: pds,
        cancellationToken: cancellationToken);
    Require(login.Succeeded && login.Result, $"login {account["handle"]}: {login.StatusCode} {login.AtErrorDetail?.Error} {login.AtErrorDetail?.Message}");
    Log.Write("app", $"logged in {account["handle"]} ({DidOf(agent)})");
    return agent;
}

static Did DidOf(AtProtoAgent agent) =>
    agent.Credentials?.Did ?? throw new InvalidOperationException("The agent is not logged in.");

async Task<RecordKey> WriteNoteAsync(AtProtoAgent agent, string text)
{
    RecordKey rkey = TimestampIdentifier.Next();
    AtProtoHttpResult<CreateRecordResult> written = await agent.CreateSpaceRecord(
        space: space,
        record: new Note(text, DateTimeOffset.UtcNow),
        jsonSerializerOptions: jsonOptions,
        collection: collection,
        rkey: rkey,
        validate: false,
        cancellationToken: cancellationToken);
    Require(written.Succeeded, $"createRecord: {written.StatusCode} {written.AtErrorDetail?.Error} {written.AtErrorDetail?.Message}");
    Log.Write("app", $"{DidOf(agent)} wrote {collection}/{rkey}: \"{text}\"");
    return rkey;
}

Task WaitForCommitAsync(Did author, RecordKey rkey, JetstreamCommitOperation operation, string description) =>
    WaitForEventAsync(
        e => e is JetstreamCommitEvent { Commit: { } commit } commitEvent &&
             commitEvent.Space == space &&
             commitEvent.Did == author &&
             commit.RKey == rkey &&
             commit.Operation == operation,
        $"{description} ({operation} {author}/{rkey})");

Task WaitForScopeAsync(Did author, string description) =>
    WaitForEventAsync(
        e => e is JetstreamScopeEvent scope &&
             scope.Space == space &&
             scope.Did == author &&
             scope.Operation == JetstreamScopeOperation.RepoRemoved,
        $"{description} (repoRemoved {author})");

async Task WaitForEventAsync(Func<JetstreamEvent, bool> matches, string description)
{
    Log.Write("wait", description);
    using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    timeout.CancelAfter(stepTimeout);

    try
    {
        // Earlier events may already contain the one wanted.
        if (seen.Any(matches))
        {
            Log.Write("ok", description);
            return;
        }

        await foreach (JetstreamEvent received in events.Reader.ReadAllAsync(timeout.Token))
        {
            seen.Add(received);
            Log.Write("event", Describe(received));
            if (matches(received))
            {
                Log.Write("ok", description);
                return;
            }
        }

        throw new InvalidOperationException("Event stream closed.");
    }
    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
    {
        throw new TimeoutException($"FAIL: timed out waiting for {description}.");
    }
}

async Task WaitUntilAsync(Func<bool> condition, string description)
{
    DateTimeOffset deadline = DateTimeOffset.UtcNow.Add(stepTimeout);
    while (!condition())
    {
        if (DateTimeOffset.UtcNow > deadline)
        {
            throw new TimeoutException($"FAIL: timed out waiting for {description}.");
        }

        await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
    }
}

static string Describe(JetstreamEvent e) => e switch
{
    JetstreamCommitEvent { Commit: { } commit } c => $"#{c.Sequence} commit {commit.Operation} {c.Did} {commit.Collection}/{commit.RKey} in {c.Space}",
    JetstreamScopeEvent s => $"#{s.Sequence} scope {s.Operation} {s.Did} in {s.Space} ({s.Cause})",
    _ => $"#{e.Sequence} {e.Kind} {e.Did}"
};

static void Require(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException($"FAIL: {message}");
    }
}

// Disposing a control client ends its run as cancelled, as disposing an HttpClient does with a pending request.
static async Task StoppedAsync(Task run)
{
    try
    {
        await run;
    }
    catch (OperationCanceledException)
    {
        Require(run.IsCanceled, "the control client stopped with an error");
    }
}

/// <summary>A note in the test board space.</summary>
[JsonPolymorphic]
[JsonDerivedType(typeof(Note), "com.example.note")]
internal record Note(
    [property: JsonRequired] string Text,
    [property: JsonRequired] DateTimeOffset CreatedAt) : AtProtoRecord;

/// <summary>Source-generated metadata for <see cref="Note"/>.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Note))]
internal sealed partial class NoteJsonContext : JsonSerializerContext;
