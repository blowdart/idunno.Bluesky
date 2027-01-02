# Built-in metrics

This is a reference for metrics built-in for .NET, produced using the [System.Diagnostics.Metrics](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.metric) API.

> [!TIP]
> For more information about how to collect and report these metrics, see the .NET documentation
> [Collecting metrics](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/metrics-collection).
>
> During development you can use the [dotnet-counters](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/dotnet-counters) tool to
> observe these metrics in real time. e.g.
>
> ```c#
> dotnet-counters monitor --process-id <pid> --counters idunno.AtProto.AtProtoHttpClient
> ```
>
> For production environments, you can use a variety of exporters to send these metrics to monitoring systems
> like Aspire, Prometheus, Grafana, or Azure Monitor.

## idunno.AtProto.AtProtoHttpClient

The `idunno.AtProto.AtProtoHttpClient` Meter reports measures from the `idunno.AtProto.AtProtoHttpClient`.

### Metric: requests.total

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `requests.total` | Counter&lt;long&gt; | {requests} | Total number of requests made by an instance of `idunno.AtProto.AtProtoHttpClient`.|

### Metric: responses.total

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `responses.total` | Counter&lt;long&gt; | {responses} | Total number of responses received by an instance of `idunno.AtProto.AtProtoHttpClient`. |

### Metric: requests.total.successful

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `requests.total.successful` | Counter&lt;long&gt; | {requests} | Total number of successful requests made by an instance of `idunno.AtProto.AtProtoHttpClient`. |

### Metric: requests.total.failure

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `requests.total.failure` | Counter&lt;long&gt; | {requests} | Total number of failed requests made by an instance of `idunno.AtProto.AtProtoHttpClient`. |

### Metric: requests.total.dpop_retry

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `requests.total.dpop_retry` | Counter&lt;long&gt; | {requests} | Total number of requests retried due to DPoP nonce rotation or other DPoP related issues by an instance of the `idunno.AtProto.AtProtoHttpClient`. |

### Metric: responses.total.deserialization_failure

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `responses.total.deserialization_failure` | Counter&lt;long&gt; | {requests} | Total number of responses that could not be deserialized from JSON by an instance of the `idunno.AtProto.AtProtoHttpClient`. |

### Metric: request.duration

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `request.duration` | Histogram&lt;double&gt; | s | Duration of individual requests made by an instance of the `idunno.AtProto.AtProtoHttpClient`. |

### Metric: requests.total.xrpc_request

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `requests.total.xrpc_request` | Counter&lt;long&gt; | {requests} | Total number of xRPC requests made by an instance of the `idunno.AtProto.AtProtoHttpClient`, tagged with the xrpc_endpoint. |

### Metric: request.content_length

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `request.content_length` | Counter&lt;long&gt; | By | Sum of request body sizes reported by `Content-Length`, when that header is present. Tagged with `server`, `xrpc_endpoint` and `http_method`. This is the declared length, not a count of bytes actually transmitted. |

### Metric: response.content_length

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `response.content_length` | Counter&lt;long&gt; | By | Sum of response body sizes reported by `Content-Length`, when that header is present. Tagged with `server`, `xrpc_endpoint` and `http_method`. This is the declared length, not a count of bytes actually consumed. |

The `request.duration` histogram is tagged with `outcome`, which is one of `success`, `http_error`, `deserialization_error`,
`response_too_large`, `cancelled` (the caller's cancellation token was cancelled), `transport_error` (including an `HttpClient` timeout) or `exception`. It also includes the `server` tag and, for XRPC calls,
the `xrpc_endpoint` tag.

Each DPoP retry records a separate attempt duration. The failed attempt is recorded before the retry starts, so its
`http_error` duration does not include time spent in the retry.

## idunno.AtProto.Jetstream

The `idunno.AtProto.Jetstream` Meter reports measures from the `idunno.AtProto.Jetstream.AtProtoJetstream` client.

### Live async enumeration queues

Names below have the prefix `idunno.atproto.jetstream.` and apply only to `StreamAsync`, not event
subscriptions or `ReplayAsync`.

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `stream.buffer.capacity` | UpDownCounter&lt;long&gt; | {events} | Sum of configured capacities of active live event queues. |
| `stream.queue.count` | UpDownCounter&lt;long&gt; | {events} | Sum of events currently queued, excluding events already yielded to consumers and the producer's event waiting for capacity. |
| `total.stream.capacity_waits` | Counter&lt;long&gt; | {waits} | Number of capacity-wait episodes that were actually pending, not the number of asynchronous writes. Includes waits ultimately canceled or faulted. |
| `stream.capacity_wait.duration` | Histogram&lt;double&gt; | s | Elapsed time per pending capacity-wait episode, recorded when it ends, whether successfully, by cancellation, or by failure. |

These instruments use only a `server` tag containing the configured server's scheme, host and port,
without paths, queries, credentials, cursors, DIDs or unique stream/connection identifiers. Multiple clients
sharing the meter and tag aggregate: for capacities 1 and 3, capacity is 4; queue count is the combined
occupancy, not the maximum, average or occupancy of either individual queue. The ratio of these sums is
aggregate utilization and can hide pressure on one client. Wait counts sum all episodes, and durations
combine their observations.

A queue contributes capacity from creation (before connecting) until attempt cleanup or Jetstream disposal.
Reading removes an event before yielding it, including duplicates suppressed during recovery. Cleanup
removes all remaining queued events and its capacity exactly once. Reconnection creates a new queue;
completed-attempt queues no longer contribute during retry delays. No observable callbacks or per-stream
references are retained by these instruments. Like other up/down counters, current values require a
listener that has observed the corresponding increments and decrements, not just the latest delta.

Only an incomplete wait for capacity counts; a write or readiness check that completes synchronously does
not. Wait durations use `JetstreamOptions.TimeProvider`'s monotonic timestamps and include time until a
canceled or faulted wait finishes, but not consumer processing after capacity is available. A wait still
in progress has increased the wait count but has not yet produced its duration observation.

Queue capacity is an event count, not a memory budget. Events have variable size. Sustained occupancy
and waiting can indicate throughput pressure, but cannot identify a particular slow consumer operation.
Larger queues absorb temporary bursts at increased memory cost; backpressure prevents local queue-overflow
termination but does not guarantee retention catch-up or prevent server-side timeouts.

### Metric: total.messages

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `total.messages` | Counter&lt;long&gt; | {messages} | Total number of messages received from the JetStream by an `AtProtoJetstream` instance. |

### Metric: total.message_parsing_failures

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `total.message_parsing_failures` | Counter&lt;long&gt; | {messages} | Total number of messages that failed to parse after receipt by an `AtProtoJetstream` instance. |

### Metric: total.message_decompression_failures

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `total.message_decompression_failures` | Counter&lt;long&gt; | {messages} | Total number of messages that failed to decompress after receipt by an `AtProtoJetstream` instance. |

### Metric: total.events_parsed

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `total.events_parsed` | Counter&lt;long&gt; | {events} | Total number of events parsed from received messages by an `AtProtoJetstream` instance. |

### Metric: total.unknown_events

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `total.unknown_events` | Counter&lt;long&gt; | {events} | Total number of events with unknown type received in messages by an `AtProtoJetstream` instance. |

### Metric: total.faults

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `total.faults` | Counter&lt;long&gt; | {faults} | Total number of WebSocket faults that occurred by an `AtProtoJetstream` instance. |

### Metric: total.connections_opened

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `total.connections_opened` | Counter&lt;long&gt; | {connections} | Total number of WebSocket connections to the JetStream opened by an `AtProtoJetstream` instance. |

### Metric: total.connections_closed

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `total.connections_closed` | Counter&lt;long&gt; | {connections} | Total number of WebSocket connections to the JetStream closed by an `AtProtoJetstream` instance. |

### Metric: total.connections_failed

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `total.connections_failed` | Counter&lt;long&gt; | {connections} | Total number of WebSocket connections to the JetStream that failed by an `AtProtoJetstream` instance. |

### Metric: connections.active

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `connections.active` | UpDownCounter&lt;long&gt; | {connections} | Current number of open Jetstream connections, tagged with the configured server URI. |

### Metric: connection.duration

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `connection.duration` | Histogram&lt;double&gt; | s | Duration of completed Jetstream connections, tagged with the configured server URI. |

### Metric: message.interarrival.duration

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `message.interarrival.duration` | Histogram&lt;double&gt; | s | Time between successive messages received on a Jetstream connection, tagged with the configured server URI. A rising interval can indicate an idle or stalled stream; it measures message arrival, not application event processing. |

### Archive snapshot and replay metrics

These counters use the same `idunno.AtProto.Jetstream` meter and a `server` tag containing only the
service origin (scheme, host and port), never credentials, paths or query parameters. They are separate
from the live WebSocket message counters above. Instrument names are prefixed with
`idunno.atproto.jetstream.` (for example, `idunno.atproto.jetstream.total.archive_bytes`).

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `total.archive_plans` | Counter&lt;long&gt; | {plans} | Successfully validated archive plan pages, including resumed pages. |
| `total.archive_blocks` | Counter&lt;long&gt; | {blocks} | Archive blocks decoded from either block or whole-segment downloads. |
| `total.archive_segments` | Counter&lt;long&gt; | {segments} | Planned segments completed, including those with no matching rows. |
| `total.archive_bytes` | Counter&lt;long&gt; | By | Archive response-body bytes read, including resumed reads and segment headers; excludes plan JSON and HTTP headers. |
| `total.archive_rate_limits` | Counter&lt;long&gt; | {requests} | HTTP 429 responses from archive planning and downloads (each retry is counted). |
| `total.archive_events` | Counter&lt;long&gt; | {events} | Archive events materialised and yielded after exact client-side filtering; at-least-once resume may count a row more than once. |
| `total.archive_filtered_events` | Counter&lt;long&gt; | {events} | Decoded archive rows rejected by exact client-side filtering, including planner false positives. |
| `total.replay_handoffs` | Counter&lt;long&gt; | {handoffs} | Attempts to connect to the live v2 stream after an archive snapshot or from a saved live checkpoint, including reconnects. |

## idunno.AtProto.Firehose

The `idunno.AtProto.Firehose` Meter reports measures from the `idunno.AtProto.Firehose.AtProtoFirehose` client. Instrument names are prefixed with `idunno.atproto.firehose.` (for example, `idunno.atproto.firehose.total.signing_key_cache_hits`).

Register the meter with `AddAtProtoFirehoseMetrics()` from the `OpenTelemetry.Metrics` namespace:

```csharp
builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics => metrics.AddAtProtoFirehoseMetrics());
```

For dependency-injection scenarios, supply the application's `IMeterFactory` through `FirehoseOptions.MeterFactory`.

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `total.messages` | Counter&lt;long&gt; | {messages} | Frames received from the firehose. |
| `total.events_parsed` | Counter&lt;long&gt; | {events} | Events parsed from the firehose. |
| `total.unknown_events` | Counter&lt;long&gt; | {events} | Frames with an unknown operation or message type. |
| `total.invalid_events` | Counter&lt;long&gt; | {events} | Events which failed validation and were yielded as `FirehoseInvalidEvent`. |
| `total.connections_opened` | Counter&lt;long&gt; | {connections} | Firehose connections opened. |
| `total.connections_closed` | Counter&lt;long&gt; | {connections} | Firehose connections closed. |
| `total.connections_failed` | Counter&lt;long&gt; | {connections} | Connection failures. |
| `total.reconnects` | Counter&lt;long&gt; | {connections} | Reconnection attempts. |
| `total.protocol_errors` | Counter&lt;long&gt; | {errors} | Connections dropped because of malformed frames or sequence violations. |
| `total.signing_key_cache_hits` | Counter&lt;long&gt; | {lookups} | Signing keys, or failures to resolve one, found in the signing key cache. Only recorded when `VerifySignatures` and `CacheSigningKeys` are both on. |
| `total.signing_key_cache_misses` | Counter&lt;long&gt; | {lookups} | Signing keys not found in the signing key cache, each of which resolved a DID document inline and delayed the stream. Only recorded when `VerifySignatures` and `CacheSigningKeys` are both on. |
| `total.signing_key_refreshes` | Counter&lt;long&gt; | {lookups} | Cached signing keys resolved again because a signature failed to verify against them, which may mean a key was rotated without an `#identity` event. |
| `connections.active` | UpDownCounter&lt;long&gt; | {connections} | Current number of open firehose connections, tagged with the server origin. |
| `connection.duration` | Histogram&lt;double&gt; | s | Duration of completed firehose connections, tagged with the server origin. |
| `message.interarrival.duration` | Histogram&lt;double&gt; | s | Time between successive frames received on a firehose connection, tagged with the server origin. A rising interval can indicate an idle or stalled stream; it measures frame arrival, not event processing. |

## idunno.AtProto.DirectoryStream

The `idunno.AtProto.DirectoryStream` meter reports PLC WebSocket activity. It is separate from the
`idunno.AtProto.Directory` meter for PLC HTTP requests. Instrument names are prefixed with
`idunno.atproto.directorystream.`.

Register the stream meter with `AddPlcDirectoryStreamMetrics()` from the `OpenTelemetry.Metrics` namespace:

```csharp
builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics => metrics.AddPlcDirectoryStreamMetrics());
```

For dependency injection, pass the application's `IMeterFactory` as the `meterFactory` argument
to `PlcDirectoryStream`. All instruments use a `server` tag containing the configured WebSocket
origin, without the path or cursor.

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `total.messages` | Counter&lt;long&gt; | {messages} | Complete data messages read, including invalid messages but excluding close frames and messages abandoned before completion. |
| `total.operations_parsed` | Counter&lt;long&gt; | {operations} | Sequenced operations yielded, including `UnknownOperation` instances. |
| `total.unknown_operations` | Counter&lt;long&gt; | {operations} | Operations yielded with an unrecognized, missing, or non-string type. |
| `total.connections_opened` | Counter&lt;long&gt; | {connections} | Successful WebSocket upgrades. |
| `total.connections_closed` | Counter&lt;long&gt; | {connections} | Previously opened connections that ended, including on cancellation or enumerator disposal. |
| `total.connections_failed` | Counter&lt;long&gt; | {connections} | Failed WebSocket upgrades, excluding cancellation. |
| `total.reconnects` | Counter&lt;long&gt; | {connections} | Reconnection attempts started after the retry delay. |
| `total.protocol_errors` | Counter&lt;long&gt; | {errors} | Connections dropped because of invalid messages or sequence violations. |
| `connections.active` | UpDownCounter&lt;long&gt; | {connections} | Current number of open connections. |
| `connection.duration` | Histogram&lt;double&gt; | s | Duration of each completed connection, including time spent waiting for the consumer. |
| `message.interarrival.duration` | Histogram&lt;double&gt; | s | Time between successive complete data message reads on the same connection. It can include time spent waiting for the consumer to request another operation. |

## idunno.Bluesky.BotSdk

`AddBlueskyBot` registers host-owned instrumentation through `IMeterFactory`. The meter is
`idunno.Bluesky.BotSdk`, version `1.0.0`. Subscribe with the OpenTelemetry hosting package and
your chosen exporter:

```csharp
using OpenTelemetry.Metrics;

builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics => metrics.AddBlueskyBotMetrics());
```

`AddBlueskyBotMetrics()` selects the meter; it does not install an exporter, map an endpoint,
or poll storage. For development:

```powershell
dotnet-counters monitor --process-id <pid> --counters idunno.Bluesky.BotSdk
```

The separate `MapBlueskyBotMetricsEndpoint()` endpoint queries storage at scrape time.
Subscribing to the runtime meter does **not** collect that durable snapshot.

### Runtime counters

Names in the following runtime tables have the prefix `idunno.bluesky.bot.`.

| Name | Instrument Type | Unit | Tags | Description |
| --- | --- | --- | --- | --- |
| `events.handled` | Counter&lt;long&gt; | {events} | `classification` | Successfully handled nonduplicate events, including deliberately audited malformed events. Ignored-event progress may still await coalesced checkpoint persistence. |
| `events.duplicates` | Counter&lt;long&gt; | {events} | None | Events suppressed by the handled sequence boundary; not counted again as handled. |
| `actions.enqueued` | Counter&lt;long&gt; | {actions} | None | Actual new action rows inserted by successful event transactions, not the number of policy intents evaluated. |
| `actions.completed` | Counter&lt;long&gt; | {actions} | `status` | Newly committed terminal outcomes. Failed, fenced-out and no-op terminal updates add nothing. |
| `actions.retries.scheduled` | Counter&lt;long&gt; | {retries} | `reason` | Retry schedules successfully saved for an unfinished action. Failed and no-op updates add nothing. |
| `rate_limit.deferrals` | Counter&lt;long&gt; | {deferrals} | `reason` | Once per outbound request's budget-deferral episode, and once per observed HTTP 429. Short pacing loops do not count the same budget episode repeatedly. |
| `ownership.transitions` | Counter&lt;long&gt; | {transitions} | `transition` | Actual local activation, loss or shutdown; ordinary lease renewal and repeated suspension add nothing. |
| `worker.recovery.episodes` | Counter&lt;long&gt; | {episodes} | `worker`, `reason` | Entry into recovery for a dependency category. Repeated attempts in that category remain one episode until that dependency successfully resumes; overlapping categories are tracked independently. Successful sender storage selection or reader state restoration clears database recovery without requiring new events. Neither clears remote recovery. Sender remote recovery clears after successful remote-capable dispatch/reconciliation, not idle polls, simulation or local exclusions. Ownership standby and lease loss are excluded. |
| `worker.failures` | Counter&lt;long&gt; | {failures} | `worker` | Newly recorded unrecoverable worker failures, excluding ordinary shutdown. |

Counter values are telemetry from this host's lifetime, not reconstructed lifetime totals from
the database. Collect them while the host is running. They are independent of terminal-row pruning.

### Runtime histograms

| Name | Instrument Type | Unit | Tags | Description |
| --- | --- | --- | --- | --- |
| `event.handling.duration` | Histogram&lt;double&gt; | s | `outcome` | Elapsed handling attempt, including required persistence. Duplicate, failed and cancelled exits also produce samples. |
| `action.dispatch.duration` | Histogram&lt;double&gt; | s | `outcome` | Elapsed dispatch, including handler validation, reconciliation and terminal persistence. Excludes the sender's preceding authentication and subsequent retry scheduling/backoff. |
| `action.reconciliation.duration` | Histogram&lt;double&gt; | s | `outcome` | Elapsed handler reconciliation call. An unresolved result is not a confirmed rejection. |
| `action.retry.delay` | Histogram&lt;double&gt; | s | `reason` | Saved retry deadline minus application time after successful persistence, clamped to zero. This is scheduled delay, not elapsed waiting. |
| `rate_limit.wait.duration` | Histogram&lt;double&gt; | s | `location`, `outcome` | Actual elapsed short outbound pacing or sender rate backoff, recorded when the wait exits, including partial cancelled waits. A future durable retry deadline is not itself a wait sample. |
| `action.latency` | Histogram&lt;double&gt; | s | `status` | Persisted enqueue-to-terminal interval from a newly committed terminal outcome in a built-in provider, including retries, reconciliation and time across restarts. |

Handling, dispatch, reconciliation and wait durations use the application's monotonic
`TimeProvider` timestamps. Action latency uses the storage clock instead: database time for SQLite,
PostgreSQL and MySQL, or the provider's clock for in-memory storage.

`action.latency` measures **confirmation**, not the unknowable instant a remote server applied a
write. Both endpoints of the interval are timestamps captured within their successful storage
operations; relational providers publish the measurement only after the terminal transaction
commits. A later reconciled success therefore includes the time before confirmation.
Unknown legacy enqueue timestamps and negative intervals caused by clock rollback produce no
latency sample, rather than a fabricated zero. The terminal completion counter still records
the newly committed outcome.

### Runtime observable gauges

| Name | Instrument Type | Unit | Tags | Description |
| --- | --- | --- | --- | --- |
| `ownership.active` | ObservableGauge&lt;int&gt; | None | None | 1 while this process locally admits work, otherwise 0. Not an independent database-lease probe. |
| `worker.healthy` | ObservableGauge&lt;int&gt; | None | `worker` | 1 while the recorded operation deadline is in the future, otherwise 0. A healthy idle or recovering worker need not be making progress. |
| `worker.recovering` | ObservableGauge&lt;int&gt; | None | `worker` | 1 while a dependency recovery episode remains recorded, otherwise 0. Ownership standby is excluded. |
| `replay.observation.available` | ObservableGauge&lt;int&gt; | None | None | 1 when a handled-event observation exists in this ownership period, otherwise 0. |
| `replay.witnessed.age` | ObservableGauge&lt;double&gt; | s | None | Application wall-clock time minus the last handled event's service witnessed time. Absent when unknown; negative values preserve clock-skew evidence. |
| `replay.observation.age` | ObservableGauge&lt;double&gt; | s | None | Monotonic elapsed time since the last successfully handled event. Absent before an observation; quiet reads and reconnects do not refresh it. |

Observable callbacks read memory only: they perform no database or network I/O. Cross-instrument
gauge readings are not one atomic snapshot. Replay observations
reset on a new ownership period and on restart; restored checkpoints and suppressed duplicates do
not establish one. Handled replay progress can be ahead of durable progress and says nothing about
outbox completion. A witnessed age near zero does not prove live-stream mode or connectivity.

### Bounded tags and host lifetime

| Tag | Values |
| --- | --- |
| `classification` | `malformed`, `delete`, `action`, `ignored`, in that precedence order |
| `status` | `sent`, `not-sent`, `simulated` |
| Retry `reason` | `rate_limit`, `remote_result`, `transport` |
| Deferral `reason` | `budget`, `http_429` |
| `transition` | `activated`, `lost`, `shutdown` |
| `worker` | `ownership`, `reader`, `sender` |
| Recovery `reason` | `database`, `archive_generation`, `archive_bandwidth`, `remote` |
| Handling `outcome` | `success`, `duplicate`, `failure`, `cancelled` |
| Dispatch `outcome` | `sent`, `not-sent`, `simulated`, `no_completion`, `failure`, `cancelled`, `ownership_lost`, `deferred`, `retryable`, `transport_error` |
| Reconciliation `outcome` | `unresolved`, `confirmed_success`, `confirmed_rejection`, `failure`, `cancelled` |
| Wait `outcome` | `success`, `failure`, `cancelled` |
| Wait `location` | `outbound`, `sender` |

Cancellation classifications include `OperationCanceledException`; they are not proof that the
remote server did nothing. No runtime tag contains a DID, handle, source/record/request URI,
action key, arbitrary action kind, record key, sequence, cursor, credential or exception message.
These actions are still measured; identity belongs in controlled-access logs and storage, not
metric dimensions.

The host's meter factory owns instrument lifetime and observable callbacks; disposing the host
removes them. Use exporter resource attributes to distinguish hosts. Do not sum boolean or age
gauges across hosts and interpret the result as one bot's state. Separate hosts can report
different local ownership, recovery and replay observations against the same database.

### Storage-backed Prometheus gauges

`MapBlueskyBotMetricsEndpoint()` maps `/metrics`. All built-in providers implement
`IBotDatabaseDiagnostics`; a custom provider without that interface returns HTTP 501 instead
of an empty, success-shaped response. Database failures are not converted to zero-valued samples.
Restrict access to operational endpoints. If a runtime Prometheus exporter is also mapped, give
it a different route to avoid colliding with this endpoint.

These names are complete and **do not** use the runtime prefix:

| Name | Labels | Description |
| --- | --- | --- |
| `bluesky_bot_processed_through_sequence` | None | Highest durably handled Jetstream sequence; not a timestamp, event count or action-completion boundary. |
| `bluesky_bot_actions` | `status`: `pending`, `uncertain`, `sent`, `not-sent`, `simulated` | Retained rows by status. Terminal counts can decrease during pruning; they are not lifetime completion counters. |
| `bluesky_bot_retry_due_actions` | None | Pending or uncertain actions with `next_retry` at or before the snapshot's storage time, including initially eligible work, not just previously failed attempts. |
| `bluesky_bot_unfinished_actions_unknown_enqueue_time` | None | Pending or uncertain rows without an original enqueue timestamp. |
| `bluesky_bot_oldest_unfinished_action_age_seconds` | None | Storage time minus the oldest unfinished enqueue, clamped to zero and including future retries. Absent if empty or **any** unfinished enqueue is unknown. |
| `bluesky_bot_oldest_eligible_action_overdue_seconds` | None | Storage time minus the earliest eligible `next_retry` among unfinished rows. Absent if no unfinished row is eligible; zero when the deadline has just arrived. |

All are gauges; age units are seconds. HELP and TYPE declarations remain even when an age sample
is absent. Pair unfinished age with the sum of `pending` and `uncertain` counts, and eligible
overdue duration with `bluesky_bot_retry_due_actions`. Missing ages do not mean zero.
An eligible action can still be waiting on ownership, request pacing or a shared cooldown.

Relational snapshots survive host restart; in-memory snapshots do not. Scraping multiple hosts
against one database repeats the same durable queue: select or deduplicate a scrape per logical
database instead of summing those copies. Runtime completed-action latency covers only terminal
observations collected from running hosts, so it cannot by itself reveal work that never finishes.
See [Diagnosing a stuck action](bots/durableBotSdk.md#diagnosing-a-stuck-action) for the combined
metrics, database and log investigation.

## idunno.Bluesky.Labeler.Persistence

The SQLite, PostgreSQL and MySQL labeler persistence providers report through the
`idunno.Bluesky.Labeler.Persistence` meter, version `1.0.0`. Its name and version are exposed by
`LabelPersistenceMetrics.MeterName` and `LabelPersistenceMetrics.MeterVersion` in the
`idunno.Bluesky.Labeler.Storage` namespace.

Register the meter with an existing OpenTelemetry metrics configuration:

```csharp
using idunno.Bluesky.Labeler.Storage;

builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics => metrics.AddMeter(LabelPersistenceMetrics.MeterName));
```

Providers use the application's `IMeterFactory` when one is registered in dependency injection,
otherwise a provider-local static meter. The application owns the factory and its meters.
The persistence packages do not install an exporter or start background monitoring.
For development, use:

```powershell
dotnet-counters monitor --process-id <pid> --counters idunno.Bluesky.Labeler.Persistence
```

### Instruments

Names below have the prefix `idunno.bluesky.labeler.`.

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `operation.duration` | Histogram&lt;double&gt; | s | End-to-end duration of a completed storage operation, including connection setup, database waits and any internal retry backoff; recorded on success, failure or cancellation. |
| `operations` | Counter&lt;long&gt; | {operation} | Completed operation outcomes plus separate retry and idempotent-retry diagnostic events; see outcome semantics below before calculating request rates. |
| `operations.active` | UpDownCounter&lt;long&gt; | {operation} | Process-local in-flight storage calls, incremented on entry and decremented on completion, including failure and cancellation. |
| `labels` | Counter&lt;long&gt; | {label} | Newly committed labels for `append`, newly exposed labels for `publish`, or returned labels for `query` and `replay`. |
| `bytes` | Counter&lt;long&gt; | By | Signed JSON bytes newly committed by `append` or returned by `query` and `replay`; excludes canonical payloads, receipts, database overhead and network traffic. Publication adds no bytes. |
| `publication.pending` | Histogram&lt;long&gt; | {label} | Number of committed but unpublished labels at an explicit successful snapshot sample. |
| `publication.oldest` | Histogram&lt;double&gt; | s | Database-clock age of the oldest unpublished label at an explicit successful snapshot sample; zero when no labels await publication. |
| `sequence.issued` | ObservableGauge&lt;long&gt; | {label} | The highest issued label sequence number, as last read from the database by this process. Not reported until the process has read the stream state. |
| `sequence.published` | ObservableGauge&lt;long&gt; | {label} | The highest label sequence number published to subscribers, as last read from the database by this process. Record it: it's the [high-water mark](labeler/troubleshooting.md#find-the-old-high-water-mark) a replacement database must start above. |

The duration histogram supplies recommended bucket boundaries of `0.001`, `0.005`, `0.01`, `0.05`,
`0.1`, `0.5`, `1`, `5` and `15` seconds. Exporters may use different boundaries.

### Tags and outcome semantics

Every instrument uses bounded `provider`, `operation` and `outcome` tags, except the `sequence.*` gauges,
which use only `provider`:

| Tag | Values |
| --- | --- |
| `provider` | `sqlite`, `postgresql`, `mysql` |
| `operation` | `initialize`, `state`, `append`, `receipt`, `publish`, `query`, `replay`, `retirement`, `grace`, `retired`, `purge`, `snapshot` |
| `outcome` | Completed calls: `success`, `cancelled`, `conflict`, `contention`, `database`, `integrity`, `failure`; diagnostic events on `operations`: `retry`, `idempotent`; activity deltas: `active`; label, byte and snapshot measurements: `success` |

No tag contains a database name, connection string, credential, issuer or subject identifier, label value,
operation key, sequence, cursor or raw exception text.

`conflict` covers rejected state or command operations, including stale revisions and invalid lifecycle
transitions. `contention` is a classified transient database failure after internal retries are exhausted;
`database` covers other database exceptions, and `integrity` covers invalid stored data or schema versions
encountered during ordinary operations. `failure` covers otherwise uncategorized failures.
Initialization reports `success`, `cancelled` or `failure`; consult its generated logs for schema failures.
Input validation rejected before an operation starts is not recorded in these instruments.

The `operations` counter records one completion per instrumented call, **and** additional `retry` or
`idempotent` events when applicable. Exclude those two diagnostic outcomes when calculating completed-call
rates or failure ratios. A successful idempotent append records both an `idempotent` event and a `success`
completion, but does not count the original batch again in `labels` or `bytes`. Internal retries contribute
one duration covering the whole call, not a duration per attempt.

### Interpreting publication and throughput

Call `ILabelStore.GetSnapshotAsync` explicitly to obtain durable backlog measurements. Merely subscribing
to the meter does not query the database, register an observable SQL callback or schedule sampling.
An unchanged or missing histogram observation is not evidence that the current backlog is zero.

Backlog and age describe **shared database state**, including work issued by other processes. Multiple
hosts sampling the same database must not have their backlog observations summed as independent queues.
All other instruments describe activity of the instrumented process. Multiple stores with the same meter
and tags aggregate; there are deliberately no per-database tags.

Append and publication throughput count labels only after a successful commit acknowledgement. An ambiguous
commit failure may therefore leave committed work absent from that process's counters; durable state and
operation receipts remain authoritative. Read counters count returned data on every call, including repeated
reads, not distinct historical labels. Publication means local durable visibility, not remote subscriber receipt.

Compare duration percentiles with `retry` and `contention` outcomes to identify lock pressure. Rising sampled
backlog and oldest age alongside low publication throughput can indicate a stopped or under-capacity publisher.
High query latency with sparse filters can reflect history scanning while holding the stream lock.
Lifecycle operations use `retirement`, `grace`, `retired` and `purge` operation tags; schema preparation uses
`initialize`. Pair those measurements with generated lifecycle logs and persisted checkpoints when diagnosing
recovery. Activity up/down counters require a listener that observes matching increments and decrements,
not just the most recent delta.

See [Standalone labeler persistence](labeler/persistence.md) for provider setup, transaction guarantees,
publication and lifecycle semantics, and backup guidance.

## idunno.AtProto.DidHandleCache

The `idunno.AtProto.DidHandleCache` Meter reports measures from `idunno.AtProto.DidHandleCache`. Instrument names are prefixed with `idunno.atproto.didhandlecache.` (for example, `idunno.atproto.didhandlecache.total.hits`).
Register the meter with `AddAtProtoDidHandleCacheMetrics()`, and supply an `IMeterFactory` with `DidHandleCacheOptions.MeterFactory`.

Hits and misses are only recorded by `ResolveHandleAsync()`; `TryGetCachedHandle()` records nothing.

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `lookup.duration` | Histogram&lt;double&gt; | s | Duration of a `ResolveHandleAsync()` call, including time waiting for a shared resolution. Tagged with `outcome`: `hit`, `miss`, `coalesced` or `rejected`. |
| `pending_lookups` | UpDownCounter&lt;long&gt; | {lookups} | Current aggregate number of distinct lookups waiting for or performing a resolution across all `DidHandleCache` instances. |

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `total.hits` | Counter&lt;long&gt; | {lookups} | Handles, including `handle.invalid`, found in the cache. |
| `total.misses` | Counter&lt;long&gt; | {lookups} | Handles not found in the cache, each of which started a resolution. |
| `total.coalesced_lookups` | Counter&lt;long&gt; | {lookups} | Handles not found in the cache which joined a resolution already in progress for the same DID rather than starting another. |
| `total.rejected_lookups` | Counter&lt;long&gt; | {lookups} | Lookups which returned `handle.invalid`, without caching it, because `Size` lookups were already pending or a resolution slot did not become free within `ResolutionTimeout`. A sustained rise suggests a source sending more distinct DIDs than the cache can resolve. |
| `total.invalid_handles` | Counter&lt;long&gt; | {resolutions} | Resolutions which failed, timed out, or returned a handle which did not resolve back to the DID, and so returned `handle.invalid`. |
| `total.invalidations` | Counter&lt;long&gt; | {invalidations} | Calls to `Invalidate()`, including those made by the firehose or Jetstream for identity events. |

## idunno.AtProto.Spaces

The `idunno.AtProto.Spaces` Meter reports managed-space access decisions, session credential lookups and local verification failures. Register it with `AddAtProtoSpacesMetrics()`.

All tags use bounded outcome, operation or protocol-code values; the meter does not include space URIs, DIDs, record keys, tokens, key material, response bodies or exception messages.

| Name | Instrument Type | Unit | Description | Tags |
| --- | --- | --- | --- | --- |
| `total.access_checks` | Counter&lt;long&gt; | {checks} | Managed-space access checks answered or rejected by a managing application. | `outcome` |
| `access_check.duration` | Histogram&lt;double&gt; | s | Duration of a managed-space access check, including token verification and the application's decision. | `outcome` |
| `total.credential_lookups` | Counter&lt;long&gt; | {lookups} | Space-session credential lookups, including cached, issued, renewed and failed outcomes. | `outcome` |
| `total.verification_failures` | Counter&lt;long&gt; | {failures} | Space responses rejected because a token, signature, MAC, archive, record or blob failed verification. | `operation`, `code` |

Access outcomes include `read_write`, `read`, `write`, `none`, `authority`, `authentication_required`, `invalid_request`, `invalid_token`, `untrusted_issuer`, `replayed`, `issuer_unavailable`, `canceled` and `failed`. Credential outcomes are `cached`, `issued`, `renewed` and `failed`. Verification operations are `get_delegation_token`, `import_delegation_token`, `authorize_sync`, `get_record`, `list_records`, `get_latest_commit`, `get_repo`, `read_repo`, `list_repo_ops` and `get_blob`; codes are fixed protocol values. An `import_delegation_token` failure means an externally supplied delegation proof failed verification. A `get_blob` failure means downloaded space blob bytes did not match the requested CID.

The Spaces meter is separate from the generic HTTP client meter. Space blob downloads and STAR snapshots now use the streaming `AtProtoHttpClient` path, including its ordinary HTTP instrumentation and account-authentication nonce handling, without buffering successful stream bodies. Spaces verification failures are counted separately. Own-account session reads do not perform a space-credential lookup and therefore do not increment `total.credential_lookups`; their integrity failures still use the existing verification operations.

Managed-access and credential lifecycle events, and verification failures from agent operations (including streamed snapshot enumeration), are also written as structured logs. These logs use bounded outcomes, HTTP status codes, exception type names or protocol codes and do not include credentials or response content. Offline `SpaceRepoReader.OpenAsync()` has no logger; its verification failures are counted but not logged.

## idunno.AtProto.Jetstream.Spaces

The `idunno.AtProto.Jetstream.Spaces` Meter reports measures from a `JetstreamSpacesAppClient`, an application's control connection
to a `jetstream-spaces` sidecar. Register it with `AddAtProtoJetstreamSpacesMetrics()`.

All instrument names are prefixed with `idunno.atproto.jetstream.spaces.`, which is omitted from the table below for brevity.
Tags use bounded values; the meter does not include space URIs, DIDs, grant identifiers, delegations or the broker secret.

| Name | Instrument Type | Unit | Description | Tags |
| --- | --- | --- | --- | --- |
| `connections.active` | UpDownCounter&lt;long&gt; | {connections} | Number of open control connections. | |
| `total.connections_opened` | Counter&lt;long&gt; | {connections} | Number of control connections opened. | |
| `total.connections_closed` | Counter&lt;long&gt; | {connections} | Number of control connections closed. | |
| `total.connections_failed` | Counter&lt;long&gt; | {connections} | Number of attempts to open a control connection which failed. | |
| `total.requests` | Counter&lt;long&gt; | {requests} | Number of requests from the sidecar. | `method`, `result` |
| `request.duration` | Histogram&lt;double&gt; | s | Time taken to handle a request from the sidecar. | `method`, `result` |
| `total.notifications` | Counter&lt;long&gt; | {notifications} | Number of space availability notifications sent to the sidecar. | `result` |

`method` is `listManagedSpaces`, `getAuthorization`, or `unknown` for a method the client does not implement. `result` is `success`,
or the protocol error sent or received: `InvalidRequest`, `MethodNotFound`, `InternalServerError`, `Unavailable`, `SpaceNotManaged`,
`NoEligibleGrant` or `InsufficientScope`.

## idunno.AtProto.Directory

The `idunno.AtProto.Directory` Meter reports measures from the `idunno.DidPlcDirectory` service.

### Metric: idunno.atproto.directory.requests.total

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `requests.total` | Counter&lt;long&gt; | {requests} | Total number of requests made for DID documents.|

### Metric: idunno.atproto.directory.requests.total.failed

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `requests.total.failed` | Counter&lt;long&gt; | {requests} | Total number of requests made for DID documents that failed. |

### Metric: idunno.atproto.directory.requests.total.succeeded

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `requests.total.succeeded` | Counter&lt;long&gt; | {requests} | Total number of requests made for DID documents that succeeded. |

### Metric: idunno.atproto.directory.request.duration

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `request.duration` | Histogram&lt;double&gt; | s | Duration of individual requests made for DID documents. |

## idunno.Bluesky.AspNet.Authentication

The `idunno.Bluesky.AspNet.Authentication` Meter reports measures from the `idunno.Bluesky.AspNet.Authentication` components,
the authentication handler, the sign-in manager, the profile claims transformer and the identity stores.

All instrument names are prefixed with `idunno.bluesky.aspnet.authentication.`, which is omitted from the tables below for brevity.

### Metric: idunno.bluesky.aspnet.authentication.authentications.total

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `authentications.total` | Counter&lt;long&gt; | {authentications} | Total authentication attempts against a request carrying an authentication cookie. Requests with no authentication cookie are not counted, as they are not authentication attempts. |

Tagged with `result`, whose value is `success` when the request authenticated, or one of the following when it did not.

| `result` | Meaning |
| --- | --- |
| `unprotect_ticket_failed` | The authentication cookie could not be unprotected. |
| `did_missing_in_cookie` | The ticket carried no DID claim. |
| `invalid_did_in_cookie` | The ticket carried a DID claim which is not a valid DID. |
| `identity_missing_in_store` | The identity store no longer holds the identity the ticket points at. |
| `no_credentials_in_stored_identity` | The stored identity carries no credentials which can be used or refreshed, so its sign-in record was removed. |
| `ticket_expired` | The ticket expired and could not be renewed. |
| `no_principal` | The ticket carried no principal. |
| `token_refresh_failed` | The authorization server rejected the refresh token with `invalid_grant`, so the sign-in record was removed, or the refresh threw an exception, such as an identity store failure. Other refresh failures keep the user signed in, are reported as `success`, and are counted by `tokenrefreshfailures.total`. |
| `identity_missing_after_refresh` | The identity vanished from the store while its token was being refreshed. |
| `request_cancelled` | The request was cancelled during authentication. |
| `authentication_store_unavailable` | The identity store threw `AuthenticationStoreSchemaException` because the authentication database schema is not current. |
| `failure` | A catch-all for any other failure, including results substituted by an application event handler. |

### Metric: idunno.bluesky.aspnet.authentication.signins.total.successful

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `signins.total.successful` | Counter&lt;long&gt; | {signins} | Total successful sign-ins. |

### Metric: idunno.bluesky.aspnet.authentication.signins.total.failure

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `signins.total.failure` | Counter&lt;long&gt; | {signins} | Total failed sign-ins. |

Tagged with `reason`, one of `NoQueryString`, `NoCorrelationState` or `OAuth2StateFailure`.

### Metric: idunno.bluesky.aspnet.authentication.signouts.total

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `signouts.total` | Counter&lt;long&gt; | {signouts} | Total sign-outs. |

### Metric: idunno.bluesky.aspnet.authentication.credentialrevocations.failures.total

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `credentialrevocations.failures.total` | Counter&lt;long&gt; | {failures} | Total failures revoking credentials at the PDS during sign-out. A non-zero value means tokens remain live at the PDS after the local session ended. |

### Metric: idunno.bluesky.aspnet.authentication.correlationstate.rejections.total

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `correlationstate.rejections.total` | Counter&lt;long&gt; | {rejections} | Total OAuth correlation states rejected when processing a login callback. |

Tagged with `reason`.

| `reason` | Meaning |
| --- | --- |
| `missing_cookie` | The callback carried no correlation cookie, so it could not be tied to a login this application started. |
| `missing_state` | The callback did not carry exactly one OAuth `state` parameter, so it could not say which login in flight it belonged to. |
| `expired_cookie` | The correlation cookie was readable but had passed the expiry it was written with. |
| `unprotect_failed` | The correlation cookie could not be unprotected. This also counts against `dataprotection.failures.total`. |
| `malformed_cookie` | The correlation cookie was unprotected successfully but its contents could not be parsed. |
| `state_not_found` | The cookie was readable but the login state it referred to was not in the state cache, either because it expired or because it had already been consumed. |

### Metric: idunno.bluesky.aspnet.authentication.tokenrefreshes.total

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `tokenrefreshes.total` | Counter&lt;long&gt; | {refreshes} | Total access tokens refreshed. |

Tagged with `outcome`, either `self` when the request performed the refresh itself, or `concurrent` when it picked up a token refreshed by another request.

### Metric: idunno.bluesky.aspnet.authentication.tokenrefreshfailures.total

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `tokenrefreshfailures.total` | Counter&lt;long&gt; | {refreshes} | Total access token refresh failures. |

### Metric: idunno.bluesky.aspnet.authentication.tokenrefreshwaits.total

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `tokenrefreshwaits.total` | Counter&lt;long&gt; | {waits} | Total waits during token refresh as another refresh is in progress. |

Tagged with `reason`, either `refresh_in_progress` for the ordinary case where the request queued behind a refresh it could see was running,
or `lock_denied` where the request tried to take the refresh lock and lost the race. A rising proportion of `lock_denied` indicates lock contention
rather than ordinary queueing.

### Metric: idunno.bluesky.aspnet.authentication.tokenrefreshwaits.duration

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `tokenrefreshwaits.duration` | Histogram&lt;double&gt; | s | Duration of waits during token refresh as another refresh is in progress. |

### Metric: idunno.bluesky.aspnet.authentication.identitystore.operations.duration

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `identitystore.operations.duration` | Histogram&lt;double&gt; | s | Duration of identity store operations. Every authenticated request reads from the identity store, so this is on the hot path for every request. |

Tagged with `operation`, one of `add`, `get`, `remove` or `update`.

### Metric: idunno.bluesky.aspnet.authentication.identitystore.misses.total

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `identitystore.misses.total` | Counter&lt;long&gt; | {misses} | Total identities which were not in the identity store when a request needed them. Each miss signs a user out. |

Tagged with `phase`, either `authentication` when the identity was missing as the authentication cookie was read,
or `token_refresh` when it disappeared while its access token was being refreshed.

### Metric: idunno.bluesky.aspnet.authentication.identitystore.writefailures.total

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `identitystore.writefailures.total` | Counter&lt;long&gt; | {failures} | Total identities which could not be written to the identity store. A write failure leaves the store without an identity the session depends on, so the user is signed out on their next request. |

### Metric: idunno.bluesky.aspnet.authentication.identitystore.evictions.total

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `identitystore.evictions.total` | Counter&lt;long&gt; | {evictions} | Total identities evicted from the identity store because it reached its size limit. Only the `EphemeralIdentityStore` has a size limit. Evicting an identity silently signs that user out, so a non-zero value means the store is too small for the number of concurrent users. |

> [!NOTE]
> The matching capacity warning is logged only once for the lifetime of the process, so this counter is the only way to see how often
> the `EphemeralIdentityStore` is evicting identities.

### Metric: idunno.bluesky.aspnet.authentication.profilecache.hits.total

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `profilecache.hits.total` | Counter&lt;long&gt; | {hits} | Total profile cache hits. |

### Metric: idunno.bluesky.aspnet.authentication.profilecache.misses.total

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `profilecache.misses.total` | Counter&lt;long&gt; | {misses} | Total profile cache misses. A miss makes a call out to the PDS, so the hit rate against these two counters is a measure of how much request latency the profile cache is saving. |

### Metric: idunno.bluesky.aspnet.authentication.handleverification.failures.total

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `handleverification.failures.total` | Counter&lt;long&gt; | {failures} | Total handles returned by a profile which did not resolve back to the DID they were returned for. A handle is only as trustworthy as the resolution which confirms it, so a failure means the handle was discarded rather than surfaced as a claim. |

### Metric: idunno.bluesky.aspnet.authentication.dataprotection.failures.total

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `dataprotection.failures.total` | Counter&lt;long&gt; | {failures} | Total data protection failures. A sustained rise usually means key ring rotation or a key ring which is not shared across every instance of a multi-instance deployment. |

Tagged with `source`, either `correlation_cookie` or `identity_store`, identifying which payload could not be unprotected.

## idunno.AtProto.OAuthCallback

Callback metric recording is best-effort. Exceptions thrown by metric listeners are logged as warnings without interrupting
HTTP responses, callback completion or server disposal.

The `idunno.AtProto.OAuthCallback` Meter reports measures from the local OAuth callback server. Register it with
`AddAtProtoOAuthCallbackMetrics()` from the `OpenTelemetry.Metrics` namespace:

```csharp
builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics => metrics.AddAtProtoOAuthCallbackMetrics());
```

| Name | Instrument Type | Unit | Description |
| --- | --- | --- | --- |
| `callbacks.total` | Counter&lt;long&gt; | {callbacks} | Callback completion outcomes, tagged with `outcome`: `success` when an authorization code was received, `oauth_error` when the provider returned an error or no code, `timeout`, `cancelled`, `disposed` or `listener_error` when the listener faults. |
| `callback.wait.duration` | Histogram&lt;double&gt; | s | Time from the first `WaitForCallbackAsync()` call until a callback, timeout, cancellation, disposal or listener failure. Tagged with the same `outcome`. Callbacks received and listener faults occurring before a wait begins have no duration measurement. |
| `requests.rejected.total` | Counter&lt;long&gt; | {requests} | Rejected requests, tagged with `reason`: `bad_request` for invalid callback requests and `method_not_allowed` for non-GET requests. |
