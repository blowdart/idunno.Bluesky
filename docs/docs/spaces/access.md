# Spaces access and authentication

[Spaces overview](index.md) · [Getting started](getting-started.md) · [Shared ASP.NET calendar](calendar.md)

## Three separate permission decisions

The space authority determines who can access a space. An OAuth grant determines what an application may do on behalf of an account. The application may impose additional rules on the data it serves. Passing one of these checks does not imply passing the others.

```mermaid
flowchart TD
    Account["Account requests an operation"] --> Policy{"Space policy admits the account?"}
    Policy -->|No| Deny["Deny"]
    Policy -->|Yes| OAuth{"App's OAuth grant permits this operation?"}
    OAuth -->|No| Deny
    OAuth -->|Yes| Rules{"Application rules permit this operation?"}
    Rules -->|No| Deny
    Rules -->|Yes| Allow["Perform the permitted operation"]
```

In words: space access is not an OAuth permission, and neither replaces application authorization. This diagram describes the decisions, not a prescribed ordering of network requests. An app's owner/editor/viewer roles are not built-in Spaces roles; see the [shared calendar tutorial](calendar.md) for an application-owned policy.

## Authentication

Space methods called with the account's own session reject app passwords, including privileged app passwords, with `InvalidToken` (`Bad token scope`). Use OAuth with the appropriate `space:` scopes, or a full account-password session for scripts and tests. The SDK returns the server error in `AtErrorDetail`; it does not convert an app-password session into a full session. Requests authenticated with a space credential, delegation token, or service authentication are unaffected by this restriction.

`SpaceScopeBuilder` builds a `space:` scope with explicitly selected actions. Include `atproto` separately in the OAuth options. For example, to inspect your own Bulletin board and create and delete posts:

```csharp
string spaceScope = SpaceScopeBuilder.ForSpaceType(new Nsid("my.bulletin.board"))
    .WithSpaceKey("self")
    .WithCollections(new Nsid("my.bulletin.post"))
    .WithActions(SpaceScopeActions.ReadSelf | SpaceScopeActions.Create | SpaceScopeActions.Delete)
    .Build();

OAuthOptions options = new()
{
    ClientId = "http://localhost",
    Scopes = ["atproto", spaceScope]
};
```

This configuration fragment uses `idunno.AtProto`, `idunno.AtProto.Authentication`, and `idunno.AtProto.Space`; it does not perform login. Follow [OAuth permissions](../oauth/oauthPermissions.md) and [local OAuth development](../oauth/localOAuthDevelopment.md) to configure and complete an OAuth flow.

The authority defaults to the account being authorized, and the space key defaults to any key. Read actions do not depend on collection permissions. When a named space type has no collections specified, an authorization server may expand its declared collections for writes; a wildcard space type cannot be expanded this way. Specify collections explicitly when possible. The reference scope formatter cannot safely round-trip explicit authority DIDs containing percent escapes, so `Build` rejects them. A `self` scope can also be affected if the authorized account's DID contains percent escapes, because the reference authorization server substitutes that DID into the issued scope. The SDK logs a warning when a directly returned space scope exposes an authority that may be decoded incorrectly. Opaque `ref:` scope references cannot be inspected for this issue.

Use `WithAnyAuthority()` when requesting access to spaces owned by other accounts, or `WithAuthority(did)` to select one authority. `Read` can cover other authors' repositories; `ReadSelf` is restricted to the authorized account's repository. Creation also needs the management permission, for example `.WithManageOperations(SpaceScopeManageOperations.Create)` in addition to the selected actions. Request only what the app needs. These scopes do not make a nonmember a member.

`SpaceScope.Parse` and `TryParse` inspect individual **granted** `space:` scopes. `Matches` checks all requested record-action flags; `MatchesManagement` checks management flags separately. `Read` implies `ReadSelf`, reads ignore collections, and writes require an explicitly granted collection or `collection=*`. Missing collections are not inferred from a declaration. Supply the granting account's DID to resolve `authority=self`; without it, that authority matches nothing.

```csharp
SpaceScope granted = SpaceScope.Parse(grantedSpaceScope);
bool canCreate = granted.Matches(
    space: space,
    actions: SpaceScopeActions.Create,
    collection: new Nsid("my.bulletin.post"),
    accountDid: accountDid);
```

Here `grantedSpaceScope` is one returned OAuth scope, not the complete space-separated scope string. Check each concrete grant as appropriate; an opaque `ref:` scope must first be resolved by the authorization server. These local checks do not authorize a request, prove policy membership or replace handling server denials.

## Policy and membership

The SDK models personal, member and managed-space policies with `PersonalSpacePolicy`, `MemberSpacePolicy` and `ManagedSpacePolicy`:

| Policy | Access decision |
| --- | --- |
| Personal | The authority's own access. |
| Member | The authority manages members and their read/write access. |
| Managed | A managing application makes access decisions. |

Other policy types are preserved as `UnknownSpacePolicy`, which can also be constructed from a JSON object containing its `$type`. Policy fields are defined by the corresponding Lexicons: [personal-space policy](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/personalspace/policy.json), [member-space policy](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/memberspace/policy.json), and [managed-space policy](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/managedspace/policy.json).

`UpdateSpacePolicy<TPolicy>` reads the latest policy before invoking a merge callback. It rejects an unexpected policy class and a replacement with a different lexicon `$type`, including changes between two `UnknownSpacePolicy` discriminators. Preserve fields you do not intend to change:

```csharp
AtProtoHttpResult<EmptyResponse> policyUpdate = await agent.UpdateSpacePolicy<MemberSpacePolicy>(
    space: space,
    update: current => new MemberSpacePolicy
    {
        PublicRead = true,
        PublicWrite = current.PublicWrite,
        PublishPolicy = current.PublishPolicy,
        PublishMembers = current.PublishMembers,
        AllowedApps = current.AllowedApps
    },
    cancellationToken: cancellationToken);
```

Inspect `policyUpdate.Succeeded`. A failed read is returned without invoking the callback or writing. This is **not atomic**: the protocol has no compare-and-swap revision, so concurrent changes can be overwritten. Use `UpdateSpace` only when intentionally replacing the complete policy, including policy-type migrations that discard policy state.

`PutSpaceMembers` adds members or updates their read and write access, and `RemoveSpaceMembers` removes them; each accepts at most 100 entries. `ListSpaceMembers` returns a page of members with an optional cursor. Its limit is 1–1000, with a server default of 100. These methods require authentication as the space authority and a member-space policy; nonexistent members are ignored on removal.

Given an authenticated authority `agent`, a member-space reference `space`, and a `cancellationToken`:

```csharp
SpaceMember member = new() { Did = "did:plc:example", Read = true, Write = false };
AtProtoHttpResult<EmptyResponse> update = await agent.PutSpaceMembers(
    space,
    [member],
    cancellationToken: cancellationToken);
```

Check `update.Succeeded` before assuming the change took effect. Types are in `idunno.AtProto` and `idunno.AtProto.Space`.

`SpacePolicyRecord` represents the published `com.atproto.space.policy` record at key `self`. `SpaceMemberRecord` represents a published `com.atproto.memberspace.member` record keyed by the member DID; unlike `SpaceMember`, it does not contain the DID in its value. These records are authoritative only in the space authority's repository. Unknown policy union values are retained.

## Space credentials and authenticated reads

### Manual credential management

`GetSpaceDelegationToken` obtains a short-lived user delegation from the account's PDS. `AuthorizeSpaceSync` resolves the space authority's PDS and exchanges that delegation, an optional supplied client attestation, or the policy's other authorization mechanism for a `SpaceCredential`. Despite its name, authorization alone does not synchronize records.

The SDK verifies delegation and credential JWT signatures against the issuer's DID signing key, their exact space and issuer, their lifetime, and the credential's binding to a freshly generated P-256 proof key. Agents use their configured PLC directory for host discovery and issuer/author-key verification. Delegation tokens are single-use: authorization consumes one even if the HTTP request fails, because the authority might have received it. A canceled operation that never starts authorization does not consume it. The caller owns the delegation token and must dispose it when finished, including when it was never consumed; authorization does not dispose it. Disposal releases the SDK's token reference but cannot guarantee erasure of managed strings, revoke the token, or cancel an authorization already in progress.

Handle unsuccessful results through `StatusCode` and `AtErrorDetail`, as with other agent methods. This fragment assumes an authenticated `accountAgent`, a separate `readerAgent`, a space reference `space`, a full space-record URI `recordUri`, and a `cancellationToken`:

```csharp
AtProtoHttpResult<SpaceDelegationToken> delegation = await accountAgent.GetSpaceDelegationToken(
    space,
    cancellationToken: cancellationToken);

if (delegation.Succeeded)
{
    using SpaceDelegationToken token = delegation.Result;
    AtProtoHttpResult<SpaceCredential> authorization = await readerAgent.AuthorizeSpaceSync(
        space: space,
        delegationToken: token,
        cancellationToken: cancellationToken);

    if (authorization.Succeeded)
    {
        using SpaceCredential credential = authorization.Result;
        AtProtoHttpResult<AtProtoRepositoryRecord> record = await readerAgent.GetSpaceRecord(
            uri: recordUri,
            credential: credential,
            cancellationToken: cancellationToken);
    }
}
```

These types are in `idunno.AtProto`, `idunno.AtProto.Space`, and `idunno.AtProto.Repo`. The reading agent does not need an account session. Authorization and reads do not forward the account's access token, even when the destination is the account's PDS. The fragment omits application-specific failure handling; inspect each unsuccessful result.

Each explicit authorization returns a separately owned disposable credential. Dispose it when access is no longer needed; expiry also releases its token and destroys its private key. Both the credential and delegation token expose `IsDisposed`, which remains readable after disposal; their other properties throw `ObjectDisposedException`. Expiration and delegation consumption do not set `IsDisposed`. Checking `IsDisposed` does not prevent another thread from disposing the object before it is used. The SDK does not expose raw space credentials or private proof keys, or support importing those credentials. Delegation proofs have a separate, one-use [cross-process handoff](#external-authorization-providers). A credential is scoped to one space but can be used with different record authors' PDSs in that space. Revocation can invalidate it before its advertised expiry, so handle authorization failures rather than retrying indefinitely.

### Agent-managed session

Account-backed sessions use the authenticated account's own PDS and account credentials for reads of that account's repository. This supports an OAuth `read_self` grant without obtaining a space delegation or credential, and never forwards the account token to another author's PDS. Own-record reads check the original URI, value and CID but do not request a record MAC, matching the official SDK. Own-repository snapshots, latest commits and operation pages still request and verify commit MACs; blob streams still verify the requested CID at EOF. Account-path HTTP 401 results are returned without trying space authorization.

Public-read sessions (`UseAccountDelegation = false`) do not take this account-authenticated shortcut, even for the agent's own repository. Other authors always use the space-credential path.

For reads that require space credentials, `BeginSpaceSession` manages the credential lifecycle. An authenticated agent lazily obtains a delegation and credential on first use of that path; an unauthenticated agent can read spaces that permit public access. Set `SpaceSessionOptions.UseAccountDelegation` to `false` to request public access without account delegation even when the agent is authenticated. Both modes cache the credential and renew it shortly before expiry. `SpaceSessionOptions` also supplies an optional async client-attestation provider and notification registration, both applied to initial authorization and each renewal. If a space-credential read is rejected with HTTP 401, the session renews and retries it once; it does not retry other failures or retry the request a second time. Concurrent renewal requests share one credential through a single-flight gate. Renewal failures are returned to the calling read; the session does not fall back to an expired credential. Existing operations are allowed to finish when the session ends, while new ones are rejected. `EndSpaceSession` waits for those operations and releases the credential; `SpaceSession` also implements `IAsyncDisposable`, so `await using` is a convenient alternative. Logout, replacing or clearing the agent's credentials, or disposing the agent ends its sessions.

Given an authenticated `agent`, a space reference `space`, an author's `writerDid`, and a `cancellationToken`:

```csharp
await using SpaceSession session = agent.BeginSpaceSession(space);

AtProtoHttpResult<PagedReadOnlyCollection<AtProtoRepositoryRecord>> records =
    await session.ListRecords(repo: writerDid, cancellationToken: cancellationToken);

AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>> writers =
    await session.ListWriters(cancellationToken: cancellationToken);
```

Call `await agent.EndSpaceSession(session)` explicitly when the end of the session is determined at runtime; disposal at the end of the `await using` scope is idempotent. Inspect the results; a successful listing is not proof of completeness or authorship. See [data verification](data.md#authenticated-record-reads) and [synchronization](sync.md).

The renewal margin is the smaller of one minute and half the credential's signed lifetime. Short-lived credentials are therefore cached instead of being renewed on every request. Signed expiry is still a hard stop, with no expiry grace period: the private proof key is destroyed at expiry. Unlike the official verifier's five-second expiry tolerance, this client never starts a request with an expired credential. It accepts at most five seconds of future issue/not-before skew, and retains the one-minute delegation and one-hour credential lifetime bounds.

### External authorization providers

A separate synchronization service should not receive user OAuth access/refresh tokens or the application's private client-signing key. The account-owning application obtains a fresh `GetSpaceDelegationToken` result, calls `SpaceDelegationToken.Export()` once, and sends that JWT with any freshly signed client attestation over an authenticated, confidential backend channel. Export consumes the original wrapper even if delivery later fails. Never persist or log the returned JWT, return it to a browser, or retry an uncertain delivery.

The receiving service calls `ImportSpaceDelegationToken` to verify the JWT's signature, delegation type, exact space and audience, issuer and lifetime. An optional expected `issuer` binds it to a known account. Otherwise, the untrusted `iss` only selects the DID whose key must verify the signature; it proves neither membership nor an eligible application grant. No account session is needed. A fresh import is not global replay protection: the broker and service must reject duplicate proof deliveries across imports, connections and processes.

For managed renewal, configure `SpaceSessionOptions.AuthorizationProvider`. It returns a `SpaceAuthorizationProof` pairing the imported delegation with its matching client attestation. This fragment assumes `requestAuthorization` is an application-supplied async callback returning a validated `(string DelegationToken, string? ClientAttestation)` pair from its authenticated broker:

```csharp
SpaceSessionOptions sessionOptions = new()
{
    AuthorizationProvider = async cancellationToken =>
    {
        (string delegationJwt, string? clientAttestation) = await requestAuthorization(cancellationToken);
        SpaceDelegationToken delegation = await readerAgent.ImportSpaceDelegationToken(
            space: space,
            token: delegationJwt,
            cancellationToken: cancellationToken);
        return new SpaceAuthorizationProof(delegation, clientAttestation);
    }
};

await using SpaceSession session = readerAgent.BeginSpaceSession(space, sessionOptions);
```

The provider is invoked on initial authorization, pre-expiry renewal and the single HTTP-401 renewal retry. Each invocation must return a fresh proof. Returning transfers ownership of its delegation to the session, which disposes it on success, refusal, cancellation or transport failure; the provider owns cleanup before returning. Provider exceptions propagate, with no fallback to public access or the agent's account. External-provider sessions never use the own-account read shortcut, even when the reading agent is authenticated.

An external provider takes precedence over `UseAccountDelegation`. Combining it with `ClientAttestationProvider` is rejected: the paired callback owns both proofs. Notification registration is still sent on each authorization. The SDK does not choose grants, implement broker protocols or automatically try a different grant after `AccountNotAuthorized`; the application owns eligible-grant selection, bounded exclusions, policy/revocation checks and transport deadlines. Renewal remains demand-driven, so an idle service must schedule maintenance to keep its notification registration alive.

### Verification failures versus HTTP errors

Local Spaces verification failures throw specific exceptions: `SpaceTokenException` for invalid or expired tokens, `SpaceSignatureException` for an invalid credential proof, `SpaceKemException` for an invalid repository KEM key, `SpaceMacException` for a missing or invalid response MAC, `SpaceRepoVerificationException` for invalid repository, commit or record data, `SpaceRepoGapException` for missing or divergent synchronization history, and `SpaceMetaArchiveException` for invalid metadata archive content. These derive from `SpaceException` and expose the official protocol failure `Code`; token codes distinguish claim, signature and expiry failures. Malformed STAR framing or common metadata raises `StarParseException`. Ordinary HTTP endpoint errors still return `AtErrorDetail`, even when their error name matches one of these codes.

Do not treat a verification exception as a successful read or publish partially verified state. Cancellation and programming errors also remain exceptions, rather than HTTP results.

## Credential proofs and client attestations

The credential proof deliberately covers only the credential and repository audience, not the request method or URL. It is reusable until expiry. It is not a request-body-bound proof either. Response MACs are not transferable proof of authorship, and neither mechanism encrypts records. Custom HTTP clients must protect resolved services against SSRF and disable automatic redirects.

Custom clients can use `SpaceCredential.SignRequest` to add a proof to an HTTP request. It checks the credential's space and lifetime but does not check the destination URL. `SpaceSignature.Verify` verifies the proof against a P-256 key DID; it does not verify the credential, its lifetime, its key binding or its intended audience.

Applications with a published OAuth client signing key can create a client attestation for authorization. Given the published `clientId`, its `clientSigningKey`, a space reference `space`, a `readerAgent`, and a `cancellationToken`:

```csharp
string attestation = SpaceClientAttestation.Create(
    clientId: clientId,
    audience: $"{space.SpaceDid}#atproto_pds",
    signingKey: clientSigningKey);

AtProtoHttpResult<SpaceCredential> result = await readerAgent.AuthorizeSpaceSync(
    space: space,
    clientAttestation: attestation,
    cancellationToken: cancellationToken);
```

The public JWK must be published under the signing key's ID. Attestations expire after one minute by default and have a fresh random JWT ID.

`SpaceNotificationRegistration` optionally supplies a base HTTPS callback endpoint and opaque secret to authorization. `SpaceNotificationHandler` and the `idunno.AtProto.AspNet.Spaces` endpoint helpers receive the resulting registration confirmation and update callbacks; the application supplies the registered secret, retains updates and keeps the same registration when renewing. See [synchronization](sync.md#notifications-and-external-services).

## Hosting a managed-space decision endpoint

For hosts implementing managed spaces, `AtProtoServer.CheckManagedSpaceAccess` calls the managing application, not the authority's PDS. It requires a service-auth credential intended for that application, obtained by the host; an ordinary account session is not a substitute. Its optional `repo` and attested OAuth `clientId` identify the requester.

The managing-app endpoint URL comes from the DID document, not from `publishPolicy`. The managed-space policy's `managingApp` field contains a DID service reference in the form `did#serviceId`. The authority's PDS resolves that DID, selects the matching DID-document service entry by its fragment (for example, `#managed-space`), and takes the entry's `serviceEndpoint` as the base URL. It then appends `/xrpc/com.atproto.managedspace.checkAccess` and supplies the `space`, optional `repo`, optional `clientId`, and a service token whose audience is the `managingApp` reference and whose method is `com.atproto.managedspace.checkAccess`. Configure the managing application's DID document with an HTTPS `serviceEndpoint` that is reachable by the authority PDS.

The framework-neutral `ManagedSpaceAccessHandler` in `idunno.AtProto` verifies that token and passes an authenticated check to your `IManagedSpaceAccessDecider`. The `idunno.AtProto.AspNet.Spaces` package builds on it with dependency-injection and endpoint helpers. This registration fragment assumes an ASP.NET Core `builder` and `app`, and your own implementation of `MyAccessDecider`:

```csharp
builder.Services.AddManagedSpaceAccess<MyAccessDecider>(options =>
{
    options.ManagingApp = new AtProtoServiceReference(
        new Did("did:plc:your-managing-app"),
        "managed-space");
});

app.MapManagedSpaceCheckAccess();
```

The `managed-space` fragment must match the service entry ID in the managing application's DID document. The helper requires HTTPS, rejects repeated request values, and returns the standard XRPC success or error shape. Its replay guard is in-memory by default; multi-instance managing apps should provide a shared implementation of `IServiceTokenReplayGuard`.

This is endpoint wiring, not a complete permissioned application. The decider must implement the app's policy, and the app must enforce its own rules on browser/API requests, cached data, and writes. Follow the [shared ASP.NET calendar walkthrough](calendar.md) and its [source sample](https://github.com/blowdart/idunno.Bluesky/tree/main/samples/Samples.AspNetCalendar) for owner/editor/viewer decisions.

## Further reading

* [Official Spaces data and app permissions](https://atproto.com/guides/spaces-data)
* [Official permission requests](https://atproto.com/guides/permission-requests#space-permissions)
