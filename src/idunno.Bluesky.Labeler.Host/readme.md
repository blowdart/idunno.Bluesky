# idunno.Bluesky.Labeler.Host

The non-packable, provider-neutral canonical hosting library supplies reusable extensions over
the existing registration and mapping helpers. Thin SQLite, PostgreSQL and MySQL applications select
their existing label-storage and OAuth packages; no new NuGet packages are published.
The base container supplies only ASP.NET runtime infrastructure and the matching CLI.
It contains no canonical executable, database provider, fallback store or secrets.

See the [labeler deployment guide](../../docs/docs/labeler/deployment.md) for environment
configuration, initial local administrator bootstrap, key installation, container deployment,
health checks, image verification, and update/recovery procedures.

For a local build, configure the required `Labeler:*` settings through environment variables
or reloadable JSON configuration, then run:

```powershell
dotnet run --project src\idunno.Bluesky.Labeler.Host.PostgreSQL
```

Select `idunno.Bluesky.Labeler.Host.MySQL` for MySQL or `idunno.Bluesky.Labeler.Host.SQLite`
for a single-host persistent SQLite database. The executable projects' Visual Studio launch profiles use the `Development` environment and loopback-only
`https://localhost:50656` and `http://localhost:50657` endpoints. HTTPS requires the ASP.NET
development certificate. Automatic browser launch is disabled until a landing page is available.
The profile contains no secrets; the deployment-specific settings below are still required.

The shared `appsettings.json` contains only non-secret defaults, with no database selection:
environment-backed signing keys, disabled account/record issuance and remote administration,
no trusted proxies, a forwarding limit of one, and standard logging levels. Environment
variables override these settings.

Supply these deployment-specific environment variables separately:

| Variable | Purpose |
|---|---|
| `Labeler__IssuerDid` | The labeler's issuer DID |
| `Labeler__PublicEndpoint` | The public HTTPS origin |
| `Labeler__ConnectionString` | The persistent SQLite file or protected connection string for the selected external engine |
| `LabelerUI__Enabled` | Optional Xenon UI; defaults to `false` and requires `LabelerModeration__Enabled=true` |
| `LabelerUI__TermsFile` | Optional path to operator-authored HTML inside the Xenon Terms panel; relative paths use the application content root |
| `LabelerUI__PrivacyFile` | Optional path to operator-authored HTML inside the Xenon Privacy panel; relative paths use the application content root |
| `LabelerModeration__Enabled` | Enables the optional moderation backend required by Xenon |
| `Labeler__DataProtection__Certificate` | Secret base64 PKCS#12 bundle with a dedicated RSA private key; required when Xenon is enabled |
| `Labeler__AdministrationAudience` | The labeler's exact `did:...#labeler_admin` service audience; the host derives `did:...#labeler_issuance` for agent issuance routes |
| `Labeler__DeclaredLabels` | Comma-separated permitted label values |
| `Labeler__InitialSigningKeyId` | The key ID used only to initialize database selection |
| `Labeler__SigningKeys__<index>__Id` | A stable key ID |
| `Labeler__SigningKeys__<index>__PrivateKeyBase64` | The protected base64-encoded private PEM for that ID |

Explicitly set `Labeler__AllowAccountLabels=true` and/or `Labeler__AllowRecordLabels=true`
for the target types your policy permits. Remote administration defaults to disabled. Set
`LabelerAdministration__RemoteMode=Enabled` to make authenticated remote administration
available, or `WebUiControlled` to let only the current labeler owner enable or disable it from Xenon.
This gate covers the remote CLI and authenticated Ozone methods. Bot label issuance
(`dev.idunno.labeler.issuance.*`) follows it unless `LabelerAdministration__IssuanceMode` is set,
which accepts the same values; set `IssuanceMode=Enabled` to let bots issue labels without enabling
remote administration. While a gate is disabled its routes return an empty `404`, even though
public label queries still work. To let bots on a private network call issuance over plain HTTP, list
their networks in `LabelerAdministration__PlainHttpIssuanceNetworks__0` and so on. Bots also need team enrollment and a permitting policy; see the
[issuance prerequisites](../../docs/docs/labeler/agent.md#prerequisites-for-label-issuance).
When `RemoteMode` is configured it takes precedence over legacy
`LabelerAdministration__RemoteEnabled`; when omitted, the old Boolean remains supported.
Neither setting bypasses authentication or team authorization. Protected local administration
remains available in every mode. Do not add private keys or database credentials to `appsettings.json`.
Use the optional Data Protection certificate password and previous-certificate settings for
certificate rotation as described in the [deployment guide](../../docs/docs/labeler/deployment.md#required-configuration).

Choose the SQLite, PostgreSQL or MySQL executable/image explicitly. Supply
`Labeler__ConnectionString` through protected environment configuration; no database credentials
or default SQLite connection string are built into the images. SQLite requires a persistent local
volume and is intended for a single host. For PostgreSQL and MySQL, supply the database provider's CA
certificate in `Labeler__DatabaseCaCertificate` (PEM text or single-line base64 DER), or mount it and
set `Labeler__DatabaseCaCertificatePath`; the host then requires TLS and validates the server's
chain and hostname against only that CA. `Labeler__DatabaseProvider`, if supplied, must match the selected variant; it cannot
switch engines.

The host requires an issuer DID, explicit HTTPS public origin, database connection,
separately configured environment keys with database-backed selection by default, an administration DID service audience,
and declared label policy. Missing values fail at startup rather than enabling a permissive
default.

Supply the current key and any retained previous key through separate indexed environment variables:

```text
Labeler__SigningKeys__0__Id=current-key-id
Labeler__SigningKeys__0__PrivateKeyBase64=<base64-encoded private PEM>
Labeler__SigningKeys__1__Id=previous-key-id
Labeler__SigningKeys__1__PrivateKeyBase64=<encrypted base64-encoded previous private PEM>
Labeler__InitialSigningKeyId=current-key-id
```

The previous-key entry is optional. Indices are not key roles: the database selects the active
key, and `InitialSigningKeyId` is used only for first setup, never to bypass coordinated rotation.
Preserve stable IDs when changing entry order. The environment provider is the default; no
signing-key files or volumes are required. Base64 is an encoding, not encryption. Supply each
`Labeler__SigningKeys__<index>__PrivateKeyBase64` through the platform's encrypted environment
settings, with a corresponding `Id`. The deployment guide describes first setup and rotation.
For filesystem-backed deployments only, explicitly set `Labeler__SigningKeyProvider=pem`
and configure the PEM directory and persistent active-key ID file.

All host projects target .NET 10 and remain non-packable. Custom applications can project-reference
`LabelerApplicationExtensions.RunAsync`, or register a provider and call
`AddCanonicalBlueskyLabeler`, `InitializeCanonicalBlueskyLabelerAsync` and
`MapCanonicalBlueskyLabeler`. The individual extensions retain caller ownership of the HTTP
client and signing-key ring. Variant extensions include durable OAuth identities, correlation state
and origin-bound Data Protection keys/revocations when the Xenon UI is enabled.
When enabled, supply `Labeler:DataProtection:Certificate` as a secret base64
PKCS#12 RSA certificate bundle; previous certificates can be retained for key
ring rotation. Unencrypted legacy keys and sign-in state that depends on them are
deleted at startup.

Xenon's Terms and Privacy pages use built-in baseline notices unless the optional `LabelerUI__TermsFile`
or `LabelerUI__PrivacyFile` path is set. The host loads configured HTML fragments at startup and fails
to start if a configured file is missing, unreadable or empty. See the
[notice customization guide](../../docs/docs/labeler/ui.md#replacing-the-terms-and-privacy-pages).

Optional [Xenon moderation](../../docs/docs/labeler/moderation.md) is disabled by
default. Set `LabelerModeration__Enabled=true` to add standard independent-labeler
reports and shared case/appeal/policy administration. The same database, keys,
roles and maintenance coordination are used. Persisted independently verified
policy then replaces configuration-backed issuance permissions; declaration drift
or stale/unavailable verification closes reports and new issuance, not distribution
or safe withdrawal. Remote administration remains independently opt-in.

Build the container from the repository root:

The images copy a pre-published payload and do not compile. Publish it, then build with the payload directory as the build context
(the Linux CLI directories must be named for the architecture you build):

```powershell
$payload = "$env:TEMP\labeler-payload"
dotnet publish src\idunno.Bluesky.Labeler.Cli -c Release -f net10.0 -r linux-x64 --self-contained -p:PublishTrimmed=true -p:PublishSingleFile=true -o "$payload\cli\linux-x64"
dotnet publish src\idunno.Bluesky.Labeler.Host.SQLite -c Release -f net10.0 -p:UseAppHost=false -o "$payload\hosts\sqlite"
dotnet publish src\idunno.Bluesky.Labeler.Host.PostgreSQL -c Release -f net10.0 -p:UseAppHost=false -o "$payload\hosts\postgresql"
dotnet publish src\idunno.Bluesky.Labeler.Host.MySQL -c Release -f net10.0 -p:UseAppHost=false -o "$payload\hosts\mysql"
New-Item -ItemType Directory -Force "$payload\downloads" | Out-Null
docker build --platform linux/amd64 --file src\idunno.Bluesky.Labeler.Host\Dockerfile --tag idunno-bluesky-labeler-base $payload
docker build --platform linux/amd64 --build-arg LABELER_BASE=idunno-bluesky-labeler-base --file src\idunno.Bluesky.Labeler.Host.SQLite\Dockerfile --tag idunno-bluesky-labeler-sqlite $payload
docker build --platform linux/amd64 --build-arg LABELER_BASE=idunno-bluesky-labeler-base --file src\idunno.Bluesky.Labeler.Host.PostgreSQL\Dockerfile --tag idunno-bluesky-labeler-postgresql $payload
```

Use the MySQL project's Dockerfile and the `idunno-bluesky-labeler-mysql` tag for MySQL. Release images are built from the signed payload
produced by the release workflows, and carry the version and commit that payload was built from.

The base image has no inherited health check;
custom derived images must provide their own readiness probe. Stable and independently optional
prerelease publications sign all four images with keyless Cosign, attest their digests and OCI
subjects, and verify anonymous access. Prerelease publication never moves stable or latest tags.
