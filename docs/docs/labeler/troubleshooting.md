# Troubleshooting a labeler deployment

This page lists the problems people most often hit when deploying the standalone labeler host,
grouped by what you see. Each entry explains the likely cause and how to fix it. For the full
settings reference, see [standalone deployment and updates](deployment.md).

## The labeler is behind a proxy and things break over HTTPS

Almost every hosting platform puts the container behind a proxy or load balancer that handles
HTTPS and forwards plain HTTP to the container. The host only trusts forwarded headers from proxies
you name, so until you configure them it thinks every request arrived over plain HTTP from the
proxy's address. Pages still load, which makes this easy to miss.

### Symptoms

* Signing in to Xenon redirects to an `http://` address, or sign-in fails after the redirect.
* A bot's issuance requests get `403 Forbidden` even though it's an active team member with the right role.
  See [troubleshoot issuance responses](agent.md#troubleshoot-issuance-responses).
* Remote CLI administration is refused.
* Rate limits and audit records show the same few private addresses for every client.
* The log contains `Parameter count mismatch between X-Forwarded-For and X-Forwarded-Proto`.

### Fix

Tell the host which proxy to trust, and how many hops to accept. Add these settings alongside the
others from the setup checklist, then redeploy.

**DigitalOcean App Platform.** App Platform's proxy connects from `100.127.0.0/16`, and it sends two
`X-Forwarded-For` values but only one `X-Forwarded-Proto`, so header symmetry has to be turned off:

```text
Labeler__TrustedNetworks__0=100.127.0.0/16
Labeler__ForwardLimit=1
Labeler__RequireForwardedHeaderSymmetry=false
```

All three are needed. With only the first two, the host still discards the forwarded headers
because their counts don't match, and the only sign is the `Parameter count mismatch` log line.
Reducing `ForwardLimit` doesn't help, because the count check runs first. If Cloudflare is in
front of App Platform, read [Native OAuth and TLS forwarding](deployment.md#native-oauth-and-tls-forwarding)
before changing `ForwardLimit`.

**Azure Container Apps.** Container Apps' ingress overwrites `X-Forwarded-Proto` with a single
value, but appends its own entry to any `X-Forwarded-For` the client sent. Only that rightmost
entry comes from Azure. Any client that sends its own `X-Forwarded-For`, such as a bot behind a
corporate proxy or a CDN in front of the app, produces mismatched counts. Turn symmetry off, and
accept exactly one hop so the host uses only the Azure-supplied entry:

```text
Labeler__TrustedNetworks__0=<infrastructure subnet CIDR>
Labeler__ForwardLimit=1
Labeler__RequireForwardedHeaderSymmetry=false
```

The address to trust is the environment's infrastructure subnet, which hosts the ingress as well as
your app. Create the Container Apps environment in your own virtual network so you know that
subnet. You set it when you create the environment, and you can read it back with
`az containerapp env show --name <environment> --resource-group <group> --query properties.vnetConfiguration.infrastructureSubnetId`
followed by `az network vnet subnet show --ids <subnet id> --query addressPrefix`. Without your own
virtual network, Azure doesn't document the address range the ingress connects from. Don't trust a
guessed or Azure-wide range; use your own virtual network instead. Keep ingress set to HTTPS only
(the default, with insecure connections not allowed), and set the target port to `8080`.

Microsoft's [.NET on Container Apps guidance](https://learn.microsoft.com/azure/container-apps/dotnet-overview#define-x-forwarded-headers)
clears the known proxy and network lists, which trusts forwarded headers from any sender. The
labeler deliberately doesn't support that, which is why the subnet setting is required.

**Your own reverse proxy (Caddy, nginx, Traefik).** Trust the address the proxy connects from, not
its public address. For a proxy container on the same Docker network, find the proxy container's address or the
network's subnet with `docker network inspect <network>`, then set one of:

```text
Labeler__TrustedProxies__0=172.20.0.2
Labeler__TrustedNetworks__0=172.20.0.0/24
```

Configure the proxy to replace, not append to, any `X-Forwarded-For` and `X-Forwarded-Proto` headers
the client sent, and to send `X-Forwarded-Proto: https`. Keep the container's HTTP port reachable
only from the proxy. Most proxies send matching header counts, so leave
`RequireForwardedHeaderSymmetry` at its default unless the log shows the mismatch message.

**Other platforms.** Find the address range the platform's ingress connects to your container from,
which isn't necessarily the platform's published public addresses, and trust that range. Platform
documentation usually lists ingress destination addresses rather than the source address your
container sees. If you can't find it, the
[forwarded headers diagnostics page](deployment.md#native-oauth-and-tls-forwarding) shows the
remote address the host received.

Never trust all networks or enable ASP.NET Core's "forward all headers" shortcut; anyone could then
claim to be any address.

### Check

Sign in to Xenon as a team member and browse to `/Xenon/ForwardedHeaders` (it isn't linked from
the menu). After forwarding, the effective scheme should be `https`. If Xenon isn't enabled, or
sign-in is the thing that's broken, check the log for the `Parameter count mismatch` message and
check that a bot's `getAvailableLabels` call no longer returns `403`.

## The host doesn't start

The host checks its configuration at startup and stops with an error in the log if something is
wrong. Common messages:

| Message | Fix |
|---|---|
| `Configuration value '…' is required.`, for example for `Labeler:IssuerDid` or `Labeler:PublicEndpoint` | Add every setting from step 1 of the setup checklist, with the exact names. Environment variables use `__` where the docs use `:`. |
| `Labeler:RequireForwardedHeaderSymmetry cannot be false unless trusted proxies or networks are configured.` | Add `Labeler__TrustedNetworks__0` or `Labeler__TrustedProxies__0` as well. |
| `Labeler:TrustedNetworks entry '…' must use CIDR notation.` | Write networks with a prefix length, for example `100.127.0.0/16`. Single addresses go in `TrustedProxies`. |
| `Labeler:ForwardLimit must be positive.` | Use `1` unless you trust more than one proxy hop. |
| `Configure either Labeler:DatabaseCaCertificate or Labeler:DatabaseCaCertificatePath, not both.` | Keep one: the certificate itself in `Labeler__DatabaseCaCertificate`, or a mounted file in `Labeler__DatabaseCaCertificatePath`. |
| `Labeler:DatabaseCaCertificate doesn't contain a valid …` or `… must be a PEM certificate or base64-encoded DER certificate.` | Paste the whole PEM, including the `-----BEGIN CERTIFICATE-----` and `-----END CERTIFICATE-----` lines, or a single line of base64 DER. If your platform strips line breaks from PEM, use the base64 form the setup wizard produces. |
| `Configure the database certificate authority either in the connection string or in the labeler settings, not both.` | Remove `Root Certificate` (PostgreSQL) or `SslCa` (MySQL) from the connection string, or remove the labeler CA setting. |
| `SQLite does not use a database CA certificate.` | Remove `Labeler__DatabaseCaCertificate` and `Labeler__DatabaseCaCertificatePath` from a SQLite deployment. |
| A database connection error | Check the connection string and that the container can reach the database server. For PostgreSQL or MySQL with a private CA, set `Labeler__DatabaseCaCertificate` to the provider's CA certificate. |

If the host restarts and your labels are gone, a SQLite deployment isn't using a persistent volume
at `/data`. Every redeploy starts from an empty database. Mount a persistent volume, or use
PostgreSQL or MySQL.

## `labeler-bootstrap` fails

| What you see | Fix |
|---|---|
| `labeler-bootstrap: not found` | You're not inside the labeler container, or the image is older than the bootstrap command. Run it in the app's console or with `docker exec`, using a current image. |
| `Configuration value 'Labeler:BootstrapAdministrator' is required.` or the same for `Labeler:IssuingAccount` | Add both settings from the setup checklist and redeploy before running bootstrap. |
| `Administrator bootstrap failed: …` | The administrator or issuing account couldn't be resolved and verified, or the team was already created with different accounts. Check that both handles or DIDs are correct and that the container can reach the internet to resolve them. Running bootstrap again with the same settings is safe. |

## Labels don't appear in Bluesky

* **The labeler has no Subscribe button.** The labeler declaration hasn't been published. Run the
  `labeler-admin declaration publish` command from the setup checklist.
* **Subscribers don't see labels.** Bluesky can't find the labeler or can't verify its signatures.
  Publish the signing key and HTTPS origin to the labeler account's DID document using the command or
  snippet from the setup checklist, and make sure the origin matches `Labeler:PublicEndpoint`.
* **The signing key was regenerated.** Running setup again creates a new key. Either deploy the new
  key and publish it again, or keep the original settings.

## A bot can't issue labels

An empty `404` usually means bot issuance is turned off (`LabelerAdministration__IssuanceMode`, or
`RemoteMode` when that isn't set), not that the address is wrong. Work
through the [bot issuance checklist](agent.md#prerequisites-for-label-issuance), then use
[troubleshoot issuance responses](agent.md#troubleshoot-issuance-responses) to interpret other
responses. A `403` with `HTTPS is required.` for a correctly enrolled bot is usually the proxy problem described
[above](#the-labeler-is-behind-a-proxy-and-things-break-over-https). If the bot calls the host over a private
network, check the [private network setup](agent.md#call-the-labeler-over-a-private-network) instead.

## If you lose or reset the label database

Bluesky and other apps keep every label they've collected from you, so deleting or losing your
database doesn't remove them. It also breaks your connection to those apps.

Each label your labeler publishes has a sequence number, starting at 1 and counting up. Apps that
subscribe to your labels remember the last number they read and ask to continue from there when they
reconnect. An empty database starts again at 1, so:

* An app that asks for a number above the new database's latest label is refused with a
  `FutureCursor` error, and doesn't receive new labels.
* An app that already read up to, say, 900 ignores your new labels numbered 1 to 900 as already seen.

The labeler can't tell you're in this position, and nothing public reports the old numbering.

### Restore a backup if you can

A restored backup keeps your numbering and your labels, so it's the best fix when the backup is
current. Before relying on it, compare the backup's last published label number (`published` in
`label_state`) with the old database's [high-water mark](#find-the-old-high-water-mark).

If they match, restore the backup and carry on.

If the backup is older, labels published after it was taken are missing, and **the restored database
reuses their numbers**. Apps that already read those numbers ignore the new labels that take them, so
you can't simply restore and carry on. There's no supported way to put the missing labels back under
their old numbers. Instead, start a new, empty database whose labels begin after the high-water mark,
as described below, then reissue the labels you still need and set up your team and policy again.

See [upgrade and back up your database](persistence.md#upgrade-and-back-up-your-database) for why
the labeler can't detect or repair this itself.

### Find the old high-water mark

If you can't restore the database, find the highest label number the old database published. Look in
as many of these as you can, and use the highest number you find:

* An old backup, even one too old to restore. In `label_state`, `published` is the last published
  label number.
* Saved output from `labeler-admin status`. **Labels published** is the number you need.
* Your metrics history for `idunno.bluesky.labeler.sequence.published`, if you collect
  [the labeler's metrics](deployment.md#metrics-collection).
* Your bot's logs. The receipt for each label it issues includes its sequence number.
* The cursor saved by any service of your own that subscribes to your labels.
* The operator of an app that subscribes to your labels, if you can ask them.

Record the high-water mark regularly while things are working, for example by scraping the
`idunno.bluesky.labeler.sequence.published` metric, so you have it if you ever need it.

### Start the new database's labels after the old ones

Before the new database issues any labels, set the number its first label uses to one above the
high-water mark, plus a generous margin in case your record is out of date. For example, if the
highest number you found is 9,214, start at 10,000 or higher.

Use the CLI's [`stream start-at`](cli.md#label-stream-start) command or the **Start the label stream at
a later number** section of Xenon's **Lifecycle** page. Both need an Administrator, show a warning, and
ask you to type the number again to confirm. The change is recorded in the activity history.

```bash
labeler-admin stream start-at 10000 --reason "Replacing the database lost on 2026-03-01; old stream published through 9214."
```

The labeler only allows this while the database has never issued a label, and the starting number can
only move forward. You can correct a typo with a higher number until the first label is issued. After
that, the starting number is fixed.

Apps that ask to continue from an old number below the new start are told their cursor is out of date
and continue from your new first label. Apps that ask for a number above the new start are refused
until your labeler catches up with it, which is why the margin matters.

### Deal with labels from the old database

The new database doesn't know about labels the old one issued, but subscribers still have them. To
withdraw one, issue the same label again and then [negate it](issuance.md#withdraw-a-decision). The
negation withdraws the label everywhere, including the copy from the old database.

If you can't find the high-water mark, or apps keep refusing your labeler, the last resort is to run
the labeler under a new account. Users have to subscribe to the new labeler. Labels from the old
account stay with subscribers unless you can still negate them from that account.
