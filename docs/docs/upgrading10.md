# Upgrading to version 10

Version 10 treats access tokens as opaque and separates an application's sign-in state from the health of its connection to the user's Personal Data Server (PDS). This guide covers upgrading authentication from 9.x. See the [version history](https://github.com/blowdart/idunno.Bluesky/blob/version/v10.0.0/CHANGELOG.md) for the complete package changes.

| If you maintain | Start here |
|---|---|
| An agent-based app, desktop client, or bot | [Access tokens and sign-in state](#access-tokens-and-sign-in-state) and [Refresh and retry](#refresh-and-retry) |
| An app that saves credentials or manages its own OAuth flow | [Saving and restoring credentials](#saving-and-restoring-credentials) and [OAuth login and in-flight state](#oauth-login-and-in-flight-state) |
| An ASP.NET app, including one with a custom store | [ASP.NET authentication](#aspnet-authentication) |
| A standalone labeler host or Xenon | [Upgrading a labeler to version 10](labeler/upgrading10.md) |

## Access tokens and sign-in state

Rename `AccessJwt` to `AccessToken` and constructor or factory arguments from `accessJwt:` to `accessToken:`. The `accessJwt` and `refreshJwt` fields on AT Protocol password-session responses have not changed. The new SDK names describe how apps should use the values: pass the strings through unchanged, even if they look like JWTs.

| Information you need | Use in version 10 |
|---|---|
| Account identity | The DID from the authentication response. Credentials created from an access token alone may have no DID. When constructing an `AccessTokenCredential`, supply the service and, if known from a trusted source, the DID separately. |
| Access-token expiry | `ExpiresOn`, where provided by the credential type. Its value comes from authentication response metadata, not the token. Treat `DateTimeOffset.MaxValue` as an unknown expiry, not a token that never expires. |
| OAuth permissions | `DPoPAccessCredentials.GrantedScope` from the token response. Do not treat `RequestedScope` as granted. The SDK refreshes explicitly restored OAuth access credentials if their granted scope was not saved. |
| Outbound service authentication | `ServiceCredential.AccessToken` and the issuing service. `ServiceCredential` no longer exposes `Did` or `ExpiresOn` and no longer implements `IAccessCredential`. Account credentials bound to a different issuing service are not accepted for a service-auth request. This does not change validation required of a service that **receives** service-auth JWTs, or how the SDK creates DPoP proofs. |

Replace `IsAuthenticated` with `HasCredentials`, but don't use it as an expiry check or proof that a PDS request will succeed. For example, a tray app can replace an `EnsureAuthenticatedAsync` gate that manually calls `RefreshCredentials` with a local check:

```csharp
// isSignedIn is your app's local sign-in state, not the result of a network probe.
bool canAttemptBlueskyRequest = isSignedIn && agent.HasCredentials;
```

Let the request determine whether the PDS accepts the credentials. Treat **needs reconnecting** as separate from **signed out**: a temporary failure can make polling or posting unavailable without requiring a new login or deleting the saved session.

## Refresh and retry

`RefreshCredentials()` now returns `CredentialRefreshResult`, not `bool`. Check `.Succeeded` for the outcome and `.Status`, `.Error`, `.StatusCode`, or `.Exception` for details. Code that previously watched SDK logs for `invalid_grant` can instead use the result's protocol error when it's available.

| `CredentialRefreshStatus` | What your app should do |
|---|---|
| `Succeeded` | Continue with the new credentials. A concurrent operation may already have performed the refresh. |
| `NotSent` | Keep the saved session. The refresh did not reach the token endpoint; try again when connectivity returns. This is the case to handle when the app launches before networking is available. |
| `Rejected` | Inspect the protocol error, not just the HTTP status. OAuth `invalid_grant`, or a password refresh explicitly reporting `InvalidToken` or `ExpiredToken`, means the old refresh token cannot be used; reconnect or sign in again. A rejection like a rate limit is not proof that the token is invalid. |
| `OutcomeUnknown` | Keep the saved session, but don't retry the same exchange automatically. A timeout after sending or a 5xx can mean the server rotated the token before the error reached your app. It may take a new sign-in to recover. |
| `InvalidResponse` | Don't accept the response or retry the exchange blindly. This includes a missing or unexpected account identity. The old refresh token might already be spent. |
| `Superseded` | Don't clear or overwrite the session on the strength of this result. Recheck which account and credentials are current before doing anything else. |

### Expired access tokens and replay

An XRPC `ExpiredToken` response can trigger a credential refresh before the agent returns the original failure. For OAuth credentials, a `401 Unauthorized` with `WWW-Authenticate: DPoP error="invalid_token"` can trigger the same bounded, coalesced refresh. A bare 401 or an `invalid_token` string in the body is not the OAuth trigger. An `invalid_token` challenge is a recovery signal, not proof the token expired. The bounded `use_dpop_nonce` challenge retry is separate.

**The SDK does not replay the original request after a credential refresh.** Read `AtProtoHttpResult<T>.CredentialRefresh` (also available from `AtErrorDetail.CredentialRefresh`). Refresh success means the agent recovered credentials; the original operation still failed. Decide whether to send the operation once more based on what failed and how it can be rebuilt:

```csharp
using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using idunno.AtProto;

static async Task<AtProtoHttpResult<T>> CallWithOneReplay<T>(
    Func<CancellationToken, Task<AtProtoHttpResult<T>>> send,
    bool isRead,
    CancellationToken cancellationToken) where T : class
{
    AtProtoHttpResult<T> first = await send(cancellationToken);
    if (first.Succeeded || first.CredentialRefresh?.Succeeded is not true)
    {
        return first;
    }

    bool writeWasRejectedBeforeApplying =
        first.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized &&
        string.Equals(first.AtErrorDetail?.Error, "ExpiredToken", StringComparison.Ordinal);

    // For writes, use this helper only if the endpoint rejects ExpiredToken before applying
    // the operation and send can construct the same request body anew.
    return isRead || writeWasRejectedBeforeApplying
        ? await send(cancellationToken)
        : first;
}
```

For example, when a scheduled thread uploads media with `uploadBlob` and then writes a post with `createRecord`, retry only the failed step. If an upload is retried, open a fresh stream over the same media. If the record write alone is retried, reuse the prepared record and the blob references from the successful upload. The same rule applies to chat sends: replay only if the first response establishes that the send was not applied and the body can be rebuilt. Don't replay writes after a timeout, a 5xx, an ambiguous refresh, or a persistence exception. Don't treat the OAuth challenge alone as proof that a particular write was not applied.

### Sleep, resume, and background refresh

Background refresh uses `expires_in` when the OAuth server provides it. Otherwise the fallback interval is **one hour**, with a **15-minute minimum**. It is not a token lifetime guarantee. To use the 1.5-hour interval discussed in [#763](https://github.com/blowdart/idunno.Bluesky/issues/763), set the option when creating the agent:

```csharp
using System;
using idunno.Bluesky;

using BlueskyAgent agent = new(new BlueskyAgentOptions
{
    CredentialRefreshFallbackInterval = TimeSpan.FromMinutes(90)
});
```

For desktop apps, rely on the first recognized rejection after resume as well as the timer; the timer may not run during sleep. Background refresh retries only pre-send failures. `CredentialRefreshMaximumAttempts` controls that burst (default three attempts), after which the next cycle uses the fallback interval. A failed manual refresh doesn't start a retry loop. `EnableBackgroundTokenRefresh = false` disables the timer, not manual or response-triggered refresh.

## Saving and restoring credentials

Saved refresh-only sessions do not need a format migration because access tokens became opaque. Keep the saved DID, issuing service, and refresh token. For OAuth, retain the original DPoP proof key, nonce state, and any client ID, requested scope, and signing-key ID needed by the session. Preserve `DPoPNonces` when available: it keeps nonces separate by origin. Don't regenerate the proof key during restore. See [Saving and restoring authentication](savingAndRestoringAuthentication.md#restoringSessions) for password and OAuth credential construction.

Pass the separately saved DID when restoring either a `RefreshCredential` or a `DPoPRefreshCredential`:

```csharp
CredentialRefreshResult result = await agent.RefreshCredentials(
    credential: restoredCredential,
    expectedDid: savedDid,
    cancellationToken: cancellationToken);
```

The agent rejects a different or missing DID as `InvalidResponse` before replacing credentials or calling `CredentialsUpdatedAsync`. The endpoint may already have processed the exchange, so this does not guarantee that the old refresh token is still usable. With `expectedDid` omitted, the SDK can bind the check to a DID carried by access credentials, but a refresh-only credential carries no DID. Migrate positional `RefreshCredentials(credential, cancellationToken)` calls to the named `cancellationToken:` argument even if you don't specify an expected DID. The no-credential overload still takes a cancellation token as its first argument.

### Persistence after rotation

Persist updated credentials, including the DID, through the awaitable `CredentialsUpdatedAsync` callback. If the save fails, let the exception reach the SDK instead of logging and returning success. For example, with your own `credentialStore`:

```csharp
agent.CredentialsUpdatedAsync = async (args, cancellationToken) =>
{
    await credentialStore.SaveAsync(args.Did, args.AccessCredentials, cancellationToken);
};
```

For an awaited login, refresh, or request that triggers a refresh, handle the persistence exception at the call site. The updated credentials may already be live, and the previous refresh token may be spent. Don't roll back credentials or repeat the exchange to recover from a storage error. Repair persistence from the current session where possible, using updates that cannot overwrite a newer sign-in or recreate a signed-out session. For background refreshes, the agent raises `TokenRefreshFailed` for normal exchange failures and logs an exception from refresh or its notification (event **1127**); your save path should also surface storage failures to the app's own monitoring or UI without logging token values.

## OAuth login and in-flight state

Initial OAuth login binds identity before the SDK returns credentials or publishes a session. Handle- and DID-started logins must return the verified account DID. If login starts from an authorization server, the SDK verifies that the returned DID resolves to a PDS that delegates to the original issuer. These checks use response metadata and discovery, not access-token contents.

If you call `OAuthClient` directly, `BuildOAuth2LoginUri(service, authority, ...)` pins the supplied PDS. If you know the DID, use `BuildOAuth2LoginUriForDid`. If you know only the authorization server, use `BuildOAuth2LoginUriFromAuthority` so the SDK discovers the account's PDS; `OAuthLoginState.ExpectedService` can be `null` for that flow. See [Connecting to Bluesky](connecting.md) for the login flow.

If your app persists `OAuthLoginState`, store the complete SDK-generated object in a store that protects it from disclosure and tampering. Restart any **in-flight** logins that started on an older version and lack the identity-binding fields. This is distinct from restoring an established session with an existing refresh token.

## ASP.NET authentication

### Local sign-in and PDS health

A request can authenticate to your app even if its PDS credentials still need refreshing. Use `HasCredentialRefreshFailed()` from `idunno.Bluesky.AspNet.Authentication` on the request's `ClaimsPrincipal` to show a reconnect warning or to avoid offering actions that depend on a healthy PDS connection. The flag is not persisted, is not set on authentication failures, and is not a substitute for checking the result of a PDS call.

| During an ASP.NET request | Version 10 behavior |
|---|---|
| A nonterminal refresh failure, or the request stops waiting for another refresh | Authenticates if the stored identity still exists, and sets the flag if its credentials still need refreshing. |
| OAuth `invalid_grant` with no usable replacement credentials in the store, or stored credentials that cannot be refreshed | Fails authentication and removes the sign-in record. |
| An unexpected exception such as an identity-store failure | Fails authentication for the request but keeps the record when it still exists. |
| The sign-in record is missing or deleted | Fails authentication; a cookie cannot recreate the record. |

To also fail authentication when the flag is set, handle `OnValidatePrincipal` and call `RejectPrincipal()`. See [Token refresh failures](asp.net.md#token-refresh-failures) for the example. If you monitor authentication outcomes, the `token_refresh_wait_expired` result is removed; see [authentication metrics](metrics.md) for how failures are counted.

### Existing cookies and databases

- **Cookies and records:** Each browser sign-in now has a separate server-side identity record. The protected cookie carries a record key, not a DID used to look up a shared identity. Users with version 9 cookies must sign in again. Old DID-keyed rows are not migrated and expire in the store. A sign-out in one browser no longer removes the other browser's record.
- **SQLite, PostgreSQL, and MySQL:** Upgrade the database before relying on sign-in in production. Stores apply the versioned schema on first use when their database account has permission. If the app can't change the schema, run the upgraded package's `schema.sql` with an account that can. See [Upgrading an existing SQL authentication database](asp.net.md#upgrading-an-existing-sql-authentication-database) for schema versions, event IDs **280–282**, `AuthenticationStoreSchemaException`, and the built-in sign-in unavailable page (HTTP 503).
- **Redis:** There is no SQL migration. Redis Cluster is supported; do not use braces in the instance name, because the SDK uses a hash tag to keep record and lock keys in the same slot.

### Custom `IIdentityStore` implementations

Update the store along with the authentication package. The [`IIdentityStore` remarks](https://github.com/blowdart/idunno.Bluesky/blob/version/v10.0.0/src/idunno.Bluesky.AspNet.Authentication/IIdentityStore.cs) define the claims and concurrency contract.

1. Key records by the generated sign-in `Guid`, not by DID. On `Add`, set `urn:bluesky:aspnet:record-key` in `Guid` `"N"` format and `urn:bluesky:aspnet:record-revision` to `0`. Return the stored claims when reading the record.
2. Make `TryUpdate` an atomic comparison against the expected revision. Advance the revision by exactly one on success. Return `false` for a changed or missing record instead of inserting or overwriting it. Don't use token expiry to order writes.
3. Ensure removal cannot race with a checked update and recreate a signed-out identity. Keep refresh locks per record, acquire atomically, and release only when the caller's ownership token matches.
4. Test two browsers signed in as the same DID, overlapping refreshes and nonce updates, and sign-out while a refresh is in flight.

## Upgrade checklist

- **Agent apps and bots:** Remove JWT parsing and token-validity gates. Test password and OAuth sign-in, a refresh after sleep, and polling or posting after an expired response.
- **Apps that persist credentials:** Restore with the saved DID, classify failures using `CredentialRefreshResult`, and surface save failures. Test launch without a network, a mismatched account, and a failed save after token rotation. Test that ambiguous upload, post, and chat failures cannot cause duplicate writes.
- **Direct OAuth callers:** Deploy with complete protected login state and restart pre-upgrade in-flight logins. Review whether your start method should pin a PDS or discover it after authorization.
- **ASP.NET apps:** Plan for users to sign in again, upgrade the store, and test that a temporary PDS failure shows a reconnect state without deleting the local identity.
- **Custom store authors:** Verify record-key addressing, atomic revision checks, and removal under concurrency before deploying.
