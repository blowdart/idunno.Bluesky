# Saving and Restoring Sessions

If you're writing an app you probably don't want to ask your user to authenticate every time your app starts, or to store their login
credentials somewhere on disk. The Agent class provides a way to restore, or authenticate from a stored refresh token
and the URI of the server that issued it.

Events and an awaitable callback are provided so you can react to background token refresh operations and store the updated refresh token for the next time
your application starts.

## <a name="authenticationEvents">Authentication Events</a>

An agent provides four authentication related events that you can subscribe to:

1. `Authenticated`
1. `CredentialsUpdated` - ⚠️ Use [`CredentialsUpdatedAsync`](#credentialsUpdatedAsync) when storing credentials, as it can be awaited and any exception it throws surfaces to the caller.
1. `TokenRefreshFailed`
1. `Unauthenticated`

There is also a `CredentialsUpdatedAsync` callback, an awaitable counterpart to the `CredentialsUpdated` event. It is the callback you should
use to persist credentials, for the reasons described [below](#credentialsUpdatedAsync).

You can subscribe to these events by adding a handler to the event. For example:

```c#
var agent = new BlueskyAgent();

agent.Authenticated += (sender, args) =>
{
    Console.WriteLine("Authenticated");
    // Now persist the refresh token and any DPoPKey and DPopNonce, along with the service URI and DID
    // it belongs to somewhere secure.
    //
    // Optionally you can also persist the handle as an indexer to support multiple accounts within the same application.
};
```

The `Authenticated` event is raised when a login is successful and a new session is created.
The `CredentialsUpdated` event is raised, and the `CredentialsUpdatedAsync` callback invoked, when the background token refresh occurs
or you call `RefreshCredentials()`, use the `CredentialsUpdatedAsync` callback to access the tokens for saving state.
A `TokenRefreshFailed` event is raised when the background refresh fails, or when a manual call to `RefreshCredentials()` fails.
`Unauthenticated` is raised when you call `Logout()`.

> [!IMPORTANT]
> When you handle `Authenticated`, and when credentials are updated,
> it is suggested you store the refresh token, any DPoPKey and DPopNonce, the URI that issued it and the DID it belongs to securely,
> in whatever way is appropriate for your platform (for example the
> [Windows Credential Store](https://learn.microsoft.com/en-us/samples/microsoft/windows-universal-samples/passwordvault/),
> or the [Mac/iOS keychain](https://developer.apple.com/documentation/security/keychain-services)).
>
> If your application supports multiple accounts you should also store the handle that was used to create the session.

Storing the access token is optional, it is meant to be short lived and may no longer be valid when your application restarts.

For OAuth credentials, also save `OAuthClientId`, `RequestedScope`, `GrantedScope`, `ExpiresOn`, `ClientSigningKeyId` and
`DPoPNonces` alongside `DPoPProofKey` and the tokens. Identity, expiry and granted scope come from the authentication
response, not from parsing the opaque access token. `DateTimeOffset.MaxValue` means the expiry is unknown.

> **ASP.NET limitation:** The current identity stores compare expiry to order credential updates. If expiry is unknown,
> unchanged, or decreases, concurrent updates can discard rotated credentials or restore stale ones. A discarded write
> does not throw, so awaiting the persistence callback does not reveal it. Revision-based ordering is tracked in
> [#779](https://github.com/blowdart/idunno.Bluesky/issues/779).

`DPoPNonces` is a snapshot keyed by HTTP origin: authorization-server nonces and PDS
nonces are independent, including when a successful response rotates a nonce. The ASP.NET identity stores and labeler CLI
credential cache preserve this map automatically.

When restoring a `DPoPAccessCredentials` or `DPoPRefreshCredential` directly, assign the saved map to its init-only
`DPoPNonces` property. `new DPoPRefreshCredential(accessCredentials)` retains the same nonce state and proof key.
The older constructors and `DPoPNonce` property remain supported; their single nonce is scoped to the credential's service,
and missing origins are learned through the normal nonce challenge and retry. Saving the map avoids those extra challenges.
Do not regenerate a proof key or replace a retained signing-key ID when restoring a session.

## <a name="credentialsUpdatedAsync">Persisting updated credentials</a>

Use the `CredentialsUpdatedAsync` callback to store your updated values. Unlike the `CredentialsUpdated` event it can be awaited, so the agent waits
for your store to be written before it continues, and any exception it throws surfaces to the caller which triggered the refresh.

```c#
agent.CredentialsUpdatedAsync = async (args, cancellationToken) =>
{
    await credentialStore.SaveAsync(args.AccessCredentials, cancellationToken);
};
```

`CredentialsUpdatedAsync` is a property rather than an event, so assigning to it replaces any callback already set, and only one can be set at a time.
If your handler has nothing to await, return `Task.CompletedTask` from it.

> [!WARNING]
> Prefer `CredentialsUpdatedAsync` over the `CredentialsUpdated` event whenever storing credentials.
> Events cannot be awaited, so an `async void` handler, or one which discards the task it starts, runs unobserved. The agent will
> carry on without waiting for your store to be written, and any exception it throws may be unobserved. Refresh tokens are
> generally single use, so a failed or incomplete persist can leave storage holding a spent token.

If persistence throws after a refresh, the rotated credentials are already live in the agent. The exception propagates;
the agent does not roll back the credentials or repeat the exchange. The normal refresh schedule continues, and the next
successful refresh calls `CredentialsUpdatedAsync` again with newer credentials. Remove stored values when the session
ends, and decide how to handle refresh failures from their actual error details: a rate limit, for example, does not prove
a credential is invalid.

## <a name="restoringSessions">Restoring or recreating a session</a>

To restore a password session, recreate its refresh credential from the values you stored securely:

```c#
AtProtoCredential restoredCredential = AtProtoCredential.Create(
    service: persistedLoginState.Service,
    authenticationType: persistedLoginState.AuthenticationType,
    refreshToken: persistedLoginState.RefreshToken);
```

For OAuth, restore the proof key, nonce state, client identifier and signing-key identifier with the refresh token:

```c#
DPoPRefreshCredential restoredCredential = new(
    service: persistedLoginState.Service,
    refreshToken: persistedLoginState.RefreshToken,
    dPoPProofKey: persistedLoginState.DPoPProofKey,
    dPoPNonce: persistedLoginState.DPoPNonce)
{
    OAuthClientId = persistedLoginState.OAuthClientId,
    RequestedScope = persistedLoginState.RequestedScope,
    ClientSigningKeyId = persistedLoginState.ClientSigningKeyId,
    DPoPNonces = persistedLoginState.DPoPNonces
};
```

Pass the restored credential, and the DID you saved with it, to `RefreshCredentials()`:

```c#
CredentialRefreshResult resumeResult = await agent.RefreshCredentials(
    credential: restoredCredential,
    expectedDid: persistedLoginState.Did);

if (!resumeResult.Succeeded)
{
    Console.WriteLine($"Restore failed: {resumeResult.Status}");
}
```

On success the agent holds the new access and refresh tokens, and `CredentialsUpdatedAsync` receives them for storage.

A refresh credential does not carry a DID and its tokens are opaque, so supplying `expectedDid` is how the agent knows which
account the refresh must return. If the server issues credentials for a different account, or does not identify the account,
the result status is `InvalidResponse`; the agent's existing credentials are kept and `CredentialsUpdatedAsync` is not invoked.
If you omit `expectedDid`, the refresh accepts whichever account the server identifies. To pass a cancellation token, name it,
for example `RefreshCredentials(restoredCredential, expectedDid: did, cancellationToken: cancellationToken)`.

Restoring saved OAuth access credentials through `Login` also refreshes them if their granted scope was not saved.

## <a name="disablingTokenRefresh">Automatic and manual token refresh</a>

Agents refresh access tokens automatically by default. When an OAuth response includes `expires_in`, refresh is scheduled
one minute before expiry. Otherwise the fallback interval is one hour by default; configure
`CredentialRefreshFallbackInterval` (minimum 15 minutes) to change it. Background refresh retries only when the request
was definitely not sent. The delay starts at one minute, doubles after each failure, and is capped at one hour.
After `CredentialRefreshMaximumAttempts` attempts (three by default), the next cycle uses the fallback interval.

If you want to disable automatic authentication token refresh in an agent you can do that by setting the `EnableBackgroundTokenRefresh` property in options to `false`.
Manual refresh and refresh triggered by an `ExpiredToken` or OAuth `invalid_token` response remain available. Inspect the returned
`CredentialRefreshResult.Status`: a sent request with an unknown outcome must not be blindly repeated.

```c#
var options = new BlueskyAgentOptions() { EnableBackgroundTokenRefresh = false };

using (BlueskyAgent agent = new (options))
{
    // Background refresh is disabled; manual and response-triggered refresh remain available.
}
```
