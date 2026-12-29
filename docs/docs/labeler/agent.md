# Remote labeler client for bots

`idunno.Bluesky.Labeler.Agent` provides `LabelerAgent`, a bot-facing client for issuing and querying labels through a separately hosted labeler. The bot authenticates to its own PDS; the client requests a short-lived service token bound to the configured labeler service reference and exact XRPC method. The labeler host continues to enforce team authorization and policy, and retains the signing key, storage and publication responsibilities.

## Prerequisites for label issuance

Label issuance on the [standalone labeler host](deployment.md) is off by default. Public label queries working, such as `com.atproto.label.queryLabels`, the sample's `query` command or `GetAppliedLabels`, **doesn't** prove that issuance is enabled. Those queries use the public, anonymous distribution routes, which stay available while issuance is disabled.

The labeler operator must confirm each of these before a bot issues labels:

- [ ] **Bot issuance is enabled on the host.** The issuance routes (`/xrpc/dev.idunno.labeler.issuance.*`) are gated by `LabelerAdministration__IssuanceMode`. When it isn't set, they follow `LabelerAdministration__RemoteMode`, which also gates the native administration routes (`/xrpc/dev.idunno.labeler.admin.*`) and the optional Ozone adapter. Set `IssuanceMode` (or, if it's unset, `RemoteMode`) to one of:
  * `Enabled`, or
  * `WebUiControlled`, with the switch turned on by the current labeler owner under **Team and membership** in Xenon. The page shows whether bot issuance is enabled.

  Bots don't need remote administration: `IssuanceMode=Enabled` with `RemoteMode=Disabled` enables only issuance. When neither mode nor the legacy `LabelerAdministration__RemoteEnabled=true` is set, the effective mode is `Disabled`. Changes to the mode apply to later requests. See [remote administration control modes](administration.md#remote-administration-control-modes).
- [ ] **The bot account is an active team member with the Issuer, Moderator or Administrator role.** Use Issuer for bots. It can issue labels, negate labels whose current decision an issuer made, and use the read-only issuance queries, but it can't inspect reports, cases or the team, or use Xenon or Ozone. An Issuer can't change a label whose current decision a moderator or administrator made, including their negations; give the bot Moderator only if it must override moderators. Viewer can only inspect. Team roles are held by DID. Being the labeler's issuer DID doesn't grant a role, so a bot that signs in as the issuer account still needs to be enrolled. An administrator can enroll the bot with `labeler-admin team add bot.example --role Issuer` (see the [CLI team commands](cli.md#inspection-labels-and-team-commands)) or from Xenon's **Team and membership** page. The [roles table](administration.md#roles-and-persistence) explains the Issuer rules.
- [ ] **The audiences match the issuer DID.** `Labeler:AdministrationAudience` must be the issuer DID from `Labeler:IssuerDid` with the `labeler_admin` fragment, for example `did:web:labeler.example#labeler_admin`. The host doesn't start otherwise. The host derives `did:web:labeler.example#labeler_issuance` for issuance routes; you don't configure it separately. Pass the same issuer DID to `LabelerAgentBuilder.WithLabelerService`, which builds the `labeler_issuance` audience. Tokens for `labeler_admin`, or for another DID, are rejected by the issuance routes.
- [ ] **The active issuance policy permits the value and target.** Without [Xenon moderation](moderation.md), the policy comes from `Labeler:DeclaredLabels`, `Labeler:AllowAccountLabels` and `Labeler:AllowRecordLabels`. The host's default settings permit neither account nor record labels. When `LabelerModeration:Enabled` is `true`, Xenon's active policy replaces both target settings: `allowAccounts` and `allowRecords` control account and record issuance, while optional `allowedRecordCollections` can further restrict record targets. These are Xenon issuance permissions; they are not published in the public labeler service declaration. New issuance stays closed until Xenon verifies the published declaration for the active policy. See the [required configuration](deployment.md#required-configuration) and [policy publication](moderation.md#policies-publication-and-recovery).
- [ ] **The host can sign labels and receives HTTPS requests.** A keyless or retiring host rejects new issuance with `IssuanceClosed`. Administration and issuance routes reject requests that the host doesn't recognize as HTTPS; behind a TLS-terminating proxy, configure [trusted forwarding](deployment.md#native-oauth-and-tls-forwarding). The only exception is issuance over a [private network](#call-the-labeler-over-a-private-network) that the host lists in `LabelerAdministration:PlainHttpIssuanceNetworks`.

### Verify access before issuing

Use the authenticated, read-only `getAvailableLabels` procedure before issuing labels. It doesn't create or change labels. With the sample, run the `list` command shown [below](#use-the-command-line-sample); in code, call [`GetAvailableLabels`](#discover-available-and-applied-labels).

A successful response confirms that:

* the remote gate is open, including the owner switch in `WebUiControlled` mode,
* the request arrived over HTTPS with a valid service token for the issuer DID's `labeler_issuance` audience,
* the bot is an active team member, and
* the active issuance policy is available. Check that the returned values include the label you intend to issue.

It doesn't confirm that the bot can issue labels or that the policy permits your target. `getAvailableLabels` also succeeds for a Viewer, and lists declared values without account or record target permissions. Call the authenticated, read-only [`getIssuanceStatus`](#discover-available-and-applied-labels) procedure to read the bot's current role and active account/record policy. The role must be `issuer`, `moderator` or `administrator` to issue labels. An allowed record-collection list of `null` means any collection; an empty list means none. Every mutation still rechecks the current team permission and policy.

The operator can also check the gate without credentials. Over HTTPS, an unauthenticated `GET /xrpc/dev.idunno.labeler.issuance.getAvailableLabels` returns an empty `404` while the gate is disabled. When the mode is `Enabled` or `WebUiControlled`, it returns `401` with `AuthenticationRequired`, whatever the state of the owner switch. The host records an unauthenticated probe as a denied invocation, subject to its denial audit budget.

### Troubleshoot issuance responses

| Response | Likely cause |
|---|---|
| `404` with an empty body; the sample reports `Could not read available labels (404 NotFound): no protocol error.` | The effective issuance mode is `Disabled`. The gate rejects the request before authentication, so this doesn't necessarily mean the route is missing. Check the effective `LabelerAdministration:IssuanceMode`, or `RemoteMode` if `IssuanceMode` isn't set, remembering that environment variables override JSON. If the mode is correct, check the host URL and any proxy path rewriting. |
| `404` with `RemoteAdministrationDisabled` | The issuance mode is `WebUiControlled` and the owner's switch is off. |
| `401` with `AuthenticationRequired` or `InvalidToken` | The token is missing, expired, replayed, or for the wrong DID, fragment or method. |
| `403` with `Forbidden` | The bot isn't an active team member, or it has the Viewer role and sent an issue or negate request. If the message is `HTTPS is required.`, the host didn't recognize the request as HTTPS: check trusted forwarding, or for private-network plain HTTP, that the bot's address is in `PlainHttpIssuanceNetworks` and no proxy added forwarding headers. |
| `400` with `ModeratorDecision` | The bot has the Issuer role, and a moderator, administrator, case decision or maintenance made the label's current decision. Retrying won't help; ask a moderator to change the label. |
| `400` with `ValueNotDeclared`, `TargetNotAllowed` or `PolicyUnavailable` | The active policy doesn't declare the value, doesn't permit the target, or isn't available. |
| `429` with `RateLimitExceeded` | The per-peer remote admission limit is exhausted; retry after the `Retry-After` interval. |

## Use the command-line sample

The `Samples.LabelerAgent` console app has four commands: `label` issues a label, `negate` negates a label, `list` prints the labels supported by the labeler, and `query` reads published labels for an account or record. The mutation and query commands accept either a complete AT URI or an account DID or handle. For example, issue a label to a post:

```powershell
dotnet run --project samples\Samples.LabelerAgent -- label `
  --username bot.example `
  --api-key xxxx-xxxx-xxxx-xxxx `
  --labeler-host https://labeler.example `
  --aturi at://did:plc:example/app.bsky.feed.post/3lxyz... `
  --label-value spam
```

Use `--account did:plc:...` or `--account person.example` instead of `--aturi` to issue or negate an account label. Specify exactly one target for `label` and `negate`. The `remove` command is an alias for `negate`; it publishes a negation rather than deleting label history. To negate a label on a post, use the same options with the `negate` command:

```powershell
dotnet run --project samples\Samples.LabelerAgent -- negate `
  --username bot.example `
  --api-key xxxx-xxxx-xxxx-xxxx `
  --labeler-host https://labeler.example `
  --aturi at://did:plc:example/app.bsky.feed.post/3lxyz... `
  --label-value spam
```

Successful mutations print "Label applied" or "Label negated". Successful no-ops print "Already applied" or "Nothing to negate" instead of exposing operation IDs, sequence numbers or raw change flags. Label outcomes have a label symbol, negation outcomes have a negation symbol, and application validation and operation errors have a cross mark.

The sample resolves handles to account IDs before sending negations, including handle-based record URIs. If resolution fails, no negation is sent. DID-based targets remain usable without handle resolution.

In interactive query output, negated label names use ANSI strikethrough, alongside the explicit negation indicator. Their timestamp is captioned "Negated at" because it describes the withdrawal, not the original application. Expiry information is omitted for negated labels. Redirected output omits ANSI styling.

For a time-limited label, add one of these options to `label`:

* `--expires-in 01:00:00` expires one hour after issuance. Durations use `[d.]hh:mm:ss`, for example `1.02:30:00` for one day, two hours and thirty minutes.
* `--expires-at "2030-01-04T18:00:00Z"` expires at an absolute date and time. Use `Z` for UTC or include an offset such as `-08:00`; dates without an offset use the machine's local timezone.

The options cannot be combined and are not accepted by `negate`, `list` or `query`. Durations must be positive and within the supported date range; absolute expiry must be in the future. Expiry is checked again immediately before issuance, so an absolute date that passes during sign-in is rejected. Without either option, the label does not expire.

List the label values declared by the labeler's current issuance policy with:

```powershell
dotnet run --project samples\Samples.LabelerAgent -- list `
  --username bot.example `
  --api-key xxxx-xxxx-xxxx-xxxx `
  --labeler-host https://labeler.example
```

The `label`, `negate` and `list` commands require a bot account enrolled on the labeler team: `list` needs the Issuer role or Viewer or higher, and `label` and `negate` need the Issuer role or Moderator or higher. Complete the [prerequisites](#prerequisites-for-label-issuance) first. You can omit `--username` and `--api-key` when `_BlueskyHandle` and `_BlueskyPassword` are set in the environment. App passwords supplied directly as command-line arguments may be visible in shell history or process listings; prefer the environment variables for routine use. The legacy `--post` option remains an alias for `--aturi`.

Query published labels without credentials:

```powershell
dotnet run --project samples\Samples.LabelerAgent -- query `
  --labeler-host https://labeler.example `
  --account person.example
```

Use `--aturi at://did:plc:example/app.bsky.feed.post/3lxyz...` instead of `--account` to query a record. Specify exactly one target. The command follows all result pages and displays verified handles rather than DIDs, including in record URIs, with "Issued by" and "Targeted at" identifying the issuer and subject. If a handle cannot be verified, it says "Handle unavailable". Each property appears on its own line with its own Unicode symbol using UTF-8 console output. Friendly dates show local time followed by `/` and the UTC equivalent. Results are retained published labels, not necessarily active labels: negated labels are marked, and expiry reads "Expired" or "Expires" as appropriate. A query failure returns a nonzero exit code; output from earlier pages may already have been printed.

The labeler host derives two service references from its issuer DID: `labeler_admin` for administration APIs and `labeler_issuance` for the labeler-agent issuance APIs. Configure the host's `Labeler:AdministrationAudience` with the issuer DID and `labeler_admin` fragment; the host derives the issuance audience from that same DID. For authenticated commands, the sample discovers the DID and uses `Audience.Issuance` through `LabelerAgentBuilder`, then checks the requested value against the host's available labels before attempting a mutation. The account must still have live team permission to issue labels: the available-label check succeeds for a Viewer, but the mutation then fails with `Forbidden`. The public `query` command calls `com.atproto.label.queryLabels` directly on the selected host without service authentication.

Authenticated `getAvailableLabels` queries use the host's configured issuance policy, including when moderation is disabled. An optional account or record target adds issuer-local applied-label state, with optional CID scope for records. Expired and negated labels are not treated as applied; URI-wide labels and labels on other record versions are distinguished. These lookups still require a live team role: Issuer, or Viewer or higher.

## Configure an owned account agent

Use an owned agent when the bot does not already have an authenticated `AtProtoAgent` or `BlueskyAgent`. The `AccountAgent` property exposes the agent for the existing login, logout, credential persistence and refresh lifecycle:

```csharp
using idunno.AtProto;
using idunno.Bluesky.Labeler.Agent;

Did labelerDid = new("did:web:labeler.example");

using LabelerAgent labeler = LabelerAgentBuilder.Create()
    .WithLabelerService(new Uri("https://labeler.example/"), labelerDid)
    .ConfigureAccountAgent(agent => agent.ForService(new Uri("https://bsky.social")))
    .Build();

AtProtoHttpResult<bool> login = await labeler.AccountAgent.Login(
    identifier: "bot.example",
    password: password,
    cancellationToken: cancellationToken);
if (!login.Succeeded)
{
    throw new AtProtoHttpRequestException("The bot could not log in.");
}
```

The owned account agent is disposed with `LabelerAgent`. Persist and restore its credentials using the existing agent credential events and storage guidance; do not keep an app password in source code.

## Reuse an existing authenticated agent

When the bot already has an agent, pass it to the builder. `LabelerAgent` borrows the instance and does not dispose it. Construction requires an active session, and protected calls check again in case the account has since logged out or credentials expired.

```csharp
using idunno.AtProto;
using idunno.Bluesky;
using idunno.Bluesky.Labeler.Agent;

Did labelerDid = new("did:web:labeler.example");

using LabelerAgent labeler = LabelerAgentBuilder.Create()
    .WithLabelerService(new Uri("https://labeler.example/"), labelerDid)
    .WithAccountAgent(blueskyAgent)
    .Build();
```

`AtProtoAgent` and `BlueskyAgent` are both accepted. This shares the existing login, token refresh and credentials rather than maintaining a second session.

## Call the labeler over a private network

When the bot and the labeler host share a private network, such as a DigitalOcean VPC, the bot can call the host by its private IP address over plain HTTP instead of going out to the public HTTPS endpoint:

```csharp
using LabelerAgent labeler = LabelerAgentBuilder.Create()
    .WithPrivateNetworkLabelerService(new Uri("http://10.110.0.7:8080/"), labelerDid)
    .WithAccountAgent(blueskyAgent)
    .Build();
```

`WithPrivateNetworkLabelerService` accepts an `http` or `https` URI whose host is an IP address literal; host names are rejected, so DNS can't redirect the bot's credentials. Use the labeler's issuer DID as for `WithLabelerService`. The agent's usual SSRF protection blocks private addresses, so labeler calls use a dedicated client that permits only the configured IP address and doesn't follow redirects. A loopback address, such as `http://127.0.0.1:8080/`, works for a labeler on the same machine. Service-token requests still go to the bot's PDS through the account agent's protected client. Public label queries made through this agent also use the private address.

The host must list the bot's network in `LabelerAdministration:PlainHttpIssuanceNetworks`, and the bot must connect directly rather than through a proxy. Plain HTTP exposes the short-lived, method-bound service token on the network, so use it only on networks you trust. See [plain HTTP bot issuance on a private network](administration.md#plain-http-bot-issuance-on-a-private-network).

## Issue and negate labels

Supply a stable, caller-generated `operationId` and retain it with the bot's work item. The result contains that ID, the stream sequence when a label event was appended, and whether the operation changed state.

```csharp
LabelOperationReceipt receipt = (await labeler.IssueLabel(
    operationId: operationId,
    target: LabelTarget.Account(new Did("did:plc:example")),
    value: "spam",
    reason: "Automated review matched the configured rule.",
    cancellationToken: cancellationToken)).EnsureSucceeded().Result;
```

For a record, use `LabelTarget.Record(atUri, cid)` and optionally pass an absolute expiry to `IssueLabel`. `NegateLabel` accepts an account or record target and a declared value. The account DID used for authorization is taken from the authenticated service token; the request body cannot choose the actor.
Issue and negate calls require a nonblank reason, which the host retains with the operation audit. Receipt and available-label queries default to an administrative inspection reason when one is omitted.

Service tokens are short-lived and single-use. The client obtains a fresh token for each call and binds it to the exact method. If a request's outcome is uncertain, repeat the same operation with the same `operationId` and original intent; the host returns the durable original receipt for a matching retry and rejects conflicting reuse.

## Recover an operation receipt

`GetLabelOperationReceipt` makes one authenticated lookup. It is not a processing-status endpoint and does not poll. Use it when the mutation response was lost or the bot restarted before saving the receipt:

```csharp
AtProtoHttpResult<LabelOperationReceipt> result =
    await labeler.GetLabelOperationReceipt(operationId, cancellationToken: cancellationToken);
```

The lookup requires current inspection permission (Viewer or higher) on the host, or the Issuer role. An Issuer can only recover its own operations; another member's operation is reported as `OperationNotFound`. A missing or expired receipt is returned as a protocol error rather than an empty success.

## Discover available and applied labels

`GetAvailableLabels` reads the current host issuance policy and requires an authenticated team member with the Issuer role or inspection permission (Viewer or higher). Success shows that the remote gate, authentication and policy are working; it doesn't show that the bot can issue labels. See [verify access before issuing](#verify-access-before-issuing).

`GetIssuanceStatus` reports the current caller's team role and account/record issuance policy without changing labels:

```csharp
AtProtoHttpResult<LabelerIssuanceStatus> result =
    await labeler.GetIssuanceStatus(cancellationToken: cancellationToken);
if (!result.Succeeded)
{
    throw new AtProtoHttpRequestException("Could not inspect label issuance status.");
}

LabelerIssuanceStatus status = result.Result;
```

`AllowAccounts` and `AllowRecords` report policy scope, not a standing authorization grant. `AllowedRecordCollections` is `null` when any record collection is permitted, and an empty collection when none are permitted. Each issue or negate operation still checks current team permission and policy.

```csharp
AtProtoHttpResult<IReadOnlyList<string>> available =
    await labeler.GetAvailableLabels(cancellationToken: cancellationToken);
```

`LabelerAgentBuilder.WithLabelerService` accepts the labeler service URI and its DID, then constructs the `labeler_issuance` audience automatically. The agent's issue, negate, operation-recovery and available-label methods call the separate `dev.idunno.labeler.issuance` XRPC namespace. Administrative CLI methods remain under `dev.idunno.labeler.admin` and use the `labeler_admin` audience. The host enforces the audience and exact method independently; neither audience is accepted by the other's routes.

The issuance procedures are:

| Procedure | HTTP method | XRPC path |
|---|---|---|
| Issue a label | `POST` | `/xrpc/dev.idunno.labeler.issuance.issueLabel` |
| Negate a label | `POST` | `/xrpc/dev.idunno.labeler.issuance.negateLabel` |
| Read an operation receipt | `GET` | `/xrpc/dev.idunno.labeler.issuance.getOperationReceipt` |
| List available labels | `GET` | `/xrpc/dev.idunno.labeler.issuance.getAvailableLabels` |
| Inspect caller role and issuance policy | `GET` | `/xrpc/dev.idunno.labeler.issuance.getIssuanceStatus` |

The lexicons and shared DTO definitions are in `lexicons/dev/idunno/labeler/issuance/`.
Query parameters, including the audit reason and optional target, appear in request URLs and may be logged; do not put secrets in them.
The labeler administration UI retains its separate `dev.idunno.labeler.admin.getManualLabelChoices` procedure.

`GetAppliedLabels` queries the public label distribution endpoint for the configured labeler source and a DID or record AT URI. It does not require the bot to be authenticated, and it never forwards the bot's PDS access credentials to the labeler. Use the returned page cursor to continue through results. Distribution queries expose the host's retained latest published slots; negations and expired winning labels can be present, so callers should inspect each `Label`'s negation and expiry fields rather than treating every returned entry as an active label.

## Errors and permissions

Issuance success bodies contain only the result declared by their lexicon; success is determined from the HTTP status, not a response `succeeded` field. Errors use the standard XRPC `{ "error": "...", "message": "..." }` body: authentication and permission failures use `AuthenticationRequired` and `Forbidden`, and malformed requests use `InvalidRequest`. Other lexicon-defined failures are mapped to typed `LabelerAgentError` subclasses; standard AT Protocol errors retain their existing typed mappings. `TargetNotFound`, `CidMismatch` and `TargetAccountDeleted` are permanent for the same request. `TargetAccountUnavailable` won't succeed until the target's account is restored. `TargetResolutionFailed` may be temporary. The host checks current team membership, permissions, policy, lifecycle, target identity and durable idempotency on every mutation and protected lookup. An unauthenticated or logged-out agent cannot make a protected call; no anonymous fallback is attempted. Applied-label queries are explicitly public.

A disabled issuance gate returns `404` with an empty body before authentication, so the client has no XRPC error to map. Treat an unexpected bare `404` from an issuance procedure as a possible configuration problem rather than a missing route; see [troubleshoot issuance responses](#troubleshoot-issuance-responses).
