# Version History

## 10.0.0 - *Unreleased*

**This release contains breaking changes. You will need to update your code.**

* For Bluesky clients see the [Upgrading to version 10](https://bluesky.idunno.dev/docs/upgrading10.html) guide.
* For labeler hosts see the [Upgrading a labeler to version 10](https://bluesky.idunno.dev/docs/labeler/upgrading10.html) guide.

### ⚠️ Breaking Changes

#### idunno.AtProto

* Access and service credentials expose `AccessToken` instead of `AccessJwt`, and credential constructor and factory parameters use `accessToken`. The protocol's `accessJwt` and `refreshJwt` fields are unchanged.
* `ServiceCredential` treats service-auth tokens as opaque strings and no longer parses them as JWTs. Its `Did` and `ExpiresOn` properties are removed, it no longer implements `IAccessCredential`, and a token without an audience is no longer rejected.
* `Agent.IsAuthenticated` is replaced by `HasCredentials`, which reports locally held credentials rather than server acceptance. Credential DIDs may be unknown, and an unknown expiry is represented by `DateTimeOffset.MaxValue`. Constructing an `AccessTokenCredential` requires its service and accepts a separately supplied DID.
* `AtProtoAgent.RefreshCredentials()` returns `CredentialRefreshResult` rather than `bool`. OAuth responses must supply the account DID and granted scope, and refresh responses must specify a DPoP token type; saved OAuth access credentials without a granted scope are refreshed when explicitly restored.
* `AtProtoAgent.RefreshCredentials(AtProtoCredential, CancellationToken)` is replaced by `RefreshCredentials(AtProtoCredential, Did?, CancellationToken)`. Calls that pass a cancellation token positionally after the credential must name it, for example `RefreshCredentials(credential, cancellationToken: cancellationToken)`.
* Service-auth requests reject account credentials bound to a different issuing service.
* In-flight OAuth logins saved without identity-binding state must be restarted. The direct OAuth login overload pins its supplied PDS, and restored login state allows an unknown PDS for authority-only logins.
* `AtJetstreamEvent.Did` is now nullable, because a Jetstream Spaces `spaceDeleted` scope event has no author. Match on a non-null `Did`, for example `case JetstreamCommitEvent { Did: Did did }`.

#### idunno.Bluesky.AspNet.Authentication

* Identity stores use per-sign-in record keys and revision-checked updates, so custom `IIdentityStore` implementations must update; the `IIdentityStore` remarks describe the record key and revision claims they must maintain. Authentication cookies contain only protected record-key references; existing cookies require users to sign in again. SQLite, PostgreSQL and MySQL databases need two new tables, which the stores add automatically, through versioned schema migrations, when their database account is allowed to create tables; otherwise run the upgraded package's `schema.sql` against the existing database, as described in [Upgrading an existing SQL authentication database](https://bluesky.idunno.dev/docs/asp.net.html#upgrading-an-existing-sql-authentication-database). Existing DID-keyed rows are not migrated and are removed when they expire.
* Nonterminal token refresh failures no longer fail authentication when the stored identity still exists. `ClaimsPrincipal.HasCredentialRefreshFailed()` marks requests that authenticate with credentials that still need refreshing, including when a request stops waiting for another refresh. An `invalid_grant` rejection with no usable replacement credentials, or stored credentials that cannot be refreshed, still fails authentication and removes the sign-in record. Other refresh exceptions can fail authentication for the request without removing the record. The `token_refresh_wait_expired` authentication result is removed. See [Token refresh failures](https://bluesky.idunno.dev/docs/asp.net.html#token-refresh-failures) for details, including how to restore the previous behaviour.

#### idunno.Bluesky.Labeler.SQLite, idunno.Bluesky.Labeler.PostgreSQL and idunno.Bluesky.Labeler.MySQL

* The label database schema is upgraded to version 21 on first start, adding a `label_issuer_entries` table. Earlier versions refuse to start against an upgraded database, so upgrade every host that shares a database together and restore a backup to roll back.

### ➕ Added

#### idunno.AtProto

* Added `PlcDirectoryStream` to read sequenced PLC directory operations over WebSocket, with cursor-based resumption and access to server close reasons. Operations decode to typed `Update`, `Tombstone`, legacy `Create` and `UnknownOperation` classes, each exposing its original `RawJson`. The stream uses an SSRF-protected `wss://` transport by default and accepts a custom `HttpClient` or `IHttpClientFactory` for scenarios such as local `ws://` testing. `PlcDirectoryStreamOptions` configures the receive-idle timeout and the default transport's TCP keep-alive probes.
* Added `AddPlcDirectoryStreamMetrics()` to collect PLC WebSocket connection, retry, and operation metrics through OpenTelemetry.
* Treat OAuth and password-session access tokens as opaque. The agent uses authentication-response metadata for identity, expiry and granted scope, and supports a configurable fallback refresh interval and safe pre-send retry attempts.
* An `ExpiredToken` response, or an OAuth `401 Unauthorized` response carrying a `WWW-Authenticate: DPoP error="invalid_token"` challenge, can trigger a credential refresh. The original request is not replayed; its result includes the refresh outcome. Credential persistence can be awaited through `CredentialsUpdatedAsync`.
* `AtProtoAgent.RefreshCredentials(AtProtoCredential, Did?, CancellationToken)` accepts the DID saved alongside a `RefreshCredential` or `DPoPRefreshCredential`. When it is supplied, credentials the server issues for a different account, or without identifying the account, are rejected before the agent's credentials are replaced or `CredentialsUpdatedAsync` is invoked.
* OAuth login verifies the authorized DID against the account or the DID document's PDS and authorization server. Authorization-server issuers are restricted to origins, as required by the [AT Protocol OAuth specification](https://atproto.com/specs/oauth#server-metadata).
* Confidential-client assertions use the complete authorization-server issuer as their audience, and token/revocation metadata discovery preserves issuer ports.
* HTTPS handle-to-DID resolution follows one well-known redirect by default. Set `MaximumHandleResolutionRedirects` on agent options or pass an explicit limit to a standalone resolver; zero disables redirects. Set `RestrictHandleResolutionRedirectsToSameOrigin` to keep redirects on the handle's scheme, host and port. Redirects away from HTTPS are always rejected, and rejected redirects are logged with their reason.
* Added support for the pre-release [`jetstream-spaces`](https://github.com/bluesky-social/jetstream-spaces) sidecar, which streams permissioned space records. See [Jetstream for Spaces](https://bluesky.idunno.dev/docs/jetstreamSpaces.html).
  * `JetstreamOptions.UseSpaces` and `AtProtoJetstreamBuilder.UseSpaces()` read the sidecar's live stream and archive. Commit and sync events carry their `Space`, `JetstreamScopeEvent` reports authors and spaces leaving the stream, and `FilterToSpaceTypes()`, `SpaceTypeFilter` and `SnapshotRequest.SpaceTypes` filter by space type.
  * `JetstreamSpacesAppClient` runs an application's control connection to the sidecar, serving its catalogue of managed spaces through `IJetstreamSpacesAppBackend`, answering its authorization requests with delegations, and notifying it of new spaces. It reconnects automatically and publishes metrics on the `idunno.AtProto.Jetstream.Spaces` meter, which `AddAtProtoJetstreamSpacesMetrics()` registers with OpenTelemetry.
  * `AtProtoServer.GetJetstreamSpacesStatus()` reads the sidecar's status.


#### idunno.Bluesky.AspNet.Authentication

* The SQLite, PostgreSQL and MySQL stores have a versioned schema. They record applied migrations in `idunno_bluesky_schema_migrations` and apply any newer packaged migrations on first use when their database account has permission. Look for event **280** (Information) when an upgrade succeeds and **281** (Critical) when it fails. A failed upgrade throws `AuthenticationStoreSchemaException`, which reports the database and required schema versions. While the schema is not current, requests carrying a sign-in cookie are treated as unauthenticated (event **282**, `authentication_store_unavailable` authentication result) rather than failing with a server error, so the login and callback pages can show their sign-in unavailable response. See [Upgrading an existing SQL authentication database](https://bluesky.idunno.dev/docs/asp.net.html#upgrading-an-existing-sql-authentication-database) for details.

#### idunno.Bluesky.AspNet.Authentication.UI

* A "Sign-in is unavailable" page, returned with HTTP status 503, is shown when sign-in fails because the authentication database is not at the required schema version. The UI logs event **290** (Critical) with the request ID instead of showing the database error to the user.

#### idunno.Bluesky.AspNet.Authentication.PostgreSQL and idunno.Bluesky.AspNet.Authentication.MySQL

* The identity stores and correlation state caches accept an `NpgsqlDataSource` or `MySqlDataSource`, so an application can configure TLS trust, such as a database CA certificate loaded from configuration, without writing it to a file. The caller owns, and disposes, the data source.

#### idunno.Bluesky.AspNet.Authentication.Redis

* The Redis stores support Redis Cluster. Each sign-in record's keys share a hash tag, so instance names must not contain braces.

#### idunno.Bluesky.Labeler

* Add the `LabelTeamRole.Issuer` team role for label bots, with the `LabelAdministrationPermission.Issue` permission. An Issuer can issue labels, negate labels whose current decision an Issuer made, list available labels and recover its own operation receipts, but can't inspect the team, audit, moderation queues or other members' operations. Changing a label whose current decision was made by anyone else fails with `LabelServiceErrorCode.ModeratorDecision` and is audited. Moderators and Administrators are unchanged.
* Add `ILabelAdministrationStore.SetStreamStartAsync`, which lets an Administrator start a label stream that has never issued a label at a later sequence number, so a database replacing a lost one can continue above the sequence numbers subscribers have already seen. The start can only move forward, up to `ILabelAdministrationStore.MaximumStreamStart`, and the change is audited. Refusals use the new `LabelServiceErrorCode.InvalidStreamStart`. See [If you lose or reset the label database](https://bluesky.idunno.dev/docs/labeler/troubleshooting.html#if-you-lose-or-reset-the-label-database).
* `LabelAdministrationReceipt` records what a label issue or negate event concerned and its outcome: `Target`, `TargetCid`, `TargetRequested`, `LabelValue`, `Changed` and `LabelSequence`. A request that matched an existing label is distinguishable from one that created a label. Policy withdrawal and retirement batch events report `TargetCount`, `FirstLabelSequence` and `LastLabelSequence`, and policy events report `PolicyVersion`.

#### idunno.Bluesky.AspNet.Labeler

* Issuers can use the `dev.idunno.labeler.issuance.*` and matching `dev.idunno.labeler.admin` issuance procedures. `getIssuanceStatus` reports their role as `issuer`, and Ozone omits them from team lists. A refused change returns a `ModeratorDecision` error, and another member's operation receipt is reported as `OperationNotFound`.
* Add the authenticated `dev.idunno.labeler.issuance.getIssuanceStatus` query for inspecting a caller's team role and active issuance policy.
* Add `LabelerAdministrationOptions.IssuanceMode`, which gates the `dev.idunno.labeler.issuance.*` routes separately from remote administration. When it isn't set, issuance follows `RemoteMode` as before. `WebUiControlled` shares the existing owner switch.
* Add `LabelerAdministrationOptions.PlainHttpIssuanceNetworks`, a list of CIDR networks from which issuance requests may use plain HTTP when they reach the host directly, without forwarding headers. Administration and Ozone routes still require HTTPS. The list is empty by default.
* Add the `setStreamStart` administration method, used by the CLI and Xenon to start an unused label stream at a later sequence number. The caller must repeat the number as confirmation, and it's refused during signing-key maintenance.

#### idunno.Bluesky.AspNet.Labeler.UI

* Xenon's **Team and membership** page can enroll members as, or change them to, Issuer.
* The **Team and membership** page shows remote administration and bot issuance status separately, and which of them the owner switch controls.
* The **Lifecycle** page can start a labeler that has never issued a label at a later label number, after a review and a typed confirmation, for replacing a lost label database.

#### idunno.Bluesky.Labeler.SQLite, idunno.Bluesky.Labeler.PostgreSQL and idunno.Bluesky.Labeler.MySQL

* Add the `idunno.bluesky.labeler.sequence.issued` and `idunno.bluesky.labeler.sequence.published` gauges, which report the highest issued and published label sequence numbers last read from the database. Record `sequence.published`: it's the number a replacement database must start above if the database is ever lost.

#### idunno.Bluesky.Labeler.PostgreSQL and idunno.Bluesky.Labeler.MySQL

* Add `AddPostgreSqlLabelStorage(NpgsqlDataSource)` and `AddMySqlLabelStorage(MySqlDataSource)` overloads that store labels through a caller-configured data source.

#### idunno.Bluesky.Labeler.Agent

* Add `GetIssuanceStatus()` to inspect the authenticated caller's team role and active account/record issuance policy.
* Add the `ModeratorDecision` error, returned when an Issuer tries to change a label whose current decision a moderator or administrator made.
* Add `LabelerAgentBuilder.WithPrivateNetworkLabelerService` for calling a labeler by its private IP address, including over plain HTTP, from a trusted private network. Labeler calls use a dedicated SSRF-protected client that permits only that address and doesn't follow redirects.

#### idunno.Bluesky.Labeler.Cli

* `labeler-admin` is published as a .NET tool package, so it can be run without installing it with `dnx idunno.Bluesky.Labeler.Cli`, including on macOS. Prereleases are published to MyGet. The signed standalone Windows and Linux executables are still provided.
* Add a local browser setup wizard with Bluesky handle suggestions and issuer DID lookup. It prepares deployment settings, a label signing key, a Data Protection certificate and a labeler declaration with each label's name, description, default Warn, Hide or Ignore setting, and optional severity and blurs settings, without sending deployment configuration to a remote service. The database provider must be chosen explicitly, and a PostgreSQL or MySQL CA certificate file can be chosen and is written as an environment setting. It recommends a personal account as the first administrator, warns without blocking when the labeler account is entered, and links to the ownership handover steps. The issuing account defaults to the labeler account. Bot issuance is selected by default and remote administration is a separate, unselected choice. All settings can be downloaded as a `labeler.env` file for import into a hosting platform or `docker run --env-file`.
* Add a create-only `declaration publish` command for publishing the labeler declaration without Xenon moderation.
* `team add` and `team update` accept `--role Issuer`.
* Add the `stream start-at` command, which starts a labeler that has never issued a label at a later label number when replacing a lost database. It warns, and requires the number to be typed again or passed with `--confirm`.

#### idunno.Bluesky.Labeler.Host

* Add a SQLite container image alongside the PostgreSQL and MySQL images.
* Add non-interactive, OS-authorized bootstrap of the initial Administrator and a distinct Issuer issuing account, with retry-safe setup.
* Add PostgreSQL and MySQL CA certificate configuration that requires TLS with full certificate and hostname verification. Supply the certificate in `Labeler__DatabaseCaCertificate`, as PEM text or single-line base64 DER, for example by binding DigitalOcean App Platform's `${db.CA_CERT}`, or mount it and set `Labeler__DatabaseCaCertificatePath`.

#### idunno.Bluesky.Labeler.SQLite / PostgreSQL / MySQL

* Storage schema version 20 records every label an audit event concerned in a new `label_audit_targets` table. Upgrading applies the change automatically; events recorded earlier are not backfilled.
* A new `label_audit_views` table indexes successful case views so they can be hidden from the audit history without reading event payloads.

#### idunno.Bluesky.AspNet.Labeler

* `getAudit` entries include the label target, pinned CID, label value, whether a label was created and its sequence, batch summaries and the policy version. Permission checks and label decisions also include an `invocation` identifier for the request that recorded them. The new `getAuditTargets` method pages through every label a batch event recorded, with the recording event's action.
* Permission-check audit actions are the permission name followed by `Check`, such as `IssueCheck` or `ModerateCheck`, so a check is never confused with a decision such as `Issue`. Events recorded earlier under the bare permission name are stored unchanged and returned with the new names.

#### idunno.Bluesky.AspNet.Labeler.UI

* The Audit page shows each label event's target, label value, and whether it created a label or matched an existing one. It can filter by target, optionally including an account's records, and by requests that changed nothing. Batch events link to a page listing every label they recorded, and downloads include targets.
* Team, case, report, Ozone, deleted-post, policy and retirement audit events record the account or post they concerned, can be filtered by it, and show it in the Target column. Automatic case assignment lists each assigned case, in one audit event per batch of up to 128 cases. Older events are not backfilled.
* Audit actions have specific names: case changes say what changed, reads say what was read, and permission checks show as allowed or denied rather than as a label outcome. Policy events show the policy version.
* Label operations link their permission checks by tracking ID. Each page collapses those checks under the label action that the same request authorized, even when requests reuse a tracking ID, and a new **Tracking ID** filter (also reached by selecting an entry's tracking ID, which includes views) shows every event for one operation.
* Successful case views are hidden by default; **Include views** shows them, for example to see who viewed a case.

#### idunno.Bluesky.Labeler.Cli

* Added `audit-targets` to list the labels a batch audit event recorded. Remote sign-in now also requests the `getAuditTargets` permission, so cached sign-ins may need to be approved again.

#### Samples

* Added `Samples.DirectoryStream` to tail PLC directory operations or resume from a saved sequence.

### 🟢 Changed

#### idunno.AtProto

* `DirectoryAgentOptions.PlcDirectoryUri`, and so `AtProtoAgentOptions.PlcDirectoryServer`, accept an `http` URI for a loopback host, such as a local development PLC directory. Other URIs must still use HTTPS. The default SSRF protection still blocks loopback connections; supply an `IHttpClientFactory` to the agent to reach one.

#### idunno.Bluesky.Labeler.SQLite / PostgreSQL / MySQL

* Successful reads of a case, its history or activity, or a case decision are now audited as views with the case's account or post as the target, including reads made through the Ozone compatibility endpoints. Other successful inspections are still not audited.

#### idunno.Bluesky.BotSdk

* Restoring saved credentials requires the refresh to be issued for `Bot:Did`. A refresh for another account fails with `InvalidResponse` before the agent holds that account's credentials.

#### idunno.Bluesky.AspNet.Labeler.UI

* Describe the owner-controlled remote switch as covering administration and label issuance.
* Allow canonical hosts to load optional operator-authored Terms and Privacy HTML fragments while retaining the Xenon layout.

#### Samples

* Display access-token expiry from authentication metadata without decoding the token, and demonstrate background refresh without modifying the agent's internal timer.
* Preserve stored credentials on nonterminal refresh failures in the agent-events and React BFF samples; the BFF does not automatically repeat exchanges with uncertain outcomes.
* Check remote issuance permissions before attempting to issue or negate labels, and explain that an empty 404 may indicate remote administration is disabled.

### ✅ Fixed

#### idunno.AtProto

* Find DID document verification methods and services whether they are identified relative to the document (`#atproto`) or absolutely (`did#atproto`), as the reference implementation does. Signature, space delegation and space KEM key verification previously required absolute identifiers, and PDS resolution required relative identifiers, so documents from the reference development PLC directory failed verification. A document that identifies the same entry in both forms is treated as ambiguous: PDS resolution finds no PDS, and key verification fails.

#### idunno.Bluesky.Labeler.Cli

* PLC identity verification accepts relative `#atproto_label` and `#atproto_labeler` identifiers. `plc.directory` publishes services with relative identifiers, so verification could not previously succeed against it. A key or service identified more than once is ambiguous and is not verified.

#### idunno.Bluesky

* Keep post edits bound to the intended account, include AppView lookup time in verified edit deadlines, report malformed repository posts and invalid merged self-labels as failed edits, and preserve tag values and facet order when moving text.

#### idunno.Bluesky.Labeler

* Allow record-case withdrawals to validate absent or already-negated label history against the selected target's current sequence, and reject CID-pinned parent requests for URI-wide withdrawal batches.
* Resolve CID-pinned record labels on account servers, such as Bridgy Fed, that reject version-specific `getRecord` requests, by fetching the current record and accepting it only when its CID matches the requested version.
* Close deleted-post review work when the author's account has been deleted. The PDS must report `RepoNotFound` or a `deleted` repository status, or the PLC directory must report the DID unregistered or tombstoned. Deactivated, suspended and taken-down accounts still leave work open.
* Report label targets whose account is gone as `TargetAccountDeleted` (an unregistered or tombstoned `did:plc`, or a PDS reporting `RepoNotFound` or a `deleted` repository), and record targets whose account is deactivated, suspended or taken down as `TargetAccountUnavailable`. Both were previously the retryable `TargetResolutionFailed`.

#### idunno.Bluesky.Labeler.Agent

* Map the `TargetAccountDeleted` and `TargetAccountUnavailable` issuance errors to typed errors.

#### idunno.Bluesky.AspNet.Labeler

* Treat a label subscription transport that fails with an `IOException` as a disconnect, and always wait for the subscription's receive loop before releasing it, so a torn-down connection no longer leaves an unobserved task exception.

#### idunno.Bluesky.AspNet.Labeler.UI

* Show when the reported post CID differs from the current CID without assuming the reported version is older.
* Keep an applicable URI-wide label selected and locked when editing one CID, preventing an accidental all-version withdrawal.

#### idunno.Bluesky.Labeler.Host

* Configure forwarded-header symmetry for trusted asymmetric proxy chains, with startup validation and Xenon diagnostics.
* Preserve the prerelease suffix in the root banner and Xenon footer without changing the separate commit stamp.

#### idunno.Bluesky.AspNet.Authentication.MySQL

* Qualify refresh-lock columns in the MySQL upsert so acquisition and expired-lock takeover work when the source sign-in table contains the same column names.

## 9.1.0 - 2026-12-18

🎉 **New** Post editing support for Bluesky.

### ⚠️ Breaking Changes

#### idunno.Bluesky

* Image, gallery image, and video alt-text properties are now writable after initialization. Recompile callers that used their `init` setters.

### ➕ Added

#### idunno.Bluesky

* Edit published posts with `BlueskyAgent.EditPost`, preserving the original record URI and fields that Bluesky does not allow edits to change. Posts expose public setters for editing.
* Use `BlueskyAgent.GetPostEditStatus` to check the AppView's edit deadline and whether it has already indexed an edit.

#### idunno.Bluesky.AspNet.Labeler

* Verify historical post CIDs through AppView history for moderation and Ozone record inspection.
* Support atomic URI-wide and case withdrawals across post versions while preserving explicit-CID scope.

#### idunno.Bluesky.AspNet.Labeler.UI

* Show the reported post version and indexed edit history in Xenon previews, with version-specific active-label details.

### ✅ Fixed

#### idunno.Bluesky

* Keep mutable image, gallery, and video embed data independent when copying posts.
* Preserve existing link destinations when moving hyperlink facets during post text edits, even when automatic extraction detects a URL inside the linked text.
* Preserve existing mention targets when automatic facet extraction re-resolves handles during post text edits.
* Recheck the locally estimated post-edit deadline immediately before the repository write.
* Report the verified-write safety interval separately from an expired post-edit deadline.

#### idunno.Bluesky.AspNet.Labeler

* Preserve explicit-CID withdrawal scope, fence URI-wide and case withdrawals against reviewed versions, withdraw only versions captured by selected appeals, and keep batch receipts scoped to the returned label.
* Keep CID-pinned Ozone negations on the selected version and reject URI-wide withdrawals if label history changes after an empty snapshot.
* Require CID admission checks for URI-wide withdrawal no-ops that use a stored version.
* Keep pending appeals open while any captured label version remains active, including CID-pinned labels on URI-wide cases.
* Classify malformed AppView post-version history as a target-resolution failure instead of allowing an unhandled parsing exception.
* Batch appeal history lookups across label values.

#### idunno.Bluesky.AspNet.Labeler.UI

* Recover the saved decision when a moderator retries an unchanged Xenon appeal submission after it was resolved.
* Avoid presenting account labels as applying across all versions of reported content.

## 9.0.2 - 2026-12-11

### ⚠️ Breaking Changes

#### idunno.Bluesky.BotSdk

* `IBotActionRemote.TargetAsync` now returns `Task<PostView?>`. It returns `null` when the authenticated AppView lookup succeeds but returns no view of the post. Custom handlers and custom `IBotActionRemote` implementations must handle `null`.

### ✅ Fixed

#### idunno.Bluesky.BotSdk

* A reply, like or repost whose target, reply parent or thread root the bot cannot see is now completed as not sent instead of stopping the sender. For example, an author might block the bot after a reply is queued. Uncertain writes still check their saved record key first.

## 9.0.1 - 2026-12-10

### 🟢 Changed

#### idunno.AtProto

* Require security-patched `Microsoft.Bcl.Cryptography` and .NET 10 `System.Formats.Cbor` dependencies for [GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg).

## 9.0.0 - 2026-12-06

🎉 **New** AT Protocol Spaces support for permissioned data and managed spaces. See the [Spaces public beta announcement](https://atproto.com/blog/the-spaces-public-beta-is-now-live).

🎉 **New** labeler SDK for issuing, signing and distributing Bluesky labels, with durable SQLite, PostgreSQL and MySQL storage.

🎉 **New** Xenon moderation backend for reports, cases, appeals, policy publication and team administration.

🎉 **New** Xenon web UI for reviewing content, applying labels and managing a labeler through Bluesky sign-in.

🎉 **New** standalone labeler host and administration CLI, with container deployment, signing-key rotation and labeler retirement workflows.

🎉 **New** opt-in Ozone compatibility for supported moderation workflows, using the same authorization, policy and storage as Xenon.

🎉 **New** recursive validation and JSON `Parse`/`TryParse` helpers for posts, profiles and other Bluesky records, including opt-in tolerant parsing for inspection.

### ➕ Added

#### idunno.Bluesky.AspNet.Labeler

* Public label distribution: `com.atproto.server.describeServer` identity discovery, label queries and HTTP/1.1 or HTTP/2 WebSocket subscriptions with stable pagination, bounded replay, live delivery, admission limits and health checks. Distribution is independent of moderation and remote administration.
* Replay-protected, method-bound service-token administration over HTTPS and protected local administration through Windows named pipes or Linux Unix sockets, with browserless owner setup, live team authorization, per-peer admission limits and Disabled, Enabled and WebUiControlled remote-administration modes.
* Optional Xenon moderation backend with authenticated report and appeal intake, shared case workflows and independent verification of the labeler's published declaration.
* Opt-in `MapOzoneCompatibility()` routes for discovery, queues, subject and event history, previews, report acknowledgment, escalation, label actions and appeals, with explicit browser-origin allowlists. Supported workflows share Xenon's policies, authorization and storage; unsupported capabilities fail explicitly. Ozone compatibility is limited, so use Xenon or the native views as the complete moderation interface.
* Optional administrator email notifications for verification failures, policy publication, team changes and CLI access changes, using mandatory STARTTLS and durable retries.
* Durable retirement, local-purge and coordinated signing-key rotation workflows, and database-outage recovery for startup and hosted workers.
* Structured diagnostics and `AddBlueskyLabelerMetrics()` OpenTelemetry registration.

#### idunno.Bluesky.AspNet.Labeler.UI

* Opt-in Xenon-branded Razor Pages UI with Bluesky OAuth sign-in, live Administrator, Moderator and Viewer authorization, and shared web and CLI administration.
* Filtered, sortable and paged case, report and appeal queues with assignment, escalation, acknowledgment, mutes, global search and live refresh, plus online-team presence.
* Account and record inspection with verified handles, report evidence, current labels, moderation history and read-only previews of posts, profiles, lists and starter packs.
* Policy-backed manual and case label decisions, appeal review, a tabbed policy editor with drafts, and explicit policy publication with independent verification.
* Team enrollment, role management, ownership transfer, owner-controlled remote CLI access and administrator email settings.
* Filterable audit history with streamed JSON export, and guided maintenance and retirement.
* Restrictive Content Security Policy, light, dark and system themes, keyboard-accessible controls, locally bundled fonts and icons, CLI downloads with checksums, and public terms, privacy and acknowledgements pages.

#### idunno.Bluesky.Labeler.Host

* Canonical, provider-neutral hosting library and separate base, PostgreSQL and MySQL container images, with independently optional Xenon moderation, web UI and Ozone compatibility.
* Environment-backed or mounted signing keys, database-backed active-key selection and coordinated rotation. Retired labelers can use keyless read-only distribution.
* Website and native CLI OAuth metadata, trusted TLS-forwarding proxy configuration with exact IP and IPv4/IPv6 CIDR allowlists, SSRF-protected identity resolution, HSTS and owner-only local administration sockets.
* Database-persisted OAuth state and certificate-encrypted Data Protection keys, with automatic deletion of legacy plaintext keys and dependent sign-ins, readiness probes and a plain-text root endpoint showing version and commit.
* Opt-in Prometheus scraping on an isolated listener and OTLP metrics export.
* Images published for linux/amd64 and linux/arm64 from the signed payload, with Cosign signatures, provenance, SBOMs and attestations. The host ships untrimmed and does not support trimming or Native AOT.
* Separate `Xenon.TestHost` for isolated browser and CLI testing, with encrypted SQLite key-ring persistence.

#### idunno.Bluesky.Labeler.Cli

* Self-contained Windows x64, Linux x64 and Linux arm64 administration CLI with signed downloads and a checksum manifest, using protected local IPC or OAuth and PDS service-authenticated remote access.
* Label issuance and negation, team management, moderation counts, audit inspection, status and operation receipts.
* Policy draft inspection and saving, conditional publication, independent verification, cleanup resume, abandonment and recovery.
* Resumable maintenance and signing-key rotation, identity snippets, PLC publication, and explicit retirement, grace, purge and key-removal commands.
* Optional `--remember-me` credential storage and `forget-me`, with `list-credentials` to show saved accounts without secrets.
* Human-readable output by default, with raw JSON and progress through `--verbose`, and generated operation IDs when omitted.

#### idunno.Bluesky.Labeler

* Host-neutral label issuance and signed negation for accounts or records, with optional CID scope and expiry, authorization and policy providers, durable retries and audited no-ops.
* Public `ILabelDecisionBatchStore` capability for custom storage providers to implement atomic URI-wide withdrawals across record versions.
* Rejects permissioned space URIs as label record targets; label record targets must identify records in public repositories.
* Signed-label storage and distribution contracts with immutable snapshots, ordered replay, stable cursors, operation receipts and persistence metrics.
* Xenon reports, exact-subject cases and appeals with retained evidence, post-version comparison, assignment, escalation, temporary mutes and atomic label and report decisions. Intake never labels content automatically.
* Verified DID and handle enrollment, Administrator, Moderator and Viewer roles, local OS delegations, live revocation, last-administrator and owner protection with explicit ownership transfer, and administrative audit.
* Editable unpublished policy drafts, publication history, independent declaration verification, scope enforcement and conditional publication with bounded withdrawal of removed labels.
* Encrypted local signing-key files, identity publication and verification helpers, durable active-key selection and verified signature replacement.
* Coordinated maintenance and irreversible retirement with confirmations, bounded signed negations, durable checkpoints and grace periods.
* Feature namespaces for `Issuance`, `Administration`, `Moderation`, `Maintenance`, `Signing`, `Storage` and `Identity`.

#### idunno.Bluesky.Labeler.Agent

* Remote bot client with borrowed or owned AT Protocol agents, method-bound service authentication, label issue and negate operations, durable receipt recovery, available-label discovery and public applied-label queries.
* Issuance calls use the `labeler_issuance` service audience, separate from `labeler_admin`, with lexicons for the issuance XRPC procedures, AT Protocol error details and typed error objects.
* Issue and negate overloads generate a GUID operation ID when none is supplied.

#### idunno.Bluesky.Labeler.SQLite / PostgreSQL / MySQL

* SQLite, PostgreSQL and MySQL providers with transactional sequence allocation, durable decisions and audit receipts, signed-label history, publication and replay metadata, and bounded reconciliation.
* Shared persistence for teams, replay protection, policies, reports, cases, appeals, mutes, search projections, Ozone events, notification leases and resumable maintenance and retirement checkpoints.
* Durable Bluesky AppView publication limits, including negations, that survive restarts and multiple hosts.
* Restartable schema initialization, packaged `schema.sql`, real-engine conformance coverage and setup and backup guidance. MySQL requires InnoDB.
* Named-volume development helpers and SQLite database creation tooling.

#### idunno.AtProto.Types

* Added `IParsable<T>` support to `AtUri`, `Cid`, `Did`, `Handle`, `Nsid` and `RecordKey`, including `Parse` and `TryParse` overloads accepting an `IFormatProvider`.
* Added `SpaceAtUri` for permissioned space and space-record URIs. `AtUri` parsing, string factories and JSON deserialization recognize both URI forms, while preserving value-based equality across `AtUri` and `SpaceAtUri`. A record-value-only compatibility path accepts legacy alpha space URIs and normalizes them to the current form.

#### idunno.AtProto

* Preserve required null CIDs when serializing Spaces repository operations.
* Honor `AllowDuplicateProperties` in custom converters, and consistently retain the last duplicate property in unknown protocol-union values when duplicates are allowed.
* Added general PLC authorization-code requests, operation signing and submission on `AtProtoAgent` and `AtProtoServer`. The existing `BlueskyAgent.RequestPlcOperationSignature` remains binary-compatible, and the labeler identity workflow uses the general signing and submission APIs.
* Preserve unrecognized account, repository and host status strings in `StatusValue`, including sessions, Jetstream and firehose events. Assigning `Unknown` to a status projection now throws because it has no wire value; set `StatusValue` to the actual status string instead.
* Added an `AtProtoAgent` constructor that defaults to the Bluesky API when no service URI is supplied.
* Added an `AtProtoServer.CreateSession` overload with an `allowTakendown` parameter, sending the lexicon's optional `allowTakendown` value only when it is `true`.
* Added an opt-in `IOpenLexiconUnion` contract for preserving unknown variants in custom Lexicon unions when using the SDK's JSON options.
* Added `UnknownSubject` and the public `SubjectTypeConverter`, so moderation report subjects with unrecognized `$type` values are preserved and written back unchanged.
* Added `SpaceScopeBuilder` for requesting specific OAuth permissions for spaces and `SpaceScope` for parsing grants and checking record and management permissions.
* Log a warning when a granted space scope contains an authority that may be decoded incorrectly.
* Added AT Protocol Spaces public beta support without experimental opt-in for creating, inspecting, listing, updating and deleting spaces; typed space policies that preserve unrecognized policy kinds as `UnknownSpacePolicy` (with public converters usable from consumer source-generated contexts), published policy and membership records, member and writer management with unknown writer updates retained in raw pages, managed-space access checks, migration archive import and export, STAR archive reading and writing, and authenticated repository synchronization through commit-MAC verification, streamed STAR snapshots with calculated record CIDs and final LtHash checks, and authenticated commit pages and replay helpers for repository operations; creating, replacing, deleting, batch-writing, reading and listing records and blobs in a space, with streamed CID verification of downloaded space blobs; client attestations and credential-proof signing and verification; typed local verification exceptions with protocol codes; and typed `AtProtoError` mappings for the Spaces lexicon errors, such as `SpaceNotFound` and `SpaceDeleted`. Operation histories are not authenticated or guaranteed complete, and subscriptions remain unsupported.
* Added verified, disposable single-use space delegation with explicit one-use cross-process export and verified import, and disposable, expiring proof-key credentials with disposal-state checks, explicit renewal, signed credential reads and export-only HPKE response-MAC verification for individual records using platform cryptography. Record listings check supplied values against CIDs but have no response-MAC profile and do not authenticate authorship or completeness.
* Added agent-managed, disposable `SpaceSession` instances that lazily acquire and cache credentials with adaptive pre-expiry renewal or one retry after HTTP 401, support public-read sessions with optional client-attestation and notification-registration providers or paired external authorization proofs for a separate synchronization process, read the account's own repository with account authentication and `read_self` permissions, and explicitly shut down with `EndSpaceSession` or `IAsyncDisposable`.
* Added source-generation-safe `SpaceLabelRecord` models for beta permissioned moderation, separate from public signed labels, and documented the SDK/application boundaries for building a .NET equivalent of Jetstream Spaces.
* Added safe writer-page enumeration with repeated-cursor protection, plus incremental `SyncRepo`, verified `GetRepoSnapshot` and snapshot-fallback `PullRepo` helpers.
* Added `SpaceSession.AllRecordsAsync` to enumerate records from verified snapshots of the latest listed writers with bounded concurrency, plus source-generation-safe typed collection schemas, explicit validators, typed record reads and validity classification that preserves invalid and unknown records.
* Added a fresh-policy read/merge/update helper that prevents accidental policy-type changes.
* Added a framework-neutral managed-space `checkAccess` handler that verifies authority service tokens, prevents replay, rejects malformed client ID URIs and delegates access decisions to the managing application.
* Added a framework-neutral `SpaceNotificationHandler` for receiving `confirmRegistration` and `notifySpaceUpdate` callbacks, with constant-time token checks and typed `SpaceUpdate` variants passed to an application `ISpaceNotificationReceiver`.
* Added optional `AddAtProtoSpacesMetrics()` OpenTelemetry registration for managed-access decisions, credential lookups and verification failures, with bounded tags and structured logs.
* Streaming synchronization and Jetstream archive responses preserve typed protocol errors, including the archive's `SegmentNotFound` error.
* Rejects permissioned space URIs in repository record reads and deletes rather than treating the space authority as a repository.
* Added validated ES256 private-JWK import, public-only JWK export and in-memory P-256 OAuth client signing-key generation.
* Exposed the optional validation status on batch-write update results, and map unrecognized validation statuses to `Unknown`.
* New OAuth sessions negotiate DPoP proof signing (ES256, PS256 or RS256) and require compatible ES256 confidential-client authentication metadata; restored sessions retain their proof key and signing-key ID.
* OAuth nonces are tracked and persisted by origin across login, refresh and authenticated resource requests, while retaining older single-nonce credentials.
* Added optional-CID support for `com.atproto.repo.getRecord` results, with `HasCid` and `TryGetStrongReference()` for safely handling records without a CID.
* Added service-token verification overloads that use the library's SSRF-protected HTTP client by default while retaining caller-supplied client overloads.
* Adds separate Ozone administration service-token verification for exact labeler service and PDS bare-DID audiences, retaining method binding, replay identifiers and strict generic/native verification.
* Allows the exact Ozone compatibility reads `app.bsky.actor.getProfile`, `app.bsky.feed.getPostThread` and `tools.ozone.setting.listOptions`, and the narrow `tools.ozone.setting.upsertOption` procedure, through that verifier without accepting other AppView or settings methods.
* Added moderation-only service authentication for exact labeler service audiences and bare issuer DIDs used by PDS proxies, with exact-method verification for reports and Ozone label appeals without relaxing administration. Added shared explicit label-policy publication validation without restricting remote DTO deserialization.
* Added exact `DID#service` token-acquisition overloads and strict AT Protocol service JWT verification. Production native loopback callbacks no longer implicitly permit insecure remote OAuth endpoints.
* Service-authentication tokens request a 14-minute-55-second lifetime by default, leaving five seconds of client/PDS clock-skew headroom below the default 15-minute verifier maximum; callers can choose another lifetime, and verifiers can configure their maximum accepted lifetime.
* Rejects malformed Unicode in service JWT JSON as invalid authentication rather than allowing an unhandled JSON-reading exception.
* Validates optional integer service-token `nbf` timestamps before and after identity resolution, rejecting premature use outside the five-second clock tolerance.
* Added canonical version-one label payload encoding, signing and negation factories, and disposable P-256/secp256k1 label keys with explicit generation, external PKCS#8 import/export (including encrypted binary and PEM), and public multikey export. Added key-handling guidance and external PowerShell/Linux OpenSSL generation examples.
* Added public multikey validation and explicit-public-key label signature verification; identity publication rejects malformed encodings and invalid curve points before contacting PLC.
* Added init-only `JetstreamOptions.StreamBufferCapacity` (default 1,024 events) and matching builder configuration for live async enumeration, separate from replay capacity and byte-oriented message buffers.
* Added live queue capacity, queued-event count, capacity-wait count and wait-duration metrics, aggregated by sanitized server authority.
* Added `Label.Verify()`, resolving `Label.VerifyAsync()`, and collection signature verification using an issuer's DID document, sharing signature encoding and low-S checks with Firehose labels.
* Preserved original label timestamp and CID representations and optional negation presence through JSON and Firehose decoding and JSON round trips so issued labels can be verified without retaining raw responses.

#### idunno.AtProto.AspNet.Spaces

* ASP.NET Core dependency-injection and endpoint helpers for managed-space access decisions and space notifications.
* HTTPS `checkAccess` endpoint wired to an application-provided decider, with service-token verification and replay protection.
* HTTPS `confirmRegistration` and `notifySpaceUpdate` callbacks wired to an application-provided receiver, with bounded JSON request bodies and token validation.

#### idunno.Bluesky

* Added typed `BlueskyError` mappings for contact-discovery endpoint errors.
* Honor `AllowDuplicateProperties` in custom converters, and consistently retain the last duplicate property in unknown Bluesky-union and record values when duplicates are allowed.
* Added optional-authentication `getFeedSkeleton` and `sendInteractions` feed-generator APIs, including typed skeleton reasons, preserved discriminators for unknown future reasons, feed contexts and interaction events.
* Preserved unknown variants and their discriminators for open feed, embed, graph and chat unions, including thread and post gate rules, in reads and write round trips.
* Preserved unrecognized labeler-service views in `GetUserSubscribedLabelerServices()` results, and consistently return the documented labeler-view collection wrappers for empty results.
* Added the experimental `getAtmosphereExploreArticleRecommendations` API for the Atmosphere Explore article skeleton.
* Added the lexicon's optional `bskyPostRef` and `viewBskyPost` values to Atmosphere Explore article and livestream items as `BlueskyPostReference` and `BlueskyPost`, and the optional application `Profile` to `AtmosphereAppCard`.
* Added `FeedFilter.PostsAndRepliesOnly`, lowercase `includePins` query values, and the lexicon's `posts_with_replies` default for `GetAuthorFeed`.
* Added `BlueskyAgent.GetPostVersions()` and typed edited-at timestamps, preserved unknown post record types in post views, and retained unrecognized feed interaction values for round trips and requests.
* Added typed edit timestamps to embedded record views and the unspecced suggested-feed, onboarding and skeleton recommendation endpoints, including their optional recommendation identifiers.
* Added `UnknownBlueskyRecord` and `ViewRecord` record-value handling to preserve unrecognized record types; `PostView` now exposes `RecordValue` and `TryGetPost()`, discards null label entries, and reads the author-only `ViewCount`.
* Added public `BlueskyRecordValueConverter` support for consumer-owned source-generated contracts containing lexicon-`unknown` record values.
* Exposed chat-log, join-link, gallery and nested profile JSON contracts needed by consumer-owned source-generated contexts, retained unknown gallery image fields and verification status strings, and corrected deleted-message log deserialization.
* Exposed the required `Post` JSON constructor and writable text bridge needed by consumer-owned source-generated contexts, while retaining required-field and text validation.
* Fixed embedded-record and gallery-view deserialization with source-generated JSON contracts on .NET 8 and 9.
* Added labeler declaration creation, authenticated record reads with CIDs, and conditional updates with publication-time policy validation.
* Added idempotent labeler declaration setup that compares JSON structurally, avoids replacing a different existing declaration, and handles named missing-record and concurrent-create protocol errors.
* Added authenticated PLC identity-signature requests and labeler-key/service updates through the PDS, including version-checked PLC state merges, DID-document verification, and signed-operation recovery results for submission and verification transport failures or malformed published DID entries.
* Added open-ended labeler declaration report reasons, preserving omitted versus empty report scopes.
* Added `Post.Parse` and `Post.TryParse` overloads accepting a `JsonDocument` or `JsonElement`. Validation is enabled by default; overloads accepting `validate: false` support tolerant parsing of over-limit post text and invalid nested facet and media values, including aspect ratio dimensions, caption languages and external card URIs. Public constructors and ordinary JSON deserialization retain their existing validation.
* Added `IValidatableObject` support to `Post`, `Facet`, `ByteSlice`, `TagFacetFeature`, `EmbeddedImages` and `EmbeddedGallery`. Post validation reports failures in nested facets and embeds, including byte ranges, tag lengths, image counts and gallery item counts.
* Added `IValidatableObject` support to `PostBuilder`, preserving the rules, messages and snapshot behavior of its existing `ValidationErrors()` and `IsValid()` methods.
* Added `IValidatableObject` support to embedded images, gallery images, videos, captions, aspect ratios, external cards and their properties, record references and records with media. Validation cascades through nested embeds, reporting indexed member paths and checking blob MIME types and declared sizes.
* Added `IValidatableObject` support and JSON `Parse`/`TryParse` overloads to `Profile`. Validation checks profile text, links, website and image blobs. Passing `validate: false` preserves over-limit text and invalid link collections for later validation without weakening public constructors, setters or ordinary JSON deserialization.
* Added `IValidatableObject` support and JSON `Parse`/`TryParse` overloads to lists, starter packs, thread gates, post gates, `MessageInput`, `Draft` and `DraftPost`. Validation is enabled by default; `validate: false` preserves constraint-invalid values for later validation, including nested facets and draft media, without disabling required-field, JSON shape or protocol identifier checks.
* Added recursive `IValidatableObject` support to draft images, videos, captions, galleries, external links, record references and local file references. Failures include indexed member paths; local file validation checks path text only and never accesses files.
* Added `IValidatableObject` support and JSON `Parse`/`TryParse` overloads to `Actor.Link`, `Actor.Status` and `Feed.Generator`. Validation checks HTTPS link destinations, title and icon constraints, status durations and nested external cards, and generator text, description facets and avatar metadata. Passing `validate: false` retains constraint-invalid values for later validation without relaxing existing public constructor or setter guards. Unknown status strings and generator content modes retain their existing handling.
* Added `BlueskyAgent.GetProfileLinks`, `AddProfileLink` and `RemoveProfileLink` helpers for viewing and managing links on the authenticated user's profile.
* Made `Graph.ListItem` public, with constructors and null validation for list and subject values, including object initializers and `with` expressions.

* Added `CreateStarterPack()`, `UpdateStarterPack()` and `DeleteStarterPack()` helpers, and `CollectionNsid.StarterPack`. Creation supports caller-supplied record keys, and updates using repository records compare the previous CID to protect against concurrent changes. These helpers modify only the starter pack record, not its referenced list or feeds.
* Rejects permissioned space URIs in Bluesky helpers that read, update or delete records in a public repository.

#### idunno.Bluesky.AspNet.Authentication

* Added production native public-client metadata and independent explicit-options metadata documents, with literal loopback callbacks and unchanged web-client defaults.

#### idunno.Bluesky.BotSdk

* Host-owned .NET runtime metrics for ingestion, dispatch, reconciliation, committed completions, retries, rate limits, ownership, worker recovery and replay observations, with `AddBlueskyBotMetrics()` OpenTelemetry registration.
* Persisted action enqueue timestamps, oldest unfinished/eligible backlog gauges and enqueue-to-terminal latency across retries and restarts in the built-in storage providers, without fabricating timestamps for legacy rows.
* Public metrics reference and read-only database/log troubleshooting guidance for delayed and uncertain bot actions.

### 🟢 Changed

#### Packaging

* Updated the build-only CommentSense documentation analyzer to 1.1.0.
* Bounded the local validation script's build workers, compiler concurrency and disposable database CPU, memory and temporary storage, with retained resource diagnostics.
* Software Bill of Materials (SBOM) files are now generated with the CycloneDX .NET tool and Syft, giving both CycloneDX and SPDX formats. Each NuGet package contains a CycloneDX and an SPDX JSON file per target framework under `sbom/<target framework>/`, and build-only dependencies are excluded. The files are also published as release assets and attested.
* Release builds suppress deprecated-code analyzer warnings through additive project settings instead of workflow overrides, preserving project-specific warning suppressions. Debug builds retain the deprecated-code warnings.

#### idunno.Bluesky

* `RecommendationReadOnlyCollection<T>` is no longer experimental. The Atmosphere Explore response, which uses it in source-generated JSON metadata, cannot reference an experimental type. The unspecced endpoints returning it remain experimental.
* Atmosphere Explore item `Featured` values are documented as deprecated; the lexicon states they are always `false`.

#### idunno.AtProto

* `StreamAsync` now asynchronously waits for bounded event-queue capacity instead of reconnecting when a consumer temporarily falls behind. The wait propagates through parsing to receiving without an unbounded secondary backlog. Genuine interruption diagnostics and replay overflow recovery are unchanged. Larger queues absorb bursts at increased memory cost; neither capacity nor backpressure guarantees that permanently slow consumers keep up with server retention or avoid server-side timeouts.
* Live backpressure preserves virtual `OnRecordReceived` callbacks, handles expected queue shutdown (including explicit `CloseAsync()` while the queue is full) without false error logs, and keeps queue-wait cancellation separate from socket reads so enumerator and asynchronous Jetstream disposal can complete a bounded graceful close.

### ⚠️ Breaking Changes

#### idunno.AtProto.Types

* `AtUri.Repo` is now nullable because a permissioned space URI's authority identifies a space, not a repository. Use `AtUri.IsSpaceUri` or `AtUri.TryGetSpaceUri()` to identify and access space-specific components.

#### idunno.AtProto

* Removed the obsolete `Resolution` class. Use the corresponding `IdentityResolution` methods with the `Async` suffix instead.
* Removed the unsupported `WebSocketOptions.Proxy` property. Configure `HttpClientOptions.ProxyUri` or the handler of a supplied HTTP client instead.
* `SubjectType` no longer carries `[JsonPolymorphic]`/`[JsonDerivedType]` attributes; it uses `SubjectTypeConverter`. A report subject with an unrecognized `$type` is now read as `UnknownSubject` instead of failing deserialization, a subject without a `$type` is rejected, and with `ReferenceHandler.Preserve` subjects are written inline and reference metadata inside a subject is rejected.
* New OAuth logins fail explicitly when authorization metadata omits a mutually supported DPoP algorithm or, for confidential clients, ES256 client authentication. Refresh and revocation fail locally if the session's saved signing-key ID is no longer configured, rather than substituting the active key.
* `AtProtoServer.ApplyWrites`, `AtProtoServer.CreateRecord`, `AtProtoAgent.ApplyWrites`, `ApplyWritesRequest` and `CreateRecordRequest` now take the repository as an `AtIdentifier` rather than a `Did`, so a handle can be supplied as the lexicon allows. Existing source that passes a `Did` still compiles, but callers must be recompiled.
* `SelfLabels` no longer carries `[JsonPolymorphic]`/`[JsonDerivedType]` attributes; it uses `SelfLabelsConverter`. Invalid label lists (more than ten values, or an over-long `val`) now fail deserialization with `JsonException` rather than `ArgumentException`, and with `ReferenceHandler.Preserve` self-labels are written inline and reference metadata inside them is rejected.
* `AtProtoJsonSerializerOptions` (`Default`, `Options`, `Create`, `CreateReadOptions` and `CreateWriteOptions`) now sets `DefaultIgnoreCondition` to `JsonIgnoreCondition.WhenWritingNull`, matching the options the SDK uses for its own requests. Unset optional properties are omitted instead of being written as `null`, which Lexicon permits only for properties it declares nullable. To write nulls, set `DefaultIgnoreCondition` in the `Create` callback.

#### idunno.Bluesky

* Removed obsolete `PostBuilder` methods. Use `Append` for text and facets, `Quote` for post references, `WithEmbed`, `ExtractFacetsAsync`, `WithInteractionPreferences`, and `SetSelfLabels`. For replies, call `BlueskyAgent.GetReplyReferences`, check `Succeeded`, and pass the result to `ReplyTo(ReplyReferences)`. `Quote` rejects a second quote instead of replacing it, and accepts only post references; `Append(string?)` ignores null.
* `PostView.Record` is now read-only. Use `RecordValue` for the underlying record and `TryGetPost()` to access it when it is a post.
* Corrected `Labeler.Service.Labels` from a collection of `SelfLabel` to an optional `SelfLabels` object. Omitted subject types now remain omitted instead of becoming an empty array.
* `EmbeddedRecordView.Record` now accepts any `Bluesky.View` projection, including feed-generator, list, labeler and starter-pack views; the constructor parameter and property type have changed.
* `EmbeddedRecordWithMediaView.Record` now exposes the nested `EmbeddedRecordView` required by the lexicon rather than treating that concrete reference as an open view union.
* `EmbeddedRecordView.Record`, `EmbeddedRecordWithMediaView.Media` and `Gallery.View.Items` are now settable rather than init-only so generated JSON contracts can resolve reference metadata while populating the existing objects.
* `Gallery.View.Items` now contains `IGalleryViewItem` values instead of `ViewImage` values, allowing unknown gallery item variants to be preserved. Existing callers that construct gallery views from images can continue using the `ICollection<ViewImage>` constructor.
* With `ReferenceHandler.Preserve`, gallery items are always written inline: the gallery and its item collection keep shared references, but individual item identity is not preserved, and `$id`, `$ref` or `$values` inside a gallery item is rejected with `JsonException`.
* `LabelerView.LikeCount` is nullable so an omitted count is distinguishable from zero.
* `AtmosphereExploreTab.Articles`, `Publications`, `Photos` and `Livestreams` are now `RecommendationReadOnlyCollection<T>` rather than `IReadOnlyList<T>`, matching the lexicon's `{ items, recIdStr }` section objects. The previous flat-array shape never matched the lexicon. Each section's `recIdStr` is exposed as `RecommendationId`.

### ✅ Fixed

#### idunno.Bluesky.AspNet.Authentication

* An authorization server response rejected by OAuth validation during the callback now fails sign-in with a logged warning and HTTP 400 instead of an unhandled exception and HTTP 500.
* Forbidden requests now honor `AccessDeniedPath` and invoke the access-denied redirect event instead of returning an empty HTTP 403 response. Denials emit a warning, making them visible when informational authentication logs are filtered out.

#### idunno.AtProto.OAuthCallback

* Callback server disposal awaits listener shutdown before disposing the host, preventing competing host disposal paths from racing file-system watcher cleanup. Failed startup also releases the host only once.
* Callback disposal during pending startup waits for startup ownership to settle, retains a stable shutdown listener, and releases cancellation resources even when shutdown faults.

#### idunno.AtProto

* OAuth sign-in and token refresh now take the granted scope from the token response, falling back to the access token's `scope` claim, so authorization servers that omit the claim from the JWT (such as some self-hosted PDS builds) no longer fail login.
* Clarified live Jetstream disconnection errors when SDK-managed reconnection is disabled or its configured attempt limit is exhausted.
* Preserved the current live Jetstream attempt's channel error as the final `IOException.InnerException` when SDK-managed reconnection is disabled or exhausted, including consumer-buffer overflow diagnostics. This preserves diagnostic evidence without changing buffering or recovery behavior and does not prevent the underlying interruptions.
* Fixed `QueryLabels()` source-filter query separators and returned pagination cursors.
* `ListRecords` now reports malformed responses as failures rather than successful empty pages, and `PutRecord` rejects responses missing their required URI or CID.
* `ListRecords` skips and logs entries missing their required CID, while `GetRecord` continues to accept its optional CID.
* Label decoding rejects explicit null signed fields instead of dropping them before verification, and accepts long fractional timestamps while retaining their signed strings and public offsets.
* Label policy validation now accepts unrecognized `severity`, `blurs` and `defaultSetting` values, matching the lexicon's open `knownValues` fields.
* Responses that omit Lexicon-required fields now fail deserialization instead of producing partially populated objects: `uploadBlob` without `blob`, `getRecord` without `value`, and label value definitions without `locales`. `AtProtoRepositoryRecord.Value` gains an `init` accessor so System.Text.Json can enforce the requirement.
* Self-labels with an unrecognized `$type` are now retained instead of failing deserialization of the whole record. `SelfLabels.IsUnknownVariant`, `UnknownTypeDiscriminator` and `UnknownVariant` expose the original value, which is written back unchanged; modifying such an instance throws `InvalidOperationException`.
* Values serialized with `AtProtoJsonSerializerOptions`, such as space policies, no longer include `null` for unset optional properties.

#### idunno.Bluesky

* Known feed skeleton reasons now serialize with their required discriminator, notification declarations reject null wire values while defaulting null API choices to followers, and timestamped base records deserialize with their declared timestamp.
* Label declaration validation rejects null required `severity` and `blurs` values while continuing to accept unknown strings. Feed not-found, detached and blocked view flags now report malformed server JSON as `InvalidResponse`, and consumer source-generation contexts can construct the skeleton reason converter.
* Unknown conversation-log entries retain absent and non-string `convoId` and `rev` values when serialized instead of inventing or duplicating fields.
* Record-with-media views now deserialize their nested record with or without a discriminator and retain unknown inner view variants.
* Fixed source-generated JSON deserialization of `MessageInput` by supplying a JSON constructor compatible with its property types. Text and facet setters retain their existing validation.
* Record parsing now enforces required blob fields and non-null reply message IDs in both validation modes, rejects non-string type discriminators and retains the SDK's handling of unknown dollar-prefixed metadata. Ordinary JSON deserialization remains unchanged.
* Recursive validation now reports indexed facet features and associated references, reports null facet indices instead of throwing, accepts galleries up to the lexicon's 20-item schema limit, and checks the post language collection's three-entry limit. Gallery authoring guards retain their ten-item limit.
* Recursive validation now checks required URI and CID members of embedded and associated strong references, and required mention DIDs and nonblank link values in known facet features. Failures preserve indexed member paths without changing unknown facet handling.
* Profile validation now checks strong references in links, pinned posts and starter pack attribution. Message validation accepts supported group-chat join-link embeds. Gate validation requires a post record key, while tolerant parsing retains collection-only targets for inspection.
* Message validation reports missing join-link codes as `Embed.Code`, including when a code is cleared through an initializer or `with` expression.
* Unauthenticated feed-skeleton requests now resolve the generator's `#bsky_fg` endpoint and call it directly; PDS proxying remains for authenticated requests. Thread helpers return a classified error rather than throwing when a repository read omits its CID.
* Atmosphere Explore requests now send country and region codes in the `x-atproto-bsky-geo-country` and `x-atproto-bsky-geo-region` headers the lexicon specifies, instead of unsupported query parameters, and reject values that are not valid header values.

## 8.0.1 - 2026-11-12

### ➕ Added

#### idunno.Bluesky

* Made `Graph.ListItem` public, with constructors and null validation for list and subject values, including object initializers and `with` expressions.

### 🟢 Changed

#### idunno.Bluesky.AspNet.Authentication

* Authentication cookies are no longer bound to the connection's TLS Token Binding ID, which current browsers do not support.
  Cookies that earlier versions issued over token-bound connections can no longer be read, so those users must sign in again.

#### Miscellaneous

* Dependency updates, including
  * `System.Formats.Cbor` for [CVE-2026-118747](https://github.com/advisories/GHSA-vmv3-wvjp-wqpj)
  * `Microsoft.AspNetCore.WebUtilities` for [CVE-2026-114149](https://github.com/advisories/GHSA-x33c-w48q-qrgc)
* Minimum SDK version updated to .NET 11.0.100 for [CVE-2026-105544](https://github.com/dotnet/announcements/issues/517)

#### Build and tests

* CI now runs the Bot SDK provider tests against disposable PostgreSQL and MySQL services on every target framework, with skipped or missing cases failing the provider test step.

#### Packaging

* Software Bill of Materials (SBOM) files are now generated with the CycloneDX .NET tool and Syft, giving both CycloneDX and SPDX formats. Each NuGet package contains a CycloneDX and an SPDX JSON file per target framework under `sbom/<target framework>/`, and build-only dependencies are excluded. The files are also published as release assets and attested.

## 8.0.0 - 2026-10-16

🎉 **New** [JetStream](https://atproto.com/blog/introducing-bluesky-protocol-services) v2 support, including archive snapshots, resumable block and segment downloads, and live replay with bounded planning.

🎉 **New** [Firehose](https://atproto.com/blog/introducing-bluesky-protocol-services) support, including commit, sync, identity, account, info and label events.

🎉 **New** Bluesky OAuth Permission Set support, including typed permission sets, progressive scope requests, and missing-scope errors.

🎉 **New** ASP.NET middleware to generate and publish OAuth client metadata, including confidential client support with `private_key_jwt` and ES256 signing keys.

🎉 **New** A bot SDK delivering a runtime with hosted Jetstream replay, durable action dispatch, credential recovery, rate-limit accounting, operational health checks, and metrics for applications that build Bluesky bots.

### ➕ Added

#### idunno.AtProto

* Added `AtProtoJsonSerializerOptions.Create(configure)` to return read-only options with tolerant JSON handling installed after resolver customization. Agent constructors and builders now copy and finalize options after all caller configuration, preserving caller settings without freezing or mutating caller options. Legacy mutable options remain available; arbitrary resolver replacement or prepending can bypass adaptation and requires explicit chaining recovery for direct serialization.
* Tolerant JSON forwarding preserves type-attached reference converters' null-handling policies, including null sentinels and null rejection.
* Tolerant JSON forwarding also preserves custom converters with reference-preserving options and null handling on polymorphic roots. Built-in protocol scalar converters avoid forwarding allocations; normalization honors configured depth limits and preserves raw opaque extension JSON.
* Decorating SDK JSON resolvers no longer creates resolver cycles. Custom reference handlers retain preservation metadata, and dictionary-key converters retain their property-name hooks.
* Tolerant JSON normalization leaves initialized extension data on unaffected sibling objects unchanged. Converters used for both dictionary keys and property values retain tolerant nested-record handling, and decorated reflection fallbacks preserve caller modifiers on Bluesky source-generated contracts.
* Custom converters with dictionary-key hooks also retain tolerant nested-record handling when used for list elements and dictionary values.
* Custom enum converters, including nullable enum properties, bypass tolerant value-forwarding buffers.
* Caller JSON modifiers customize original contracts rather than SDK converter shells, allowing type-only object callbacks and property changes. Reflection resolver modifiers also apply when Bluesky source-generated fallback contracts are selected.
* Custom JSON resolvers also receive original contracts instead of SDK converter shells, preserving property customization and object callbacks with polymorphism and reference preservation.
* Reference-preserving asynchronous serialization keeps async-enumerable roots and containing objects on the built-in asynchronous writer path.
* Async-enumerable contract discovery does not suppress tolerant decoding for later standalone reads.
* Added direction-specific `CreateReadOptions` and `CreateWriteOptions` helpers for tolerant deserialization and reference-preserving async-enumerable serialization.
* Tolerant JSON normalization uses bounded temporary property names to prevent allocation amplification from long input names and many unknown metadata fields.
* Tolerant JSON normalization preserves ordinary extension fields in culture-sensitive dictionaries and restores only each object's own aliases, in input order. Reference-preserving options support unknown metadata while retaining shared references across object and collection roots.
* Tolerant JSON handling recognizes nested polymorphic values in non-generic derived lists and dictionaries and interface-typed collections on .NET 8 and .NET 9.
* SDK JSON options automatically tolerate unknown `$` properties in polymorphic contracts, retaining their original names and values in extension data when supported and otherwise ignoring them. Duplicate unknown metadata properties preserve the last value unless .NET 10 `AllowDuplicateProperties` is disabled, in which case normalization preserves duplicate-property rejection. Existing discriminator, required-property and protocol `$link`/`$bytes` handling is preserved. Resolvers appended after creating `JsonOptions` or mutable SDK options, nested values handled by custom converters (including property-level, options-registered and value-type converters), and default server record listings are supported. After replacing or prepending resolvers, or customizing options copied with `new JsonSerializerOptions(...)`, use `AtProtoServer.BuildChainedTypeInfoResolverJsonSerializerOptions` to restore SDK contract adaptation around the customized resolver. Chained resolvers support .NET 9 and .NET 10 Native AOT without recursive type resolution.
* Repository imports use the configured logger factory, and missing-blob responses exclude null collection entries.
* Added `JetstreamOptions.ReplayLiveBufferCapacity` and builder support to configure the bounded decoded-event
  buffer during live replay and live-cursor catch-up (default 1,024 events), independently of WebSocket byte buffers.
  Overflow diagnostics now include the configured capacity alongside occupancy; draining and recovery remain unchanged.
* Added `AddAtProtoFirehoseMetrics()` to register firehose instrumentation with OpenTelemetry.
* Added HTTP request outcome tags, declared request and response `Content-Length` counters, DID handle cache lookup duration and pending lookup metrics,
  and active connection, connection duration and message inter-arrival metrics for the firehose and Jetstream.
* Added optional `OAuthOptions.ClientName`, `ClientUri`, `TosUri` and `PolicyUri` for client metadata branding and policy links, configurable through agent settings.
* Added confidential OAuth client support. Set `OAuthOptions.ClientSigningKey` to an `OAuthClientSigningKey`, created from an ES256 (ECDSA P-256) private key with `OAuthClientSigningKey.FromPem()` or `FromPemFile()`, and pushed authorization, token, refresh and revocation requests authenticate with `private_key_jwt` client assertions. `OAuthOptions.ClientSigningKeyPath` and `ClientSigningKeyId` hold the key file location for hosts that load it from configuration.
  `OAuthOptions.ClientAssertionClockSkew` controls how far client assertions backdate `iat` to tolerate small clock differences with authorization servers. It defaults to 30 seconds, while expiration remains one minute after creation.
* Added client signing key rotation. `OAuthOptions.AdditionalClientSigningKeys` and `AdditionalClientSigningKeyPaths` hold previous keys, which are used only for sessions that started with them. `DPoPAccessCredentials.ClientSigningKeyId` and `DPoPRefreshCredential.ClientSigningKeyId` record the key a session started with, and `AtProtoClaims.OAuthClientSigningKeyId` names the claim it is stored in.
  Pending logins retain their PAR signing key in `OAuthLoginState.ClientSigningKeyId`, including across serialization and rotation before the callback. Revocation retries generate fresh client assertions after DPoP nonce challenges.
  Metadata generation rejects duplicate signing key identifiers at pipeline startup rather than silently dropping a key.
  Generated callback URLs use the same URI representation as OAuth requests for exact redirect URI matching.
* Enabled structured configuration binding for `OAuthOptions.PermissionSets` using validated `Nsid` and optional `Audience` fields.
* Added an `AtProtoAgent.ProcessOAuth2LoginResponse()` overload accepting `expectedDid`, which rejects an account mismatch before replacing the session, including during progressive scope requests.
* Added typed `ScopeMissingError` and `InsufficientScope` errors, mapped from missing-scope responses by `AtProtoError.Map()`.
* Added `OAuthPermissionSet` for referencing published AT Protocol permission-set lexicons, including inherited RPC audiences.
* Added `OAuthOptions.PermissionSets` and `GetRequestedScopes()` to combine typed permission sets with existing raw scopes for OAuth requests.
* Added AOT- and trimming-safe CARv1 `CarReader` and `CarWriter` implementations using `System.Formats.Cbor`. `CarReader` can validate repository root commit signatures using a resolved DID document and supports secp256k1 and P-256 signing keys; `CarWriter` provides asynchronous creation, block writes and disposal.
* Added streaming `AtProtoServer.GetRepo()` and `AtProtoAgent.GetRepo()` methods to download repository CAR files.
  Overloads accept a `since` revision to download a CAR diff, retaining the original signatures and keeping cancellation tokens last.
* Added streaming `AtProtoServer.GetBlob()` and `AtProtoAgent.GetBlob()` methods to download blobs from a repository's personal data server.
  They return a disposable `BlobContent` containing the blob stream and the server-reported, untrusted, content type and length.
* Added streaming `AtProtoServer.GetBlocks()` and `AtProtoAgent.GetBlocks()` methods to download specific repository blocks as a CAR file.
* Added streaming `AtProtoServer.GetSyncRecord()` and `AtProtoAgent.GetSyncRecord()` methods for `com.atproto.sync.getRecord`, to download the blocks proving a record's existence or non-existence as a CAR file.
* Added `AtProtoServer.GetRepoStatus()` and `AtProtoAgent.GetRepoStatus()` methods, and the `RepoHostingStatus` and `RepoStatus` types, to get the hosting status of a repository.
* Added `AtProtoServer.ListBlobs()` and `AtProtoAgent.ListBlobs()` methods, and the `PagedCidCollection` type, to list the blob CIDs in a repository.
* Added `AtProtoServer.ListHosts()` and `AtProtoAgent.ListHosts()` methods to enumerate the upstream hosts a relay consumes from.
* Added `AtProtoServer.ListRepos()` and `AtProtoAgent.ListRepos()` methods, and the `HostedRepository` type, to enumerate the repositories hosted by a PDS or relay.
* Added `AtProtoServer.ListReposByCollection()` and `AtProtoAgent.ListReposByCollection()` methods, and the `PagedDidCollection` type, to enumerate the DIDs of repositories with records in a collection.
* Added `AtProtoServer.RequestCrawl()` and `AtProtoAgent.RequestCrawl()` methods to ask a relay to crawl a host.
* The relay-only sync methods (`GetHostStatus()`, `ListHosts()`, `ListReposByCollection()` and `RequestCrawl()`) on `AtProtoServer` accept optional access credentials, and the `AtProtoAgent` versions send the agent's credentials when authenticated and calling the service the agent is authenticated to.
* Added `AtProtoServer.GetHostStatus()` and `AtProtoAgent.GetHostStatus()`, which query a relay for the status of an upstream host, returning a `HostDescription` and `HostStatus`.
* Added `AtProtoServer.GetLatestCommit()` and `AtProtoAgent.GetLatestCommit()`, which get the current commit CID and revision of a repository.
* Added Jetstream v2 support to `AtProtoJetstream`, selected with `JetstreamOptions.ProtocolVersion` or `AtProtoJetstreamBuilder.UseProtocolVersion()`.
  * Added `KindFilter`, and `AtProtoJetstreamBuilder.FilterTo(JetStreamEventKind[])`, to filter events by kind.
  * Added `AtJetstreamSyncEvent`, `AtJetstreamSync` and `JetStreamEventKind.Sync` for sync events.
  * Added `AtJetstreamEvent.Sequence` and `AtJetstreamEvent.WitnessedAt`, and `AtProtoJetstream.LastSequence` to resume from the last event received.
  * Added the `InfoReceived` event for informational notices, and `FaultRaisedEventArgs.Error` for errors sent by the server.
  * Added `JetstreamConnectionException`, thrown when a server refuses a connection, carrying the status code and error the server returned.
  * Compressed v2 connections download the server's current zstd dictionary.
  * Changing a filter on an open v2 connection reconnects, resuming from the last sequence received.
  * Live and archive events expose the preferred account, identity and sync payload types. `AtJetstreamCommit`
    converts implicitly to `JetstreamCommit`, preserving record fields and deferred archive CIDs.
* Added decoded Jetstream archive snapshots and live replay with bounded planning, resumable block and segment downloads,
  byte-quota pacing, durable checkpoints, cancellation and lazy record CIDs. `JetstreamCommitEvent.IsSyncBackfill`
  distinguishes records asserted during sync from live creates. Added `JetstreamOptions.ApiKey` and
  `AtProtoJetstreamBuilder.WithApiKey()` for archive HTTP calls only. The Jetstream meter now reports archive
  plans, blocks, segments, downloaded bytes, rate limits, delivered and filtered events, and live handoffs.
  Archive downloads now use a configurable per-read inactivity timeout (`JetstreamOptions.ArchiveReadTimeout`,
  default 30 seconds), and only SDK-created HTTP clients follow cross-origin signed download redirects.
  Snapshot resume rejects unrelated above-tip checkpoints, and archive plans reject null segment entries and
  non-nullable fields before processing.
  `SnapshotAsync()` and `ReplayAsync()` accept an optional archive-error callback to stop on invalid records or blocks
  (the default), skip one record, or skip the remainder of a block and continue. The callback receives payload decode,
  row-validation, and block decode exceptions. Block checkpoints advance only after the selected recovery action completes.
* Added `AtProtoJetstream.StreamAsync()` for single-consumer live v2 async enumeration, with reconnect and inclusive
  cursor handling and an optional consecutive-retry limit; event subscriptions and event-driven connections are
  exclusive with enumeration. The `Samples.Jetstream` live-tail sample now uses this API with five retries.
* Added `AtProtoFirehose`, an AOT- and trimming-safe AT Protocol event stream reader for `com.atproto.sync.subscribeRepos`
  (`SubscribeReposAsync()`) and `com.atproto.label.subscribeLabels` (`SubscribeLabelsAsync()`), returning `IAsyncEnumerable<FirehoseEvent>`.
  * Commit, sync, identity, account, info, labels, unknown and invalid events are surfaced as `FirehoseEvent` subtypes. Unknown events
    with a valid `seq` are sequenced and advance the cursor.
    Commit operations expose their record CID, previous CID and lazily decoded record.
  * Frames, CAR blocks, operations and label batches are size and count limited, block CIDs are recomputed, the commit must be
    the first CAR root, and the commit's DID and revision must match the event. Timestamps must be strict AT Protocol datetimes.
    Unknown map fields are skipped without being allocated, and nothing is sized from a server-declared length.
    Sequence numbers must be strictly increasing, apart from the cursor event and a single identical repeated event, of the same type and payload,
    a relay sends on each connection opened with a cursor, which are dropped.
    Server-supplied error and info text, and identity handles, are stripped of control and bidirectional formatting characters and truncated, but remain untrusted.
  * Optional commit and label signature verification with `FirehoseOptions.VerifySignatures`. Verification resolves signing keys inline and
    cannot keep up with the full relay; it suits labelers, a single PDS, or other low-volume streams.
    A labels message with labels from more than `MaximumLabelSourcesPerMessage` distinct sources is rejected before any are resolved.
    Resolved signing keys are cached by default, bounded by `SigningKeyCacheSize` and `SigningKeyCacheDuration`, invalidated by `#identity` events,
    and refreshed at most once every five minutes when a signature fails against a cached key, keeping the cached key if the refresh fails. Set `CacheSigningKeys` to `false` to turn it off.
  * Resumes from the last sequence after transport failures, idle timeouts, `ConsumerTooSlow` and retryable HTTP statuses,
    with jittered backoff and `Retry-After` support. `FirehoseConnectionException` reports refused connections and server errors.
    Only events with a sequence number reset the reconnection attempt count.
  * Redirected connections are refused, not retried, including when a supplied client has already followed the redirect.
  * Connects through its own SSRF-protected client by default, or through a supplied `IHttpClientFactory` or `HttpClient`.
* Added `Label.ExpiresAt`, the optional label expiry time.
* Added `DagCbor`, which converts DAG-CBOR encoded data, such as the blocks in a repository CAR, to a `JsonElement` or `JsonDocument`,
  representing byte strings as `$bytes` and CID links as `$link`, as the AT Protocol data model specifies.
* Added `AtProtoJsonSerializerOptions.Default`, a shared, read-only `JsonSerializerOptions` which caches the type metadata it resolves.
  `AtProtoJsonSerializerOptions.Options` still returns a new, mutable copy on every call; use it only when you need to change the options.
* The JSON serializer options used internally for every XRPC request and response are now cached, rather than rebuilt for each call,
  so their type metadata is resolved once rather than on every request.
* Added `DidHandleCache`, an `IDidHandleResolver` which resolves the handle for a DID, bidirectionally verifying it, and caches the result.
  Handles which cannot be resolved or verified return `Handle.Invalid`, which is cached for a shorter time. The cache is bounded by
  `DidHandleCacheOptions.Size` and `Duration`, concurrent lookups for the same DID share a single resolution, at most `MaximumConcurrentResolutions`
  resolutions run at once, at most `Size` lookups can be pending, and each resolution, including any wait to start, is bounded by `ResolutionTimeout`.
  A lookup rejected because too many are pending, or which times out waiting to start, returns `Handle.Invalid` without caching it. Set `FirehoseOptions.DidHandleResolver`, `JetstreamOptions.DidHandleResolver` or call
  `AtProtoJetstreamBuilder.WithDidHandleResolver()` to invalidate cached handles when an identity event is received.
  Added `AddAtProtoDidHandleCacheMetrics()` and the `idunno.AtProto.DidHandleCache` meter.
* Added `IdentityResolution`, which replaces `Resolution`. Its methods take the `Async` suffix, for example `IdentityResolution.ResolveHandleAsync()`.
* Added `TimeProvider` properties to `AtProtoAgentOptions`, `FirehoseOptions` and `JetstreamOptions`, defaulting to `TimeProvider.System`.
  The agent uses it for token expiry and refresh scheduling, the firehose for its signing key cache, reconnection delays, and idle and close
  timeouts, and the jetstream for its reconnection, receive failure and archive retry delays, archive read timeouts, and close and send timeouts.
* Added `AtProtoAgentBuilder.WithTimeProvider()` and `AtProtoJetstreamBuilder.WithTimeProvider()` to configure these clocks through their builders.
* Added `IAccessCredential.IsExpiredAt(TimeProvider)`, a default interface method which checks access token expiry against a supplied time provider.
* Added `AtProtoServer.ListMissingBlobs()` and `AtProtoAgent.ListMissingBlobs()` to find blobs missing from the authenticated repository, and `AtProtoServer.ImportRepo()` and `AtProtoAgent.ImportRepo()` to import a repository from a CAR file.

#### idunno.AtProto.OAuthCallback

* Added `CallbackServer.CreateAsync()`, which reserves loopback sockets and waits until the callback listener is ready before returning.
* Added `AddAtProtoOAuthCallbackMetrics()` and the `idunno.AtProto.OAuthCallback` meter, reporting callback outcomes, wait duration and rejected requests.
  The package now depends on `OpenTelemetry.Extensions.Hosting`.

#### idunno.AtProto.Types

* Added `Cid.FromDagCbor()`, which calculates the version 1, SHA-256, DAG-CBOR content identifier for a block of encoded data.
* Added `Nsid.ValidationRegex`, `RecordKey.ValidationRegex` and `TimestampIdentifier.ValidationRegex`, the syntax regular expressions from the
  AT Protocol specifications, for client side validation. Like `Did.ValidationRegex` and `Handle.ValidationRegex` they check syntax only;
  use `TryParse()` to validate a value fully.
* `Bytes` now accepts empty byte arrays and empty base64 values, as permitted by the Lexicon `bytes` format.

#### idunno.Bluesky

* Added authenticated contact discovery APIs for phone verification, importing contacts, reading matches and synchronization status, dismissing matches and removing contact data.
* Added `ProfileAssociatedChat.AllowGroupInvites`, preserving known and future group invitation policy strings.
* Malformed profile-link collections return standard `InvalidResponse` results from HTTP reads instead of escaping as argument exceptions. Assigning invalid profile-record links directly retains argument validation.
* Malformed link-record titles and icons now use standard repository error handling: single-record reads return `InvalidResponse`, and paged reads skip and log invalid records. Public constructors and initializers retain argument validation.
* Added experimental Atmosphere Explore retrieval with typed article, publication, gallery, livestream, announcement and application views.
* Added typed projections for hydrated external article, publication, theme, gallery, gallery-image and livestream data while preserving the original JSON. Content identifiers retain AT URIs as well as HTTPS addresses.
* Added profile-record link references, OP thread position/count on embedded records, feed start cursors and starter-pack recommendation identifiers without replacing existing API signatures.
* Suggested starter-pack reads honor the configured public AppView for unauthenticated agents while retaining authenticated PDS routing.
* Preserve unrecognized list-purpose strings when reading and reserializing list records and views.
* Added the `Actor.Link` record, profile link views, and `ProfileViewDetailed.Links`, including support for link self-labels.
* Notification preference models preserve service-defined values for open Lexicon `knownValues` when read and serialized again. Set the raw wire-value properties to retain new values; enumeration setters reject unknown sentinels without an original wire value.
* Added `BlueskyJsonSerializerOptions.Create(configure)` for read-only options finalized after resolver customization. Bluesky agent finalization also handles JSON options replaced or customized after constructing `BlueskyAgentOptions`, without mutating caller options.
* Added direction-specific `CreateReadOptions` and `CreateWriteOptions` helpers for tolerant deserialization and reference-preserving async-enumerable serialization.
* Posts containing additional `$` properties such as `"$via": "kazahana"` now decode automatically through SDK options, including nested embeds, feed views and repository records. Bluesky agent HTTP JSON options now use the supplied configuration and include the Bluesky source-generated contracts.
* Added fluent `PostBuilder.WithEmbed()` and `WithInteractionPreferences()` methods. The corresponding void methods are obsolete.
  `Append()` is now the preferred API for post text and rich-text facets; the equivalent `Add()` overloads are obsolete.
  `Add(StrongReference)` is obsolete in favor of `Quote()`, and `Label()` is obsolete in favor of `SetSelfLabels()`.
  The network-backed `ReplyTo(StrongReference, BlueskyAgent, CancellationToken)` overload is obsolete; retrieve references explicitly and use `ReplyTo(ReplyReferences)`.
  Added chainable `PostBuilder.ExtractFacetsAsync()`; the original `ExtractFacets()` method is obsolete.
* Chat account exports return a response-owned JSON Lines stream instead of buffering the export; callers must dispose the stream.
* Chat account export requests advertise the lexicon's `application/jsonl` response media type.
* Age-assurance configuration reads use the configured public AppView, and unknown regional rules retain their discriminator and fields.
* Age-assurance configuration responses exclude null regions and rules, and complete external-embed responses exclude null verified and unverified strong references.
* Corrected author-feed filter wire values, added the video filter, corrected the popular-feed-generator query parameter name, and corrected unread-count group-chat query parameters.
* Added list-feed and timeline `since` options, quote sorting, suggested-feed pagination, and list-purpose filtering through compatibility overloads.
* Added `GetEmbedExternalViewResponse()` and `EmbeddedExternalViewResponse` for complete external-embed data and associated references/records, including the `canonicalUri` query option.
* Added `BlueskyAgent.GetAgeAssuranceConfig()` and `GetAgeAssuranceStateForRegion()` with typed models for age-assurance regions, rules, and state.
* Added `BlueskyAgent.DeleteChatAccount()` and `ExportChatAccountData()` for chat account deletion and JSON Lines export.
* Added caller-supplied record keys to eligible single-record creation helpers for posts, replies, quotes, likes, reposts, follows, blocks, lists, list items, list blocks, and reference-list opt-outs. Documented fixed-key recovery and APIs that use singleton, derived, or multi-record keys.
* Added video and external-card `Quote` convenience overloads, with or without text and caller-supplied record keys. External cards can now be used in `EmbeddedRecordWithMedia`, where they are represented by `EmbeddedExternalMedia`, without changing the existing `EmbeddedExternal` inheritance or equality APIs.
* Added `BlueskyOAuthPermissionSets` for all nine published Bluesky app permission sets and the full chat client permission set.
* Added `BlueskyAgentBuilder.WithTimeProvider()` to configure the agent clock through its builder.
* Added `FeedViewPost.OpThreadPostIndex` and `FeedViewPost.OpThreadPostCount`, which expose canonical original-poster thread numbering in feed responses, following [Add OP thread numbering to feed lexicon](https://github.com/bluesky-social/atproto/pull/5540).
* Added the `Feed.Generator` record and its `GeneratorContentMode` type for reading and writing `app.bsky.feed.generator` repository records.
* Registered `ThreadGate` and `PostGate` as `BlueskyRecord` subtypes so polymorphic record deserialization retains their gate data.
* Added `BlueskyJsonSerializerOptions.Default`, a shared, read-only `JsonSerializerOptions` which caches the type metadata it resolves.
  `BlueskyJsonSerializerOptions.Options` still returns a new, mutable copy on every call; use it only when you need to change the options.
  `BlueskyJsonSerializerOptions.TypeInfoResolver` no longer builds a new set of options each time it is read.

#### idunno.Bluesky.BotSdk

* Added a hosted durable Jetstream v2 replay and action runtime with complete checkpoint persistence, transactional event progress, stable action identities, uncertainty reconciliation, credential encryption, durable rate-limit accounting, health endpoints, and Prometheus diagnostics.
  * Added built-in reply, like, repost, private bookmark, and existing-list author membership handlers, plus versioned application-defined action handlers.
  * InMemory storage for development and tests. It logs that its process-local state is not production durable.
  * Replay validates mandatory sequence and witnessed-time metadata before policy evaluation or durable event effects.
  * Pending deleted actions are finalized locally without authentication; uncertain deleted actions still authenticate for remote reconciliation.
  * DI-resolvable `BotReplayProgress` with an atomic, read-only handled-event snapshot containing sequence, service witnessed time, and local observation time, independently of logs, durable checkpoints, and liveness.

#### idunno.Bluesky.BotSdk.MySQL

* Added a MySQL 8.4+ storage provider with transactional ownership, replay state, action outbox, credentials, and rate accounting.

#### idunno.Bluesky.BotSdk.PostgreSQL

* Added a PostgreSQL storage provider with transactional ownership, replay state, action outbox, credentials, and rate accounting.

#### idunno.Bluesky.BotSdk.SQLite

* Added a persistent local SQLite storage provider with transactional ownership, replay state, action outbox, credentials, and rate accounting.

#### idunno.Bluesky.AspNet.Authentication

* Documented the minimum `app.bsky.actor.getProfile` RPC permission required by claims transformation, replacing the incorrect requirement for `transition:generic`.
* Added opt-in OAuth client metadata generation and publishing with `AddBlueskyOAuthClientMetadata()`, `UseBlueskyOAuthClientMetadata()` and `BlueskyOAuthClientMetadataOptions.GenerateJson()`, using the configured web client's URLs, scopes and permission sets.
* Generated OAuth client metadata describes a confidential client, publishing the public key in `jwks` with `private_key_jwt` and `ES256`, when `OAuthOptions.ClientSigningKey` is set.
* `OAuthOptions.ClientSigningKey` is loaded from `OAuthOptions.ClientSigningKeyPath` when set, expanding `~` and environment variables and resolving relative paths against the content root.
* Keys in `OAuthOptions.AdditionalClientSigningKeyPaths` are loaded into `AdditionalClientSigningKeys`, and the generated metadata publishes every configured signing key in `jwks`.
* The identity stores persist the client signing key ID of each OAuth session, so refresh and revocation use the key the session started with.
* Added `BlueskyClaimsTransformerOptions.TimeProvider`, defaulting to `TimeProvider.System`. It is used for credential expiry checks and, when no custom `Cache` is set, to expire cached profiles.

#### idunno.Bluesky.AspNet.Authentication.SQLite

* Added `SqliteCorrelationStateCache.CreateWithTimeProvider()` and `SqliteIdentityStore.CreateWithTimeProvider()`, which create stores that
  use the supplied `TimeProvider` for entry expiry, refresh locks and expired entry sweeps.

#### idunno.Bluesky.AspNet.Authentication.PostgreSQL

* Added PostgreSQL implementations of the identity store and correlation state cache, `PostgreSqlIdentityStore` and `PostgreSqlCorrelationStateCache`, with schema definitions in `schema.sql` and development container setup in `Start-PostgreSqlAuthenticationContainer.ps1`.

#### Samples

* Added `Samples.AspNetCalendar`, an OAuth-authenticated ASP.NET Core shared calendar with application-managed owner/editor/viewer grants, persistent role storage, per-author event editing, authenticated Space snapshots, event AT URIs and a complete setup walkthrough.
* Added `Samples.Bulletin`, which lists existing posts from the board's writers, creates a timestamped post on the user's Bulletin board and deletes it on request.
* Added `Samples.BotSdk`, a reply-only durable bot sample with developer-mode simulation, in-memory storage, and health and metrics endpoints.
* Added `Samples.LabelerAgent` commands to issue and negate labels for accounts or records with readable change/no-op outcomes, list labels supported by a remote labeler, and publicly query published labels by account or AT URI with automatic pagination, verified handles, friendly local dates and explicit negation and expiry status.
* Added optional `--expires-in` durations and `--expires-at` absolute dates to the sample's `label` command, with mutually exclusive options and future-expiry validation before issuance.
* Added `remove` as an alias for the sample's `negate` command.
* Resolved account and record handles before sample negation requests, avoiding `InvalidTarget` while retaining record version scope and DID-based withdrawals.
* Added `--replay-live-buffer-capacity` to `Samples.JetstreamReplay` to configure the decoded-event buffer during live replay, defaulting to 1,024 events and rejecting non-positive values.
* Added `Samples.BlazorAuthentication`, an Interactive Server Blazor Web App with Bluesky OAuth authentication, timeline, claims and conditional profile editing, using the ASP.NET authentication handler and UI. Circuit operations validate the session and refresh server-side credentials. Activity-based, antiforgery-protected HTTP heartbeats renew cookies and synchronize circuit expiry without reloading the page; idle sessions still expire.
* Added a success indication after saving a profile in `Samples.AspNetAuthentication`.
* Added `Samples.AspNetProgressiveAuthentication`, demonstrating read-only login, just-in-time profile-write consent and safe completion of encrypted, expiring, account/session-bound pending edits, with focused tests.
* Added a packaged WinUI 3 OAuth sample (`Samples.WinUIOAuth`) with native protocol activation, in-memory login state and credentials, read-only profile display, profile refresh and token revocation on logout. The app is in the main solution and evaluates as an empty library on non-Windows hosts; callback routing tests run cross-platform.
* Added `Samples.ReactBff`, a React and ASP.NET backend-for-frontend sample demonstrating OAuth, isolated server-side credentials, timeline retrieval, creating and deleting a post, and CSRF-protected logout.
* Added `Samples.AspNetTunnelAuthentication`, an HTTPS reverse-tunnel sample that requires Bluesky authentication and displays the authenticated DID using only the `atproto` scope. It is a confidential client, includes `New-ClientSigningKey.ps1` to create its signing key, and provides controls to refresh credentials and log out.
  The sample uses npm-restored Bootstrap styling for its session, authentication, privacy and terms pages.
  Its key-generation script restricts private-key files to the current user before writing key material, including when replacing an existing key.
  A Bash/OpenSSL equivalent also generates key pairs and rotation configuration.
  The PowerShell generator preserves existing keys in directories containing literal brackets unless replacement is explicitly requested.
* Added `Samples.AspNetClientMetadata`, which previews generated OAuth client metadata for example.org with the `atproto` scope and Bluesky `ViewAll` permission set.
* Added `Samples.ProgressiveOAuth`, which reads the timeline, demonstrates a missing-scope post failure, adds create/delete Permission Sets for the same account, then retries and deletes the same post.
* Added `Samples.OAuthPermissionSets`, which uses permission sets to create a post, refresh credentials, and delete the same post.
* Added `Samples.Firehose`, which reads the relay firehose and prints each kind of event, using `DidHandleCache` to show verified handles.
* Added `Samples.ModerationLabels`, which prints the labels a labeler applies and negates, defaulting to the Bluesky moderation service and
  selectable with `--labeler`. `--list` enumerates every labeler which has published a labeler service record, annotated with its handle,
  display name and declared label values, with an optional case-insensitive wildcard pattern to filter handles. `--live` narrows that list
  to the labelers which answer a query. `--labels` prints the selected labeler's declared label values, one per line.
* Added `Samples.RepoCar`, which downloads and verifies a repository CAR, then prints its records and selected post and graph fields.
* Added `Samples.JetstreamReplay`, which replays a selected handle's records and account events from the archive
  before tailing live, with an optional `_JetstreamApiKey` environment variable and checkpoint file.

### 🟢 Changed

#### idunno.AtProto

* DAG-CBOR readers now consistently limit nesting to 64 levels across supported runtimes and report the SDK depth-limit error before the platform reader rejects the value.
* XRPC responses are now deserialized directly from their UTF-8 bytes, held in a pooled buffer, rather than first being decoded into a string.
  A response that is not valid UTF-8 now fails to deserialize, rather than having its invalid bytes replaced, and a leading UTF-8 byte order mark is ignored.
  Raw string responses also reject invalid UTF-8 and report an `InvalidResponse` error.
* XRPC request bodies are now serialized directly to UTF-8 bytes. The `Content-Type` header is unchanged, `application/json; charset=utf-8`.
* Firehose and Jetstream web socket messages are now received into pooled buffers. A message that arrives in a single fragment is copied once, rather than
  being assembled in a `MemoryStream`, and compressed Jetstream messages are decoded without an intermediate copy.
* Reduced allocations when merging request headers, recording XRPC metrics, and copying Jetstream extension data.
* Firehose commit and sync events now take their CAR block and record data from the event's `Blocks` rather than copying each block, reducing
  allocations when decoding a commit by about 16%.
* Jetstream archive blocks are decoded without copying the decompressed block or its columns, and Jetstream metrics no longer format the server
  address for every message or archive event.
* Jetstream archive identity, account and sync events are deserialized directly from their converted JSON, rather than through a `JsonElement`,
  and `DagCbor.ToJsonElement()` no longer copies the element it returns.
* Preparing a moderation label for signature verification now removes the signature from the encoded label, rather than re-encoding
  every other field, more than halving its cost and cutting its allocations by more than 80%.

#### idunno.AtProto.OAuthCallback

* The default OAuth failure page now displays the same logo in the same position as the success page.
* OAuth callback failure pages now display HTML-encoded `error` and `error_description` values when present.

#### idunno.AtProto.Types

* `Cid` now caches its string form and hash code, so repeated calls to `ToString()`, `Value` and `GetHashCode()`, such as when a `Cid` is a dictionary key, no longer allocate.
  `Cid.FromDagCbor()` no longer copies the hash it has just calculated, and `ToBytes()` and the byte constructors no longer copy through intermediate lists.
* `AtUri` now caches its string form, so repeated calls to `ToString()` no longer allocate.
* `Did`, `Handle`, `Nsid`, `RecordKey`, `AtUri` and `TimestampIdentifier` now validate with single pass parsers rather than regular expressions, making
  parsing between four and ten times faster and allocating far less. `Nsid` equality no longer allocates, and `Nsid.Name` and `Nsid.Authority`
  no longer split the NSID. Generating a `TimestampIdentifier` no longer validates the value it has just built.

#### idunno.Bluesky

* `PostView.SelfLabels` and `ProfileViewBasic.SelfLabels` (for both actors and chat members) no longer allocate when there are no labels, and allocate less when there are.
* Posts and `PostBuilder` now accept empty text without requiring an embed, matching the lexicon's required-string semantics. Null text without an embed remains invalid.
* Embedded-only posts now expose and serialize empty `text` instead of omitting the required field. A builder still distinguishes unset text from explicitly empty text.

#### Samples

* Updated `Samples.JetstreamReplay` to recover from archive generation mismatches using the latest saved checkpoint, with up to five retries and a cancellable 30-second wait before each retry. Documented runtime recovery and possible repeated events.
* Updated `Samples.JetstreamReplay` to log and skip invalid archive records and undecodable blocks through `onArchiveError`, documenting the potential data loss as checkpoints advance.
* Returning to an idle Blazor sample tab checks the session immediately. Account-bound, per-tab profile drafts survive session expiry and sign-in, retaining their original CID for conditional saves.
* The Blazor sample navigation displays an account dropdown triggered by the authenticated user's avatar and handle, with manage-profile and sign-out options on component and authentication UI pages.
* The Blazor timeline renders images attached to quoted posts, inline animated GIFs with alt text and hover descriptions, and video controls with a Bluesky playback fallback. Static images open in closable full-size dialogs with alt-text captions. Signed-out navigation places the sign-in link on the right.
* Blazor sample credential writes atomically check the original session against logout and login replacement. Cookie renewal uses the handler's reference-cookie sliding renewal without re-adding identities, and authorization-failure sign-in links retain the current local route.
* Blazor sample heartbeat recovery retains the current page, discarded drafts are removed from the editor even when profile reload fails, and image-viewer buttons have an accessible action name.
* Updated `Samples.AspNetAuthentication` to request `BlueskyOAuthPermissionSets.FullApp` at login, keeping its standard authentication UI and direct profile-save flow. Added an ASP.NET progressive authorization guide covering permission planning, same-session consent and safe completion of pending operations.
* `Samples.Jetstream` now uses `DidHandleCache` rather than its own cache, so handles are bidirectionally verified, a handle which
  cannot be verified is shown as `handle.invalid`, and cached handles are invalidated when the jetstream receives an identity event.
* Updated `Samples.OAuth`, `Samples.OAuthNonceRollover`, `Samples.ConsoleShellOAuth` and `Samples.AgentEvents` to use
  `CallbackServer.CreateAsync()` for race-free callback server startup.

### ⚠️ Breaking Changes

#### idunno.Bluesky

* The `PostBuilder + StrongReference` operator now follows `Quote()` behavior: it throws `InvalidOperationException` when a quote already exists instead of replacing it, and `ArgumentException` when the reference does not identify a Bluesky post. The obsolete static `PostBuilder.Add(PostBuilder, StrongReference)` overload retains its previous quote-replacement behavior for compatibility.
* `Quote` text-only and image helpers now extract facets by default, matching text-bearing `Post` and `ReplyTo` helpers. URLs and mentions can gain facets, and mentions can trigger handle-resolution network requests. Pass `extractFacets: false` to preserve the previous quote behavior. All quote and card-only post helpers expose explicit facet control while retaining existing method signatures and positional cancellation-token calls. `PostBuilder` publishing remains prepared-facets-only.

#### idunno.AtProto

* `Cid.Hash` now returns an `IReadOnlyList<byte>` rather than a `byte[]`, so callers can no longer cast it to `byte[]` and change the hash.
  Use `Hash.ToArray()` if a mutable `byte[]` is required.
* `IdentityResolution.ResolveVerifiedHandleAsync()` and `IdentityResolution.VerifyHandleAsync()`, and the `Resolution` methods they replace, now only consider
  the first valid handle in a DID document's `alsoKnownAs` entries, as the [AT Protocol DID specification](https://atproto.com/specs/did) requires.
  Previously every declared handle was tried, so a DID document could claim any handle it listed, and each listed handle cost a resolution.
* `AtProtoJetstream` and `AtProtoJetstreamBuilder` now default to Jetstream v2 and `wss://jetstream.us-west.bsky.network`.
  To keep using v1 set `ProtocolVersion` to `JetstreamProtocolVersion.V1`.
* Agent JSON options are now copied and finalized as a read-only snapshot during construction. Configure serializer settings, converters, and resolvers on `AtProtoAgentOptions.HttpJsonOptions` or `BlueskyAgentOptions.HttpJsonOptions` before constructing the agent; changes to `agent.JsonOptions.JsonSerializerOptions` after construction now throw instead of changing subsequent requests.
* `AtProtoJetstream.ConnectAsync()` now throws `JetstreamConnectionException`, rather than `WebSocketException`, when a server refuses the connection with an HTTP error, for both protocol versions.
* `AtProtoJetstream.CollectionFilter`, the `collections` constructor parameters and `AtProtoJetstreamBuilder.FilterTo()` now take
  `CollectionSelector` rather than `Nsid`, so a collection filter can name a wildcard namespace such as `app.bsky.feed.*` as well as an exact
  collection. `CollectionSelector` converts implicitly from both `string` and `Nsid`, so only code which builds a typed `Nsid[]` needs changing.
* The preferred Jetstream event and payload class names now start with `Jetstream` rather than `AtJetstream`
  (including the former `AtJetStreamIdentity`). Old type names remain for compatibility; update event type
  patterns and newly written code to use `JetstreamEvent`, `JetstreamCommitEvent` and the corresponding new names.
* `WebSocketOptions.Proxy` is obsolete. `AtProtoJetstream`, `AtProtoJetstreamBuilder.WithWebSocketOptions()` and `AtProtoFirehose` now throw
  `ArgumentException` when it is set. Both connect their web sockets through an `HttpClient`, and .NET does not allow a web socket which does
  that to have its own proxy, so setting it already made every connection attempt fail with an `ArgumentException`.
  Set `HttpClientOptions.ProxyUri` instead, or configure the proxy on the handler of an `HttpClient` or `IHttpClientFactory` you supply.
* `Resolution` is obsolete. Use `IdentityResolution` and its `Async` methods instead; `Resolution` forwards to them. Resolution log messages now use the
  `idunno.AtProto.IdentityResolution` category rather than `idunno.AtProto.Resolution`.
* `Label.Signature`, and the `signature` parameter of the `Label` constructor, are now `Bytes?` rather than `IEnumerable<byte>`.
  Over JSON the AT Protocol data model encodes bytes as a `$bytes` object, which `IEnumerable<byte>` cannot read, so every signed
  label failed to deserialize. Use `Signature.Value` for the bytes as a collection, or `Signature.ToBytes()` for a `byte[]`, and pass
  `null` rather than an empty collection for an unsigned label.

#### idunno.Bluesky

* `ThreadGate` and `PostGate` now derive from `BlueskyRecord` instead of directly from `AtProtoRecord`. Their `Type` properties have been removed because the record discriminator is written by `System.Text.Json` polymorphism.
* `ThreadGate` and `PostGate` are no longer `sealed`. `System.Text.Json` does not support polymorphism metadata on sealed types, and that metadata is what writes the lexicon `$type` when a gate is serialized as its own concrete type.
* `BlueskyServer.GetUploadStatus()` now takes a `ServiceCredential`, because the video service rejects unauthenticated upload status requests.
* `BlueskyServer.SearchStarterPacks()`, `SearchStarterPacksV2()`, `GetPostThreadV2()`, `GetLabelerServices()`, `GetSuggestions()` and `SearchPostsV2()`
  now take an optional `AccessCredentials?`, rather than a required one.
* `BlueskyServer.BlueskyJsonSerializerOptions` now returns the shared, read-only `BlueskyJsonSerializerOptions.Default`.
  Changing it, for example by adding a converter or a type info resolver, now throws `InvalidOperationException`.
  Use `BlueskyJsonSerializerOptions.Options` to get a copy you can change.

### ✅ Fixed

#### Build and test

* Replaced timing-sensitive streaming, authentication, callback, and concurrency test delays with controlled clocks and explicit synchronization. Database deadline and request-order assertions no longer depend on later wall-clock samples. New clock and synchronization seams are internal; public APIs are unchanged.
* Made default post, draft-post, and notification-seen timestamp tests deterministic, and replaced remaining OAuth and Jetstream state/log polling with explicit completion signals.
* Made OAuth access-token lifetime validation tests and the Jetstream HTTP-date retry test independent of wall-clock time, including checking the retry deadline with a controlled clock.
* CI now runs the AT Proto and Bluesky allocation-budget tests in dedicated processes with background GC disabled,
  without changing their thresholds. GC traces, measurements and raw test results are retained even when tests fail.

#### idunno.AtProto

* Labels and self-labels now accept empty values while retaining their UTF-8 length limits and rejecting null.
* OAuth login-response cleanup clears residual login context on completion, including cancellation and failure, without discarding a newer login prepared or restored on the same client.
* `DescribeServer()` now accepts an empty required `availableUserDomains` array.
* Tolerant JSON normalization now handles unknown metadata on polymorphic dictionary envelopes and preserves caller-defined composite resolvers when finalizing options.
* Tolerant JSON normalization now preserves polymorphic collection `$values` envelopes selected through interface contracts and does not capture ignored properties as extension data.
* Tolerant JSON normalization now consumes malformed dictionary envelope metadata safely and preserves preinitialized extension-data entries when inserting temporary aliases.

* Fixed Jetstream receive-side close replies racing a completed close or socket disposal. Asynchronous disposal now waits for the receive loop and message parsers to finish.
* Jetstream asynchronous cleanup attempts every stage even after a handler failure, waits for outstanding receive loops from replaced connections, prevents delayed post-connect receive tasks from starting during disposal, and associates deferred state notifications with their source socket without holding locks during callbacks.
* Concurrent Jetstream asynchronous disposal calls share one cleanup operation, and parser drains are serialized to prevent competing drains from deadlocking.
* Replay reconnect diagnostics retain queued server errors instead of masking them with a following remote close or transport disconnect.
* Jetstream queues collected connection transitions before allowing a competing close, preserving same-socket notification order without invoking callbacks under the connection semaphore.
* Replay now drains pending message parsers before completing a faulted live handoff, and logs distinct overflow, close, transport, server-error and expired-cursor recovery reasons without changing the bounded buffer or checkpoint semantics.
* Accepted access-token scope claims beginning with the case-sensitive `ref:` prefix for server-resolved scopes and permission sets.
* OAuth callbacks, refreshes and credential revocation now preserve the original client identifier and scope overrides, including restored logins and stored identities.
* Missing-scope warnings no longer compare permission-set references literally against expanded grants, or opaque `ref:` grants against requested scopes.
* `AddAtProtoAgentOptions(AtProtoAgentOptions)` now preserves the configured `TimeProvider`.
* Fixed `QueryLabels()` failing against every labeler which returns a signed label. `Label.Signature` was typed as `IEnumerable<byte>`,
  but a signature is encoded as a `$bytes` object over JSON, so deserializing the response threw and the call returned a null result
  with an `OK` status code. See the breaking change above for the new type.
* `did:web` resolution no longer accepts a DID whose host ends with a percent encoded new line, such as `did:web:example.com%0A`.

#### idunno.AtProto.Types

* `Bytes` now accepts a base64 string whose `=` padding has been omitted, which the AT Protocol data model allows.
  Jetstream, and other Go based implementations, encode `$bytes` without the padding, which previously caused deserialization to
  throw a `JsonException`, most visibly when reading the `blocks` of a version 2 jetstream sync event.
  Encoding is unchanged, and still emits the padding.
  Only a wholly unpadded string has its padding inferred, so a partially padded one, such as `TQ=`, is still rejected.
* `Did`, `Handle`, `RecordKey` and `AtUri` no longer accept a value with a trailing new line, such as `"did:plc:abc\n"`. Their regular
  expressions ended in `$`, which in .NET also matches before a final new line.
* The `Handle` constructor now validates a handle before lower casing it, so it no longer accepts a handle containing a non-ASCII character
  which lower cases to an ASCII letter, such as the Kelvin sign, U+212A. `Handle.TryParse()` already rejected these.

#### idunno.Bluesky

* Corrected `ChatPreference` obsolete guidance to reference the existing chat notification APIs and types, clarifying that they use separate endpoints rather than being drop-in replacements. The legacy type remains available for compatibility.
* Fixed the missing query separator before `cid` in `GetLikes()`.
* Fixed view polymorphism metadata by making `LabelerView` derive from `View` and removing a duplicate chat join-link registration.
* Added chat join-link embedded views through `MessageView.EmbeddedView`, retaining the existing record-only `Embed` property and constructor.
* Unknown rich-text facet features and chat message views now retain their `$type` and all extra fields when round-tripped.
* Post deserialization now requires `text`, and timestamped record deserialization requires `createdAt`. Empty text remains valid.
* Draft post text, draft caption content and generator display names now accept empty strings without weakening their explicit limits or formats.
* Actor searches now accept empty or omitted query strings, preserving the distinction between `q=` and an absent `q`.
* Chat methods and models now accept empty unconstrained identifiers, revisions, join-link codes and open-string values, while retaining null, group-name and reaction constraints.
* Chat member, facet, facet-feature, reaction, label, join-link preview and related-profile collections now reject null entries instead of exposing them through non-nullable contracts.
* Corrected generator `descriptionFacets` and profile-associated `feedgens` JSON property names.
* Registered chat actor declarations for deserialization through `BlueskyRecord`.
* Notification filterable preferences now enforce required `include`, `list` and `push` fields.
* Blocked posts now expose the required author and enforce the required `blocked: true` flag.
* Corrected post, quote and reply helper documentation to identify null-tag failures as `ArgumentNullException`.
* Fixed whitespace-only post text being rejected during deserialization and creation through `Post`, `PostBuilder` and `BlueskyAgent.Post()`. Nonempty whitespace is preserved, and text length limits are unchanged.
* Fixed empty and whitespace-only rich-text facet tags being rejected by `TagFacetFeature` during deserialization. Tag values are preserved unchanged; null and length validation and `HashTag` authoring validation remain unchanged.
* Fixed schema-valid empty post-level tags and rich-text facets with empty feature arrays being rejected during record deserialization. Null values and required-field validation remain enforced.
* `PostBuilder` and the `BlueskyAgent` post, quote and reply authoring methods now accept empty post-level tags, matching the post lexicon. Null tags and tag length limits remain enforced.
* `AddBlueskyAgentOptions(BlueskyAgentOptions)` now preserves the configured `TimeProvider`.
* Textless video and external-card `Quote()` helpers omit language metadata, matching textless image quotes. Text-bearing quotes retain their language metadata.
* Fixed `ThreadGate` and `PostGate` writes to include their lexicon `"$type"` discriminator when serialized as their concrete record types.
* `BlueskyAgent.SearchStarterPacks()`, `SearchStarterPacksV2()`, `GetPostThreadV2()`, `GetLabelerServices(IEnumerable<Did>)`, `GetSuggestions()` and
  `SearchPostsV2()` no longer throw `AuthenticationRequiredException` when the agent is unauthenticated, as their lexicons describe public endpoints.
* Unauthenticated `SearchPostsV2()` now uses `api.bsky.app` even if the agent's service still points to a former PDS after logout.
* `BlueskyAgent.GetThreadGate()`, `GetThreadGateRecord()`, `GetPostGate()` and `GetPostGateRecord()` now read the gate from
  the post author's repository, on the author's PDS, rather than the authenticated user's repository, and no longer require authentication.
* `BlueskyAgent.GetUploadStatus()` now sends a service authentication token to the video service, which previously rejected the request,
  and throws `AuthenticationRequiredException` when the agent is unauthenticated.
* `LabelerPolicies.LabelValues` and `LabelValueDefinitions` now drop any `null` entries a labeler returns.
  Neither `JsonRequired` nor `RespectNullableAnnotations` applies to a collection's element type, so a null entry inside an otherwise well formed
  collection was handed to callers of `GetLabelerServices()` and `GetLabelerDeclaration()` despite the non-nullable element types.
* Bounds `DeleteFromList` pagination and returns an explicit upstream pagination error if the list API cycles cursors or exceeds the page limit.

#### idunno.Bluesky.AspNet.Authentication

* Temporary agents used for credential revocation and refresh now use the authentication handler's configured `TimeProvider`,
  keeping token expiry decisions consistent without changing the shared agent options.
* Temporary agents used for profile claims transformation now use the transformer's configured `TimeProvider` for token expiry,
  keeping cache-miss lookups consistent with the transformer's credential precheck without changing the shared agent options.
* Temporary OAuth agents used during sign-in now use the authentication handler's configured `TimeProvider` without changing the shared agent options.
* `DistributedCacheCorrelationStateCache` entries now expire relative to when they are stored, so expiry is measured by the backing cache's
  clock rather than the local wall clock.
* Authentication ticket and correlation-cookie expiry, refresh waits, and the default ephemeral identity and correlation caches now use the
  authentication handler's configured `TimeProvider`.

### Documentation

* Added BotSDK documentation for the replay and action runtime, including its durable checkpointing, transactional event handling, and health and metrics endpoints.
* Added warnings that data returned from Bluesky and AT Protocol APIs, Jetstream, the firehose, and other remote sources is untrusted and must be
  encoded or validated before display, and that sample code does not sanitize or validate the data it uses.
* Added a warning to the logging documentation that log messages can contain remote or request-controlled values which may pollute plain text logs,
  and a recommendation to use a production-quality structured logger.

## 7.0.1 - 2026-09-26

### ✅ Fixed

#### idunno.AtProto

* Fixed a race condition which could leave a subscriber holding a spent refresh token as the last credentials persisted, and which could leave a subscriber holding credentials for a session which had already ended.
  * Prevented stale DPoP nonce updates from replacing newer credentials or invalidating a refresh in progress; nonce changes are carried into credentials issued by that refresh.
  * Ended OAuth sessions whose refresh token is known to have been spent without replacement instead of retrying indefinitely. Sessions issued from a handle and password keep retrying, as they did before, so that a refresh which failed part way through is retried rather than ending the session.
  * Serialized credential update notifications so a handler which is still running when a refresh completes cannot persist superseded credentials.
  * Made the notification for credentials a refresh has already committed uncancellable, so cancelling the caller cannot leave a superseded set of credentials as the last ones persisted.
  * Deferred credential update notifications raised from inside a handler until that handler has finished, so a handler which refreshes before it persists is given the refreshed credentials last.
  * Notified credentials committed by a refresh a handler triggered even when that handler then fails, so a failure cannot leave a spent refresh token as the last credentials a handler was given.
  * Raised `Unauthenticated` before `TokenRefreshFailed` when a refresh ends a session, so a `TokenRefreshFailed` handler which throws can no longer suppress the notification that the session has ended, and one which reauthenticates can no longer make it arrive after the new session's `Authenticated`.
  * Notified credentials committed by a refresh a handler started but did not await. Work started inside a handler carries the notification it was started from, so a refresh which outlived that handler previously handed its credentials to a notification which had already finished and nothing raised them.
  * Ordered `Unauthenticated` behind any credential update notification which is still running, so a handler suspended when the session ends can no longer finish afterwards and leave credentials for the ended session in durable storage with nothing following to discard them.
  * Dropped a deferred credential update notification whose credentials the agent has already replaced, so a notification which reaches the queue after the credentials which superseded it can no longer displace, and discard, the notification for the current ones.
  * Deferred `Unauthenticated` raised from inside a credential update handler until that handler has finished, so a handler which ends the session can no longer persist the ended session's credentials after the event has been raised.
  * Ordered `Authenticated` behind any credential update notification which is still running, so a handler suspended when a new session starts can no longer finish afterwards and write the previous session's credentials over the new ones.
  * Raised `Unauthenticated` for a session replaced by a login, so a subscriber is told the previous session is finished with rather than being left holding credentials for it.
  * Raised `Unauthenticated` when a failed login or a failed logout discards the agent credentials. The credentials were cleared silently, leaving a subscriber holding a session the server had rejected in durable storage and restoring it on the next start.
  * Raised `Authenticated` when refreshing a stored credential starts a session on an agent which did not have one, so restoring a session reports itself in the same way logging in does.
  * Discarded credentials a refresh produced for a different actor to the one the agent is authenticated as, rather than publishing them. Refreshing a stored credential for another account re-pointed the agent, and everything built on it, at that account with no indication the session had changed.
  * Declined a refresh of a credential belonging to a different actor before the token endpoint is called, so the supplied credential is left unspent. Rejecting the result afterwards exchanged the caller's refresh token and then discarded its replacement, destroying the stored session it was asked to refresh.
  * Forgot the refresh tokens a session exchanged when that session ends or is replaced by a login. A session which ended because its refresh token had been spent kept those records, so a later session whose refresh token matched one of them had its first refresh treated as already spent and was cleared immediately.
  * Notified credentials a refresh has committed even when an `Authenticated` subscriber throws, so a failure to handle a session starting can no longer leave durable storage holding the spent refresh token those credentials replaced.
  * Applied the DPoP nonce freshness check to any credential implementing `IDPoPBoundCredential`, rather than only to `DPoPAccessCredentials`. A credential type of your own passed to `Login` previously took an unguarded path which published the snapshot the request started with, restoring a spent refresh token and discarding the credentials a refresh had just been issued.
  * Reported credential changes in the order they were committed in, rather than in the order the notifications happened to reach the queue. A session which ended because its refresh token had been spent could be reported as ending after a login which followed it, so a subscriber which discards its stored credentials when a session ends discarded the session which was actually live.
  * Raised `Authenticated` for a session a login started even when the subscriber for the session it replaced throws. The new credentials are live by then, so a subscriber which was never told the session started went on holding the ones for the session it replaced.
  * Stopped `Logout` deadlocking with a credential update handler which calls back into the agent. The session ending was raised while the refresh semaphore was held, so a handler waiting for that semaphore and a logout waiting for that handler's notification turn waited on each other for ever.
  * Checked that a refresh of credentials issued from a handle and password returns a session for the account being refreshed, throwing `SecurityTokenValidationException` when it does not, matching the check already made on an OAuth refresh. Restoring a stored credential on an agent which holds no credentials has no current account to compare against, so nothing downstream caught a session issued for the wrong one.
  * Rechecked that a refresh is still for the account the agent is authenticated as once the refresh semaphore has been granted. A login or another refresh could re-point the agent while the call queued, so the exchange went ahead on a stale check, spending the caller's refresh token and destroying the stored session it was asked to refresh.
  * Reserved a place in the notification queue for every change, including one committed by work a handler started but did not await. Such work could see the handler's notification running when it committed and find it finished by the time it raised, so its events were queued behind a change which was committed after it and a session which had already ended was reported as ending after the one which replaced it.
  * Stopped a cancelled notification the queue had already stepped over being recorded again, which left an entry for a turn nothing would ever visit. A long lived agent whose notifications are repeatedly cancelled grew that list without bound.
  * Notified credentials committed by a refresh started from inside an `Authenticated` or `Unauthenticated` subscriber. The notification was deferred into the session event and then discarded, so a subscriber was never told about a live token pair and went on storing a refresh token the server would not honour.
  * Skipped `Authenticated` for a session a subscriber for the session it replaced has itself logged out of or replaced, so a session start describing credentials the agent no longer holds is no longer announced last.
  * Gave up the notification turn before raising `TokenRefreshFailed`, so a subscriber which reauthenticates on that thread no longer waits for a turn only the thread it is blocking can give up.
  * Carried a DPoP nonce rotated during a refresh into the credentials that refresh issued for any credential implementing `IDPoPBoundCredential`, rather than only for `DPoPAccessCredentials`.
  * Stopped a login called from inside a deferred `Unauthenticated` handler deadlocking. The scope the handler was running under could close before the handler ran, so the login it started waited for a notification turn instead of deferring, and deadlocked against the notification still holding the queue it was waiting for.
  * Stopped a reentrant login or logout leapfrogging a change already committed and waiting for its own place in the notification queue. Draining what a handler deferred previously raised it as soon as the handler which caused it returned, rather than behind the change it was reentrant from, so a subscriber could be told about a session which had already been replaced after the one which replaced it.
  * Held the refresh semaphore whilst clearing credentials for a failed login. Taking the notification turn and clearing the credentials were previously two separate steps, so a login or refresh which committed in the gap between them could have its own credentials read and cleared instead, and reported as ending before the session it actually started was reported as beginning.
  * Stopped a notification leapfrogging a turn which had reserved its place in the queue but not yet reached it. The earliest genuinely waiting turn was previously found by scanning only registered waiters, which a caller has no entry in between taking its turn and actually waiting for it, so a reentrant drain running in that window could not see it was there.
  * Stopped a reentrant call which raises both `Authenticated`/`Unauthenticated` and `CredentialsUpdated` from the same commit having that ordering reversed once both ended up deferred. The drain always took a deferred credential notification ahead of a deferred session event regardless of which was actually deferred first, reversing the ordering `RaiseSessionStartAndCredentialsUpdatedAsync` relies on for a refresh which starts a session.
  * Drained deferred session events in ascending turn order rather than the order they happened to be appended in. Two reentrant commits can take turns in ascending order but append their deferred session events in the reverse of that order once both have released the refresh semaphore, so a later commit's session-start or session-end could be raised ahead of an earlier commit's.
  * Ordered a deferred credential notification against a deferred session event by turn number first, rather than by which was deferred sooner. A credential notification for a later turn could be deferred before an earlier turn's session event, giving it a lower sequence number despite committing second, letting a stale `Unauthenticated` raised for that later turn overwrite credentials an earlier turn had already restored.
  D* Stopped the deferred-notification drain spinning forever on an uncommitted leftover, such as a DPoP nonce rotation, that nothing else was left to raise. The loop's "keep going" check did not require the same commit that its "take the next one" step already did, so the two disagreed about whether the leftover was safe, and the loop asked forever while still holding the notification turn.

## 7.0.0 - 2026-09-24

🎉 **New** ASP.NET Authentication support for Bluesky, including a default Razor Pages UI and MySQL, Redis and SQLite implementations of the identity store and correlation state cache.

⚠️ **Important** If saving authentication state migrate to `CredentialsUpdatedAsync` from `OnCredentialsUpdated`.
  See [Persisting updated credentials](https://bluesky.idunno.dev/docs/savingAndRestoringAuthentication.html#credentialsUpdatedAsync).

### ➕ Added

#### idunno.AtProto.Types

* Added `Cid.TryParse(string, out Cid?)` which attempts to parse a string into a `Cid` instance, returning a boolean indicating success or failure.

#### idunno.AtProto

* Added `DeleteResult`, the result type returned by the record deletion APIs, which carries the optional commit a record was deleted in.
* Added `OAuthOptions.AllowInsecureProtocols` and `OAuthOptions.AllowLoopback`, which allow an OAuth flow to reach an authorization server or personal data
  server over HTTP, or on a loopback address, without the OAuth return uri having to use one itself. Both default to `false`, and apply to the validation of a
  discovered endpoint as well as to the transport, so a single setting now covers local development against a server on the local machine.
* Added `JetstreamOptions.CloseTimeout` and `AtProtoJetstreamBuilder.SetCloseTimeout()`, which bound how long a jetstream waits for a server to answer a close handshake before aborting the connection. The default is 30 seconds.
* Added `Resolution.VerifyHandle()` and `Resolution.ResolveVerifiedHandle()`, which check that a handle and a DID resolve to each other.
* Added an optional `maximumWellKnownResponseSize` parameter to the `Resolution.ResolveDidDocument()` and `Resolution.ResolvePds()` overloads which resolve a handle.
* Added `StringExtensions.GetUtf8Length()`, which returns the length of a string when encoded as UTF-8 bytes. AT Protocol lexicons count their
  `maxLength` constraints in UTF-8 bytes rather than in UTF-16 characters, so use this rather than `string.Length` when validating a value against a
  `maxLength` limit. It sits alongside the existing `GetGraphemeLength()`, which covers the matching `maxGraphemes` constraint.
* Added `AtProtoAgentOptions.MaximumWellKnownResponseSize`, an optional `maximumWellKnownResponseSize` parameter on the `AtProtoServer.ResolveHandle()`
  and `Resolution.ResolveHandle()` overloads, and the `AtProtoServer.DefaultMaximumWellKnownResponseSize` constant, which configure the number of bytes
  read from a `/.well-known/atproto-did` response when resolving a handle. The default is 4KB.
* Added `AtProtoAgentOptions.MaximumResponseSize`, an optional `maximumResponseSize` parameter on every `AtProtoServer` and `BlueskyServer` endpoint
  method, and the `AtProtoHttpClient.DefaultMaximumResponseSize` constant, which cap the number of bytes read from an XRPC response body. A response
  larger than the maximum fails with an `AtErrorDetail` whose `Error` is `ResponseTooLarge`. The default is 32MB. An agent applies its configured value
  to every request it makes.
* Added `DirectoryAgentOptions.MaximumResponseSize` and an optional `maximumResponseSize` parameter on the `DirectoryServer.ResolveDidDocument()`,
  `Resolution.ResolveDidDocument()` and `Resolution.ResolvePds()` overloads, which cap the number of bytes read from a DID document response.
  An `AtProtoAgent` applies its `MaximumResponseSize` to the DID documents it resolves. A `did:web` DID names the host its document is resolved
  from, so that response is untrusted.
* Added `IServiceCollection.AddAtProtoHttpClient()`, which registers the named `HttpClient` an agent constructed with an `IHttpClientFactory` resolves,
  configured with the same SSRF protections, proxy and certificate revocation settings an agent applies when it builds its own `HttpClient`. Supplying
  an `IHttpClientFactory` to an agent without this registration produces a client with none of those protections.
* Added an `AtProtoJetstream` constructor which takes an `IHttpClientFactory`, so a jetstream can share an application's connection pool rather than
  building a service provider and a `SocketsHttpHandler` of its own.
* Added `AtProtoJetstreamBuilder.WithHttpClientFactory()` and `AtProtoJetstreamBuilder.ConfigureHttpClientOptions()`, so a jetstream built through the
  builder can use an application's `IHttpClientFactory`, or configure the `HttpClient` it builds for itself.
* Added `AtProtoJetstreamBuilder.WithWebSocketOptions()` and `AtProtoJetstreamBuilder.SetMaximumTotalMessageSize()`. The `WebSocketOptions` the jetstream
  constructor accepts, which carry the WebSocket proxy and keep-alive interval, and the maximum total message size, could not be expressed through the
  builder at all, so a jetstream created by the builder always used the defaults for both.
* Added `WebSocketOptions.KeepAliveTimeout`, which bounds how long a WebSocket waits for a keep-alive ping to be answered before the connection is
  considered dead. A jetstream now defaults both `KeepAliveInterval` and `KeepAliveTimeout` to 30 seconds, so a peer which stops responding without
  closing its socket is noticed rather than leaving the jetstream reading forever. `KeepAliveTimeout` is ignored on .NET 8, whose `ClientWebSocketOptions`
  has no keep-alive timeout.
* Added `JetstreamOptions.MaximumConcurrentMessageParsers` and `AtProtoJetstreamBuilder.SetMaximumConcurrentMessageParsers()`, which bound how many
  messages a jetstream parses at once. Reading pauses when the limit is reached, so a slow event handler applies back pressure to the server rather
  than growing an unbounded number of in-flight parses. The default is 64.
* Added `WebSocketMessageAbandonedException`, thrown when a WebSocket message is abandoned because it exceeded the maximum message size or arrived as
  too many consecutive empty fragments.
* Added `Agent.HasCredentials` which returns a flag indicating whether the agent has access credentials, regardless of whether the credentials are expired.
* Added `AtProtoAgent.CredentialsUpdatedAsync`, an awaitable counterpart to the `CredentialsUpdated` event, of type
  `Func<CredentialsUpdatedEventArgs, CancellationToken, Task>?`. Unlike the event, the agent awaits this callback before continuing, so asynchronous
  credential persistence completes before the updated credentials are used, and any exceptions it throws surface to the caller rather than being
  silently swallowed. Code which persists credentials should move from the `CredentialsUpdated` event to `CredentialsUpdatedAsync`.
* Added `JetstreamOptions.SendTimeout` and `AtProtoJetstreamBuilder.SetSendTimeout()`, which bound how long a jetstream waits to send a message to the
  server. The default is 30 seconds.
* `AtProtoJetstream` now implements `IAsyncDisposable`, so an `await using` closes the connection with a handshake and waits for it to complete, rather
  than the synchronous `Dispose()` aborting the socket underneath the server.
* Added `JetstreamCommitOperation`, the enumeration `AtJetstreamCommit.Operation` now returns. An operation the library does not know about is reported
  as `JetstreamCommitOperation.Unknown` rather than making the commit unreadable.
* Added the `Forbidden`, `NotAcceptable`, `PayloadTooLarge`, `UnsupportedMediaType`, `RateLimitExceeded`, `InternalServerError`, `UpstreamFailure`,
  `NotEnoughResources` and `UpstreamTimeout` errors, which cover the XRPC protocol errors a service can return for any endpoint, and the `InvalidHandle`
  and `InvalidPassword` errors declared by `com.atproto.server.createSession`. These were previously reported as a plain `AtErrorDetail`.
* `SelfLabels.MaximumLabels` exposes the maximum number of self labels a record may carry, which was previously a magic number.

#### idunno.AtProto.OAuthCallback

* Added `CallbackServer.ContentSecurityPolicy`, which sets the `Content-Security-Policy` header sent with every response. It defaults to a policy which
  allows only what the built in page needs.
* Added `CallbackServer.FailureTitle` and `CallbackServer.FailureBody`, the page rendered when a callback arrives without an authorization code.

#### idunno.Bluesky

* Added `Actor.SuggestedProfiles`, the result type for `GetSuggestions()`. It extends `PagedViewReadOnlyCollection<ProfileView>` with `RecIdStr`,
  the snowflake identifying the recommendation which produced the suggestions. `app.bsky.actor.getSuggestions` returns this value, to be quoted when
  submitting recommendation events, but it was previously discarded.
* Added `Chat.Messages.RelatedProfiles`, which carries the profiles of every member who authored or reacted to the messages returned by
  `GetMessages()`, including the members referred to by any system message. `chat.bsky.convo.getMessages` returns these profiles, but they were
  previously discarded. A `SystemMessageView` refers to the users it concerns by `Did` only, so this collection was the only way to resolve them.
* Added `BlockModList()` and `UnblockModList()`, which block and unblock every actor in a moderation list by creating and deleting an
  `app.bsky.graph.listblock` record. They sit alongside the existing `MuteModList()` and `UnmuteModList()`; blocks are public, mutes are private.
* Added `RecommendationReadOnlyCollection<T>`, returned by `GetSuggestedUsers()` and `GetTrends()`, exposing the recommendation identifier the service returns for feedback events.
* Added `ThreadItemBlocked.Author`, which was previously discarded when deserializing a v2 post thread.
* Added `Maximum.PostThreadV2Below` and `Maximum.PostThreadV2BranchingFactor`.
* `ListNotifications()` now accepts a `reasons` filter, limiting the returned notifications to the specified `NotificationReason` values.
* Added `Maximum.ProfilesToGet`, `Maximum.ActorSearchResults`, `Maximum.ActorTypeaheadSearchResults`, `Maximum.InterestTags`, `Maximum.MutedWordLengthInBytes` and `Maximum.MutedWordLengthInGraphemes`.
* Added `Maximum.PostsToList`, `Maximum.PostsToGet`, `Maximum.PostThreadDepth` and `Maximum.PostThreadParentHeight`.
* Added `BlueskyAgent.GetThreadGateRecord()` and `BlueskyAgent.GetPostGateRecord()`, which return the repository record so its `Cid` is available.
* Added `BlueskyAgent.UpdateThreadGate(ThreadGate, Cid?, CancellationToken)` and `BlueskyAgent.UpdatePostGate(PostGate, Cid?, CancellationToken)`, allowing a conditional update.
* Added `BlueskyAgent.UpdateThreadGate(ThreadGate)` and `BlueskyAgent.UpdatePostGate(PostGate)`.
* Added `BlueskyAgent.UpdateProfile(Profile, Cid?, CancellationToken)` which allows updating a user's profile with an optional `Cid` parameter.
  The `Cid` is used to identify the specific version of the profile being updated, ensuring that updates are applied to the correct version and preventing conflicts.
* Added an optional `maxPageSize` parameter to `BaseEmbeddedCardGenerator.GetPageContent()` and the `BaseEmbeddedCardGenerator.DefaultMaximumPageSize`
  constant, which cap the number of bytes read from a page when generating an embedded card. The default is 1MB.
* Added `Maximum.MessageLengthInGraphemes`, `Maximum.ConversationRequestsToList`, `Maximum.JoinRequestsToList`, `Maximum.GroupMembers`,
  `Maximum.GroupNameLengthInBytes` and `Maximum.GroupNameLengthInGraphemes`, replacing the hard coded limits used by the chat endpoints.
* Added `readState`, `status`, `kind` and `lockStatus` filter parameters to `BlueskyAgent.ListConversations()` and `BlueskyServer.ListConversations()`,
  exposing the filters `chat.bsky.convo.listConvos` supports.
* Added `Chat.ConversationReadState`, and `Chat.ConversationKind.Direct` and `Chat.ConversationKind.Group`, holding the known values for the new
  `readState` and `kind` filters.
* Added `Maximum.ReactionLengthInBytes`.
* Added `Maximum.JoinLinkPreviewCodes`, which `GetJoinGroupLinkPreviews()` now validates against in place of a hardcoded `50` in each of its two
  overloads.
* Added `Maximum.ListNameLengthInBytes`, `Maximum.ListDescriptionLengthInBytes`, `Maximum.ListDescriptionLengthInGraphemes`,
  `Maximum.StarterPackNameLengthInBytes`, `Maximum.StarterPackNameLengthInGraphemes`, `Maximum.StarterPackDescriptionLengthInBytes`,
  `Maximum.StarterPackDescriptionLengthInGraphemes` and `Maximum.FeedsInStarterPack`, replacing the hard coded limits used by the graph records.
* Added `UploadStatus.RawState` and `AbortUploadResponse.RawState`, exposing the upload state exactly as the video service returned it, so a state the library
  does not yet map can still be read and logged. `JobStatus.RawState` already did this.
* Added `Maximum.VideoMimeTypeMinimumLengthInBytes`, `Maximum.VideoMimeTypeLengthInBytes`, `Maximum.VideoUploadNameLengthInBytes` and
  `Maximum.VideoJobIdLengthInBytes`, replacing the hard coded limits used by the video upload APIs.
* Added `BlueskyAgent.Post(DraftWithId, DraftMediaPathValidation, CancellationToken)`.
* Added `DraftMediaPathValidation`, `BlueskyAgentOptions.DraftMediaRoots` and `BlueskyAgent.DraftMediaRoots`, which control where a draft's embedded media may be read from.
* Added `Maximum.DraftDeviceIdLengthInBytes`, `Maximum.DraftDeviceNameLengthInBytes`, `Maximum.DraftPosts`, `Maximum.DraftLangs`,
  `Maximum.DraftPostGateEmbeddingRules`, `Maximum.DraftThreadGateAllowRules`, `Maximum.DraftEmbedImages`, `Maximum.DraftEmbedVideos`,
  `Maximum.DraftEmbedExternals`, `Maximum.DraftEmbedRecords`, `Maximum.DraftEmbedCaptions`, `Maximum.DraftEmbedAltTextLengthInGraphemes`,
  `Maximum.DraftEmbedCaptionContentLengthInBytes` and `Maximum.DraftEmbedLocalRefPathLengthInBytes`, replacing the hard coded limits used by the draft types.
* Added `Maximum.EmbedExternalViewUris` and `Maximum.EmbedVideoCaptions`, replacing the hard coded limits used by the embed APIs.
* Added `BaseEmbeddedCardGenerator.DefaultMaximumThumbnailSize` and `BaseEmbeddedCardGenerator.DefaultThumbnailDownloadBufferSize`.
* Added `EmbeddedViewTypeDiscriminators.ImagesView`, `EmbeddedViewTypeDiscriminators.ExternalView`, `EmbeddedViewTypeDiscriminators.VideoView`,
  `EmbeddedViewTypeDiscriminators.RecordWithMediaView` and `EmbeddedViewTypeDiscriminators.GalleryView`.
* Added the `BlockedByActor`, `UnknownFeed`, `UnknownList`, `NotFound`, `ConvoLockedByModeration`, `ReplyTargetNotFound`, `InvalidJoinRequest`,
  `LinkAlreadyEnabled` and `UnsupportedCollection` errors, which are declared by the Bluesky lexicons but were previously reported as a plain
  `AtErrorDetail`. Note that `BlockedByActor`, returned by `app.bsky.feed.sendInteractions`, is a different error to the existing `BlockedActor`.

#### idunno.Bluesky.AspNet.Authentication

* Contains ASP.NET Core authentication support for Bluesky. It includes an `AuthenticationHandler` which can be registered with
  `AuthenticationBuilder.AddBluesky()`, and a `ProfileClaimsTransformer` which can be registered with `IServiceCollection.AddProfileClaimsTransformer()`.
  The handler and transformer work together to authenticate users via Bluesky, and to transform their profile into claims for use in the application.
  Credentials and OAuth login state are held through the `IIdentityStore` and `ICorrelationStateCache` extension points, protected with data protection
  by default, and the authentication cookie is a reference to the stored identity which carries only the DID claim.

#### idunno.Bluesky.AspNet.Authentication.UI

* Contains a default UI for the Bluesky ASP.NET Core authentication handler.
  It includes Razor Pages for login and logout, and can be added to an application with `services.AddBlueskyAuthenticationUI()`.
  The package is not trimming or Native AOT compatible, because its Razor Pages require runtime code generation.

#### idunno.Bluesky.AspNet.Authentication.MySQL

* Contains MySQL implementations of `IIdentityStore` and `ICorrelationStateCache`. Expiry is computed from the database clock, and the rows which have been
  allowed to expire are swept periodically, on an interval configurable through the `expiredEntrySweepInterval` constructor parameter.

#### idunno.Bluesky.AspNet.Authentication.Redis

* Contains Redis implementations of `IIdentityStore` and `ICorrelationStateCache`.

#### idunno.Bluesky.AspNet.Authentication.SQLite

* Contains SQLite implementations of `IIdentityStore` and `ICorrelationStateCache`, and `New-AuthenticationDatabase.ps1`, a PowerShell script which creates
  a new SQLite authentication database from the packaged schema. The rows which have been allowed to expire are swept periodically, on an interval
  configurable through the `expiredEntrySweepInterval` constructor parameter.

### 🟢 Changed

#### idunno.AtProto

* `AtProtoJetstream` no longer builds a `ServiceCollection`, a `ServiceProvider` and a `SocketsHttpHandler` of its own when an `IHttpClientFactory` is
  supplied, and now shares the single definition of the SSRF protected handler an agent uses rather than carrying a second copy of it.
* The constructors on the `AtProtoError` subclasses are now public, so an error can be constructed directly from an `AtErrorDetail`, matching the
  `BlueskyError` subclasses.
* `OAuthClient.OpenBrowser()` now throws an `ArgumentException` for a relative uri, or one whose scheme is not `http` or `https`, rather than handing it
  to the platform shell and launching whichever handler is registered for it.
* `AtProtoAgent.CreateOAuthClient()` is now `public virtual`, so the transport an agent uses for OAuth can be replaced.
* `AtProtoAgent.RefreshCredentials()` now throws `SecurityTokenValidationException` when the authorization server issues a token for an account other
  than the one being refreshed.
* The `AddAtProtoAgentOptions()` overloads which bind configuration are now annotated with `RequiresUnreferencedCode` and `RequiresDynamicCode`, matching
  their use of the runtime configuration binder.

#### idunno.AtProto.OAuthCallback

* `CallbackServer` now sends a `Content-Security-Policy` header with every response. A caller whose `SuccessBody`, `FailureBody` or `ResponseStyleSheet`
  loads anything beyond inline CSS and data URI images has to widen `CallbackServer.ContentSecurityPolicy` to match.
* `CallbackServer.WaitForCallbackAsync()` now throws `ObjectDisposedException` when disposal runs between its disposal check and taking its lock,
  rather than returning a task cancelled with a token which was never cancelled.
* The documentation for `CallbackServer.SuccessTitle` and `CallbackServer.ResponseStyleSheet` now says that the value is written into the `head` of the
  page verbatim, so it has to carry its own `title` or `style` element.

#### idunno.Bluesky

* `DefaultFacetExtractor` now uses a more permissive regex for URLs, which allows for query strings to be included in the extracted URL.
* The documentation for `JobState.Unknown` and `UploadState.Unknown` no longer describes them as errors. The lexicon specifies that any state which is not a
  known value indicates the job is still in process, so callers should keep polling rather than give up.

### ⚠️ Breaking Changes

#### idunno.AtProto.Types

* `AtUri` now reports an invalid record key segment as an `AtUriFormatException` rather than a `RecordKeyFormatException`, so that every way an AT URI can
  be malformed is reported the same way. Code which catches `RecordKeyFormatException` around `new AtUri(string)` should catch `AtUriFormatException`
  instead. `AtUri.TryParse()` is unaffected. `RecordKey` itself still raises `RecordKeyFormatException` for callers parsing a record key in isolation.
* `RecordKey.Value` is now read only. Previously it had an `init` accessor, which allowed object initializer syntax to replace a validated record key
  with an arbitrary string, for example `new RecordKey("self") { Value = "../../../etc/passwd" }`.
* The `protected AtIdentifierException(SerializationInfo, StreamingContext)`, `AtUriFormatException(SerializationInfo, StreamingContext)`,
  `NsidFormatException(SerializationInfo, StreamingContext)` and `RecordKeyFormatException(SerializationInfo, StreamingContext)` constructors have been
  removed. They chained to the parameterless base constructor and discarded both arguments, so an exception deserialized through them lost its message,
  stack trace and inner exception. Binary serialization of exceptions is obsolete from .NET 8 onwards.

#### idunno.AtProto

* `SelfLabels.AddLabel()` now throws an `ArgumentOutOfRangeException` when adding a label would take the collection past
  `SelfLabels.MaximumLabels`. It previously enforced no maximum at all, while the constructor and the `Values` setter both did,
  so labels added one at a time could exceed the limit and be rejected by the service.
* `AtProtoAgent.DeleteRecord()`, `AtProtoServer.DeleteRecord()` and the `BlueskyAgent` helpers built on them
  (`DeletePost()`, `DeleteLike()`, `DeleteRepost()`, `DeleteQuote()`, `DeleteBlock()`, `DeleteFollow()`, `DeleteList()`, `DeleteFromList()`,
  `DeleteReferenceListOptOut()`, `DeleteStatus()`, `DeleteThreadGate()`, `DeletePostGate()`, `DeleteContentVisibilityDeclaration()`, `Unblock()`,
  `UnblockModList()` and `Unfollow()`) now return an `AtProtoHttpResult<DeleteResult>` rather than an `AtProtoHttpResult<Commit>`. The
  `deleteRecord` lexicon declares no required output properties, so a service may delete a record without reporting the commit it was deleted in.
  Carrying the commit inside a result type means such a delete is now reported as a success with a `null` `DeleteResult.Commit`, where previously
  it was reported as a failure. Read `result.Result.Commit` where you previously read `result.Result`.
* `AtProtoRecord` and its derived record types now compare `ExtensionData` by its contents rather than by reference, so two records carrying the same extension data are now equal.
* `AtProtoRepositoryRecord` and `AtProtoRepositoryRecord<TRecord>` now have value equality, comparing `Uri`, `Cid`, `Value` and the contents of
  `ExtensionData`. Previously both redeclared `ExtensionData`, which meant they fell back to reference equality.
* `ApplyWritesResults.Commit` is now nullable. The `applyWrites` lexicon declares no required output properties, so a service is free to return
  neither the commit nor the results.
* `WriteOperation.Collection`, `WriteOperation.RecordKey`, `CreateOperation.RecordValue` and `UpdateOperation.RecordValue` are now read only.
  Previously they had `init` accessors, which allowed object initializer and `with` syntax to bypass the validation their constructors perform,
  for example replacing the record key of an `UpdateOperation` with `null`.
* `AtProtoRecord`'s copy constructor now throws an `ArgumentNullException` when the record it is given is `null`, rather than silently producing
  an empty record.
* `SelfLabels` now has value equality, comparing its labels by their contents rather than by reference.
* Renamed `AtProtoJetstreamBuilder.MaximumMessageSize` to `ReadBufferSize` and `AtProtoJetstreamBuilder.SetMaximumMessageSize()` to `SetReadBufferSize()`, as they configure the size of each block read from the web socket rather than a limit on a message. Use `SetMaximumTotalMessageSize()` to limit how large a message may be.
* `AtProtoJetstream.ConnectAsync()` now throws `WebSocketException` when a connection cannot be made, instead of returning normally.
* `AtProtoJetstreamBuilder.WithCompressionDictionary()`, `WithTaskFactory()` and the `FilterTo()` overloads now throw `ArgumentNullException` when passed `null`.
* A cancelled request now throws `OperationCanceledException` instead of returning a result with a status code of `OK`.
* Removed the `ReaderWriterLockSlim` property in `Credentials` to avoid potential deadlocks. Any custom credentials using this property should now use its own locking mechanism to avoid deadlocks.
* `DPoPRevokeCredentials` no longer implement `IDisposable`.
* The `onCredentialsUpdated` parameter on `AtProtoServer` and `AtProtoHttpClient` methods has changed from `Action<AtProtoCredential>?` to
  `Func<AtProtoCredential, CancellationToken, Task>?`, and the callback is now awaited. Previously the callback was invoked synchronously, which meant
  asynchronous credential persistence could not be awaited, and any work it started could be abandoned. Callers passing a lambda should change
  `credential => Save(credential)` to `(credential, cancellationToken) => SaveAsync(credential, cancellationToken)`.
* `Label.Signature` is now `IEnumerable<byte>?` rather than `IEnumerable<byte>`. The `sig` property is optional in
  `com.atproto.label.defs`, so most labels carry no signature. Previously an absent `sig` left the non-nullable property `null`,
  and code following the annotation would fail with a `NullReferenceException`. Check `Signature` for `null` before enumerating it.
* `AtJetstreamCommit.Record` is now `JsonElement?` rather than `JsonDocument?`. A `JsonDocument` owns memory rented from the array pool and has to be
  disposed, but a record handed to an event handler has no owner to dispose it, so every commit leaked the buffer it had rented. A `JsonElement` owns
  nothing. Replace `Record.RootElement` with `Record.Value`, and remove any `using` or `Dispose()` around the record.
* The `idunno.atproto.jetstream.total_connections_failed` counter has been renamed to `idunno.atproto.jetstream.total.connections_failed`, matching the
  documented name and every other counter the jetstream publishes. Dashboards and alerts using the old name need updating.
* `AtJetstreamCommit.Operation` is now a `JetstreamCommitOperation` rather than a `string`. Comparing it against `"create"`, `"update"` or `"delete"`
  should become a comparison against `JetstreamCommitOperation.Create`, `Update` or `Delete`.
* `AtJetstreamAccountEvent.Account`, `AtJetstreamCommitEvent.Commit` and `AtJetstreamAccount.Active` are now init only. They were settable, which let a
  caller change an event another handler was already reading. Use a `with` expression to produce a changed copy.
* `AtJetstreamAccount` and `AtJetStreamIdentity` no longer serialize a `$type` discriminator. A jetstream carries no such property, so writing one
  produced JSON no jetstream would emit. Deserialization is unaffected.
* Removed `AtProtoHttpClient.MapError`. It was never read, so adding a mapper to it had no effect. Pass error mappers to the `AtProtoHttpClient`
  constructor instead.
* Removed the `InvalidPasscode` error. No AT Protocol lexicon declares an error with that name, so it could never be returned by a service. The error
  `com.atproto.server.createSession` actually declares is `AuthFactorTokenRequired`, which is unchanged.
* Removed the `protected X(SerializationInfo, StreamingContext)` constructors from `AccessTokenException`, `AtProtoException`,
  `AtProtoHttpRequestException`, `AuthenticationRequiredException`, `InvalidResponseTypeException`, `LogoutException`, `RecordException`,
  `ResponseParseException`, `SecurityTokenValidationException`, `SessionRestorationFailedException`, `CredentialException` and `OAuthException`.
  They chained to the parameterless base constructor and discarded both arguments, so an exception deserialized through them lost its message, stack
  trace and inner exception. Binary serialization of exceptions is obsolete from .NET 8 onwards.
* `LogoutException.StatusCode`, `LogoutException.Error`, `SessionRestorationFailedException.StatusCode` and `SessionRestorationFailedException.Error`
  are now `init` only, so an exception cannot have its state rewritten after it has been thrown. Object initializers are unaffected.
* `AtErrorDetail` is no longer marked `[Serializable]`. It has no serialization constructor and is only ever transported as JSON, so the attribute
  advertised a capability it did not have.

#### idunno.Bluesky

* `BlueskyAgent.GetSuggestions()` and `BlueskyServer.GetSuggestions()` now return an `Actor.SuggestedProfiles` rather than a
  `PagedViewReadOnlyCollection<ProfileView>`, so that the recommendation identifier the service returns can be surfaced. `SuggestedProfiles`
  derives from `PagedViewReadOnlyCollection<ProfileView>`, so the results are still enumerated and paged in exactly the same way.
* `Feed.FeedGeneratorDescription.Links` is now `Links?`. `app.bsky.feed.describeFeedGenerator` requires only `did` and `feeds`, so a generator
  which supplies no links previously produced a null in a non-nullable property.
* `Chat.Actor.Declaration.AllowGroupInvites` is now `string?` and defaults to `null`, and the `allowGroupInvites` parameter on
  `BlueskyAgent.SetConversationDeclaration()` is now `string?`. `chat.bsky.actor.declaration` only requires `allowIncoming`, so a declaration
  record which omits `allowGroupInvites` is valid; it previously produced a null in a non-nullable property, and could not be created at all.
* `Chat.ConversationAvailability.CanChat` is now `bool` rather than `bool?`. `canChat` is required by `chat.bsky.convo.getConvoAvailability`,
  so callers no longer have to null-check a value the service always sends.
* `BlueskyAgent.ListNotifications()` and `BlueskyServer.ListNotifications()` no longer take a `seenAt` parameter, as it has been removed from the lexicon
  and causes an error - see [APP-3082: deprecate notification seenAt parameter- #5538](https://github.com/bluesky-social/atproto/pull/5538).
* `BlueskyAgent.GetTrends()` and `BlueskyServer.GetTrends()` now return a `RecommendationReadOnlyCollection<TrendView>` rather than an `ICollection<TrendView>`.
* `BlueskyAgent.GetSuggestedUsers()` and `BlueskyServer.GetSuggestedUsers()` now return a `RecommendationReadOnlyCollection<ProfileView>` rather than an `ICollection<ProfileView>`.
* `BlueskyAgent.GetPopularFeedGenerators()`, `GetSuggestedStarterPacks()`, `GetTaggedSuggestions()`, `GetTrendingTopics()` and `GetTrends()` now take an optional `subscribedLabelers` parameter before their cancellation token.
* `PostThreadV2.Thread`, `ThreadGate` and `HasOtherReplies` are now get-only.
* `LabelerView.Labels` is now an `IReadOnlyCollection<Label>` which can be set during construction.
* `WellKnown.ReportOptions` now exposes read only lists through a read only dictionary, and `WellKnown.ReportTargets` is a snapshot, so neither can be changed by callers.
* `LabelerViewDetailed.Policies` is now init only.
* `LabelersPreference` throws an `ArgumentNullException` when given no labelers, and copies the collection it is given.
* `CreateModerationReport()` throws an `ArgumentOutOfRangeException`, rather than a `KeyNotFoundException`, when given an undefined `ReportType`.
* `Facet.Features` now takes a defensive copy of the collection it is given and returns a read only collection.
* `ByteSlice` now throws an `ArgumentOutOfRangeException` when either byte position is negative, or the end position is before the start position.
* `HashTag` no longer validates its display text against the tag length limits.
* `LinkFacetFeature.Uri` is now init only.
* `Preferences` gains a `Like` positional parameter, changing its constructor and `Deconstruct` signatures.
* `Notification.Author` is now a `ProfileView` rather than a `ProfileViewBasic`.
* `SubjectActivitySubscription.ActivitySubscription` is now nullable, as the API omits it from `PutActivitySubscription()` responses.
  `BlueskyServer.PutActivitySubscription()` now throws an `ArgumentException` when it is passed a `SubjectActivitySubscription` whose `ActivitySubscription`
  is `null`, as the lexicon requires it on input. Previously the request was sent and rejected by the server.
* `ListNotificationsResponse.SeenAt` is now nullable, as the lexicon marks it optional.
* `NotificationCollection.Priority` and `NotificationCollection.SeenAt` no longer have internal setters.
* `Preferences.MutedWords` now returns `IReadOnlyList<MutedWord>` rather than `IList<MutedWord>`.
* `Preference` polymorphism is now handled by a `JsonConverter` rather than `JsonPolymorphicAttribute`, so an unrecognized preference round-trips unchanged. Any new preference type must be registered with the converter.
* `InterestsPreference` now validates the number of tags it is given, and the byte and grapheme length of each tag.
* `MutedWord` now validates the byte and grapheme length of its value, and no longer accepts a null value or targets.
* `BlueskyServer.GetTimeline()` and `BlueskyServer.GetSuggestedFeeds()` now take a non-nullable `AccessCredentials`, matching the authentication both endpoints require.
* The cancellation token on `BlueskyAgent.UpdateThreadGate(ThreadGate, CancellationToken)` and `BlueskyAgent.UpdatePostGate(PostGate, CancellationToken)` is no longer optional.
* `ThreadGate.Rules`, `ThreadGate.HiddenReplies`, `PostGate.Rules` and `PostGate.DetachedEmbeddingUris` now return a read-only copy of the collection they were constructed from, so entries can no longer be added past the validated maximum.
* `BlueskyAgent.AddPostGate(PostGate, CancellationToken)` now throws `ArgumentException` when the gated post is not owned by the current user, matching its sibling methods.
* `BlueskyAgent.SearchPostsV2()` now validates hashtag lengths against `Maximum.TagLengthInGraphemes` and `Maximum.TagLengthInBytes`.
* `Post`, `EmbeddedImages`, `EmbeddedGallery`, `EmbeddedVideo` and `Embed.External.Properties` now compare their collection properties by contents rather than by reference. `Post` equality still includes `CreatedAt`, so two posts created at different times are never equal.
* `EmbeddedImages` now copies the collection it is constructed from instead of holding on to the caller's collection.
* The `imageMimeType` parameter on `BaseEmbeddedCardGenerator.DownloadAndUploadImageBlob()` is now only a hint; the type recorded on the uploaded blob is always the sniffed one.
* The `Maximum` constants which carry a lexicon `maxLength` have been renamed to end in `InBytes`, because a lexicon `maxLength` is counted in UTF-8
  bytes rather than in characters. `PostLengthInCharacters`, `TagLengthInCharacters`, `MessageLengthInCharacters` and `DraftTextLengthInCharacters`
  become `PostLengthInBytes`, `TagLengthInBytes`, `MessageLengthInBytes` and `DraftTextLengthInBytes`, and `DisplayNameLength`, `DescriptionLength`
  and `PronounLength` become `DisplayNameLengthInBytes`, `DescriptionLengthInBytes` and `PronounLengthInBytes`. Their values are unchanged.
* Post text, tags, direct messages, group names, draft text, profile display names, descriptions and pronouns are now measured in UTF-8 bytes when
  validated against those limits, rather than with `string.Length`. A UTF-8 byte count is always greater than or equal to the number of UTF-16
  characters in the same string, so the previous check was too permissive and never too strict: text which the PDS would reject could pass local
  validation and fail at the server instead. Text which was accepted before and is within the real limit is still accepted. Non-ASCII text close to a
  limit may now be rejected locally, which is the limit the server was always applying.
* `RichText.LinkFacetFeature.Uri` has been changed from a `Uri` type to a `string` type as the Bluesky web app can create facets with illegal URIs. The constructor has also been updated to accept a `string` instead of a `Uri`.
* `Embed.External.Properties.Uri` has been changed from a `Uri` type to a `string` type as the Bluesky web app can create facets with illegal URIs. The constructor has also been updated to accept a `string` instead of a `Uri`.
* `Embed.EmbeddedExternal` has been updated to only accept a `string` for its `uri` constructor parameter instead of a `Uri` type, as the Bluesky web app can create facets with illegal URIs.
* `Embed.EmbeddedExternal` constructors have been simplifed to a single constructor, which has defaults for all optional parameters.
* The `onCredentialsUpdated` parameter on `BlueskyServer` methods has changed from `Action<AtProtoCredential>?` to
  `Func<AtProtoCredential, CancellationToken, Task>?`, mirroring the change in `idunno.AtProto`.
* `BlueskyAgent.ListJoinGroupRequests()` and `BlueskyServer.ListJoinGroupRequests()` now take a single `conversationId` and an optional `limit`, and
  return a `PagedViewReadOnlyCollection<Chat.Group.JoinRequestView>` rather than a `PagedViewReadOnlyCollection<Chat.Group.JoinRequestConversationView>`.
  The `chat.bsky.group.listJoinRequests` endpoint takes one required `convoId` and returns `joinRequestView`, so the previous signature could not be
  called successfully.
* `BlueskyServer.ListConversations()` now takes `readState`, `status`, `kind` and `lockStatus` parameters between `cursor` and `service`. Callers
  passing the `service`, `accessCredentials` and `httpClient` arguments positionally will need to update. `BlueskyAgent.ListConversations()` takes the
  same four filters as optional parameters, so only callers passing its `cancellationToken` positionally are affected.
* The properties on `Chat.Group.JoinRequestView` and `Chat.Group.JoinRequestConversationView`, and the `Facets`, `Embed` and `ReplyTo` properties on
  `Chat.MessageInput`, are now `init` only. They are populated when the object is created and describe a message which has been sent or a request which
  has been made.
* `GetNotificationUnreadCount()` on `BlueskyAgent` and `BlueskyServer` now returns an `AtProtoHttpResult<int?>` rather than an `AtProtoHttpResult<int>`,
  and `UpdateAllRead()` on both now returns an `AtProtoHttpResult<ulong?>` rather than an `AtProtoHttpResult<ulong>`. `AtProtoHttpResult<T>.Succeeded`
  requires `Result` to be non-null, which a non-nullable value type can never be, so these methods reported a failed call as a success carrying a
  meaningless count. Callers reading `Result` will need to handle a `null`, which now unambiguously means the call failed.
* `BlueskyAgent.UpdateList(AtProtoRepositoryRecord<List>)` now sends the record's `Cid` as the `swapRecord` of the underlying `putRecord`, so an update
  fails with a conflict if the list changed since it was read rather than silently discarding the other change. Use the
  `UpdateList(AtUri, List)` overloads for an unconditional update.
* `Graph.List` now validates `Name` against `Maximum.ListNameLengthInBytes` in UTF-8 bytes rather than in UTF-16 characters, and validates `Description`
  against `Maximum.ListDescriptionLengthInBytes` as well as the existing grapheme limit. A name or description which the service would have rejected
  now throws rather than being sent.
* `Graph.StarterPack` now validates `Name`, `Description` and `List`, which were previously unchecked. The limits are the lexicon's, in both graphemes
  and UTF-8 bytes.
* `BlueskyServer.MuteActorList()` now declares its `accessCredentials` parameter as non-nullable. It always required credentials, and threw when passed
  a `null`.
* `BlueskyAgent.StartUpload()`, `BlueskyServer.StartUpload()`, `BlueskyAgent.UploadPart()` and `BlueskyServer.UploadPart()` now take their `size` and `part`
  parameters as `long` rather than `int`, and `StartUploadResponse.PartSize`, `StartUploadResponse.PartCount` and `UploadStatus.ReceivedParts` are now
  `long` based. The AT Protocol `integer` type is a signed 64 bit value, and a `partSizeBytes` or `partCount` over `int.MaxValue` threw a `JsonException`
  rather than deserializing.
* `BlueskyAgent.Post()` now validates the local file paths a draft carries against `BlueskyAgent.DraftMediaRoots` before reading them. A draft is fetched from a server, so its paths are untrusted input; previously any path the server supplied was read off disk and uploaded. A draft containing media can no longer be posted unless media roots are configured, or the overload taking `DraftMediaPathValidation.Trust` is used.
* `Draft.DeviceId` is now a `string?` rather than a `Guid?`. The lexicon declares it as a string of up to 100 bytes, and a device id that was not a GUID
  threw a `JsonException` rather than deserializing.
* The collection properties of `Draft`, `DraftPost`, `DraftEmbedVideo` and `DraftEmbedGallery` are now `IReadOnlyList<T>` and are get only, and both the
  constructors and the property initializers take a defensive copy. They previously stored the caller's collection by reference, so it could be mutated
  after construction, and `init` allowed the constructor's validation to be bypassed entirely.
* `DraftEmbedGallery.Items` is now required and non-nullable, and `DraftEmbedGallery` is no longer a positional record.
* `ListPurpose` has a new `Unknown` member, declared first, so it is the default value of the enum. The `listPurpose` lexicon definition is an open union,
  so a purpose added to the service after this library shipped now deserializes to `Unknown` rather than throwing and failing the entire response it
  arrived in. The other members have been renumbered as a result, so code which persisted or transmitted the underlying numeric values must be updated.
  `Unknown` cannot be serialized, and the public `List` constructor rejects it, so a list can still only be created with a purpose the service understands.
* `ListViewBasic` no longer validates the length of, or rejects a whitespace only, `Name`. A view is a projection of whatever the service returned, so
  validating it turned a single out of spec list into an exception which failed the whole page it arrived on. Those limits still apply to `List`, which is
  the record actually written. The `uri`, `cid` and `name` null guards remain.
* The properties of `Relationship` are now `init` only rather than settable.
* `StarterPackViewBasic` now validates its `uri`, `cid`, `record` and `creator` arguments, and takes a defensive copy of the labels it is given rather
  than storing the caller's collection by reference.
* `ThreadSortingMode`, `LabelVisibility`, `SavedFeedPreferenceType`, `MutedWordTarget`, `MutedWordActorTarget` and `AllowIncomingChat` have each gained an
  `Unknown` member, so a value added to the service after this library shipped now deserializes to `Unknown` rather than throwing and failing the entire
  response it arrived in. `Unknown` was appended to each enum, so the existing members keep their numeric values. `Unknown` cannot be written back, and
  the public constructors reject it, so these types can still only be created with a value the service understands.
* `ThreadViewPreference.SortingMode`, `ContentLabelPreference.Visibility`, `SavedFeed.Type`, `MutedWord.Targets` and `MutedWord.ActorTarget` are now
  projected from the value the service sent and can no longer be set directly. Use the constructors, which take the enumerations as before.
* `ThreadViewPreference` reads and writes `sort` rather than `sortingMode`. Code which reached into `ExtensionData` for `sort` will no longer find it
  there.
* `StatusView` now takes an `isDisabled` argument, and its `uri` and `cid` properties are now named `Uri` and `Cid`. Its `Labels` are now an
  `IReadOnlyCollection<Label>`.
* `SavedFeedsPreference.Saved` and `Pinned` now return read only collections. They are still typed as `ICollection<AtUri>`, so code which mutated them in
  place will now throw a `NotSupportedException`. Build a new `SavedFeedsPreference` instead.
* `ProfileViewBasic`, and therefore `ProfileView` and `ProfileViewDetailed`, no longer validate the length of `DisplayName`. A view is a projection of
  whatever the service returned, so validating it turned a single out of spec profile into an exception which failed the whole response it arrived in.
  That limit still applies to `Profile`, which is the record actually written.
* `Maximum.PronounLengthInBytes` is now 200 and `Maximum.PronounLengthInGraphemes` is now 20, as the lexicon declares. Pronouns which were accepted
  before, and which the service would have rejected, are now rejected here.
* `EmbeddedGallery.Items` is now an `IReadOnlyList<GalleryImage>` rather than an `ICollection<GalleryImage>`, and takes a copy of the collection it is
  given, so callers can no longer mutate a gallery's contents behind its back or bypass its authoring limits. Use `Add()`, `Remove()` and `Clear()`.
* `EmbeddedVideoView.ThumbnailUri` and `EmbeddedVideoView.AltText` are now nullable. The `app.bsky.embed.video#view` lexicon requires only `cid` and
  `playlist`, so a view without a thumbnail or alt text is valid and could not previously be deserialized.
* `External.View.Uri` is now a `string` rather than a `Uri`, matching `External.Properties.Uri`, because the Bluesky web app can create link cards
  whose URI is not a legal `Uri`.
* `BlueskyServer.GetEmbedExternalView()` and `BlueskyAgent.GetEmbedExternalView()` now report a resolvable but empty response as a result whose
  `StatusCode` is `NoContent` and whose `Result` is `null`, rather than throwing or reporting a success carrying a null view. The `PostView`
  overloads no longer throw an `ArgumentException` when the post has no `AssociatedRefs`; they report `NoContent` too.
* `BaseEmbeddedCardGenerator.DownloadAndUploadImageBlob()` now defaults its maximum download size to 1,000,000 bytes, matching the `thumb` blob
  `maxSize` the `app.bsky.embed.external` lexicon declares, rather than 2,000,000, and defaults its buffer size to 81,920 bytes rather than 1,000,000.
* `Embed.ViewBlocked.Blocked`, `Embed.ViewDetached.Detached` and `Embed.ViewNotFound.NotFound` are now instance properties rather than static
  properties, so they can be reached through an instance and through pattern matching.
* Removed the `protected X(SerializationInfo, StreamingContext)` constructors from `BlueskyException`, `HandleResolutionException`,
  `PostBuilderException` and `DraftException`. They chained to the parameterless base constructor and discarded both arguments, so an exception
  deserialized through them lost its message, stack trace and inner exception. Binary serialization of exceptions is obsolete from .NET 8 onwards.

### ✅ Fixed

#### idunno.AtProto.Types

* `TimestampIdentifier.Next()` no longer returns duplicate identifiers when called concurrently.
* `Nsid.TryParse` now returns `false` for `null`, empty or whitespace input rather than throwing an `ArgumentException` or `ArgumentNullException`.
* `RecordKey` values which are syntactically invalid now throw a `JsonException` when deserialized, rather than allowing a `RecordKeyFormatException` to escape.
* `Did.Method` now returns the correct method for DIDs containing more than three colon separated segments. Previously `did:web:example.com:user:alice`
  and `did:web:localhost:3000` reported a method of `INVALID`.
* `new Handle(null)` now throws an `ArgumentNullException` rather than a `NullReferenceException`. This also applies to the implicit conversion from
  `string` to `Handle`.
* `Cid.ToString()` and `Cid.Value` no longer lower case CIDv0 identifiers. CIDv0 is base58btc encoded, whose alphabet is case sensitive, so case
  normalizing it produced a different identifier which no longer parsed back into an equal `Cid`. The base32 used by CIDv1 is case insensitive and
  continues to be normalized to lower case.
* An invalid `RecordKey` now throws a `RecordKeyFormatException` rather than an `NsidFormatException`.
* `AtUri` no longer validates the collection segment twice. The duplicate check meant a malformed collection could be reported by either of two code
  paths, only one of which produced an `AtUriFormatException`, leaving an `NsidFormatException` able to escape had the first check ever been changed.
* `TimestampIdentifier.Next()` now generates a clock identifier over the full 10 bit range required by the specification, rather than only 5 bits.
* `TimestampIdentifier` now rejects hyphenated identifiers rather than trimming the hyphens and accepting them.
* `Cid` now rejects truncated, over-long and missing multihash byte sequences rather than producing a `Cid` with an empty hash.
* `Cid` now reports the offending version number when a CID version is unsupported.
* `Cid(byte, ulong, byte[])` now validates its arguments and takes a copy of the supplied hash.
* `AtUri` and `Nsid` now check the length of their input before scanning, splitting or matching it.
* `AtIdentifier` now quotes the offending value in the exception message thrown when it cannot be parsed, matching `Did` and `Handle`. The message was
  written without its interpolation prefix, so it read `{s} is not a valid AtIdentifier` regardless of the value supplied.
* `AtUri.Equals()` and `AtUri.ToString()` no longer test `Authority` for `null`. `Authority` is not nullable, so the checks could never fire and
  `ToString()` could not return the empty string those checks implied.

#### idunno.AtProto

* An `AccountStatus` the library does not recognize now deserializes to the new `AccountStatus.Unknown` rather than throwing. The account status
  values in `com.atproto.server.getSession` and `com.atproto.sync` are an open list decided by the service, so a status added upstream previously
  made every Jetstream account event carrying it fail to deserialize. `Session` also silently discarded an unrecognised status, leaving `Status`
  null and indistinguishable from a response which supplied no status at all.
* `SelfLabels.Values` now reads its backing collection under the same lock its mutators write it under. The unsynchronised read
  carried no memory barrier, so a caller on another thread could keep observing the collection as it was before an `AddLabel()`.
* `AtProtoAgent.ApplyWrites()` no longer throws a `NullReferenceException` when a service returns no commit, and no longer fails to deserialize a
  response which returns no results. The `applyWrites` lexicon declares neither as required.
* The record retrieval overloads of `AtProtoAgent` now name the uri they were given in the exception thrown when it carries no collection or record key.
  The messages were written without their interpolation prefixes, so they read `{uri} does not have a collection.` regardless of the uri supplied. The
  same overloads no longer test `AtUri.Repo` for `null`, which is not nullable, so the check could never fire.
* Both public `CreateRecordResult` constructors now validate their `uri` and `cid` arguments. Their `ArgumentNullException.ThrowIfNull()` guards
  were passing a string literal rather than the argument, so they could never throw.
* `AtProtoRepositoryObject.StrongReference` and `ApplyWritesUpdateResult.StrongReference` are now calculated from the current `Uri` and `Cid`.
  Both were computed once in the constructor, so a `with` expression which changed either left a stale strong reference behind.
* `AtProtoServer.CreateRecord()`, `PutRecord()`, `GetRecord()` and `ListRecords()` now validate their `jsonSerializerOptions` argument, rather than
  failing later with a `NullReferenceException`.
* `ApplyWritesUpdateResult` now validates the response it is constructed from, as its sibling result types already did.
* `AtProtoServer.ListRecords()` now formats the `limit` query string parameter using the invariant culture.
* A credential refresh which is in flight when the agent's credentials are replaced no longer publishes what it was issued over the replacement.
  A background refresh which started before a `Logout()` could re-establish the session that logout ended, with tokens the revocation never saw,
  and one which started before a `Login()` could leave the agent running as the previous account. `Login()` and `Logout()` are now serialised
  against credential refreshes, and a refresh whose credentials moved on whilst it ran discards its result and reports failure.
* `AtProtoCredential.TryCreate(ClaimsIdentity, out DPoPAccessCredentials?)` now returns `false` for an access token claim which cannot be parsed,
  or for empty or whitespace DPoP claims, rather than throwing `ArgumentException`. The claims come from whatever persisted the identity, so a
  corrupted or tampered with cookie or identity store entry must read as an identity which cannot be used rather than as an exception out of the
  middleware which reads it.
* `OAuthOptions.Scopes` now copies the collection assigned to it. It previously stored a deferred `Distinct()` query over the caller's collection,
  so later changes to that collection silently changed the scopes requested, and every read re-enumerated it.
* A second OAuth login on an `OAuthClient` no longer inherits the first login's correlation id, and no longer inherits its extra properties when
  the second login supplies none. The extra properties supplied are also copied rather than aliased.
* `OAuthClient.ProcessOAuth2LoginResponse` now reads the correlation id once, with the rest of the login state, rather than re-reading the field
  after the state has been cleared.
* The access token subject is now compared to the expected DID using an ordinal, case sensitive comparison. DIDs are case sensitive, so a token
  issued for a DID differing only in case was previously accepted.
* `DPoPAccessCredentials` now rejects a whitespace only DPoP proof key or nonce, as its documentation said it did.
* The HTTP message handler used by an OAuth credential refresh is no longer disposed twice.
* `AtProtoJsonSerializerOptions.Options` did not set `AllowOutOfOrderMetadataProperties`, so deserializing a polymorphic AT Protocol type threw `NotSupportedException`
  when the server placed the `$type` discriminator after the other properties, which it is free to do. The same options are used by
  `idunno.Bluesky.AspNet.Authentication`, so the authentication handlers were affected too.
* A jetstream event whose `kind` is one this library does not model is now surfaced as `JetStreamEventKind.Unknown` rather than failing to deserialize.
  The jetstream server decides which kinds it emits, so a kind added upstream previously made every message carrying it unparsable and dropped.
* `AtJetstreamEvent.DateTimeOffset` now clamps a `time_us` outside the range a `DateTimeOffset` can hold to `DateTimeOffset.MinValue` or
  `DateTimeOffset.MaxValue`, rather than throwing `ArgumentOutOfRangeException` out of a property getter on remote input.
* Copying an `AtJetstreamEvent` with `with { TimeStamp = ... }` now reports the new timestamp. A cached value was copied by the record copy
  constructor, so a copy whose original had already been read reported the original's time.
* The jetstream connection counters are no longer tagged with the subscription uri, which names every DID and collection being watched and the cursor.
  The tag now carries only the server, so who is being watched is not published to whatever collects the metrics, and the tag has a bounded set of values.
* A jetstream whose `TaskFactory` refuses to start a message parser now gives back the parse slot it took. Previously enough such failures left the
  receive loop waiting forever for a slot with the socket still open, reading nothing and reporting nothing.
* An exception thrown by a `RecordReceived` handler is no longer counted as a message parsing failure or logged as an unparsable server message.
* The jetstream now bounds how long it waits to send a close reply or an options update, so an unresponsive server cannot leave it blocked indefinitely
  holding the send lock.
* The `ZstdSharp.Decompressor` a jetstream shares across messages is now used under a lock, as it is not thread safe and messages are parsed concurrently.
* A handle whose `_atproto` DNS record set carries more than one, conflicting, `did=` text record is now treated as unresolvable, and the conflict is
  logged as an error. Resolution previously fell back to `/.well-known/atproto-did`, which let the host the handle points at choose which of the
  conflicting records won. Identical, repeated, records are still resolved.
* A rotated DPoP nonce is now applied to the credentials it belongs to whether or not a credentials updated callback was supplied, so calls made directly through `AtProtoServer` and `BlueskyServer` no longer fail once a server rotates its nonce.
* A failed or throwing call to `AtProtoAgent.RefreshCredentials()` no longer leaves the background refresh timer stopped for the lifetime of the agent.
* A refresh token the server has already exchanged is now remembered even when the credentials it issued cannot be validated, so it is not presented a second time.
* A refresh token which was exchanged by an attempt that never completed is no longer reported as a successful refresh, so the background refresh keeps retrying instead of leaving the agent on credentials it never refreshed.
* `TokenRefreshFailed` is now raised when an OAuth refresh fails, and when the access token a refresh issues cannot be validated.
* `TokenRefreshFailed` is now raised outside the credential refresh semaphore, so a handler which refreshes the agent no longer deadlocks it.
* An access token which is already close to expiry when the refresh timer starts is now refreshed through the timer rather than inline, which stops a server issuing short lived tokens driving an unbounded chain of immediate refreshes.
* `AtProtoAgent.Logout()` now reads the agent credentials once, so a concurrent logout or refresh cannot leave it revoking one credential having checked another.
* Setting `AtProtoAgent.Credentials` on a disposed agent now throws `ObjectDisposedException` rather than silently discarding the credential.
* `AtProtoAgent.RefreshCredentials()` now reads the agent credentials once, so a refresh which runs concurrently cannot leave it refreshing a credential it did not check.
* `AccessCredentials.ExpiresOn` and `AccessCredentials.Did` are now read under the lock their values are written under.
* Setting `AccessTokenCredential.AccessJwt` now updates `Did` and `ExpiresOn` from the new token, rather than leaving them describing the token it replaced.
* An OAuth login response is now processed with the proof key of the login it belongs to, rather than with a cached client left over from an earlier
  login, which bound the issued token to a key the returned credentials did not carry.
* The state of a login in progress is now discarded however processing its response ends, rather than only when the authorization server returned an
  error, so a spent PKCE code verifier and a private proof key are no longer readable through `OAuthClient.State` after a login completes or fails.
* `OAuthClient.BuildOAuth2LogoutUri()` no longer sends the access token as an `id_token_hint`, so a live token does not reach the browser address bar,
  history, or the `Referer` of anything the logout page goes on to request.
* `OAuthClient.BuildOAuth2LogoutUri()` no longer overwrites the proof key and authority of a login in progress, and no longer writes them outside the
  lock the rest of the login state is published under.
* An OAuth refresh which is answered with a token for a different account is now rejected rather than silently re-pointing the agent at that account.
* `AccessTokenCredential` and `DPoPAccessCredentials` now report a value which cannot be parsed as a token, or which carries a subject which is not a
  DID, as an `ArgumentException` naming the parameter it came from.
* Setting `AccessJwt` on `AccessCredentials`, `AccessTokenCredential` and `ServiceCredential` now extracts the new token's identity and expiry before publishing any of them, so a token which cannot be read leaves the credential untouched instead of pairing a new token with an old identity.
* `ServiceCredential.ExpiresOn` and `ServiceCredential.Did`, and `AccessTokenCredential.ExpiresOn` and `AccessTokenCredential.Did`, are now read under the lock their values are written under.
* A service token carrying no audience is now rejected with `ArgumentException` rather than `InvalidOperationException`.
* `AtProtoCredential.TryCreate()` now rejects a `ClaimsIdentity` whose `did` claim disagrees with the subject of its access token, and requires the service to be an absolute http or https `Uri`.
* An empty or whitespace `DPoP-Nonce` response header is no longer treated as a nonce to rotate to, which could throw whilst handling a response or discard a working nonce.
* `DPoPRefreshCredential` and `DPoPRevokeCredentials` no longer build a DPoP proof token factory on every request.
* `AccessCredentials.ExtractJwtProperties()` is no longer exposed as a protected member.
* `AtProtoHttpClient` no longer disposes the HTTP handler it shares between requests, which left every request after the first on an instance throwing `ObjectDisposedException`.
* Request headers supplied to an individual `AtProtoHttpClient` call are now sent with that request. Previously only headers configured on the client were sent, which silently dropped the headers passed to methods such as `BlueskyAgent.GetFeed()`.
* A header collection supplied to an `AtProtoHttpClient` call is no longer modified, so a collection reused across calls no longer accumulates the headers configured on the client.
* A header supplied for an individual call now replaces the one configured on the client rather than both being sent.
* A failed `Login()` no longer leaves background token refresh stopped for the session it did not replace. A login which could not resolve a PDS, or whose
  issued access token could not be validated, left the agent holding its existing credentials with nothing left to refresh them, and the session then expired.
* A failed `Logout()` no longer leaves background token refresh stopped for the session it did not end.
* An OAuth `Logout()` whose token revocation fails now discards the agent credentials, as a username and password logout already did. The agent previously
  went on reporting itself as authenticated, and refreshing, against a session the caller had asked it to end.
* Disposing an agent now clears the credentials it is holding, so a live access token and refresh token are not left reachable through a disposed agent.
* `AtProtoAgent` no longer throws `ObjectDisposedException` from its credential refresh semaphore when it is disposed during a refresh.
* `DPoPAccessCredentials` now reuses its DPoP proof token factory instead of importing the proof key on every request.
* `OAuthClient` now reuses its DPoP proof token factory when refreshing credentials instead of importing the proof key on every request it makes.
* `OAuthClient` now rejects an access token whose `sub` is missing or is not a DID, rather than letting it escape as an `ArgumentException` when the credential is built.
* `OAuthClient` now rejects a login whose token response is not of type `DPoP`, so a token which is not bound to the proof key is no longer stored as though it were.
* Restoring `OAuthClient.State` now rejects an expected authority or expected service which is not an absolute http or https uri. The expected authority is what an issued token's `iss` is checked against, so tampered state can no longer widen that check.
* `OAuthClient` no longer replaces the proof key, expected authority and expected service of a login in progress when a subsequent call to `BuildOAuth2LoginUri()` is rejected or fails to prepare.
* A failed login now clears all of the `OAuthClient` login state rather than just the proof key, so the next call reports that there is no login in progress instead of a missing proof key.
* `OAuthClient` now enumerates the scopes it is passed once, so a sequence which can only be enumerated once is handled correctly.
* `OAuthClient` now logs a warning for each requested scope the authorization server did not grant.
* `AtProtoJetstream` now reads each connection on the socket it was opened for, so reconnecting no longer leaves the previous receive loop reading the new connection alongside the new one and tearing messages in half between them.
* `AtProtoJetstream` now raises `ConnectionStateChanged` when a connection is lost without a close handshake, rather than ending its receive loop silently.
* `AtProtoJetstream` now serialises writes to the underlying WebSocket, which allows only one at a time.
* `AtProtoJetstream.CloseAsync()` now works against a single socket, so a concurrent reconnection cannot leave it aborting one socket having inspected another.
* `AtProtoJetstream.MessageLastReceived` and `AtProtoJetstream.DisconnectedGracefully` are now published to the threads which read them.
* Trimming and AOT suppressions which never reached the IL trimmer have been corrected, so `idunno.AtProto` and `idunno.Bluesky` now trim and publish as native AOT without warnings.
* `AtProtoJetstream` connection state change events are now raised outside the lock which guards its filters and outside the semaphore which serialises connections, so a handler which sets a filter or reconnects no longer deadlocks.
* `AtProtoJetstream.CloseAsync()` now abandons the close handshake once `JetstreamOptions.CloseTimeout` expires, instead of waiting indefinitely for a server which never answers it.
* `AtProtoJetstream` now truncates a message to 1024 characters before logging it, instead of writing the whole of a remote message to the log.
* `AtProtoJetstream` no longer throws when an event names a payload it does not carry.
* `AtProtoJetstream` no longer counts a single connection failure twice in its `total_connections_failed` metric.
* `AtProtoJetstream` no longer throws `ObjectDisposedException` from its connection semaphore when it is disposed during a connection attempt.
* `AtProtoJetstream` now replaces its WebSocket whenever the previous one has been connected, rather than only when it reached `Aborted` or `Closed`. A close which did not complete left a socket in `CloseSent` or `CloseReceived`, which was then reused, and a `ClientWebSocket` can only be connected once, so every subsequent reconnection failed for the lifetime of the jetstream.
* `AtProtoJetstream.CloseAsync()` now aborts the socket when the close handshake is cancelled or throws, rather than leaving a half closed socket behind.
* `AtProtoJetstream` now closes the connection when a message is abandoned because it exceeded the maximum message size or arrived as too many consecutive empty fragments. The remainder of the abandoned message is still queued on the socket and cannot be skipped, so reading on returned its tail as though it were a message of its own.
* `AtProtoJetstream` now resets `DisconnectedGracefully` when it connects, so a new connection no longer reports how the connection before it ended.
* The `AtProtoJetstreamBuilder` properties which correspond to a `Set` or `With` method now apply the same validation as the method, rather than accepting `null` or an out of range value which then failed, or silently misbehaved, when the jetstream was built.
* An `HttpContent` request body supplied by the caller is no longer disposed by the client, and is buffered so that it survives a DPoP nonce retry.
* A failed background credential refresh now schedules a retry even when the refresh timer had not been created yet, which previously ended background refresh for the lifetime of the agent.
* The refresh token replay check now remembers the last few exchanged tokens rather than only the most recent one.
* Exchanged refresh tokens are now forgotten when the session ends, so they are not retained for the lifetime of the agent.
* `DPoPAccessCredentials` and `DPoPRefreshCredential` now read their token once when signing a request, so the DPoP proof and the authorization header always carry the same token.
* `DPoPRefreshCredential` now stores an absent DPoP nonce as an empty string rather than leaving the non-nullable `DPoPNonce` property returning `null`.
* `DPoPRevokeCredentials` now throws an `ArgumentNullException` rather than a `NullReferenceException` when constructed with `null`.
* OAuth access token validation now matches `atproto` as a discrete entry in the `scope` claim rather than as a substring.
* OAuth access token validation now throws an `OAuthException` rather than an `ArgumentException` when the token has no `scope` claim.
* OAuth access token validation no longer throws an `ArgumentOutOfRangeException` in time zones east of UTC when the token has no `nbf` or `exp` claim.
* OAuth access token lifetimes are now validated with a clock skew allowance, configurable through the new `OAuthOptions.ClockSkew` property.
* The log message written when an OAuth access token has an unexpected issuer no longer reports the actual and expected authorities the wrong way around.
* `OAuthLoginState.GetHashCode()` now derives the hash code from the contents of `ExtraProperties`, matching `Equals()`.
* `did:web` DIDs are now resolved only when they meet the restrictions AT Protocol places on the method.
* `ResolvePds()` now rejects an `#atproto_pds` service endpoint which is neither `https`, nor `http` to a loopback address.
* The background credential refresh timer no longer throws an `ArgumentException` when an access token expires in exactly sixty seconds. The refresh
  interval subtracts a minute from the expiry, which at exactly sixty seconds left an interval of zero, a value `System.Timers.Timer` rejects.
* `Label`, `SelfLabel` and `CreateModerationReport()` now measure their lexicon `maxLength` limits in UTF-8 bytes rather than in UTF-16 characters,
  matching `com.atproto.label.defs` and `com.atproto.moderation.createReport`. A UTF-8 byte count is never smaller than the UTF-16 character count, so
  the previous checks were too permissive for non-ASCII values and accepted text the server rejects.
* `CreateModerationReport()` now also rejects a `reason` longer than 2,000 graphemes, the `maxGraphemes` limit in
  `com.atproto.moderation.createReport`, which was never checked.
* `AtProtoAgent.Logout()` now revokes OAuth credentials rather than always failing. The revocation credentials rejected the empty DPoP nonce every
  revocation necessarily starts with, so an `ArgumentException` was thrown before any request was made to the authorization server, leaving access and
  refresh tokens live until they expired.
* The `AtProtoAgent` constructors which take an `IHttpClientFactory` now keep the `AtProtoAgentOptions` they are given. Previously the options were
  discarded, so an agent created through dependency injection behaved as if no options had been supplied. Amongst other things this left `OAuthOptions`
  unset, which made logging out of an OAuth session throw.
* `AtProtoJetstreamBuilder.Build()` now passes the `IMeterFactory` given to `WithMeterFactory()` to the jetstream it builds. Previously it was
  discarded, so jetstream metrics were published through the shared static meter instead of the application's meter factory.
* A jetstream built by `AtProtoJetstreamBuilder` now uses compression by default, matching the default on `JetstreamOptions`. Previously building a
  jetstream, rather than constructing one, silently turned compression off unless `UseCompression(true)` was called.
* The response body is now buffered, up to `MaximumResponseSize` bytes, before an `OnResponseReceived` handler is called. Requests are made with
  `HttpCompletionOption.ResponseHeadersRead`, so the handler was previously given an unbuffered network stream and a handler which read it allocated
  whatever the service chose to send, bypassing `MaximumResponseSize` entirely. A response larger than the limit is now rejected as `ResponseTooLarge`
  without the handler being called. Responses are not buffered when no handler has been attached.
* `AtProtoHttpClient.OnSendingRequest` and `AtProtoHttpClient.OnResponseReceived` can now be set. Both were documented as settable but only had a
  getter, so neither handler could be attached through the non-generic client at all. Setting either to `null` now throws an `ArgumentNullException`
  rather than leaving the client in a state where sending a request would throw a `NullReferenceException`.
* Reading a response body no longer throws from `ArrayPool` when `MaximumResponseSize` is set above 1GB. The read buffer was doubled in `int`
  arithmetic, which overflowed to a negative length rather than stopping at `MaximumResponseSize`, so an over-large response threw instead of being
  reported as `ResponseTooLarge`.
* A jetstream now limits how far a compressed message is allowed to expand. `JetstreamOptions.MaxMessageSize` was only applied to the compressed frame
  as it arrived, and decompression was left at its own 2GB default, so a small frame could declare and expand to hundreds of megabytes. A 24KB frame
  expanding to 768MB was enough to exhaust a client. The limit is now applied to the decompressed message, and a message which exceeds it is dropped in
  the same way as one which cannot be decompressed.
* A jetstream configured with `UseCompression` set to `false` now delivers the messages it receives. The receive loop copied each message out of an
  empty buffer rather than out of the message it had just read, so every uncompressed message arrived as a run of zero bytes and failed to parse,
  and a message larger than `JetstreamOptions.BufferSize` threw instead.
* A jetstream now sends the maximum message size to the server under the name the server expects. The `maximumMessageSizeBytes` query string parameter
  does not exist, the parameter is `maxMessageSizeBytes`, so the server applied no limit at all. The value sent is now `MaxMessageSize` rather than
  `BufferSize`, which is the size of the blocks a message is read in rather than a limit on the message itself.
* Reading a message from a web socket now gives up on a message made up of empty fragments. An empty fragment adds nothing to the message being
  assembled, so the maximum message size could never bring the read to an end, and a peer which sent them endlessly held the read loop for as long as
  it cared to. A message which closes part way through is now abandoned as well, rather than being handed to the caller as if it had ended there.
* `AtProtoJetstream.DisconnectedGracefully` is now `true` when the server closed the connection and the jetstream completed the close by replying to
  it. Previously it was set to `false`, which is the value for a connection which was dropped, so the two could not be told apart.
* `AtProtoJetstream.ConnectAsync()` now serialises connection attempts. Callers which arrived together both reached the underlying web socket's
  connect, where the second threw, and could each start a receive loop reading the same socket. A caller which arrives whilst a connection attempt is
  in progress now waits for it, and returns without doing anything if it left the jetstream connected.
* `AtProtoJetstream.DidFilter` and `AtProtoJetstream.CollectionFilter` now throw `ArgumentNullException` when set to `null`, are updated under a lock,
  and are copied under that lock when the filters are sent to the server, so the server is sent a consistent pair of filters rather than one from
  before a concurrent update and one from after it.
* `AtProtoServer.ApplyWrites()` now throws an `ArgumentException` when an operation is not a `CreateOperation`, `UpdateOperation` or `DeleteOperation`, or when its record value cannot be serialized, rather than silently dropping the operation from the batch.
* `ListRecords()` now skips and logs a record it cannot deserialize, rather than failing the entire page, and no longer throws a `NullReferenceException` when the service returns a null `records` collection or a null record within it.
* `UploadBlob()` now validates the mime type with `MediaTypeHeaderValue.TryParse()` and sends the parsed value, rejecting mime types containing control characters and accepting well formed values with surrounding whitespace which previously threw a `FormatException`.
* The `PutRecord()` overload which takes an `AtProtoRepositoryRecord<TRecord>` and a `JsonSerializerOptions` now sends the record's `Cid` as `swapRecord` rather than as `swapCommit`. A record CID never matches a commit CID, so the compare-and-swap that overload performed could never succeed.
* `ListRecords()` now calls `com.atproto.repo.listRecords`, matching the casing in the lexicon.
* The exception thrown when `limit` is out of range now reports the supplied value rather than the literal text `{limit}`.
* Responses are now deserialized with `RespectNullableAnnotations` enabled, so a property declared non-nullable which the service sends as `null` fails deserialization rather than leaving a `null` in a non-nullable member.
* `ApplyWrites()` no longer throws a `NullReferenceException` when the service omits the `results` collection or sends it as `null`.
* `UploadBlob()` and `DescribeRepo()` now use the same `JsonSerializerOptions` as every other endpoint, rather than the source generation context's own options.
* `QueryLabels()` now skips and logs a `null` entry inside an otherwise well formed `labels` collection rather than handing that `null` to the caller. Neither
  `JsonRequired` nor `RespectNullableAnnotations` applies to a collection's element type.
* Disposing an `AtProtoJetstream` whilst a compressed message was being decompressed could free the zstd decompression context underneath the native
  call reading it. The decompressor is now disposed under the same lock the receive loop decompresses under, and a receive loop which finds the
  jetstream disposed abandons the message and exits rather than decompressing into freed memory.
* An `options_update` message now names the DID filter `wantedDids`, the name a jetstream reads. The camel case naming policy produced `wantedDIDs`,
  which a server matching property names exactly would read as no DID filter at all, subscribing the connection to every DID.
* `AtJetstreamEvent.Did`, `AtJetstreamCommit.Collection`, `AtJetstreamCommit.Rev`, `AtJetstreamCommit.RKey`, `AtJetstreamAccount.Did`,
  `AtJetStreamIdentity.Did`, `AtJetstreamAccountEvent.Account`, `AtJetstreamCommitEvent.Commit` and `AtJetstreamIdentityEvent.Identity` now reject an
  explicit JSON `null`. Marking a property required makes the serializer insist the property is present, not that its value is not `null`, so a message
  carrying an explicit `null` left a `null` behind a non-nullable annotation.
* A jetstream receive loop which fails repeatedly now backs off between attempts and gives up after sixteen consecutive failures, rather than spinning
  on a socket which cannot be read from.
* Disposing an `AtProtoJetstream` now waits, bounded by `JetstreamOptions.CloseTimeout`, for an in-flight connection attempt to finish before disposing
  the `HttpClient` and service provider that attempt is using.
* `AtProtoJetstream.MessageLastReceived` is now reset when the jetstream connects, so a reconnection no longer reports a timestamp from the connection
  before it.
* Text taken from a server is now stripped of control characters before it is logged, as well as being truncated, so a hostile message cannot forge
  entries in a plain text log.
* Deriving a typed event from an `AtJetstreamEvent` now carries over any extension data other than the key it consumed, rather than dropping properties
  a newer jetstream sends.
* `AtProtoJetstream.ConnectAsync()` now throws an `ArgumentException` for a relative URI, or one whose scheme is not `ws`, `wss`, `http` or `https`,
  and logs a warning when connecting without transport security.
* `JetstreamOptions.Dictionary` and `AtProtoJetstreamBuilder.CompressionDictionary` now copy the array they are given and the array they return, so a
  caller holding a reference cannot change a compression dictionary whilst native code is reading it.
* Corrected the documentation for `AtProtoJetstreamBuilder.CollectionsToFilterOn`, which described itself as a collection of DIDs, and the return
  documentation on both `AtProtoJetstreamBuilder.FilterTo()` overloads.
* Passing error mappers to an `AtProtoHttpClient` no longer adds the base error mapper to the caller's list. The list was mutated in place, so a caller
  which reused it across clients accumulated duplicate mappers, and a caller which passed a read only list got a `NotSupportedException`.
* Copying an `AtErrorDetail` no longer shares its `ExtensionData` dictionary with the original, so mapping an error to a typed error and then adding to
  either dictionary no longer changes the other.
* An error body which cannot be deserialized because of a serialization misconfiguration is now logged rather than silently discarded. The error is
  still reported with its raw content.

#### idunno.AtProto.OAuthCallback

* `CallbackServer` now binds Kestrel to the loopback adapter explicitly and ignores ambient configuration. `WebApplication.CreateBuilder()` reads
  `appsettings.json` from the current working directory, environment variables and the command line, and a `Kestrel:Endpoints` section found there
  replaced the loopback address the server configured, silently moving the server which receives OAuth authorization codes onto an externally
  reachable interface whilst `CallbackServer.Uri` continued to report loopback. Host filtering did not contain this, as it only inspects the `Host`
  header, which any client can set to `127.0.0.1`.
* `CallbackServer.WaitForCallbackAsync()` now completes when the supplied `CancellationToken` is cancelled. Previously the timeout was implemented by
  awaiting `Task.Delay(timeout, cancellationToken)`, which throws when the token is cancelled, so the code which cancelled the returned task was never
  reached and the caller waited forever.
* `CallbackServer.WaitForCallbackAsync()` no longer completes whilst the response to the callback is still being written, and no longer runs the
  waiting caller's continuations on the request thread. A caller which did any blocking work when its callback arrived stalled the page the browser was
  waiting on.
* `CallbackServer` now surfaces a failure to start, rather than discarding the task returned by `RunAsync()`. If the port was taken between
  `GetRandomUnusedPort()` returning it and the server binding to it the instance appeared to construct correctly but was dead, and callers waited for a
  callback which could never arrive.
* Disposing a `CallbackServer` now completes any pending `WaitForCallbackAsync()` task with an `ObjectDisposedException` instead of leaving it pending
  forever, and calling `WaitForCallbackAsync()` on a disposed server now throws `ObjectDisposedException`.
* `CallbackServer` now validates its `port` and `timeoutInSeconds` arguments. A `timeoutInSeconds` large enough to overflow the millisecond conversion
  previously threw on a background thread where the exception could not be observed.
* Repeated calls to `CallbackServer.WaitForCallbackAsync()` no longer start an additional timer for each call.
* `CallbackServer` now sends `Referrer-Policy: no-referrer` and `Cache-Control: no-store` with every response, keeping the authorization code in the callback URL out of `Referer` headers and browser caches.
* `CallbackServer` responses now declare `charset=utf-8` rather than leaving the encoding to the browser.
* Repeated calls to `CallbackServer.WaitForCallbackAsync()` no longer leak a `CancellationTokenSource` when the supplied `CancellationToken` was already cancelled.
* Disposing a `CallbackServer` without ever calling `WaitForCallbackAsync()` no longer raises a `TaskScheduler.UnobservedTaskException`.
* `CallbackServer` now listens on, and accepts requests addressed to, the IPv6 loopback address and `localhost` as well as `127.0.0.1`.
* `CallbackServer` now only treats a request as the callback when it carries a `code`, `state` or `error` query string parameter and, where the browser
  says so through `Sec-Fetch-Dest`, is a top level navigation. The callback is single shot, so any page the user happened to be visiting during a login
  could previously consume it with a cross site request to the loopback address, leaving the redirect which actually carried the authorization code to
  arrive after the wait had already finished. A request with no query string is now rejected rather than answered with the success page.
* `CallbackServer` now rejects a `path` containing a character which does not mean the same thing in a route pattern and in a URI. `{`, `}` and `*` were
  read as a route parameter or a catch all, and `?`, `#` or a space made `CallbackServer.Uri` describe something other than the route which was mapped.
* `CallbackServer` now answers every method other than `GET` with `405 Method Not Allowed`, as its documentation said. Only `POST` did so previously, and
  `PUT`, `DELETE`, `PATCH` and `HEAD` fell through to a `400 Bad Request`.
* `CallbackServer.GetRandomUnusedPort()` now returns a port which is free on both loopback families. It only checked IPv4, but the server binds both, so a
  port already taken on IPv6 stopped the server from starting.
* `CallbackServer` now sends `X-Content-Type-Options: nosniff` with every response.
* `CallbackServer` no longer throws an `InvalidOperationException` over the original failure when writing the callback response fails after the response
  has started.
* `CallbackServer` now renders a failure page, rather than the success page, when a callback arrives without an authorization code. A user who denied
  consent was previously told the login had completed.
* `CallbackServer` now rejects a `path` which a `Uri` resolves away, such as one containing a `.` or `..` segment. `CallbackServer.Uri` described a
  different address from the route which was mapped, so the redirect arrived to find nothing listening for it.
* `CallbackServer` now releases the timeout registration on the caller's `CancellationToken` once a callback has arrived, rather than leaving the server
  rooted to a long lived token until it is disposed.
* `CallbackServer` no longer logs that it is awaiting a callback with a timeout it will not use when `WaitForCallbackAsync()` is called a second time.

#### idunno.Bluesky

* `NotificationAllowedFrom`, `ChatNotificationsFrom`, `LimitTo` and `AgeAssuranceStatus` now deserialize a value the library does not recognize to
  their new `Unknown` member rather than throwing. Each of these is an open list of known values decided by the service, so a value added upstream
  previously made the entire preferences or age assurance response fail to deserialize. `Unknown` cannot be sent back to the service.
* `Feed.GeneratorFeed.Uri` is now marked as required for serialization, so a feed which omits its `uri` is rejected rather than deserializing to a
  null in a non-nullable property. `app.bsky.feed.describeFeedGenerator` requires `uri` on every feed it returns.
* Reading a conversation whose `members` collection is empty no longer throws. `chat.bsky.convo.defs#convoView` places no lower bound on `members`,
  but `ConversationView` rejected an empty collection from inside its JSON constructor, so a valid response threw out of deserialization.
* `Chat.Actor.Declaration.AllowIncoming` is now marked as required for serialization, so a declaration record which omits it is rejected rather than
  deserializing to a null in a non-nullable property. The same applies to `Chat.ConversationAvailability.CanChat`.
* `BlueskyAgent.CreateGroup()` and `BlueskyServer.CreateGroup()` now reject an empty group name, which `chat.bsky.group.createGroup` disallows,
  rather than sending it to the service. They now throw an `ArgumentException` rather than an `ArgumentNullException` when the name is null.
* `BlueskyAgent.GetJoinGroupLinkPreviews()` and `BlueskyServer.GetJoinGroupLinkPreviews()` now reject a null or empty join link code with an
  `ArgumentException` naming the `codes` parameter, rather than failing while building the query string.
* The chat group request models now copy the collection of members they are given, so a change to the caller's collection can no longer alter a
  request after it has been validated.
* `BlueskyAgent.DeleteLike()` now works. The `AtUri` overload required a like record uri, then looked that uri up as a post, so it could
  never find the like to delete; the `StrongReference` overload passed a post uri into it and always threw an `ArgumentOutOfRangeException`.
  Both overloads now accept either a post uri or a like record uri and resolve the like accordingly, matching `DeleteRepost()`. A uri which is
  neither now throws an `ArgumentException` naming both accepted collections rather than an `ArgumentOutOfRangeException`.
* The notification and chat preference responses, and the notification response itself, now reject a response which omits a property the
  lexicon declares required, rather than silently deserializing it as null. A missing `preferences` previously surfaced as a failed result
  carrying an OK status code and no error detail, and a notification missing its `uri`, `cid`, `author`, `reason` or `record` was handed to
  the caller with those properties null.
* `PostBuilder.Equals()` no longer throws an `InvalidOperationException` when the builder it is comparing against is being mutated
  on another thread. It took its own lock but read the other builder's images, gallery images and gate rules without taking that
  builder's lock. Both builders are now snapshotted under their own locks and compared outside them.
* `MessageInput.Text` now validates the maximum message length when it is assigned in an object initializer or a `with` expression, rather than only in the constructor.
* `EmbeddedGallery` can now deserialize a gallery containing more than `Maximum.GalleryItems` items, or no items at all. The authoring limit is a client
  limit, not a schema limit, so applying it when reading rejected galleries the service is entitled to send.
* `EmbeddedGallery` copied with a `with` expression no longer shares its items with the instance it was copied from.
* `EmbeddedGallery.Add()` now rejects a null item, an item with no image and an item whose image is not an image MIME type before it checks the maximum
  number of items, so the same validation applies whether items are supplied to a constructor or added afterwards.
* `EmbeddedGallery.Items`, `Gallery.View.Items`, `EmbeddedImagesView.Images`, `EmbeddedVideo.Captions`, `External.View.Labels`,
  `External.View.AssociatedRefs`, `External.View.AssociatedProfiles`, `External.Properties.AssociatedRefs` and `ViewRecord.Labels` and `ViewRecord.Embeds`
  now take a defensive copy of the collection they are given, so the caller can no longer change them afterwards.
* `ViewRecord.StrongReference` is now derived from the current `Uri` and `Cid` rather than being built once in the constructor and stored, so a record
  copied with a `with` expression which changes either no longer points at the record the original came from.
* `AspectRatio.Width` and `AspectRatio.Height` now validate that they are at least 1, as the lexicon declares, when assigned in an object initializer or a
  `with` expression, rather than only in the constructor.
* `Gallery.ViewImage` no longer requires its thumbnail and full size URIs to be absolute. The lexicon does not require it, so a view the service sent
  could fail to deserialize.
* `OpenGraphEmbeddedCardGenerator` and `StandardSiteEmbeddedCardGenerator` now find `meta` and `link` elements whatever order their attributes are in,
  whatever case they are written in, and whether their values are double quoted, single quoted or unquoted. They also HTML decode the values they read,
  so a title containing an entity such as `&amp;` is no longer surfaced with the entity in it.
* `StandardSiteEmbeddedCardGenerator` now asks for `text/plain` when reading `/.well-known/site.standard.publication`.
* `GalleryImage`, `EmbeddedImage`, `EmbeddedImageView`, `EmbeddedRecord`, `EmbeddedRecordView`, `EmbeddedRecordWithMediaView`, `EmbeddedImagesView`,
  `EmbeddedVideo.Caption`, `EmbeddedVideoView` and `ViewRecord` now reject null arguments rather than storing a null in a property their callers may
  assume is never null.
* The polymorphic type discriminators on `EmbeddedBase` and `EmbeddedView` now use the constants in `EmbeddedRecordTypeDiscriminators` and
  `EmbeddedViewTypeDiscriminators` rather than repeating the NSIDs as literals.
* `EmbeddedViewTypeDiscriminators.EmbedViewBlocked` and `EmbeddedViewTypeDiscriminators.EmbedViewDetached` are now `app.bsky.embed.record#viewBlocked`
  and `app.bsky.embed.record#viewDetached`, as the lexicon declares, rather than `#Blocked` and `#Detached`. A blocked or detached embedded record
  never deserialized into `Embed.ViewBlocked` or `Embed.ViewDetached` before.
* `Embed.ViewBlocked`, `Embed.ViewDetached` and `Embed.ViewNotFound` can now be deserialized. None of them declared a `[JsonConstructor]`, so the first
  blocked, detached or not found record view to arrive threw a `NotSupportedException` which failed the whole response it arrived in.
* `Embed.ViewBlocked.BlockedAuthor` now reads and writes `author` rather than `blockedAuthor`, as the lexicon declares.
* `StarterPackViewBasic.StrongReference` is now derived from the current `Uri` and `Cid` rather than being built once in the constructor and stored, so a
  view copied with a `with` expression which changes either no longer points at the record the original came from.
* `BlueskyServer.GetActorStarterPacks()` now validates `limit` against the 1 to 100 range the lexicon declares, matching every other graph endpoint,
  rather than sending it on and letting the service answer with an opaque error.
* `BlueskyAgent.AddToList()` now checks that the uri it is given points at a list, so a list item can no longer be created against any other collection.
* `BlueskyAgent.DeleteReferenceListOptOut()` now validates its arguments before checking whether the agent is authenticated, so an unauthenticated caller
  passing a bad uri is told which argument is wrong. The `ArgumentException` it throws now also carries a parameter name.
* `BlueskyAgent.Like(StrongReference, CancellationToken)` now validates the collection of the reference before checking whether the agent is authenticated.
* `BlueskyAgent.Repost()`, `BlueskyAgent.DeleteRepost()` and `BlueskyAgent.DeleteLike()` now name the collections and uris they expected in the errors they
  report. The messages were written without their interpolation prefixes, so the placeholders reached the caller verbatim, and the one thrown by `Repost()`
  named a type which does not exist.
* Corrected the documentation of `BlueskyAgent.UpdateList()`, which declared `ArgumentException` where it throws `ArgumentOutOfRangeException`,
  `BlueskyAgent.DeleteFromList()`, which named the list item collection where it requires the list collection, `BlueskyServer.GetListsWithMembership()`,
  which declared an `ArgumentException` for a non string parameter, and `BlueskyAgent.Like()`, whose remarks pointed at `Repost()`.
* `ConversationView.Members`, `MessageView.Facets` and `MessageView.Reactions` now take defensive copies of the collections assigned in an object initializer or a `with` expression, so a caller can no longer mutate them after the fact. `MessageView.Facets` and `MessageView.Reactions` normalize a `null` to an empty collection, matching the constructor.
* The `embed` parameter on the `MessageView` constructor is now nullable, matching the `Embed` property and the lexicon, which does not require an embed.
* `BlueskyServer.GetJoinGroupLinkPreviews()` now declares `accessCredentials` as non nullable, matching every other chat endpoint and the `ArgumentNullException` it already threw, and checks its arguments before building the query string.
* `AgeAssuranceState` is now registered for JSON source generation, so it can be serialized and deserialized by callers, and rejects a response without a `status` rather than silently reading it as `Unknown`.
* `AgeAssuranceStatus` now serializes as the lowercase values the lexicon declares rather than as its .NET member names.
* `GetTrendingTopics()` now sends the authenticated user as the `viewer` query string parameter, as the lexicon requires, rather than as `did`, and percent encodes it. Follower boosted ranking previously never applied.
* `GetTaggedSuggestions()` now percent encodes parameter keys as well as values, closing a query string injection, and formats parameter values with the invariant culture.
* `GetPostThreadV2()` now accepts `0` for `below` and `branchingFactor`, as the lexicon allows, and validates both in the server layer.
* `GetPopularFeedGenerators()`, `GetSuggestedStarterPacks()`, `GetSuggestedUsers()`, `GetTaggedSuggestions()`, `GetTrendingTopics()` and `GetTrends()` no longer send a trailing `?` when no query string parameters are specified.
* `TrendView.Actors`, `TrendingTopics.Topics` and `TrendingTopics.Suggested` now take defensive copies of the collections they are given.
* A missing `status` in an `app.bsky.unspecced.getAgeAssuranceState` response is now rejected rather than silently read as `Unknown`.
* Corrected the documented maximum for `GetSuggestedStarterPacks()` from 50 to 25, and the summary on `GetAgeAssuranceState()`.
* Labels applied to a labeler are no longer silently discarded when a labeler view is deserialized.
* `GetBookmarks()` no longer sends an empty `cursor` parameter, or a `limit` parameter with no value, when neither is supplied.
* `GetLabelerServices()` and `GetUserSubscribedLabelerServices()` no longer throw an `ArgumentOutOfRangeException` when the actor subscribes to a large number of labelers. `app.bsky.labeler.getServices` sets no maximum on the number of `Did`s it accepts, so no upper bound is imposed.
* `GetLabelerServices()` now names `dids` as the parameter when it rejects an empty collection, rather than an internal variable.
* `GetLabelerServices()` no longer throws a `NullReferenceException` when the request for the actor's preferences fails without returning error detail.
* The `reason` passed to `CreateModerationReport()` is now validated as UTF-8 bytes and graphemes, matching the limits the underlying endpoint enforces.
* `GetLabelerServices()` no longer enumerates the collection of `Did`s it is given more than once.
* Trailing sentence punctuation is no longer swallowed into a link facet extracted by `DefaultFacetExtractor`, and the facet's byte range now matches the trimmed uri.
* Facets extracted by `DefaultFacetExtractor` are now returned in document order rather than grouped by facet type.
* `HashTag` no longer rejects a tag of the maximum allowed length because of the `#` prefix added to its display text.
* `ToString()` on a `PostBuilderFacetFeature` with no text no longer returns `null`.
* The `like` notification preference was missing from `Preferences`, so `SetNotificationPreferences()` silently reset the user's like notification setting on every call.
* `Preferences.StarterPackJoined` serialized as `starterPackJoined` rather than the lexicon's `starterpackJoined`, so the value was dropped on write.
* `FilterablePreference.Include` and `ChatPreference.Include` serialized their enum values in Pascal case rather than the lexicon's lower case.
* `GetNotificationUnreadCount()` sent `seenAt` as a nameless, unescaped query string value, so the API ignored it.
* `ListNotifications()` did not escape `seenAt` when building its query string.
* `Notification.ReasonSubject` was never populated from the API response.
* `Notification.Author` was deserialized as `ProfileViewBasic`, discarding the description, banner, follower counts and other properties the API returns.
* The `contact-match` notification reason was not mapped, falling back to `NotificationReason.Unknown`.
* `Notification.Labels` did not defensively copy the collection passed to it.
* Removed a dead `[JsonPropertyName]` attribute on `Notification.Reason`.
* An unrecognized preference returned by the API lost its `$type` discriminator when deserialized, so a get, modify and `PutPreferences()` cycle silently corrupted every preference type the SDK does not yet know about.
* `ProfileViewBasic` measured `DisplayName` against the maximum byte length using its character length, accepting names the API rejects.
* `Preferences` wrapped the list it was given rather than copying it, so the caller could mutate the collection afterwards.
* `PostInteractionSettingsPreferences.ThreadGateAllowRules` and `PostInteractionSettingsPreferences.PostGateEmbeddingRules` wrapped the collections they were given, so entries could be added past the validated maximum.
* `BlueskyAgent.SetContentVisibility(LabelerDeclaration, string, ContentVisibility, CancellationToken)` did not validate its `declaration` argument, throwing `NullReferenceException` instead of `ArgumentNullException`.
* `Actor.DeclaredAgePreference` and `Actor.VerificationPreferences` were not registered in the source generation context.
* `SearchPostsV2()` sent `embeddedAtUris`, `excludeEmbeddedAtUris`, `replyParentUri` and `threadRootUri` under parameter names the lexicon does not define, so those filters were silently ignored.
* `SearchPostsV2()` sent `allTime` as `until`, losing the flag and corrupting the requested time window.
* `SearchPostsV2()` emitted a dangling `&` in the query string when no query was supplied.
* `BlueskyServer.SearchPosts()` sent `author` as `mentions`, so it filtered on the wrong field and dropped `mentions` when both were supplied.
* `BlueskyServer.GetQuotes()` and `BlueskyServer.SearchPosts()` threw `ArgumentNullException` when called without credentials, although both endpoints allow unauthenticated requests.
* `ThreadViewPost.Replies` could contain `null` entries returned by a service.
* `BlueskyAgent.GetThreadGate()` and `BlueskyAgent.GetPostGate()` always threw, as `AtProtoRepositoryRecord<ThreadGate>` and `AtProtoRepositoryRecord<PostGate>` were not registered for serialization.
* Feed limits are now validated against the `Maximum` constants rather than hard coded values.
* `BlueskyAgent.DeleteFromList(AtUri, Did)` and `BlueskyAgent.DeleteFromList(AtUri, Handle)` now page through the list correctly. The loop which
  searched for the subject never carried the cursor of the previous page forward and never re-read, so removing anyone who was not on the first page of a
  list hung forever rather than returning.
* `BlueskyAgent.DeleteFromList()` now reports a subject which is not in the list as a failed result carrying an `AtErrorDetail`, rather than as a result
  with no status, no value and nothing to diagnose it with.
* `BlueskyServer.GetList()` no longer throws when called without credentials. The endpoint is readable unauthenticated and the parameter was already
  declared nullable.
* `BlueskyServer.GetRelationships()`, `BlueskyServer.GetSuggestedFollowsByActor()` and `BlueskyServer.SearchStarterPacksV2()` now skip and log a `null`
  entry in the collection they return rather than handing it to the caller.
* `BlueskyServer.GetRelationships()` now rejects a `null` entry in `others` with an `ArgumentException` rather than throwing a `NullReferenceException`.
* `BlueskyAgent.Unblock()` no longer logs a failure to resolve a handle, or a user who is not blocked, as a follow failure.
* `PostBuilder.GetHashCode()` no longer returns a different value on every call for an unchanged builder.
* `PostBuilder.Equals()` now compares builder contents rather than collection references, so two builders holding the same content are now equal. It also takes `DisableReplies` and any embedded video into account.
* `PostBuilder.Append()` and `PostBuilder.WithText()` now measure text against the maximum post length in UTF-8 bytes rather than in UTF-16 characters, matching the constructor and the lexicon. Text which is within the character limit but over the byte limit is now rejected instead of producing a post the server refuses.
* `PostBuilder.ToPost()` no longer modifies the builder it was called on, and the returned `Post` no longer shares an image collection with it.
* The embedded card generators now decide a thumbnail's MIME type by sniffing the downloaded content rather than trusting the type declared by the page.
* The embedded card generators now reject an `og:url` whose scheme is not http or https.
* The embedded card generators now read `/.well-known/site.standard.publication` with a 4KB limit rather than the 1MB page limit.
* The embedded card generators now apply the image download limit before writing to the temporary file rather than after.
* The embedded card generators no longer request a thumbnail whose URI scheme is not http or https.
* The embedded card generators now create their temporary file readable only by the current user on Unix.
* The embedded card generators now decode a page using the character set it declares rather than always assuming UTF-8.
* The embedded card generators now throw `ObjectDisposedException` once disposed rather than continuing to make requests.
* `BlueskyAgent.SendMessage()` now rejects an over-long message before extracting facets from it, rather than after scanning it and resolving every handle it mentions.
* `RichText.DefaultFacetExtractor` now resolves each distinct handle mentioned in a piece of text at most once. A handle mentioned more than once, or
  one which does not resolve, caused a separate network round trip for every time it appeared.
* String length checks for various methods were corrected to work on UTF-8 lengths.
* The embedded card generators no longer buffer an entire page or image into memory before applying their size limits.
* `RichText.DefaultFacetExtractor` no longer extracts a mention from an `@` which is not preceded by the start of the text, whitespace or an opening
  parenthesis. An email address in a post, such as `bob@example.com`, was extracted as a mention of the handle `example.com`, which silently mentioned
  and notified whoever holds that handle. This also means that two mentions which are not separated, such as `@alice.example@bob.example`, are now
  read as a single mention, matching the behaviour documented for Bluesky rich text.
* `RichText.DefaultFacetExtractor` no longer abandons the rest of the text when it skips a tag. A tag which was only punctuation, such as `#!`, or one
  longer than the maximum tag length, discarded every hash tag or cash tag which followed it in the post.
* `RichText.DefaultFacetExtractor` now returns the correct byte range and tag value when a hash tag or cash tag is preceded by whitespace other than a
  space, or by an opening parenthesis. Previously only a space was accounted for, so a tag following a tab or a newline produced a facet whose range
  covered the preceding whitespace and whose value retained its `#` prefix, and `($AAPL)` produced a tag of `($AAPL`.
* `RichText.DefaultFacetExtractor` now extracts a single letter cash tag which starts the post text, and throws an `ArgumentNullException` rather than a
  `NullReferenceException` when the text it is given is `null`.
* The regular expressions used by `RichText.DefaultFacetExtractor` now use a one second match timeout rather than five seconds.
* `TypeResolver.JsonTypeInfoResolvers` now returns a read only list. It previously returned the live list, allowing any caller to change how every
  consumer in the process deserializes AT Protocol and Bluesky types.
* `ListConversationRequests()` now sends the `cursor` it is given to the server. It was accepted and documented, but never placed in the query string, so
  every page after the first repeated the first page and a caller paging until the returned cursor was `null` never terminated.
* `Chat.MessageInput` now rejects text longer than `Maximum.MessageLengthInGraphemes` (1,000) as well as text longer than
  `Maximum.MessageLengthInBytes`, matching the `chat.bsky.convo.defs#messageInput` lexicon and the other text fields in the library.
* `EditGroup()` now limits a group name to `Maximum.GroupNameLengthInBytes` (500) and `Maximum.GroupNameLengthInGraphemes` (50), matching the
  `chat.bsky.group.editGroup` lexicon and `CreateGroup()`. It previously allowed names two and a half times longer than the server accepts.
* `BlueskyAgent.GetJoinGroupLinkPreviews()` now throws `AuthenticationRequiredException` when the agent is not authenticated, matching every other chat
  method on the agent.
* `ListConversations()` now returns the cursor the service sent, rather than always returning `null`. Paging conversations returned the first page
  repeatedly, and a caller paging until the cursor was `null` never terminated. It was the only paged chat endpoint which did not return its cursor.
* `AddReaction()` now rejects a reaction longer than `Maximum.ReactionLengthInBytes` (64) UTF-8 bytes.
* Paged readers no longer throw a `NullReferenceException` or `ArgumentNullException` when the service omits a collection or sends it as `null`. `ListNotifications()`, `SearchActors()`, `GetSuggestions()`, `GetProfiles()`, `GetBookmarks()`, `SearchPostsV2()` and `GetTrendingTopics()` now require their collections to be present and non-null.
* A response which returns `200 OK` but cannot be deserialized is no longer reported as a successful empty page. Fifteen readers returned an empty collection alongside the original status code, which left `Succeeded` returning `true`, hiding the failure and silently reporting no results.
* `ListNotifications()` now skips and logs a null notification within a page, rather than throwing a `NullReferenceException`.
* Paged readers now skip and log a null entry within an otherwise well formed collection, rather than handing the `null` to the caller. Twenty nine readers wrapped the collection returned by the service wholesale, and neither `JsonRequired` nor `RespectNullableAnnotations` applies to the element type of a collection.
* A further fifteen readers which returned `200 OK` with a body which could not be deserialized no longer report the failure as a successful empty result. These readers built their empty result with a constructor call, such as `new Timeline()` or `new Followers(subject: null, followers: [], null)`, so were missed when this was first fixed.
* `GetPreferences()` now reports a response which omits its `preferences` collection as a failure, rather than throwing an `ArgumentNullException`.
* `GetLabelerServices()` now reports a response which omits its `views` collection as a failure, rather than returning an empty collection alongside a successful status code.
* `GetNotificationUnreadCount()` no longer reports a failed call as a success carrying a count of `-1`, and `UpdateAllRead()` no longer reports a failed call as a success carrying a count of `0`. See the breaking changes above.
* Eighteen properties across nine types applied `JsonRequired` with the `field:` attribute target rather than `property:`. The attribute landed on the
  compiler generated backing field, where `System.Text.Json` ignores it, so none of those properties were ever actually required. `ChatStatus`,
  `ReplyReference`, `ListConvoRequestsResponse`, `SearchStarterPacksResponse`, `SearchStarterPacksV2Response`, `TrendingTopic`, `TrendView`,
  `GetPostThreadOtherV2Response` and `GetPostThreadV2Response` now use `property:` and reject a response which omits the property.
* `SearchPosts()`, `SearchActorsTypeahead()`, `GetRelationships()` and `ListJoinRequests()` now report a response which omits its collection as a failure.
  The collection is required by the lexicon, but a missing property is not covered by `RespectNullableAnnotations`, which rejects only an explicit `null`,
  so the collection was silently `null`.
* `LabelersPreference` now reports a preference which omits its `labelers` collection as a failure rather than leaving it `null`. Its sibling preference
  types already guarded against this.
* `KnownFollowers` now reports a response which omits its `followers` collection as a failure, rather than throwing an `ArgumentNullException`.
* `EmbeddedImages` no longer throws an `ArgumentOutOfRangeException` when deserializing an empty `images` array. `app.bsky.embed.images` sets no minimum,
  so an empty array is a valid payload. Constructing an `EmbeddedImages` directly still requires at least one image.
* `GetPosts()`, `GetSuggestedStarterPacks()`, `GetSuggestedUsers()`, `GetSuggestions()`, `GetTrends()` and `SendMessageBatch()` now skip and log `null` entries
  inside an otherwise well formed collection rather than handing those `null`s to the caller, matching the paged readers.
* The recommendation identifier returned by `app.bsky.unspecced.getSuggestedUsers` is now read as nullable. It is optional in the lexicon, and a missing
  property is not covered by `RespectNullableAnnotations`, so the member claimed a guarantee the wire format does not give.
* `GetConversationMembers()`, `GetListsWithMembership()`, `GetPopularFeedGenerators()`, `GetStarterPacksWithMembership()`, `GetSuggestedStarterPacks()`,
  `GetTaggedSuggestions()`, `GetTrends()` and `ListActivitySubscriptions()` now report a response which omits its collection as a failure. The collection is
  required by the lexicon, but it is declared as a positional record parameter, where `JsonRequired` has to be applied with the `property:` target to have any
  effect. Without it a missing collection surfaced to the caller as a `NullReferenceException` rather than as a failed result.
* `ListActivitySubscriptions()` now skips and logs `null` entries inside an otherwise well formed `subscriptions` collection rather than handing those `null`s
  to the caller.
* `GetTimeline()` now reports a response which omits its `feed` collection as a failure. The collection is required by the lexicon, but the response type
  declared it as nullable and substituted an empty collection when it was absent, so a malformed response was indistinguishable from an empty timeline.
* `GetConversationLog()`, `GetMessages()`, `ListConversations()`, `GetList()`, `GetFeedGenerators()`, `GetLikes()`, `GetQuotes()`, `GetRepostedBy()`,
  `GetSuggestedFeeds()`, `GetTimeline()`, `SearchPosts()`, `SearchPostsV2()` and `GetPostThreadOtherV2()` now skip and log `null` entries inside their
  collections rather than returning them. Neither `JsonRequired` nor `RespectNullableAnnotations` applies to a collection's element type, so a service could
  place a `null` inside an otherwise well formed collection and it would be handed straight to the caller.
* `UploadVideo()` no longer throws when a `409 already_exists` response carries a `jobId` which is not a usable string. The value comes from the service's
  error extension data and was read with `GetString()!`, so a number, `null`, an array, an object or a blank string threw rather than returning the conflict
  to the caller. Such a response is now logged and the original result is returned.
* `UploadStatus.ReceivedParts` is now a defensive copy. It previously exposed the caller's or the deserializer's own collection through an
  `IReadOnlyCollection<int>`, which could be cast back to `List<int>` and mutated.
* `UploadVideo()` now validates `mimeType` and throws an `ArgumentException` when it is not a valid media type. An invalid value previously reached
  `MediaTypeHeaderValue` and surfaced as an undocumented `FormatException`.
* `StartUpload()` and `UploadVideo()` now measure `mimeType` and `name` in UTF-8 bytes, as the lexicon does, and `StartUpload()` validates `name`, which was
  previously unchecked.
* Removed `image/svg+xml` from the MIME types a draft's embedded images may be uploaded as. Bluesky does not accept SVG images, and an SVG is an active content format.
* `BlueskyServer.UpdateDraft()` now reports success. It declared its response as `CreateDraftResponse` while the endpoint returns no body, so a successful
  update deserialized to `null` and surfaced as a failure.
* `BlueskyServer.GetDrafts()` now escapes `cursor` before placing it in the query string. A cursor containing a reserved character was sent unescaped and
  truncated or corrupted the request.
* `BlueskyServer.DeleteDraft()` no longer sends the draft id in the query string as well as the request body. The lexicon declares the id as an input body
  property only.
* `DraftPost.Text` now validates its value in all cases. Validation was skipped entirely when the post carried an image or a video, so an over-length or
  empty text was accepted.
* `BlueskyAgent.Post()` no longer throws an `ArgumentOutOfRangeException` when a draft post carries an empty `EmbedExternals` or `EmbedRecords` collection.
  Both were indexed after a null check alone.
* A draft's embedded external link is no longer posted with its URI as the card title and description. The lexicon exposes only a `uri`, so both are now
  empty.
* The logging scope `BlueskyAgent.Post()` creates for a draft is now applied. Its `IDisposable` was discarded, so the scope ended immediately and the
  enclosed log entries carried none of its state.
* A draft's embedded video is now uploaded with a media type derived from the file extension rather than a hard coded `video/mp4`.
* The video processing poll in `BlueskyAgent.Post()` now honours its `CancellationToken`. It previously exited the loop silently on cancellation and
  continued as if the upload had completed.
* A `Draft` no longer rejects an empty `Langs`, `PostGateEmbeddingRules` or `ThreadGateAllowRules` collection. The lexicon declares no minimum for any of
  them.
* `BlueskyAgent.Post()` now numbers the posts in its validation exceptions and log entries from zero rather than one.
* `Draft`, `DraftPost`, `DraftEmbedCaption` and `DraftEmbedLocalRef` now measure their string properties in UTF-8 bytes, as the lexicon does, rather than in
  UTF-16 characters.
* `ThreadViewPreference` now reads and writes its sorting mode under the `sort` property name the lexicon declares. It previously used `sortingMode`, so a
  sorting mode set through this library was never applied, and one set anywhere else was silently discarded on the next write.
* `ThreadSortingMode` now includes `Hotness`, which the lexicon has declared since the thread sorting modes were expanded.
* `ContentLabelPreference`, `SavedFeed`, `MutedWord` and `ThreadViewPreference` now keep the value the service sent for each of their open union
  properties verbatim, so a value this library does not recognize survives the read, modify and write cycle `putPreferences` requires rather than being
  discarded. `putPreferences` replaces the entire preference set, so discarding a value silently corrupted the preferences it was not asked to change.
* The pronoun limits in `Maximum` are now the 200 bytes and 20 graphemes the lexicon declares, rather than the description limits of 2560 and 256 they
  were copied from.
* `BlueskyAgent.GetSuggestions()`, `SearchActors()` and `SearchActorsTypeahead()` now send the limit they document when none is supplied. The limit was
  interpolated from a variable which was never assigned, so the query string carried no limit at all and the service applied its own default.
* `BlueskyAgent.GetSuggestions()` and `SearchActors()` no longer send an empty `cursor` parameter when no cursor is supplied.
* The content visibility declaration methods on `BlueskyAgent` now use `CollectionNsid.ContentVisibilityDeclaration` rather than five copies of a string
  literal.
* `BlueskyServer.PutPreferences()` now validates that the preferences it is given are not null, and the agent overloads now reject an empty collection,
  which they already documented.
* `StatusView` now exposes the `isDisabled` property the lexicon declares.
* `Status.DurationMinutes` now rejects a duration below the lexicon minimum of one minute.
* `ProfileViewBasic.SelfLabels` and the `VerificationState` status properties are now projected from the values their record currently holds, rather than
  snapshotted in the constructor, so they are no longer stale after a `with` expression changes the values they are derived from.
* `KnownFollowers`, `MutedWordPreferences`, `HiddenPostsPreferences`, `SavedFeedPreferencesV2`, `SavedFeedsPreference`, `ProfileViewBasic`, `StatusView` and
  `VerificationState` now take a defensive copy of the collections they are given, and validate them, whichever way the collection is set.
* `InterestsPreference.Tags` and the `Status`, `ViewerState` and `ProfileAssociatedGerm` properties now validate whatever is assigned to them, rather than
  only what is passed to the constructor.
* The `Blocking` and `BlockedBy` documentation on `ViewerState` was the wrong way round, and `BlockingByList` described muting rather than blocking.
* `ApproveJoinGroupRequest()` mapped the errors on its result a second time. The mapping is already applied by the client, so the extra call was
  redundant.

## 6.0.0 - 2026-09-05

### ➕ Added

#### idunno.Bluesky

* Added support for opt-ing out of a reference list (typically a starter pack), via `BlueskyAgent.CreateReferenceListOptOut`. `ListReferenceListOptOuts` allow
  for enumeration of an authenticated user's opt-outs, and `DeleteReferenceListOptOut` allows the deletion of the opt-out. Bluesky allows multiple optout
  records for the same list. If another opt-out record for the list still exists after deletion the opt-out remains in effect. See [APP-2933: implement reference-list opt-outs in AppView](https://github.com/bluesky-social/atproto/pull/5461).

  To check if the authenticated user has opted out of a reference list, you use `agent.GetList`, then check `List.Viewer?.ReferenceListOptOut != null`.

  As a list owner you can check if a user has opted out of your reference list by calling `agent.GetList`, then checking `List.Viewer?.ReferenceListOptOut`. If the user has opted out,
  the `ReferenceListOptOut` property will be non-null with a value of `true`. For example:
  ```c#
  var myListResult = await agent.GetList(myList, cancellationToken: cancellationToken);
  var optedOutUsers = from item in myListResult.Result
                      where item.SubjectOptedOut is not null && item.SubjectOptedOut.Value
                      select item.Subject;
  ```
* `ListBlock` has been added in the `idunno.Bluesky.Graph` namespace, representing a block relationship against an entire list of accounts (actors).
* Added `Actor.ProfileAssociatedActivitySubscription` and the known values `AllowSubscriptionsKnownValues`. This appears in the lexicon, but does not current seem to be used anywhere.
* Added gallery support to Draft posts, via `Draft.EmbeddedGallery`.
* Added optional `UpdatedAt` property to `Actor.InterestsPreference`, which indicates when the account owner last updated their interests. See [Add updatedAt to base prefs lexicon- #43](https://github.com/bluesky-social/bsky/pull/43/)
* Added `Preferences.Interests` property, which is an `InterestsPreference` instance, which in turn allows for a new `UpdatedAt` property.
* Added `Preferences.LiveEventPreferences` property, which is a `LiveEventPreferences` instance.

### ⚠️ Breaking Changes

#### idunno.Bluesky

* Namespace changes to match the lexicon:
  * `BlueskyList` been renamed to `List` and has moved namespaces from `idunno.Bluesky.Record` to `idunno.Bluesky.Graph`.
  * `BlueskyListItem` has been renamed to `ListItem` and has moved namespaces from `idunno.Bluesky.Record` to `idunno.Bluesky.Graph`.
  * `Block` has moved namespaces from `idunno.Bluesky.Record` to `idunno.Bluesky.Graph`.
  * `Follow` has moved namespaces from `idunno.Bluesky.Record` to `idunno.Bluesky.Graph`.
  * `StarterPack` has moved namespaces from `idunno.Bluesky.Record` to `idunno.Bluesky.Graph`.
  * `Verification` has moved namespaces from `idunno.Bluesky.Record` to `idunno.Bluesky.Graph`.
  * `Record.Like` has been moved to `Feed.Like` to match the lexicon definition.
  * `Record.Repost` has been moved to `Feed.Repost` to match the lexicon definition.
  * `Record.Profile` has been moved to `Actor.Profile` to match the lexicon definition.
  * `Record.Status` has been moved to `Actor.Status` to match the lexicon definition.
  * `Record.KnownStatusValues` has been moved to `Actor.KnownStatusValues`.
  * `Record.LabelerDeclaration` has been moved to `Labeler.Service` to match the lexicon definition.
* `BlueskyAgent.GetContentVisibilityDeclaration` now returns a `ContentVisibilityDeclaration` instance instead of a `bool`.
  The `HideFromAlgorithmicRecommendations` property on the returned object indicates whether the content is hidden from algorithmic recommendations.
* Removed deprecated `Bluesky.UploadAnimatedGif`. Use `BlueskyAgent.UploadVideo` with a MIME type of `image/gif` instead.
* Removed deprecated `UploadVideo(string fileName, byte[] video, CancellationToken cancellationToken)`.
  Use `UploadVideo(string fileName, byte[] video, string mimeType, CancellationToken cancellationToken)` with a MIME type of `video/mp4` instead.
* `BlueskyAgent.UnmuteModeList` spelling has been corrected to `BlueskyAgent.UnmuteModList`.
* `ListViewerState` has been converted to a C# Record and now has all it's properties as nullable, to match the lexicon.
* `Feed.Likes` has been renamed to `LikesCollection` to better reflect its purpose.
* `Feed.Like` has been moved to its own `Feed.Likes` namespace, as it is only a component in the `LikesCollection` collection.
* Actor preferences have had major changes, to match the published lexicons and fix deserialization issues with the previous implementation.
  * The `SavedFeedPreferences2` type has been renamed to `SavedFeedPreferencesV2` to match the lexicon.
  * The `SavedFeedPreference` type has been renamed to `SavedFeedsPreference` to match the lexicon.
  * The `SavedFeedPreference2` type has been renamed to `SavedFeed` to match the lexicon.
  * Changed `InterestsPreference.Tags` from `IReadOnlyList<string>` to `ICollection<string>` to allow for easier modification of the list of tags.
  * `Preferences.SavedFeedPreference2s` has been replaced by `Preferences.SavedFeedsPreferenceV2`,
    which is an `IReadOnlyList<SavedFeed>`.
  * `Preferences.InterestTags` has been removed, use `Preferences.Interests` instead, and iterate through the `Tags` property.
  * `Preferences.SavedFeedPreferences`, an `IReadOnlyList<SavedFeedPreference>`, has been removed and replaced with `Preferences.SavedFeedsPreference`, a single nullable `SavedFeedsPreference`.
  * Changed `SavedFeedsPreference.Saved` and `SavedFeedsPreference.Pinned` from `IReadOnlyList<AtUri>`
    to `ICollection<AtUri>` to allow for easier modification.
  * `Preferences.InteractionPreferences` has been renamed to `Preferences.PostInteractionSettingsPreferences` to match the lexicon definition.
  * `Preferences.FeedViewPreferences` guards against multiple instances of `FeedViewPreference` for the same feed,
    and will use the last instance in the list if duplicates are present. Whilst duplicates are technically valid in the lexicon,
    they are not expected to be present in the wild, and this change prevents deserialization errors when they are encountered.
  * `BlueskyAgent.PutPreference` has been removed, use `BlueskyAgent.PutPreferences` instead, which accepts a `Preferences` instance and replaces the entire preferences for the authenticated user.
* `ActivitySubscription` has been replace with `Actor.ProfileAssociatedActivitySubscription` to match the lexicon definition. `ProfileAssociated` has been updated to use the new record.

### ✅ Fixed

#### idunno.Bluesky

* Fixed a bug in the deserialization of `Actor.Preferences` where `SavedFeedsPreferenceV2` was not being deserialized correctly, resulting in null values.
* `Preferences.SavedFeedsPreference` is now correctly deserialized.
* `Preferences.SavedFeedsPreferenceV2` is now correctly deserialized.

## 5.0.0 - 2026-08-24

### ➕ Added

#### idunno.Bluesky

* Added support for the new multi-part video upload API, via `StartUpload`, `UploadPart`, `FinishUpload`, `GetUploadStatus` and `AbortUpload`.
* Added new error classes for errors from the multi-part video upload APIs.
  * `BadAspectRatio`
  * `DailyLimitExceeded`
  * `InvalidPartNumber`
  * `MissingParts`
  * `PartSizeMismatch`
  * `TooManyOpenUploads`
  * `ServiceOverloaded`
  * `UnsupportedContentType`
  * `UploadAborted`
  * `UploadAlreadyCompleted`
  * `UploadExpired`
  * `UploadFailed`
  * `UploadForbidden`
  * `UploadNotFound`
  * `UploadNotReady`
  * `VideoTooLarge`
  * `VideoTooLong`
* Added support for `ContentVisibilityDeclaration`, with
  `BlueskyAgent.GetContentVisibilityDeclaration`, `BlueskyAgent.SetContentVisibilityDeclaration` and `BlueskyAgent.DeleteContentVisibilityDeclaration`.
  See [Add content visibility lexicon](https://github.com/bluesky-social/atproto/pull/5372).
* Added `KnownLikers` view. See [Add knownLikers to viewer state](https://github.com/bluesky-social/atproto/pull/5427).

### ⚠️ Breaking Changes

#### idunno.AtProto
* `accessCredentialsUpdated` parameter on `AtProtoServer.GetServiceAuth` has been renamed to `credentialsUpdated` to match other methods.

#### idunno.Bluesky

* `BlueskyServer.GetVideoJobStatus` has been renamed to `BlueskyServer.GetJobStatus` to reflect the new multi-part video upload API.
* `BlueskyAgent.GetVideoJobStatus` has been renamed to `BlueskyAgent.GetJobStatus` to reflect the new multi-part video upload API.
* `FeedViewerState` has been renamed to `ViewerState` to match the lexicon definition. All properties in `ViewerState` are now nullable, as they're defined as optional in the ATProto lexicon
  A `KnownLikers` property has been added to provide a list of likers of a post who the authenticated user also follows. See [Add knownLikers to viewer state](https://github.com/bluesky-social/atproto/pull/5427).
* `UploadVideo` now requires a MIME type parameter to allow for more video formats. The previous method which assumed a MIME type of `video/mp4` has been marked obsolete.
* `UploadAnimatedGif` has been marked obsolete. Use `UploadVideo` with a MIME type of `image/gif` instead.
* `GetVideoUploadLimits` has been renamed to `GetUploadLimits` to more accurately reflect the lexicon.
* `GetAnimatedGifJobStatus` has been removed, use `GetJobStatus` instead.

### ✅ Fixed

#### idunno.AtProto

* Fixed a bug in `AtProtoAgent.GetServiceAuth` where if OAuth credentials were used DPoP nonce updates were not respected.

## 4.0.0 - 2026-08-10

### ➕ Added

#### idunno.AtProto

* Added `BlobUploadLimit` to `ServerDescription`, which indicates the maximum size of a blob that a server will accept via uploadBlob. See [pds: expose blobUploadLimit through describeServer](https://github.com/bluesky-social/atproto/pull/5277).

#### idunno.Bluesky

* Added support for muting actors reposts and quote posts, with the addition of scopes to the `MuteActor` method to specify the type of mute. See [Add repost and quotepost-only mutes](https://github.com/bluesky-social/atproto/pull/5118).
   For example, to mute only reposts from an actor, you can use the following code:
   ```c#
   await agent.MuteActor(
     new Handle("jcsalterego.bsky.social"),
     onlyReposts: true,
     onlyQuotePosts: null);
   ```
* Added optional `FailureCode` property to `JobStatus` class to provide machine-readable failure codes for video processing jobs. Known values are defined in the `FailureCodes` class. See [Add video job failure codes](https://github.com/bluesky-social/atproto/pull/5283).
* Added new, undocumented, `Uploading` and `Encoding` states to the `JobState` enum to reflect the discovered video processing states.
* Added implementation of the unspecced `GetPostThreadV2` and `GetPostThreadOtherV2` apis.
* Updated `CreateGroup` to allow up to 10000 members in a group. See [update chat lexicons](https://github.com/bluesky-social/atproto/pull/5303).
* Added fallback in `OpenGraphEmbeddedCardGenerator` to also look for `<meta name="og:([^\"]+)" content="([^\"]+)"` tags, not just `<meta property="og:([^\"]+)" content="([^\"]+)"` tags.
* Added `SubscribedLabelers` optional parameter to `ListActivitySubscriptions`, `ListNotifications` and `GetSuggestedUsers` to allow labels to be applied to the returned results.

### ✅ Fixed

#### idunno.AtProto

* Fixed `BlueskyServer.GetVideoUploadStatus` to correctly use the correct service credentials.

#### idunno.Bluesky

* Fixed a bug in `GetMutes` where the cursor query string parameter was being generated incorrectly.

### ⚠️ Breaking Changes

#### idunno.AtProto

* `ServerDescription`, `Links` and `Contact` are now part of the `idunno.AtProto.Server` namespace.
* `InviteCodeRequired` and `PhoneVerificationRequired` properties of `ServerDescription` are now nullable, as they're defined as optional in the ATProto lexicon.

#### idunno.Bluesky

* `ActorViewerState` has been renamed to `ViewerState` to match the lexicon definition. Its constructors have updated to be `internal`,
  and the `Muted` and `BlockedBy` properties are now nullable, as they're defined as optional in the ATProto lexicon.
  Two new properties, `MutedOnlyReposts` and `MutedOnlyQuotePosts`, have been added to reflect the new mute scopes.
* Removed the ambiguous `ListNotifications` method.
* Removed the ambiguous `GetSuggestedUsers` method.

## 3.1.0 - 2026-07-29

### ➕ Added

#### idunno.Bluesky

* Added support for the new `SearchStarterPacksV2` API endpoint.
* Added a Starter Pack property to the `Notification` class, which is present when the notification is for a follow originating from a starter pack. See [Hydrate starter pack info for follow notifications](https://github.com/bluesky-social/atproto/pull/5263).
* Added an optional `Sort` parameter to the `GetFollowers` and `GetFollows` methods, which allows sorting by "latest" or "top". See [Add sort order to follows endpoints](https://github.com/bluesky-social/atproto/pull/5257).
* Added description field to trending topics. See [Add description field to trending topics](https://github.com/bluesky-social/atproto/pull/5254).

## 3.0.0 - 2026-07-11

### ➕ Added

#### idunno.AtProto

* Added error classes for known error messages.
  * `AccountNotFound`
  * `AccountTakedown`
  * `AuthenticationRequired`
  * `AuthFactorTokenRequired`
  * `BadExpiration`
  * `BlobNotFound`
  * `BlockNotFound`
  * `ConsumerTooSlow`
  * `DidDeactivated`
  * `DidNotFound`
  * `DuplicateCreate`
  * `ExpiredToken`
  * `FutureCursor`
  * `HandleNotAvailable`
  * `HandleNotFound`
  * `HeadNotFound`
  * `HostBanned`
  * `HostNotFound`
  * `IncompatibleDidDoc`
  * `InvalidEmail`
  * `InvalidInviteCode`
  * `InvalidPasscode`
  * `InvalidRequest`
  * `InvalidSwap`
  * `InvalidToken`
  * `MethodNotImplemented`
  * `RecordNotFound`
  * `RepoDeactivated`
  * `RepoNotFound`
  * `RepoSuspended`
  * `RepoTakenDown`
  * `TokenRequired`
  * `UnresolvableDid`
  * `UnsupportedDomain`
  * `XrpcNotSupported`
* Added `MapError` property to `AtProtoHttpResult<TResult>` which is an `IList<Func<AtErrorDetail?, AtErrorDetail?>>`
  to allow mapping for the generic `AtErrorDetail` type to a more specific derived error type.

#### idunno.Bluesky

* Added `BlueskyHttpClient` which derives from `AtProtoHttpClient` and adds the Bluesky specified error mapping.
* Added error classes for known error messages.
  * `AccountSuspended`
  * `ActorNotFound`
  * `BadQueryString`
  * `BlockedActor`
  * `BlockedSubject`
  * `ConversationLocked`
  * `EnabledJoinLinkAlreadyExists`
  * `FollowRequired`
  * `InsufficientRole`
  * `InvalidCode`
  * `InvalidConversation`
  * `LinkDisabled`
  * `MemberLimitReached`
  * `MessageDeleteNotAllowed`
  * `MessagesDisabled`
  * `NewAccountCannotCreateGroup`
  * `NoJoinLink`
  * `NotFollowedBySender`
  * `OwnerCannotLeave`
  * `ReactionInvalidValue`
  * `ReactionLimitReached`
  * `ReactionMessageDeleted`
  * `ReactionNotAllowed`
  * `RecipientNotFound`
  * `UserForbidsGroups`
  * `UserKicked`
* Added `Embed.EmbeddedGallery` and `Embed.Gallery.GalleryImage` types to support the new [image gallery format](https://github.com/bluesky-social/atproto/pull/4827).
  Note that `GalleryImage` requires an aspect ratio, unlike the `EmbeddedImage` type.
* Added new overloads to `BlueskyAgent.Post` to support `EmbeddedGallery` content.
  If you pass more than 4 `EmbeddedImage` items to `Post()`, it will attempt to convert them an `EmbeddedGallery`. Your `EmbeddedImage`
  instances must have an aspect ratio for this to work, otherwise an exception will be thrown.
  You can use [Magick.NET](https://github.com/dlemstra/Magick.NET), [ImageSharp](https://github.com/SixLabors/ImageSharp) or other image processing libraries to calculate the aspect ratio of your images if needed.
* Added new overloads to `PostBuilder` to support `EmbeddedGallery` content.
  If you use the `+` operator to add more than 4 `EmbeddedImage` items to a `PostBuilder`, it will attempt to convert them to `EmbeddedGallery` format. Your `EmbeddedImage`
  instances must have an aspect ratio for this to work, otherwise an exception will be thrown.
  You can use [Magick.NET](https://github.com/dlemstra/Magick.NET), [ImageSharp](https://github.com/SixLabors/ImageSharp) or other image processing libraries to calculate the aspect ratio of your images if needed.
* Added support for group conversation APIs, including
  * `AddMembersToGroup`
  * `ApproveJoinGroupRequest`
  * `CreateGroup`
  * `CreateJoinGroupLink`
  * `DisableJoinGroupLink`
  * `EditGroup`
  * `EditJoinGroupLink`
  * `EnableJoinGroupLink`
  * `GetJoinGroupLinkPreviews`
  * `ListJoinGroupRequests`
  * `ListMutualGroups`
  * `RejectJoinGroupRequest`
  * `RemoveGroupMembers`
  * `RequestJoinGroup`
  * `UpdateJoinGroupRequestsRead`
  * `WithdrawJoinGroupRequest`
* Added support for locking conversations with `LockConversation` and unlocking conversations with `UnlockConversation`.
* Added Animated GIF support with `BlueskyAgent.UploadAnimatedGif()`
* Expanded video support with a new overload to `BlueskyAgent.UploadVideo()` which accepts a MIME type parameter to allow for more video formats.
* Added `GetStarterPacksWithMembership` to allow the authenticated user to search their starter packs and see which ones a specified actor is a member of.
* Added `SearchPostsV2` to allow searching for posts with more advanced filtering options.

### ✅ Fixed

#### idunno.AtProto

* Added error handling inside `AtProtoAgent.ResolveHandle()` to swallow exceptions from DNS and HTTP lookup.
  Errors are logged as Debug log messages and the method will return null if errors are encountered.

#### idunno.Bluesky

* Added missing `Like` settings to `Notification.Preferences`.

### 🟢 Changed

#### idunno.AtProto.Types

* Added comparison operators to `TimestampIdentifier` to allow for equality comparisons and sorting.

#### idunno.Bluesky

* `GetUnreadConversationCounts` now has an optional `includeGroupChats` parameter, which defaults to `true`, to include or exclude group conversations in the unread counts.

## Breaking Changes

#### idunno.Bluesky

* Corrected case of `AllowSubscriptions` property on `ActivitySubscriptions`.
* Changed `BlueskyAgent.GetRelationships()` to accept `AtIdentifier` instead of `Did` types for the `actor` and `others` parameters.
  This allows for more flexibility in specifying the subject and actor, as they can now be provided as either a DID or a handle, and matches the API definition.
* Changed return type of `BlueskyAgent.GetRelationships()` to `RelationshipMap`.
* `MessageViewBase` has had its properties removed, and is now an empty class.
  The `Id`, `Revision`, and `SentAt` properties have been moved to the derived classes `MessageView`, `DeletedMessageView` and `SystemMessageView`. This was
  necessary to support the new `MessageBeforeUserJoinedGroupView` type, which does not have these properties.
* `Notifications.PreferenceTypes.ChatPreference` has been marked obsolete.
  Use `GetChatNotificationPreferences` and `SetChatNotificationPreferences` with `Chat.Notifications.Preferences` instead.
* Marked `BlueskyAgent.UploadVideo()` without the MIME type parameter as obsolete, as it only supports MP4 video files. Use the new overload with the MIME type parameter instead.

## 2.0.0 - 2026-06-02

### ➕ Added

#### idunno.AtProto.Types

* Moved the atproto `Blob` type from idunno.AtProto.
* Added the atproto `CidLink` type.
* Added the atproto `Bytes` type and associated JSON converter.

#### idunno.Bluesky

* Added classes for Germ Network lexicon.
* Added classes for Standard.Site lexicon.
* Added `Labels` property to `StatusView` to represent labels associated with a status. See [[APP-1775] Hydrate labels for actor statuses](https://github.com/bluesky-social/atproto/pull/4555)
* Added `OpenGraphEmbeddedCardGenerator` to generate embedded records from Open Graph metadata, and documented its use.
* Added `StandardSiteEmbeddedCardGenerator` to generate embedded records from [standard.site](https://standard.site), and documented its use.

### 🟢 Changed

#### idunno.Bluesky

* `BlueskyAgent.Post(Post post)` now extracts facets from the post text by default, as promised in documentation. You can use the `extractFacets` parameter to control this behavior.
* Updated `EmbeddedExternalView` to support the new [Standard Site integration](https://github.com/bluesky-social/atproto/discussions/4978).
* Updated `EmbeddedExternal` to support the new [Standard Site integration](https://github.com/bluesky-social/atproto/discussions/4978).
* Updated `ProfileViewBasic` to add properties for [Germ integration](https://github.com/bluesky-social/atproto/pull/4415).
* Updated `VerificationView` to add properties for [Fix app.bsky.actor.getProfile verifier data](https://github.com/bluesky-social/atproto/pull/5016)

### ⚠️ Breaking Changes

#### idunno.AtProto

* Moved `Blob` type to `idunno.AtProto.Types`.
* Moved `BlobReference` type and renamed to `CidLink` in `idunno.AtProto.Types`.

#### idunno.Bluesky

* Moved various external Embedded content classes to their own files and namespaces. This is a breaking change if you are using these classes directly, rather than through the utility methods on `BlueskyAgent`.
* Removed previously marked obsolete `BlueskyAgent.SetLiveStatus` method. Update your code to use `BlueskyAgent.CreateLiveStatus` instead.
* Removed previously marked obsolete `BlueskyAgent.SetStatus` method. Update your code to use `BlueskyAgent.CreateStatus` instead.
* Removed previously marked obsolete `SelfLabelNames` class. Update your code to use `SelfLabelValues` instead.
* `CreateLiveStatus` now requires a description.

## 1.8.3 - 2026-05-16

### ➕ Added

#### idunno.Bluesky

* Added validation to `PostBuilder` to check its internal state before converting to a post.
  You can call `IsValid()` to check if the `PostBuilder` is coherent and enumerate through `ValidationErrors()` to
  see the errors that are present.
* Added some more helpers to `PostBuilder`, including `Add` overloads for self labels,
  `ContainsGraphicMedia`, `ContainsNudity`, `ContainsPorn` and `ContainsSexualContent` for setting individual self labels.
* Added `.ReplyTo()` to `PostBuilder` for replying to a post or a thread.
* Added `.Quote()` to `PostBuilder` for adding a quote of another post to the post content.
* Added various `Add` overloads to `PostBuilder` for adding content to the post body, including hash tags, links and mentions.

### 🟢 Changed

#### idunno.Bluesky

* Updated `PostBuilder` to allow for replies to quote other posts. Fixes [#343](https://github.com/blowdart/idunno.Bluesky/issues/343), thank you [OatmealDome](https://github.com/OatmealDome).

## 1.8.2 - 2026-05-11

### ➕ Added

#### idunno.Bluesky

* Added support for `GetListsWithMembership()`, which enumerates the lists created by the authenticated user, and includes membership information about the specified actor in those lists.

### 🟢 Changed

#### idunno.Bluesky

* Updated `EmbeddedExternal` to include option `AssociatedRecord` property. See [Add associatedRecord to external embed record](https://github.com/bluesky-social/atproto/pull/4915)

## 1.8.1 - 2026-04-23

### 🟢 Changed

* Updated OpenTelemetry dependencies to address [CVE-2026-40894 - OpenTelemetry dotnet: Excessive memory allocation when parsing OpenTelemetry propagation headers](https://nvd.nist.gov/vuln/detail/CVE-2026-40894)

## 1.8.0 - 2026-04-04

### ➕ Added

#### idunno.AtProto

* Added metrics in `AtProtoHttpClientMetrics` including request duration, request count and failure count.
* Added metrics in `DidPlcDirectory` including request duration, request count and failure count.
* Added extensions for `OpenTelemetry.Metrics`: `AddAtProtoHttpClientMetrics`, `AddAtProtoDirectoryMetrics`, and `AddAtProtoJetStreamMetrics`.
* Added new constructor overloads for `AtProtoHttpClient` to allow for use with `MetricsFactory`.
* Added `Throttled` to `AccountStatus` in Jetstream account events.
* Added `MaxMessageSize` to `JetStreamOptions` to guard against a malicious jetstream server sending overly large messages.
* Added optional validation callbacks to `AtProtoAgent.BuildOAuthLoginUri` to allow for validation of the discovered PDS and authorization server URIs.
* Added default validation function to disallow loopback and private IP ranges in discovered URIs, to mitigate SSRF attacks.
* Added override on `ToString()` on `AtProtoCredential` to return a redacted string in case of accidental logging.
* Added default SSRF protections to `AtProtoAgent`, `AtProtoHttpClient` and `AtProtoJetStream` with [idunno.Security.Ssrf](https://github.com/blowdart/idunno.Security.Ssrf/blob/main/src/idunno.Security.Ssrf/).
  This can be disabled by passing your own `HttpClient` when creating an agent, or into `AtProtoHttpClient`.
* Added `AllowLoopback` parameter to `BuildOAuth2LoginUri` to allow loopback addresses in discovered URIs for testing and development purposes. This is disabled by default.

### idunno.AtProto.Types

* Added == and != operations to `Cid`.

### idunno.Bluesky

* Added `Bot` property to `Profile` record to set or unset the profile self label
  indicating a bot account, see [[APP-1928] add bot/automated account badge and self-labeling settings](https://github.com/bluesky-social/social-app/pull/10008/)
* Added `SelfLabels` property to `ProfileViewBasic` which returns a list of self labels applied to a profile,
  which can be used in conjunction with `SelfLabelValues` to check if a profile has applied any self labels to itself,
  including the `Bot` self label and `DiscourageShowingToLoggedOutUser` self label. e.g.

  ```c#
  var profile = await agent.GetProfile("beans.monster");
  if (profile.Result.SelfLabels.Contains(SelfLabelValues.Bot))
  {
      // 🤖 - Do some action because the profile self identifies as a bot.
  }
  ```
* Added `SelfLabels` property to `PostView`.
* Added `SelfLabelValues` class.
* Added `Bot` and `DiscourageShowingToLoggedOutUser` to `SelfLabelValues`.
* Added `JsonPolymorphic` attributes to individual records to remove the extraneous `ExtensionData` entries.
* Added `CreateStatus`, `GetStatus` and `UpdateStatus` to `BlueskyAgent`.
* Added a setter to `DurationMinutes` on `Status` and setters to `ExternalProperties` to allow for updating of an existing profile status.

### Documentation

* Added documentation for metrics.
* Added documentation for setting a status on a profile.

### 🟢 Changed

#### idunno.AtProto

* Changed `AtJetStreamIdentity` class to make `Handle` property nullable.
* Add version to `JetstreamMetrics`
* Made `JetStream.MeterName` and `JetStream.MeterVersion` properties public to allow for easy OTEL configuration.
* Fixed OAuth logout.
* Changed `JetStreamMetrics` from `public` to `internal` because it is not intended for public use.
* Remove `[Serializable]` from `AtProtoCredential`.
* Exclude `Credential` in `CredentialException` from serialization because it may contain sensitive information.

#### idunno.AtProto.Types

* Updated DID validation regex to align with [specs: allow digits in DID method](https://github.com/bluesky-social/atproto-website/issues/292).

#### idunno.Bluesky

* Updated `SuggestedActors` to include `RecIdStr`, see [Add recIdStr to suggested follows by actor](https://github.com/bluesky-social/atproto/pull/4644)
* Added setter to `Notification.Declaration.AllowSubscriptions` for easy updating of the value.
* Mark `SetStatus` as obsolete in favor of `CreateStatus` and `UpdateStatus`.
  This allows for better handling of the case where a profile does not have an existing status,
  and clearer intent when updating an existing status.
* Marked `SelfLabelNames` as obsolete in favor of `SelfLabelValues`, as the new name is more correct.

#### idunno.AtProto

## 1.7.0 - 2026-03-12

### ⚠️Security Advisory - [CVE-2026-26127 - .NET Denial of Service](https://github.com/dotnet/announcements/issues/384)

* A transitive dependency of `idunno.AtProto` and `idunno.AtProto.OAuthCallback`, `Microsoft.Bcl.Memory`
  had a Denial of Service security vulnerability,
  [CVE-2026-26127](https://github.com/dotnet/announcements/issues/384)

  v1.7.0 updates the dependencies on `Duende.IdentityModel.OidcClient` and
  `Duende.IdentityModel.OidcClient.Extensions` which have
  updated their dependency on `Microsoft.Bcl.Memory` to 10.0.4, resolving the vulnerability.

  All previous versions of the library are now marked as vulnerable to CVE-2026-26127.
  Please update to v1.7.0 or later to resolve this vulnerability.

## 1.6.0 - 2026-02-21

### ➕ Added

#### idunno.AtProto

* Added `AccessTokenException`, which will be thrown if a supplied access token is not valid for a service.
* Added `GetRawRecord` to `AtProtoAgent` and `AtProtoServer`.

#### idunno.AtProto.Types

* Added `Self` property to `RecordKey` which returns a `RecordKey` with the value of `self`.

#### idunno.Bluesky

* Added support for drafts, including `Draft` record, `CreateDraft()`, `GetDraft()`, `ListDrafts()`, `DeleteDraft()` and `PublishDraft()`.
* Added `Post(DraftWithId)` to create a post from a draft.

### ✅ Fixed

#### idunno.Bluesky

* Fixed `DeleteLike()` to use the correct collection when validating the `uri` parameter.

#### Documentation

* Removed erroneous references to `CreatePost()`, thanks [shiftkey](https://github.com/shiftkey)

### 🟢 Changed

#### idunno.AtProto

* `GetRecord<T>` and `ListRecords<T>` will now attempt to resolve the PDS hosting the record if a service is not specified.
* `GetRecord`, `CreateRecord`, `DeleteRecord`, `PutRecord`, `ListRecords` and `ApplyWrites` methods on `AtProtoServer` will now
  throw `AccessTokenException` if any specified credentials have not been issued by the specified service.
* Removed `Type` property from `Blob`.
* Removed `Type` property from `SelfLabels`.

#### idunno.Bluesky

* Removed `Type` property from `Facet`.

### ⚠️ Breaking Changes

#### idunno.AtProto

* The overloads for `ListRecords<T>` that requires authentication will ignore any service parameter passed to it.

#### idunno.Bluesky

* Switched `RemainingDailyVideos` and `RemainingDailyBytes` in `UploadLimits` to `long?`

## 1.5.0 - 2026-02-02

### ➕ Added

#### idunno.AtProto

* Added `TypeResolver` static class.
* Added `TimestampIdentifier` to `SourceGenerationContext.`

#### idunno.AtProto.Types

* Added new constructor on `TimeStampIdentifier` to create from a `RecordKey`.
* Added `TimeStampIdentifierJsonConverter` for `TimeStampIdentifier`.
* Added explicit and implicit conversions between `TimeStampIdentifier` and `RecordKey`.
* Added tests for `TimeStampIdentifier` serialization and deserialization.

#### idunno.Bluesky

* Added `TypeResolver` static class.
* Added support for `GetActorStarterPacks()`, addresses [#288](https://github.com/blowdart/idunno.Bluesky/issues/288), thank you [j-childers](https://github.com/j-childers)
* Added `FeedItem` record to represent feeds added in a `StarterPack` record.
* Added `Presentation` property to `EmbeddedVideo` and `EmbeddedVideoView` to for video presentation hints.
* Added `VideoPresentationKnowValues` static class with known presentation values for videos.

### 🟢 Changed

#### idunno.Bluesky

* Added `Status` property to `ProfileViewBasic`, `ProfileView` and `ProfileViewDetailed` to represent live streaming status for a profile, if any.
* Changed `Description` property in `ListView` to be nullable to match the API, fixes [#289](https://github.com/blowdart/idunno.Bluesky/issues/289)
* `EmbeddedVideo` and `EmbeddedVideoView` include the optional `Presentation` property. See [Add presentation to video embed as a hint to the client about how to display the video](https://github.com/bluesky-social/atproto/pull/4581).
* `EmbeddedVideo` and `EmbeddedVideoView` constructors updated to take optional `presentation` parameter.

### ⚠️ Breaking Changes

#### idunno.AtProto

* `BlobReferences` now enforces that the link property is a CID.

#### idunno.Bluesky

* Changed `StarterPack` `Feeds` property to be a list of `FeedItem`, fixes [#288](https://github.com/blowdart/idunno.Bluesky/issues/288)
* Changed `StarterPack` constructor to take a list of `FeedItem` for feeds parameter, fixes [#288](https://github.com/blowdart/idunno.Bluesky/issues/288)
* Changed `EmbeddedVideo` and `EmbeddedVideoView` to include the optional `Presentation` property.
* `EmbeddedVideo` constructor overload that took a single `Caption` parameter has been removed. Use the constructor that takes an `ICollection` of `Caption`.

## 1.4.0 - 2026-18-01

### ➕ Added

#### idunno.AtProto
* Add public `AtProtoJsonSerializerOptions` to enable easier creation of `JsonSerializerOptions` with chained resolvers
for custom `AtProtoRecord` classes.
* Add `ToAccessCredentials` and `ToAccessTokenCredential` methods to `Session`.

#### idunno.Bluesky

* Add "cashtag" facet detection to the default facet extractor. See [Add cashtag support for stock ticker discussions](https://github.com/bluesky-social/social-app/pull/9689)
* Add `SetLiveStatus` to indicate if a user is live streaming, and `SetStatus` and `DeleteStatus` to set and delete a user's status.
* Add `BlueskyJsonSerializerOptions` to enable easier creation of `JsonSerializerOptions` with chained resolvers

### ✅ Fixed

#### idunno.AtProto

* Fix `PutRecord<TRecord>(AtProtoRepositoryRecord<TRecord>)` to use the record CID for `swapRecord`, not the `swapCommit`.

### 🟢 Changed

#### idunno.AtProto

* Update `Value` property on `AtRepositoryRecord` to be settable.

## 1.3.0 - 2026-01-10

### ➕ Added

#### idunno.AtProto

* Add non-generic version of `AtProtoHttpClient` to allow for "raw" get/post operations.
* Add `AccessTokenCredential` to wrap an access jwt for which no refresh token is available.
* Add `Resolution` class with static methods to resolve DIDs for handles,and DidDocuments and PDS URIs for handles and DIDs without needing to instantiate a client.
* Add `GetGraphemeLength` extension method on `string` to get the grapheme length of a string.

### Documentation

* Add documentation for using the raw client.
* Add documentation on using your own record types with typed client, and an approach to mapping a lexicon definition to a C# POCO.

### 🟢 Changed

#### idunno.AtProto

* Bump `ZstdSharp.Port` from 0.8.6 to 0.8.7.

#### idunno.Bluesky

* Change `DeleteRepost` to accept either a repost AT-URI, or the AT-URI of the original post.
* Change access modifiers on the constructors for `Facet` and `PostBuilderFacetFeature` to `public`.

## 1.2.0 - 2025-12-27

### ➕ Added

#### idunno.AtProto

* Add .NET 10 support
* Add support for configuration binding and options in DI.
* Add `OAuthLoginState` to `SourceGenerationContext`.
* Expose `ValidationRegex` constants on `Did` and `Handle`.
* Add optional parameter `uriExtraParameters` to `BuildOAuth2LoginUri`.
* Add optional parameter `stateExtraProperties` to `BuildOAuth2LoginUri`.

#### idunno.AtProto.OAuthCallback

* Add .NET 10 support

### idunno.AtProto.Types

* Create common ATProto types `idunno.AtProto.Types` package.

#### idunno.Bluesky

* Add .NET 10 support
* Add support for configuration binding and options in DI.

### 🟢 Changed

#### idunno.AtProto

* Update 3rd party dependencies.
* Fix `AtProtoAgent.RefreshCredentials()` to attempt a refresh if the access token has expired and there is a refresh token available.
* Update OAuth code for `IdentityModel.OidcClient.Extensions` version 7.0.0.

#### idunno.AtProto.OAuthCallback

* Update 3rd party dependencies.

### idunno.Bluesky

* Update 3rd party dependencies.
* Add Uri and Cid to statusView on profile responses. See [[APP-1750] Add uri and cid to statusView on profile responses](https://github.com/bluesky-social/atproto/pull/4516).

### ⚠️ Breaking Changes

#### idunno.AtProto

* Move common ATProto types to `idunno.AtProto.Types` package.
* The `AtProtoAgent` constructor can now take an `ClaimsPrincipal` or `ClaimsIdentity`.
  This means you must now use named parameters to call the desired constructor, e.g.
  ```c#
  using var agentWithoutLogging =
    new AtProtoAgent(service: new("https://bsky.social"));
  {
  }
  ```

#### idunno.Bluesky

* Add block information to `Graph.Relationship`, see [bsky: Expand getRelationships to include blocks](https://github.com/bluesky-social/atproto/pull/4418).
* Add `contactMatch` to `NotificationReason`, see [bsky: Add contact-match notification type](https://github.com/bluesky-social/atproto/pull/4436)
* Add `DeclaredAgePreference` to `Preferences`, see [[APP-1672] Add new read-only #declaredAgePref](https://github.com/bluesky-social/atproto/pull/4432)

## 1.1.0 - 2025-09-30

### ➕ Added

#### idunno.Bluesky

* Add support for pronouns and website in `Profile` and its associated views.
* Add support for some of the more useful unspecced APIs
  * `GetAgeAssuranceState()`
  * `GetPopularFeedGenerators()`
  * `GetSuggestedStarterPacks()`
  * `GetSuggestedUsers()`
  * `GetTaggedSuggestions()`
  * `GetTrendingTopics()`
  * `GetTrends()`
* Add support for Tags in `ReplyTo()` and `Quote()` methods.
* Expose `FacetExtractor` on `BlueskyAgent`.

### ✅ Fixed

#### idunno.AtProto

* Calling logout on an agent which is authenticated via OAuth no longer causes a DPoP error on the AtProto API.

### ⚠️ Breaking Changes

#### idunno.Bluesky

* The constructor for `Profile()` which takes requires values for all parameters now includes a pronouns and website parameter.

## 1.0.0 - 2025-09-17

### ➕ Added

#### idunno.Bluesky

* Add support for Tags in `Post()` methods.

## 0.9.9 - 2025-09-11

* Bump System.Text.Json from 9.0.8 to 9.0.9.

## 0.9.8 - 2025-09-08

### ➕ Added

#### idunno.AtProto

* Added extra validation to `Cid`.

#### idunno.Bluesky

* Bookmark support, `CreateBookmark()`, `DeleteBookmark()`, `GetBookmarks()` and the `BookmarkCount` property on `PostView`.

### ✅ Fixed

#### idunno.AtProto

* Fixed `TimeStampIdentifier` generation to generate correct values.

### ⚠️ Breaking Changes

#### idunno.AtProto

* Moved `WebSocketOptions` from `idunno.AtProto.JetStream` to `idunno.AtProto`.
* Renamed `JetstreamOptions.MaximumMessageSize` to `JetstreamOptions.BufferSize`.

## 0.9.7- 2025-07-11

### ➕ Added

#### idunno.Bluesky

* Added new overloads to `agent.Like()` and `agent.Repost()` that take a `FeedViewPost` which check if you are acting on a repost.
* Added new overloads to `agent.Like()` and `agent.Repost()` that take a `PostView`.
* Added new optional `Via` parameter to `Record.Like` and `Record.Repost` constructors that take a `StrongReference` to a repost record,
  to enable [notifications of likes and reposts of reposts](https://bsky.social/about/blog/07-02-2025-more-notification-control).
* Added new property `DisconnectedGracefully` to `JetStream`.
* Added a `RawNotificationReason` property to `Notification` for when the notification reason can't be parsed into a `NotificationReason`.
* Added the ability to declare an account's declaration for who can subscribe to notifications about their activity, `agent.SetNotificationDeclaration()`.
* Added the ability to get and set notification preferences, `agent.GetNotificationPreferences()` and `agent.SetNotificationPreferences`.
* Added the activity subscription support, `agent.ListActivitySubscriptions()`, `agent.SetActivitySubscription()`

### ✅ Fixed

#### idunno.Bluesky

* Passing a DateTime to `JetStream.ConnectAsync()` sends the current cursor when opening a socket to the JetStream.
* Added `Deleted` to the JetStream `AccountStatus` enum.
* Added new notification reasons to `NotificationReason`.
 
#### Documentation

* Added details on a reconnect/retry strategy for the `JetStream`.

### ⚠️ Breaking Changes

#### idunno.Bluesky

* Moved `Actions.Like`, `Actions.Repost`, `Actions.Block` and `Actions.Follow` into the `Record` namespace.
* `Notification` has a new property, `RawReason`, which contains the over the wire reason for a notification as a string.
  The `Reason` property can now be `Unknown` in cases where the notification raw reason does not map to a `NotificationReason`.
* Added new notification reasons to `NotificationReason` for `Verified`, `Unverified`, `LikeViaRepost`, `RepostViaRepost` and `SubscribedPost`

## 0.9.6 - Unreleased

* Various dependency bumps

## 0.9.5 - 2025-06-10

### ➕ Added

#### idunno.Bluesky

* Add optional parameter, `embeddedPost` to `SendMessage` to allow for embedding of posts in direct messages.
* Add live status to profile views

### ✅ Fixed

#### idunno.Bluesky

* Fix serialization exception in `SendMessage`. Fixes [#169](https://github.com/blowdart/idunno.Bluesky/issues/169)

## 0.9.4 - 2025-05-30

### ✅ Fixed

#### idunno.Bluesky

* Fix cursor pagination in `GetFollowers`, `GetBlocks`, `GetFollows`, `GetKnownFollowers`, `GetListBlocks`, `GetListMutes`, `GetList`, `GetLists`, and `ListConversations`.

## 0.9.3 - 2025-05-30

### ✅ Fixed

#### idunno.AtProto

* Properly restore service uri when credentials are refreshed from a stored state. Fixes [#164](https://github.com/blowdart/idunno.Bluesky/issues/164)

## 0.9.2 - 2025-05-29

### ➕ Added

#### idunno.AtProto

* Enable trimming for .NET 9.0 projects

#### idunno.AtProto.OAuthCallback

* Enable trimming for .NET 9.0 projects

#### idunno.Bluesky

* Enable trimming for .NET 9.0 projects


## 0.9.1 - 2025-05-21

### ➕ Added

#### idunno.AtProto

* Add new overrides for `Login` to accept Handles and Dids.
* Add `ClientState`, `MessageLastRecieved` and `FaultCount` properties to `AtProtoJetstream` to enable health monitoring.
* Add metrics to `AtProtoJetStream`.

#### idunno.Bluesky

* Add `ExtractFacets()` to `PostBuilder` to enable auto-detection in `ReplyTo()`.
* Add new `ReplyTo()` overload to `BlueskyAgent`.
* Exposed `BlueskyServer.JsonSerializationOptions` so bots can deserialize payloads into Bluesky records with AOT support.

## 0.9.0 - 2025-05-11

### ➕ Added

#### idunno.AtProto

* New `AtProtoJetstream` class for consuming the jetstream.

#### Docs

* Add Jetstream docs
* Add guidance for writing a simple scheduled post bot.

#### Samples

* Add Jetstream sample
* Add bot sample

### ⚠️ Breaking Changes

#### idunno.AtProto

* Grand renaming
  * `AtProtoRecord` is renamed to `AtProtoRepositoryRecord`
  * `AtProtoRecordValue` is renamed to `AtProtoRecord`
  * `AtProtoReferencedObject` is renamed to `AtProtoRepositoryObject`
  * `CreateRecord<TRecordValue>` is now `CreateRecord<TRecord>` and the `recordValue` parameter is renamed to `record`
  * `GetRecord<T>` is now `GetRecord<TRecord>` and returns `AtProtoRepositoryRecord<TRecord>`.
  * `ListRecords<TRecordValue>` is now `ListRecord<TRecord>`
  * `PutRecord<TRecordValue>` is now `PutRecord<TRecord>` and the `recordValue` parameter is renamed to `record`
  * `AtProtoRepositoryRecord<T>` added to wrap the responses from `GetRecord<T>`

#### idunno.Bluesky

* Grand renaming
  * `BlueskyRecordValue` is renamed to `BlueskyRecord`
  * `BlueskyTimestampedRecordValue` is renamed to `BlueskyTimestampedRecord`
  * `LabelerDeclarationRecord` is renamed to `ReferencedLabelerDeclaration`
  * `LabelerDeclarationRecordValue` is renamed to `LabelerDeclaration`
  * `PostRecord` is renamed to `ReferencedPost`
  * `ProfileRecord` is renamed to `ReferencedProfile`
  * `ProfileRecordValue` is renamed to `Profile`
  * `StarterPackRecordValue` is renamed to `StarterPack`
  * `VerificationRecord` is renamed to `ReferencedVerification`
  * `VerificationRecordValue` is renamed to `Verification`
  * `BlockRecordValue` is renamed to `Block`
  * `FollowRecordValue` is renamed to `Follow`
  * `LikeRecordValue` is renamed to `Like`
  * `RepostRecordValue` is renamed to `Repost`
  * `CreateBlueskyRecord<TRecordValue>` is now `BlueskyRecord<TRecord>` and the `recordValue` parameter is renamed to `record`
  * `GetPostGate()` and `GetThreadGate` now use `AtProtoRepositoryRecord<T>` internally.
  * `ReferencedLabelerDeclaration` deleted in favor of `AtProtoRepositoryRecord<LabelerDeclaration>`
  * `ReferencedPost` deleted in favor of `AtProtoRepositoryRecord<Post>`.
  * `ReferencedProfile` deleted in favor of `AtProtoRepositoryRecord<Profile>`.
  * `ReferencedVerification` deleted in favor of `AtProtoRepositoryRecord<Verification>`.

## 0.8.0 - 2025-05-01

### ➕ Added

#### idunno.Bluesky

* Add list management APIs and documentation.

## 0.7.0 - 2025-04-26

### ➕ Added

#### idunno.AtProto

* Added overload to UploadBlob that takes a filename.

#### Docs

* Added simple tutorial docs with the same topic as the official sdk docs

### ✅ Fixed

#### idunno.Bluesky

* Correct how DeleteLike() works so it takes the ATUri of the post to delete the like from.

### ⚠️ Breaking Changes

#### idunno.Bluesky

* Aligned some method and parameter names to be closed to the official SDK.

## 0.6.1 - 2025-04-23

### ✅ Fixed

#### idunno.AtProto

* Fix DPoP nonce handling for resource providers.

#### idunno.Bluesky

* Update `BlueskyTimestampedRecordValue` to use UTC DateTimeOffsets.
* Add `CreateBlueskyRecord` to make manually creating known Bluesky records easier.
* Make `VerificationRecordValue` public so everyone can create vanity verification records for [Jerry Chen](https://bsky.app/profile/did:plc:vc7f4oafdgxsihk4cry2xpze).

### ⚠️ Breaking Changes

#### idunno.AtProto

* Change `CreateRecord` record parameter name from `record` to `recordValue` to more accurately reflect what the parameter type.

## 0.6.0 - 2025-04-21

### ➕ Added

#### idunno.Bluesky

* Add support for verification, `VerificationView` is added to `ProfileViewBasic`, `ProfileView` and `ProfileViewDetailed`.

## 0.5.0 - 2025-04-21

### ✅ Fixed

#### idunno.Bluesky

* Fix [direct message support](https://github.com/blowdart/idunno.Bluesky/issues/135).

### ➕ Added

#### idunno.AtProto

* Add support for JSON source generation.
* Add builder for `AtProtoAgent`.
* Add support for `CreateModerationReport()`.
* Removed previously marked obsolete `RefreshSession()`, use `RefreshCredentials()` instead.

#### idunno.Bluesky

* Add support for JSON source generation.
* Add builder for `BlueskyAgent.`
* Wire up `at-proxy` support for Bluesky API endpoints due to upcoming [automatic forwarding deprecation](https://docs.bsky.app/blog/2025-protocol-roadmap-spring).
* Add support for adding and reading reactions to and from direct messages.
* Add support for `GetLabelerDeclaration()` and `GetLabelerServices()`.
* Add support for `CreateModerationReport()`, including well-known constants.

### ⚠️ Breaking Changes

#### idunno.AtProto

* Repo operations now return `*Result` records (`ApplyWritesCreateResult`, `ApplyWritesDeleteResult`, `ApplyWritesUpdateResult`, `CreateRecordResult`, `PutRecordResult`). 
  If you are using unwrapped repo operations you will need to update your type declarations, if not using `var`.

#### idunno.Bluesky

* Mirror `idunno.AtProto` return types.

## 0.4.1 - 2025-03-17

### ✅ Fixed

#### idunno.Bluesky

* Fix video uploading code, sample and documentation.

## 0.4.0 - 2025-02-18

### ➕ Added

#### idunno.Bluesky

* Support for user thread gate and post gate preference settings.

## 0.3.0 - 2025-02-15

### ➕ Added

#### idunno.AtProto

* OAuth support.

### ⚠️ Breaking Changes

* Agent constructors no longer take parameters directly. Use the appropriate options class instead.

  For example

  ```c#
  using (var agent = new BlueskyAgent(
    proxyUri: proxyUri,
    loggerFactory: loggerFactory))
  ```

  becomes

  ```c#
  using (var agent = new BlueskyAgent(
    new BlueskyAgentOptions()
    {
      LoggerFactory = loggerFactory,

      HttpClientOptions = new HttpClientOptions()
      {
        ProxyUri = proxyUri
      }
    }))
  ```

* Authentication has be reworked to support OAuth.
  * `agent.Login(Credentials)` has been removed.
     Use `agent.Login(Login(string identifier, string password, string? authFactorToken = null)` instead.

* The `Session` property on an agent has been removed.

  `Credentials` can be accessed by the `Credentials` property.

  The DID for the authenticated user, if any, can be accessed by the `Did` property.

* The agent events for changes in session state have been replaced with events for changes in authentication state.

  The `SessionChanged` event has been removed, replaced by the `Authenicated` event.

  The `SessionEnded` event has been removed, replaced by the `Unauthenticated` events.

  Event arguments have changed to support OAuth credentials. If you are saving authentication state please see the AgentEvents sample for details.

* `RefreshToken()` has been removed, to manually refresh the agent credentials use `agent.RefreshCredentials()`.

#### idunno.AtProto.OAuthCallback

* Local HTTP server for testing OAuth authentication.

## 0.2.1 - 2025-01-05

### ➕ Added

#### idunno.AtProto

* Extra logging in token refresh

### ✅ Fixed

#### idunno.AtProto

* Fixed incorrect JWT DateTime comparison - thank you [alexmg](https://github.com/alexmg).
* Fixed json deserialization errors in `GetSessionResponse`.

#### Samples

* Added catch in Samples.SessionEvents when a bad token is being set on purpose - thank you [peteraritchie](https://github.com/peteraritchie).

## 0.2.0 - 2024-12-27

### ➕ Added

#### idunno.AtProto

* Add support for `GetServiceAuth()`.

#### idunno.Bluesky

* Add support for video.

## 0.1.3 - 2024-12-22

### ➕ Added

#### idunno.Bluesky

* Add self labels for posts.
* *Breaking* - Consolidation of record value classes.

### ✅ Fixed

#### idunno.Bluesky

* Fixed facet positioning.

### ⚠️ Breaking Changes

#### idunno.Bluesky

*  Consolidation of record value classes.

### Docs

* Add Profile editing sample.

## 0.1.2 - 2024-12-19

### ➕ Added

#### idunno.Bluesky

* Adds Profile editing.

### ✅ Fixed

#### idunno.Bluesky

* Fixed positioning bug for `PostBuilder` facets.
* Removed incorrect link length check.

## 0.1.1 - 2024-12-14

### ✅ Fixed

#### idunno.AtProto

* Fixed bug when making requests a personal PDS timed out after authentication.

## 0.1.0 - 2024-12-12

### ➕ Added

#### idunno.AtProto

* PDS authentication and session management.
* List, Create, Get, Put, Delete records.
* Blob uploads.
* Handle and PDS resolution.

#### idunno.Bluesky

* Viewing feeds.
* Viewing a user's timeline and notifications.
* Viewing threads.
* Creating and deleting posts.
* Gating threads and posts.
* Likes, quotes, and reposts.
* Viewing user profiles.
* Following and unfollowing users.
* Muting and blocking users.
* Sending, receiving, and deleting messages.
