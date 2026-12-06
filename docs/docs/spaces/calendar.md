# Build an application-managed calendar

The runnable [Samples.AspNetCalendar](https://github.com/blowdart/idunno.Bluesky/tree/main/samples/Samples.AspNetCalendar) project is an ASP.NET Core Razor Pages application in which **the application decides who can read and write a shared Space**. Users sign in with their own AT Protocol accounts using OAuth. There is no shared account password, service-account writer, or app password.

The [official calendar tutorial](https://atproto.com/guides/private-app-tutorial) introduces a personal calendar. This sample uses the same community calendar lexicons but creates a **managed** Space, with an owner, editors and viewers. Start with the [Spaces overview](index.md) if authorities and authors are unfamiliar.

> [!IMPORTANT]
> Spaces are in public beta. Use test accounts and disposable events while evaluating this sample. Access control is not encryption: the relevant PDS operators can access stored data.

> [!WARNING]
> This is a demonstration, not a production-ready calendar. The app writes access grants to a local JSON file and keeps a separate in-memory snapshot in each process. Multiple instances can use stale permissions or overwrite one another's changes. Use a transactional shared authorization store, such as a database, with appropriate access controls, backups and auditing in a real application. The OAuth signing key is also supplied as a local PEM file; protect it using your deployment's key-management practices. Calendar events themselves are stored in their authors' PDS repositories, not in these local files.

## What you will build

| Account | Read all calendar events | Create, update and delete its own events | Create the Space and manage roles |
| --- | --- | --- | --- |
| Configured owner | Yes | Yes | Yes |
| Editor | Yes | Yes | No |
| Viewer | Yes | No | No |
| Signed-in but unlisted | No | No | No |
| Not signed in | No | No | No |

The configured owner's DID is also the Space authority. The owner is immutable in the running application's grant store and cannot be revoked from its Access page. The protocol independently gives the authority full access; the SDK's managed-access handler does not consult the application decider for authority access.

Each editor's events live in that editor's repository on their PDS, not in the owner's public repository. All accounts use one Space:

```text
at:space/<owner-did>/community.lexicon.calendar.collection/team
```

An event also identifies its author:

```text
at:space/<owner-did>/community.lexicon.calendar.collection/team/<author-did>/community.lexicon.calendar.event/<record-key>
```

The web UI only changes the signed-in author's records. Being the application owner does not make its edit forms cross-author administration tools.

```mermaid
sequenceDiagram
    participant Browser
    participant App as Calendar application
    participant PDS as Account / Space PDS
    Browser->>App: Sign in with own account
    App->>App: Check current application grant
    App->>PDS: Authorized Space request
    PDS->>App: Service-authenticated checkAccess
    App->>App: Verify service token, then consult grants
    App-->>PDS: Read / write decision
    PDS-->>App: Enforce policy and return result
    App-->>Browser: Verified calendar or explicit error
```

The callback can be cached or avoided by existing credentials, and authority requests have the bypass described above; it is not necessarily a callback on every operation.

## 1. Prepare accounts and tools

You need:

* The .NET SDK selected by this repository's `global.json`, and PowerShell 7 for the commands below.
* A checkout containing the Spaces projects and this sample. Released NuGet packages may not contain them yet.
* One owner account on a Spaces-capable PDS. For a meaningful permission exercise, also prepare an editor, a viewer and an unlisted test account; their PDSes must support the Space operations they use.
* Public DNS and HTTPS reachability for the application. The authorization servers and PDSes must be able to fetch its OAuth metadata and DID document and call its access endpoint.
* Either a development HTTPS tunnel to your computer, or an HTTPS deployment with a correctly configured trusted reverse proxy.

This is not a PDS installation tutorial. Confirm that your PDS supports managed Spaces. A normal account on a server without that support is not sufficient. The PDS does not need to know the calendar event lexicon, although it cannot validate an event against a schema it does not know.

From your existing checkout's root:

```powershell
dotnet --version
dotnet build .\samples\Samples.AspNetCalendar\Samples.AspNetCalendar.csproj -c Debug
```

Find each account's DID using its account tools, or resolve its public handle. For example, replace the demonstration handle in this unauthenticated request:

```powershell
$handle = [Uri]::EscapeDataString("owner.example.com")
(Invoke-RestMethod "https://public.api.bsky.app/xrpc/com.atproto.identity.resolveHandle?handle=$handle").did
```

Record the owner, editor and viewer DIDs separately. **A handle is not an application grant.** Do not use somebody else's DID simply because it appears in an example.

## 2. Establish the public origin

The sample requires an origin such as `https://calendar.example.com`: a public HTTPS DNS name, default HTTPS port, and no subpath. Do not configure a localhost URL, an IP address, or a URL ending in `/calendar`.

For a temporary local exercise, one option is a Cloudflare Quick Tunnel. Install `cloudflared` using its [official installation instructions](https://developers.cloudflare.com/cloudflare-one/connections/connect-networks/downloads/), then run this in a separate terminal:

```powershell
cloudflared tunnel --url http://127.0.0.1:5088
```

Keep the connector running. Note the assigned `https://...trycloudflare.com` origin and use that exact value below. Until the application starts, the tunnel will not have a responding backend. A Quick Tunnel URL is temporary: after restarting it, a different hostname means a different OAuth client ID and managing-app DID. Use a stable named tunnel or deployment for anything you want to retain.

The proxy must preserve the public `Host` header and supply `X-Forwarded-Proto: https`. The sample trusts forwarded headers only from the default loopback proxies, which suits a connector on the same computer. It also restricts accepted hosts to the configured public hostname and local loopback names. Do not disable host filtering or clear trusted-proxy allowlists to make a deployment work.

If your reverse proxy is not on loopback, explicitly configure its known address or network in the sample's forwarded-header options before deployment. An arbitrary client must not be able to declare itself HTTPS.

## 3. Create private local storage and an OAuth signing key

The app needs two different kinds of local state: a persistent confidential OAuth client signing key and a persistent application-role file. Neither belongs in the source tree, `wwwroot`, or a publicly served directory.

The following Windows example creates a private directory for your current user and generates an ES256/P-256 private key **without printing it**. Keep the key stable across restarts. Do not overwrite an existing deployment key just to repeat the instructions.

```powershell
$state = Join-Path $env:LOCALAPPDATA "idunno\SpacesCalendar"
New-Item -ItemType Directory -Path $state -Force | Out-Null
$account = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
icacls $state /inheritance:r /grant:r "${account}:(OI)(CI)F"
if ($LASTEXITCODE -ne 0) { throw "Could not restrict the calendar state directory." }

$keyPath = Join-Path $state "oauth-client.pem"
if (Test-Path $keyPath) { throw "A signing key already exists; keep it or choose a separate sample directory." }
$key = [System.Security.Cryptography.ECDsa]::Create(
    [System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    [System.IO.File]::WriteAllText(
        $keyPath,
        $key.ExportPkcs8PrivateKeyPem(),
        [System.Text.UTF8Encoding]::new($false))
} finally {
    $key.Dispose()
}
```

On other operating systems, use an equivalent private directory owned by the application user, restrict its permissions, and generate a P-256 PEM key, for example with `openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256`. Use absolute platform-appropriate paths in configuration.

For production, grant access only to the actual service identity, store secrets with your deployment's secret-management facilities, and back up the key and grants appropriately. ASP.NET development user secrets are a convenience, not an encrypted production secret store.

## 4. Configure this application

Run these commands from the repository root in the same PowerShell session as the preceding step. Replace both demonstration values:

```powershell
$project = ".\samples\Samples.AspNetCalendar\Samples.AspNetCalendar.csproj"
$ownerDid = "did:plc:REPLACE_WITH_YOUR_OWNER_DID"
$origin = "https://REPLACE_WITH_YOUR_PUBLIC_HOST"
$grantsPath = Join-Path $state "grants.json"

dotnet user-secrets set "Calendar:OwnerDid" $ownerDid --project $project
dotnet user-secrets set "Calendar:PublicOrigin" $origin --project $project
dotnet user-secrets set "Calendar:GrantsPath" $grantsPath --project $project
dotnet user-secrets set "BlueskyAgent:OAuthOptions:ClientSigningKeyPath" $keyPath --project $project
dotnet user-secrets set "BlueskyAgent:OAuthOptions:ClientSigningKeyId" "calendar-key-1" --project $project
```

Do not create `grants.json` yourself. If absent, the application starts with only its configured owner; the first role change creates the file. The path must be absolute and outside the application's content root.

You do not supply account passwords to the application, configure an owner refresh token, or paste credentials into a terminal. Accounts authenticate in their PDS's browser-based OAuth flow.

The sample derives the following values from `$origin`:

| Purpose | Derived value for `https://calendar.example.com` |
| --- | --- |
| OAuth client ID and public metadata | `https://calendar.example.com/oauth-client-metadata.json` |
| OAuth redirect URI | `https://calendar.example.com/Bluesky/Callback` |
| Managing application's DID | `did:web:calendar.example.com` |
| Policy's managing-app reference | `did:web:calendar.example.com#calendar-manager` |
| DID document | `https://calendar.example.com/.well-known/did.json` |
| Managed-access callback | `https://calendar.example.com/xrpc/com.atproto.managedspace.checkAccess` |

It publishes its own `did:web` document. You do not need to edit the owner's PLC DID document or add the web app as the owner's PDS.

The OAuth scope is bound to this exact Space and the event collection, with read/create/update/delete and Space creation permission. These are permissions the OAuth client may request, **not application roles**: consenting to them does not make an unlisted account a member or turn a viewer into an editor.

## 5. Start and check public discovery

For the local development setup, enable development configuration so that ASP.NET loads the user secrets:

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --project $project --no-launch-profile --urls http://127.0.0.1:5088
```

Keep this process and the tunnel running. In another terminal, set `$origin` to the same public origin and check:

```powershell
$origin = "https://REPLACE_WITH_YOUR_PUBLIC_HOST"
Invoke-RestMethod "$origin/.well-known/did.json"
Invoke-RestMethod "$origin/oauth-client-metadata.json"
```

The DID document's `id` must match the managing-app DID. Its `service` entry must have the complete `#calendar-manager` ID and your origin as its endpoint. The metadata must advertise the exact client ID and redirect URI above, `private_key_jwt`, and the public signing key; it must not expose the private PEM.

Perform these checks through the public origin, preferably from another network, not just localhost. Login redirects, access gates or tunnel interstitials on these machine-readable endpoints can prevent discovery. Both the metadata and the access callback must remain reachable without a browser session.

The callback is **not unauthenticated authorization**: the SDK verifies the authority's service JWT, its audience, method, lifetime and replay constraints before invoking `CalendarAccessDecider`. A browser cookie or a submitted account DID alone is insufficient to invoke it successfully.

Now open the **public HTTPS origin** in a browser. Do not use the backend's HTTP loopback address for login: secure cookies, the OAuth callback and the managed-app identity all depend on the public origin.

## 6. Bootstrap as the owner

1. Select **Log in**, enter the owner's handle, and complete the PDS's OAuth flow. Check the account and permissions on its consent page.
2. Open **Setup**. Confirm that the authority, `.../team` Space, and managing-app reference are the values you intended.
3. Select **Create or verify the managed calendar**.
4. Open **Access** and add the editor's DID with **Editor**, then the viewer's DID with **Viewer**.

The Setup GET only displays configuration; creation is an antiforgery-protected POST. The app creates a managed Space with a nonpublic policy. If the Space already exists, it checks that its managed policy points to this managing app. It does not silently convert an existing personal or differently managed Space.

If it reports an error, inspect the cause before trying again. A timeout does not establish that the PDS rejected a write, and a successful login does not establish that the PDS implements Spaces.

## 7. Exercise every permission boundary

Use separate browser profiles or private sessions so the test accounts do not share cookies.

As the **editor**, log in and open **Calendar**. Create an event named `Team planning` with an explicit-offset timestamp such as `2026-12-01T10:00:00-08:00` or `2026-12-01T18:00:00Z`. Each event displays its full Space record AT URI beneath its author. Edit its name, then delete it. The page shows write controls only for events authored by the signed-in account; another editor's events are readable but not editable there.

As the **viewer**, log in and confirm that the calendar is readable but there are no write controls. The protection is not merely presentational: all three POST handlers check the editor policy before making a write, even if somebody constructs a request manually. Razor forms also require antiforgery validation.

As the **unlisted account**, sign in and confirm that Calendar, Access and Setup redirect to the **Access denied** page, which returns HTTP 403 with an HTML explanation. The authentication handler logs a warning for each forbidden request. This rejection happens in the web application's role check before any Space read or managed-access callback, so it does not produce a PDS permission error. OAuth login proves account identity, not application membership.

As the **owner**, change the editor to Viewer or choose **No access (revoke)**. New protected actions in this web app consult the current grant snapshot, including for users whose authentication cookies already exist. The server does not trust a role cached in a cookie.

The app's grant update does **not** instantly revoke already issued Space credentials, cached PDS access decisions or an operation already in flight. Other authorized applications may continue to use existing credentials until their expiry or the host's revocation mechanisms take effect. Revocation also neither erases an author's existing records nor retracts copies already downloaded.

## How the sample maps to the SDK

`CalendarGrantStore` owns the explicit editor/viewer grants. The configured authority always has Owner. The sample serializes grants to a temporary JSON file, replaces the configured grants file, and then publishes a changed immutable snapshot for concurrent readers in that process. A failed save does not claim that access changed. The write lock and snapshot are process-local: another instance does not receive updates and can overwrite them, so this is not a production authorization store.

`CalendarAuthorizationHandler` applies the same live grants to Razor Pages. `CalendarAccessDecider` uses them to answer the PDS's managed-access check for this exact Space and an explicitly delegated account. It denies unlisted accounts, other Spaces and app-only requests with no repository DID. The SDK's authority bypass still applies, as described above.

`CalendarService` uses each request's authenticated `BlueskyAgent`, not a singleton logged-in owner. It rechecks the agent account's application role before SDK operations. On update/delete, the browser supplies a record key, never the author to impersonate.

Calendar authors are displayed with a handle only after `DidHandleCache` verifies the handle against the writer's DID; if resolution fails, the UI displays the DID. The cache is shared for the application's lifetime, and handles are resolved only for writers with calendar events after their repository snapshots have been authenticated.

This sample grants access by **account DID**, not by attested client identity. `SpaceSession` supplies account delegation but does not add client attestation. Do not interpret the example as locking the calendar to this one web app, nor assume another app can never use an otherwise authorized account's Space access.

### Records, reads and writes

The community event lexicon requires `name` and `createdAt`; `startsAt` is optional in the record schema. This UI requires an explicit-offset start for events it creates or edits, but can display an unscheduled event written elsewhere. It edits only name/start and retains other fields through `AtProtoRecord.ExtensionData`.

The SDK defaults to requiring server-side lexicon validation. This sample passes `validate: null` for both create and update, so the PDS validates schemas it knows and accepts an unknown lexicon without schema validation. The app validates its name and timestamp inputs, but does not validate every retained extension field against the full community lexicon. Do not treat an accepted write as proof that an unknown schema was validated.

`CalendarJsonContext` registers both the concrete event and `AtProtoRepositoryRecord<CalendarEvent>`. The concrete record has its own `$type` metadata. The composed SDK serializer options accept metadata outside the first JSON property, which matters for records converted from canonical DAG-CBOR ordering.

Reads discover writers and then fetch fresh STAR snapshots through `SpaceSession.GetRepo`. Each writer's records are staged until enumeration finishes and **both** `IsIntegrityVerified` and `IsCommitAuthenticated` are true. A failed snapshot fails the page; it is not displayed as an empty calendar or partially accepted data.

Authenticated snapshots establish each returned writer's state, not the completeness of the writer listing. A server could omit a writer. This deliberately small sample supports at most 100 writers, 100 listing pages and 10,000 records per writer; it reports an explicit error on those limits rather than silently truncating. It is not a background synchronization service.

Updates fetch the existing authenticated record, preserve its original creation time and extra fields, and write a replacement. The Spaces write APIs do not expose a swap-record precondition: concurrent edits are **last-writer-wins**, not optimistic concurrency protected.

See [data operations](data.md), [access decisions](access.md) and [snapshot verification](sync.md) for the corresponding library APIs.

## Deployment and persistence boundaries

This is a runnable single-instance sample, not a complete production calendar service:

* Keep the public origin, owner DID, signing key and grants file stable. Changing the origin changes both the OAuth client and managing-app identity; an existing Space policy will still refer to the old identity.
* The grants file is durable, but only one process should own it. Multiple instances need a transactional shared grant store, not independent file copies.
* The default OAuth identity/correlation stores and service-token replay guard are in-memory. Restarting loses sessions and pending logins. A multi-instance deployment needs suitable shared identity/correlation storage, a shared replay guard and persistent, shared ASP.NET Data Protection keys.
* Preserve HTTPS, secure cookies, antiforgery, host filtering, and explicitly trusted proxies. Bind an unencrypted backend only to loopback or a properly isolated private network.
* Configure the five settings above through your host's configuration/secret facilities; environment-variable keys use `__`, for example `Calendar__OwnerDid`. Production does not load development user secrets automatically.
* Review logging, retention, access audits, backups, rate limits and authorization-cache lifetimes before storing real private schedules. Do not log event bodies or credentials.

Other accounts can retain their previously written records after losing membership. Add an intentional moderation and retention design rather than treating removal from the role file as deletion, especially before extending this into administrative record removal or public reporting.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| Startup rejects the origin or grants path | Use a public HTTPS DNS origin with no subpath and a private absolute grants path outside the application's content root. |
| Startup cannot load the signing key | Check the PEM path, P-256 key format, and permissions for the process identity. Keep private-key material off the console and out of logs. |
| OAuth metadata is unavailable or has wrong URLs | Check the configured origin, HTTPS proxy headers, host preservation and tunnel lifetime. Fetch the public URL without cookies. |
| Login callback fails | Check the exact `/Bluesky/Callback` redirect, stable key/key ID, same public origin, secure cookies and uninterrupted application process. Repeat consent after scope changes rather than assuming old credentials gained new scopes. |
| Login works, but Calendar is denied | Sign in as the configured owner or have that owner grant the current account's DID. A matching display name or handle is not enough. |
| Setup reports `SpaceNotFound` on its first check | This can be expected before the Space exists: setup then attempts to create it. Check the subsequent result and confirm that the page reports success; a failure during creation still needs investigation. |
| Setup fails with unknown method, type or policy | Confirm the owner PDS implements managed Spaces and supports the selected Space type and policy. |
| Creating an event reports `Unknown lexicon type` | Restart the rebuilt sample. It omits the strict validation flag so a PDS can accept an event whose lexicon it does not know; that PDS cannot validate the unknown schema. |
| Space already exists with another policy | Inspect that Space first. Use a different intentional test identity/key or explicitly migrate its policy; the sample will not overwrite it. |
| A PDS cannot obtain managed access | Check public DID resolution, the `#calendar-manager` service, HTTPS callback reachability, service authentication and the requested account's live grant. Never remove service-token verification. |
| Calendar reports an integrity or authentication failure | Do not render the staged records, suppress the error or retry a write blindly. Investigate the source data, credential/key state and host response. |
| Access persists outside this app after revocation | Check outstanding credentials and the PDS's policy-cache/expiry behavior. App role changes cannot erase downloaded data. |

## Finish the exercise

Delete disposable events **while signed in as their authors** before revoking their editor access. The sample intentionally has no delete-Space button: deleting a shared Space affects other accounts and should be a separate explicit administrative decision.

Log each account out, stop the application and tunnel, and revoke the test OAuth client through the PDS's account tools if appropriate. Only after deciding not to reuse this deployment should you remove its particular user-secrets entries and the dedicated key/grants directory you created. Do not delete another deployment's state or expect local cleanup to delete records from PDSes.
