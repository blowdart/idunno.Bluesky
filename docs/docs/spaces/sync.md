# Synchronizing Spaces

[Spaces overview](index.md) · [Access and authentication](access.md) · [Migration archives](migration.md)

## A space is its own synchronization boundary

Space records do not travel over the public relay/firehose. A sync service must obtain access, discover the space's writers, and fetch their repositories from their respective PDSs. The authority's PDS coordinates the writer set and notifications; it does not become the storage host for every author's records.

```mermaid
sequenceDiagram
    participant Author as Author's app
    participant Writer as Author's PDS
    participant Authority as Authority's PDS
    participant Sync as Authorized sync service
    Author->>Writer: Write a record into the space
    Writer->>Authority: Notify that the author's repository changed
    Authority->>Sync: Notify registered service
    Sync->>Writer: Fetch repository state with space credential
    Writer-->>Sync: Records and authenticated commit
    Note over Sync: Verify complete state before publishing it
```

In words: the author writes locally, change notifications pass through the authority's host, and the reader fetches records directly from the author's host. Notifications indicate change, not the verified contents of that change.

An application that can sync a space must still authorize each viewer of its local copy. Public account events, such as deactivation and deletion, remain relevant alongside space-specific updates. See the [official synchronization guide](https://atproto.com/guides/space-sync) for the network model.

## Discovering writers

`ListSpaceWriters` uses the space credential to query the authority's PDS and returns recognized `SpaceRepoWrite` and `SpaceRepoRemoved` updates in space-revision order. The result is a `SpaceWriterPage`: its `RawUpdates` retains every untrusted entry in response order, including unknown types omitted from the typed collection, and `HasUnknownUpdates` indicates when any were omitted. Its limit is 1–1000, default 100. A repository can appear again on a later page if updated while paging; its latest update wins. The cursor is a space revision, not an offset. Removed writers may be forgotten after 72 hours, so restart without a cursor and discard absent repositories when resuming from an older revision. `SpaceSession.ListWriterPagesAsync` enumerates pages and stops if the server repeats a cursor; a repeated cursor can mean the listing is incomplete. The writer listing is not response-MAC authenticated and does not prove completeness or freshness.

`SpaceSession.AllRecordsAsync` reads the latest writer set, fetches complete repository snapshots with bounded concurrency, and yields each record with its repository DID after that repository's snapshot has passed integrity verification. A later removal supersedes an earlier write update. An unrecognized writer update causes `InvalidDataException` before any snapshots are fetched because it may supersede a known update. Missing, taken-down, suspended and deactivated repositories are skipped; other failed HTTP responses are yielded as a failed result and stop enumeration. If `SpaceSessionOptions.Schema` supplies a [schema registry](data.md#typed-schemas-and-validation), `item.Validation` classifies each record without dropping invalid or unknown collections; otherwise its classification is `UnknownCollection`. Earlier records may already have been yielded if a later request fails, so stage output when the application needs all-or-nothing publication. Because the writer list is unauthenticated, this is a convenient verified snapshot of the listed writers, not proof of a complete space-wide view.

```csharp
await foreach (AtProtoHttpResult<SpaceAllRecordsItem> result in session.AllRecordsAsync(cancellationToken: cancellationToken))
{
    if (!result.Succeeded)
    {
        // Handle the HTTP error; enumeration ends after this result.
        break;
    }

    SpaceAllRecordsItem item = result.Result;
    // item.Repo identifies the author; item.Record contains the verified record.
}
```

`RemoveSpaceWriter` requires the space authority's account session and removes a repository from the writer set, not its stored records. A later authorized write adds it back. `ClearSpaceRecords` instead deletes the authenticated account's own records in the space, preserving published configuration records in the authority's repository. It does not delete other writers' records. Neither operation should be mistaken for a complete application membership-revocation flow.

## Authenticated repository synchronization

`GetSpaceLatestCommit` authenticates the current repository commit with the space commit-MAC profile. `GetSpaceRepo` authenticates the commit metadata in a streamed STAR archive. As it reads, the reader validates the framing, strictly ordered record paths, and DAG-CBOR map values, then calculates each CID from the original record bytes. The archive does not supply a separate per-record CID to compare against. Each path and calculated CID contributes to the repository LtHash; after the complete stream is read, the SHA-256 digest of that LtHash is compared with the authenticated commit's `Data`. This checks the resulting snapshot, not each record independently, and does not validate record values against their lexicon schemas or verify referenced blobs.

The returned `SpaceRepoReader` owns the HTTP response and must be disposed. Records are yielded before the final comparison, so stage updates until `IsIntegrityVerified` becomes `true`. Framing or repository verification exceptions can be raised during enumeration. If enumeration stops early or verification fails, the snapshot has not been verified. A MAC authenticates the commit for this request, but is not transferable authorship proof and does not encrypt the archive.

Two flags answer different questions:

| Flag | Meaning |
| --- | --- |
| `IsCommitAuthenticated` | The reader verified the commit MAC. |
| `IsIntegrityVerified` | Complete record enumeration passed the final LtHash comparison against that commit. |

An authenticated commit alone does not verify an unread snapshot. An intact archive alone does not authenticate its commit. `GetSpaceRepo` supplies commit authentication; offline `SpaceRepoReader.OpenAsync` does not. Trust the snapshot only after the final state comparison **and** commit authentication, or an independently trusted commit.

`SpaceSession.GetLatestCommit`, `GetRepo` and `ListRepoOps` reuse the [session-managed credential](access.md#agent-managed-session), except for the account's own repository, which uses account authentication while retaining commit-MAC verification. A reader returned by `GetRepo` remains caller-owned and must be disposed even if the session ends. `GetRepoSnapshot` collects a snapshot and returns it only after complete archive and commit verification.

Given an active `SpaceSession session`, an author's `writerDid`, and a `cancellationToken`, the following fragment illustrates the verification boundary. The comments stand for application-owned staging and publication; this is not a complete sync worker:

```csharp
AtProtoHttpResult<SpaceCommit> latest = await session.GetLatestCommit(writerDid, cancellationToken);
AtProtoHttpResult<SpaceRepoReader> snapshot = await session.GetRepo(writerDid, cancellationToken);

if (snapshot.Succeeded)
{
    await using SpaceRepoReader reader = snapshot.Result;
    await foreach (SpaceRepoRecord record in reader.ReadRecordsAsync(cancellationToken))
    {
        // Stage each record; do not publish the staged snapshot before verification.
    }

    if (reader.IsCommitAuthenticated && reader.IsIntegrityVerified)
    {
        // The complete snapshot matched the authenticated reader.Commit.Data.
    }
}
```

These types are in `idunno.AtProto` and `idunno.AtProto.Space`. Inspect both HTTP results; the separately fetched `latest` commit is not a substitute for the snapshot's own commit and may describe a different state after concurrent writes. Roll back staged data on exceptions, cancellation or incomplete enumeration. See [local verification exceptions versus HTTP errors](access.md#verification-failures-versus-http-errors).

## Operations, LtHash and replay

`ListSpaceRepoOps` authenticates the page's current commit, but not the operations or the completeness of the history. Included record values are checked against their CIDs. Pages cannot exceed the requested limit, or the lexicon default of 100 when omitted. `SyncRepo` applies every page to a caller-supplied LtHash state, checks operation ordering and each operation's previous CID against a local lookup, fetches and verifies any final values omitted from the operation pages, then matches the result against the final authenticated commit. A gap or mismatch raises `SpaceRepoGapException` or `SpaceRepoVerificationException`.

`PullRepo` runs incremental synchronization when given a known revision, state and lookup callback. It falls back to a complete verified snapshot if incremental synchronization has a gap or verification failure, rejects a snapshot older than the known revision, and reports a missing repository as empty. Apply returned changes only after success, and persist the repository data, resulting state and revision atomically.

The commit MAC covers only the commit, which includes `Data`, the SHA-256 digest of the complete repository state's LtHash. It does **not** cover the list of operations. A server could leave out, reorder or invent operations, and every page would still carry a valid MAC.

To trust the result, start from a repository state you already trust (an empty repository, or a snapshot whose `IsIntegrityVerified` was `true` and whose commit was authenticated or independently trusted) and apply every operation to your own copy of its LtHash: remove the hash of each record's previous CID and add the hash of its new CID. At the end of the history, compare the SHA-256 digest of your LtHash with `Data` from a final authenticated commit for the same resulting state, such as one returned by `GetSpaceLatestCommit`.

`SpaceRepoCommit.FromRecords` builds this state from a verified snapshot, and `ApplyOp` or `ApplyOps` applies later operations. `SetHash.GetState()` returns the full state for persistence; construct a `SpaceRepoCommit` from it to resume later. `Matches` compares that state with a commit but does not authenticate the commit, so use a separately authenticated commit and stage your record changes until the comparison succeeds.

If the two match, the resulting set of records matches the authenticated commit, subject to the security of the hash functions. This verifies the resulting repository state, not the history. Changes that leave the final state the same are not detected: reordering independent operations, or adding an operation together with one that undoes it, produces the same hash. A match therefore does not prove that each operation happened, or happened in the order the server reported. A mismatch can also occur if concurrent writes cause the operations and commit to describe different states, or if you did not fetch every page. As with `GetSpaceRepo`, hold changes back in staged state until the comparison passes, and discard them if it fails.

Persist the application records, LtHash state and replay position consistently so a restart cannot combine records from one state with a checkpoint from another. A verified final set is not an authenticated audit log.

## Notifications and external services

`SpaceNotificationRegistration` can supply a base HTTPS callback endpoint and opaque secret to `AuthorizeSpaceSync`. The space authority then calls `com.atproto.space.confirmRegistration` on that endpoint to prove you control it, and `com.atproto.space.notifySpaceUpdate` when the space changes. Both callbacks present the registered secret.

The framework-neutral `SpaceNotificationHandler` in `idunno.AtProto` parses and validates those callbacks, compares the presented token with the registered one in constant time, echoes the confirmation challenge, and passes typed updates (`SpaceRepoWrite`, `SpaceRepoRemoved`, `SpaceDeletedUpdate` and `SpaceRegistrationExpired`) to your `ISpaceNotificationReceiver`. Unrecognized update types are rejected after authentication. The `idunno.AtProto.AspNet.Spaces` package hosts both routes over HTTPS, accepts only `POST` with a bounded `application/json` body and no query string, and marks responses as non-cacheable:

```c#
builder.Services.AddSpaceNotificationReceiver<MyNotificationReceiver>();
// ...
app.MapSpaceNotificationEndpoints();
```

`GetNotificationToken` returns the secret you registered for the space, or `null` for an unknown space. `ReceiveUpdate` should durably queue the update and return `true`; return `false` to send a retryable 503. Treat updates as hints and verify writes with credentialed sync reads. Your application still owns durable work scheduling and retaining the registration across credential renewals. The SDK does not expose Spaces subscriptions.

Polling is another way to discover updates, subject to the writer-list and operations limitations above. A production worker needs durable per-space and per-repository state, recovery from missing history, credential renewal, and viewer authorization for anything it serves. Neither a notification nor successful pagination proves a complete space-wide view.

The official guide also describes the external [`jetstream-spaces`](https://github.com/bluesky-social/jetstream-spaces) service. It can aggregate multiple spaces into a private replay/live stream. Its stream is sensitive: consumers may see data from every followed space, so restrict access and do not forward it directly to arbitrary viewers. Blob references still require separate permissioned fetches.

**The existing public Jetstream client is not a dedicated Jetstream Spaces client.** The reference service uses `network.bsky.jetstream.spaces.*`, carries the space in event identities and has additional lifecycle/filter semantics. The public client's endpoint paths and typed event handling do not provide that contract. This is separate from using the SDK's Spaces APIs to build the service itself.

## Building a .NET equivalent of Jetstream Spaces

The December 1, 2026 audit compares the [public-beta announcement](https://atproto.com/blog/the-spaces-public-beta-is-now-live), [AT Protocol implementation at `675396f`](https://github.com/bluesky-social/atproto/tree/675396f349891c9a153a0046d35c86ec7032bc82), and [`jetstream-spaces` at `7916fc1`](https://github.com/bluesky-social/jetstream-spaces/tree/7916fc1dad4476a09818550f9e52c7899ec26946). The Spaces lexicons and implementation are unchanged from the previously audited `62331a5` snapshot; the single intervening commit changes unrelated Bluesky timeline grouping.

The SDK supplies the client-side network and verification primitives for an equivalent service. It does **not** implement the daemon, its private application protocol or its durable archive:

| Reference-service requirement | SDK support and application boundary |
| --- | --- |
| Obtain fresh proofs from an account-owning application, without sharing OAuth credentials or client private keys | One-use `SpaceDelegationToken.Export`, verified `ImportSpaceDelegationToken`, and paired `SpaceSessionOptions.AuthorizationProvider`. The app/broker owns grant eligibility, temporary grant exclusions, proof replay prevention and authenticated transport. A `read_self` grant is insufficient for whole-space synchronization. |
| Exchange proofs, bind fresh credential keys, authenticate per-author reads and renew access | `AuthorizeSpaceSync`, `SpaceCredential` and `SpaceSession` supply verification, proof signing and demand-driven renewal. The daemon owns scheduled idle maintenance, registration leases and application-level retry/backoff policy. |
| Discover writers and reconcile removals | `ListSpaceWriters` and `ListWriterPagesAsync` expose writes, removals and revision cursors. The daemon owns persisted inventories and periodic complete reconciliation within the 72-hour removal-retention window. A callback is only a hint, not admission to the writer set. |
| Backfill verified repositories | `GetSpaceRepo`/`SpaceSession.GetRepo` stream authenticated STAR snapshots with record-CID and final LtHash verification. Stage to disk or another transactional store; publish only after complete verification. `AllRecordsAsync` is a convenience, not a durable synchronization engine. |
| Resume and recover missing history | `SyncRepo`, `PullRepo`, `SpaceRepoCommit` and persisted LtHash state support incremental replay and verified snapshot fallback. The application commits records, head revision, hash state and replay offsets atomically and supplies its local CID lookup. |
| Handle account removal, recovery and PDS migration | Public Jetstream account/identity events, DID/PDS resolution and typed HTTP errors are available. The application owns the account state machine, cancellation/admission fences and recovery. Confirm identity/PDS resolution and reconcile before treating an unavailable or missing previously stored repository as a durable removal. |
| Archive, replay and stream private events | Application responsibility: durable segments, replay cursors, bounded queues, subscribers, compression, authentication and backpressure. Record identity must include `(space, authorDid, collection, rkey)`; ordinary public-repository keys are insufficient. |
| Serve permissioned views and moderation | Space policies, scope checks and `SpaceLabelRecord` are available. The app owns projections, trusted labeler selection and per-viewer authorization. Synchronization access does not authorize every viewer. |
| Handle blob references | Existing verified record and CID-checked blob reads apply. Like the reference daemon, a record archive need not archive blob bodies; fetch blobs separately under the viewer's access policy. |

The reference service's `/app` WebSocket is an **application-to-service** protocol, not an excluded PDS-to-PDS callback. An interoperable implementation must implement its `jetstreamspaces.app.v1` handshake, managed-space catalogue snapshots, `getAuthorization`, `notifySpaceAvailable`, request sequencing, bounds, deadlines and authorization-policy fencing. The SDK's external proof hooks enable its PDS-facing credential exchange; they do not implement or certify that WebSocket protocol. See the pinned [application protocol specification](https://github.com/bluesky-social/jetstream-spaces/blob/7916fc1dad4476a09818550f9e52c7899ec26946/docs/APP_WEBSOCKET_PROTOCOL.md).

`confirmRegistration` and `notify*` remain excluded from client SDK endpoint parity because the SDK never calls them. A callback-driven equivalent service receives them instead; `SpaceNotificationHandler` and `MapSpaceNotificationEndpoints` implement that receiving side, matching the reference daemon's body limit, status codes and error names. The reference daemon rejects unknown JSON properties; the SDK ignores them for forward compatibility. A polling-based implementation can avoid callback ingress, but is not operationally identical to the callback-driven reference daemon.

This is a source-level capability comparison, not an end-to-end conformance claim for a .NET daemon. No such daemon or compatibility test against the Go service is provided here.

## Further reading

* [Official Space sync guide](https://atproto.com/guides/space-sync)
* [Credentials, proofs and their limits](access.md)
* [Record and blob verification limits](data.md)
* [Offline STAR archives and migration](migration.md)
