# Jetstream for Spaces

[Permissioned spaces](https://github.com/bluesky-social/proposals/tree/main/0016-permissioned-data) are not in the public
firehose or the public Jetstream. An application that needs a stream of the spaces it manages runs
[`jetstream-spaces`](https://github.com/bluesky-social/jetstream-spaces), a sidecar that reads each space with a delegated
credential and serves its events through the same Jetstream v2 protocol, on a private listener.

> [!WARNING]
> `jetstream-spaces` is pre-release, and its protocols may change. This support is deliberately small.

The SDK has three parts for working with the sidecar:

| Part | Use |
|---|---|
| `JetstreamSpacesAppClient` | The application's control connection. It serves the sidecar the catalogue of spaces to read, authorizes it to read them, and tells it about new spaces. |
| `AtProtoJetstream` with `UseSpaces` | Reads events, live and from the archive, from the sidecar. |
| `AtProtoServer.GetJetstreamSpacesStatus()` | Reads the sidecar's status, for diagnostics and health checks. |

The sidecar's private listener, which defaults to `http://127.0.0.1:3002`, serves all three. It serves the private data of
the spaces it manages **without authentication**, so keep it on loopback or a private network. Only the control
connection is authenticated, with a broker secret shared through the sidecar's `--broker-token-file`. Protect the
secret as you would a password.

[!include[Untrusted data warning](includes/untrusted-data-warning.md)]

## The control connection

The sidecar asks the application, over the control connection, which spaces to read and for authorization to read
each one. Implement `IJetstreamSpacesAppBackend` to answer it:

```csharp
using idunno.AtProto;
using idunno.AtProto.Jetstream.Spaces;
using idunno.AtProto.Space;

sealed class Backend(AtProtoAgent owner, string grantId) : IJetstreamSpacesAppBackend
{
    private readonly SemaphoreSlim _policyGuard = new(1, 1);
    private readonly HashSet<SpaceAtUri> _catalogue = [];

    public async ValueTask<IReadOnlyCollection<SpaceAtUri>> ListManagedSpaces(CancellationToken cancellationToken)
    {
        await _policyGuard.WaitAsync(cancellationToken);
        try
        {
            return [.. _catalogue];
        }
        finally
        {
            _policyGuard.Release();
        }
    }

    public async ValueTask<JetstreamSpacesAuthorizationRefusal?> Authorize(
        JetstreamSpacesAuthorizationRequest request,
        CancellationToken cancellationToken)
    {
        await _policyGuard.WaitAsync(cancellationToken);
        try
        {
            if (!_catalogue.Contains(request.Space))
            {
                return JetstreamSpacesAuthorizationRefusal.SpaceNotManaged;
            }

            if (request.ExcludeGrantIds.Contains(grantId))
            {
                return JetstreamSpacesAuthorizationRefusal.NoEligibleGrant;
            }

            AtProtoHttpResult<SpaceDelegationToken> delegation =
                await owner.GetSpaceDelegationToken(request.Space, cancellationToken: cancellationToken);
            if (!delegation.Succeeded)
            {
                return JetstreamSpacesAuthorizationRefusal.Unavailable;
            }

            using SpaceDelegationToken token = delegation.Result;

            // Still holding the guard: this returns only once the response has been written.
            await request.RespondAsync(token, grantId);
            return null;
        }
        finally
        {
            _policyGuard.Release();
        }
    }
}
```

Then run a client for the lifetime of the application, for example from a hosted service:

```csharp
await using JetstreamSpacesAppClient client = new(
    new Uri("http://127.0.0.1:3002"),
    brokerSecret,
    new Backend(agent, grantId),
    new JetstreamSpacesAppClientOptions { LoggerFactory = loggerFactory });

await client.RunAsync(stoppingToken);
```

`RunAsync()` connects, and whenever the connection is lost it reconnects after a delay which starts at one second and
doubles, with jitter, up to `MaximumReconnectDelay`. It runs until its cancellation token is cancelled or the client is
disposed, and, as with a pending `HttpClient` request, either ends it with an `OperationCanceledException`. The sidecar
accepts one application connection at a time, so run one client per sidecar.

### The catalogue

`ListManagedSpaces()` returns the whole catalogue, in any order. The client sorts it, removes duplicates, derives a
revision from its contents, and serves it to the sidecar a page at a time, holding it for up to a minute so every page
of a listing comes from the same catalogue. Every entry must be a space, not a record, with a DID authority; if one is
not, or the method throws, the sidecar is sent `InternalServerError` and keeps the catalogue it last read.

### Authorization

The sidecar asks for authorization for each space, again whenever its credential is close to expiring, and with
`ExcludeGrantIds` set when a grant it was given has stopped working. To authorize it, check the space is still in the
catalogue and a grant, which has not been excluded, covers reading it. Then, **whilst still holding whatever guard
protects those checks**, call `RespondAsync()` with a fresh delegation and the grant's identifier, and return `null`.
`RespondAsync()` returns only once the response has been written, so a grant cannot be revoked between the checks and the
sidecar receiving the delegation. To refuse, return a `JetstreamSpacesAuthorizationRefusal` without responding.

Delegations are single use. `RespondAsync()` consumes the token, so never cache or replay one. Its arguments are checked
before the token is consumed, so a call which throws `ArgumentException` can be corrected and retried.

Each request has a deadline of 12 seconds, after which, or when the connection closes, its cancellation token is
cancelled. Pass it on to OAuth, storage and other calls.

### Adding and removing spaces

Commit a new space to the catalogue, then tell the sidecar so it starts reading it without waiting for its next full
reconciliation:

```csharp
JetstreamSpacesAppError? error = await client.NotifySpaceAvailable(space, cancellationToken);
```

`NotifySpaceAvailable()` makes a single attempt and returns `null` on success. `Unavailable` means the client is not
connected, the sidecar is busy, or the 12 second deadline passed, which does not mean the sidecar rejected the
notification. Retry `Unavailable` with a growing, jittered delay and an overall deadline; other errors are permanent.
Disposing the client cancels a notification in progress with an `OperationCanceledException`.
Do not hold catalogue or authorization locks whilst notifying or waiting to retry. A failed notification does not remove
the space from the catalogue, and the sidecar finds missed spaces when it next reconciles.

To stop the sidecar reading a space, leave it out of the catalogue. The sidecar withdraws it at its next full
reconciliation, which every new control connection also triggers, and emits a `repoRemoved` scope event, with the cause
`catalogueWithdrawn`, for each author.

## Reading events

Set `UseSpaces` to read from the sidecar's `network.bsky.jetstream.spaces` endpoints, then use `AtProtoJetstream` as
usual. Spaces mode requires protocol v2 and an explicit service URI:

```csharp
using idunno.AtProto.Jetstream;

using AtProtoJetstream jetstream = AtProtoJetstreamBuilder.Create()
    .ConnectTo(new Uri("ws://127.0.0.1:3002"))
    .UseSpaces()
    .FilterToSpaceTypes([new Nsid("com.example.board")])
    .Build();

jetstream.RecordReceived += (_, e) =>
{
    switch (e.ParsedEvent)
    {
        case JetstreamCommitEvent commit:
            Console.WriteLine($"{commit.Commit.Operation} {commit.Did} {commit.Commit.Collection}/{commit.Commit.RKey} in {commit.Space}");
            break;

        case JetstreamScopeEvent scope:
            Console.WriteLine($"{scope.Operation} {scope.Did} in {scope.Space} ({scope.Cause})");
            break;
    }
};

await jetstream.ConnectAsync(cancellationToken);
```

Events carry the space they belong to in `Space`. Scope events report a change to what the stream covers: `RepoRemoved`
when an author's records leave a space, for example because the space was withdrawn from the catalogue, and
`SpaceDeleted` when a space is deleted. A `RepoRemoved` event has the author in `Did` and the last revision the sidecar
knew of in `LastKnownRev`; a `SpaceDeleted` event has no author, so its `Did` is `null`, which is why `AtJetstreamEvent.Did` is nullable.

`FilterToSpaceTypes()` and `SpaceTypeFilter` limit the stream to spaces of the given types, and `Scope` can be used in a
kind filter. Both are only supported in Spaces mode.

`SnapshotAsync()` and `ReplayAsync()` read the sidecar's archive, as described in
[Network replay and snapshots](jetstreamReplay.md). In Spaces mode the archive is read without an API key, and
`SnapshotRequest.SpaceTypes` filters decoded events by space type.

## Status

`AtProtoServer.GetJetstreamSpacesStatus()` reads the sidecar's status: the archive it is writing, whether it has
finished its initial reads, the state of each space's source and authorization, and its connection to the public
account stream:

```csharp
AtProtoHttpResult<JetstreamSpacesStatus> status = await AtProtoServer.GetJetstreamSpacesStatus(
    new Uri("http://127.0.0.1:3002"),
    httpClient,
    cancellationToken: cancellationToken);

if (status.Succeeded)
{
    foreach (JetstreamSpacesSourceStatus source in status.Result.Sources)
    {
        Console.WriteLine($"{source.Space}: complete {source.Complete}, authorization {source.Authorization}");
    }
}
```

Sources are paged with `limit` and `cursor`. An authorization state added to the sidecar after this library was built is
reported as `Unknown`, with the value the sidecar sent in `AuthorizationValue`.

## Logging and metrics

`JetstreamSpacesAppClient` logs connections, protocol violations and backend failures, but never the broker secret,
delegations or attestations. It publishes metrics on the `idunno.AtProto.Jetstream.Spaces` meter, including open
connections, connection failures, requests from the sidecar by method and result, how long they took, and notifications
by result. Register it with OpenTelemetry using `AddAtProtoJetstreamSpacesMetrics()`; see [Built-in metrics](metrics.md)
for the full list.

## Testing locally

The repository's `.artifacts/Start-SpacesJetstreamHarness.ps1` starts a disposable Docker stack: a development PLC
directory and PDS, the sidecar, and the supporting services it needs. `-RunScenario` runs an end-to-end scenario, in
`.artifacts/spaces-jetstream/scenario`, which uses all three parts of the SDK; `-Remove` tears the stack down.
