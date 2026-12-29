# Upgrading a labeler to version 10

This guide is for operators upgrading a standalone labeler host, or its Xenon moderation web UI, from
9.x. Labels, cases and the team carry over: the host upgrades the database schema on first start,
adding one table, and doesn't change existing data. Most of the work is configuration. See the [version history](https://github.com/blowdart/idunno.Bluesky/blob/version/v10.0.0/CHANGELOG.md)
for every package change. If you've built your own host on the labeler and authentication packages,
also read [Upgrading to version 10](../upgrading10.md), which covers the library changes, including
custom `IIdentityStore` implementations.

| If you run | You must | Then read |
|---|---|---|
| A host with Xenon enabled (`LabelerUI__Enabled=true`) | Add a Data Protection certificate before upgrading, and expect everyone to sign in to Xenon again | [Xenon needs a Data Protection certificate](#xenon-needs-a-data-protection-certificate) |
| A PostgreSQL or MySQL host that trusts a private database CA | Nothing, but you can replace the mounted certificate file with an environment variable | [Database CA certificates](#database-ca-certificates) |
| A bot that issues labels remotely | Nothing, but consider moving it to the new Issuer role and have it check its permission before issuing | [Bots that issue labels](#bots-that-issue-labels) |
| A host behind DigitalOcean App Platform, Azure Container Apps or another proxy that rewrites headers | Nothing, unless sign-in or bot issuance breaks over HTTPS | [Proxies](#proxies) |

## Before you upgrade

* **Back up the whole database and your configuration.** On first start, a Xenon host deletes its
  unencrypted website keys and sign-ins, so restoring that backup is the only way back to 9.x.
* **Upgrade every host that shares the database at the same time.** A version 10 host upgrades the
  schema when it starts, and a 9.x host refuses to start against the upgraded database. Rolling back
  means restoring the backup.
* **Pin the new image by digest**, as described in [safe updates and rollback](deployment.md#safe-updates-and-rollback).

## Xenon needs a Data Protection certificate

Xenon protects its sign-in cookies with ASP.NET Core Data Protection keys, which the host stores in the
labeler database. In 9.x those keys were stored unencrypted, so anyone who could read the database
could forge a Xenon sign-in. Version 10 encrypts them with a certificate you supply, and refuses to
start Xenon without it:

```text
Configure Labeler:DataProtection:Certificate with a base64-encoded PKCS#12 certificate.
```

Hosts without Xenon don't need the certificate.

### Create the certificate

The certificate is a base64-encoded PKCS#12 bundle containing an RSA private key. It's used only to
encrypt the key ring, so a self-signed certificate is correct. Create it on your own computer with
whichever of these suits you. Each prints one long line: that's the setting's value.

**PowerShell 7**, on Windows, macOS or Linux:

```powershell
$rsa = [System.Security.Cryptography.RSA]::Create(2048)
try {
    $request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new(
        'CN=idunno.Bluesky.Labeler.DataProtection',
        $rsa,
        [System.Security.Cryptography.HashAlgorithmName]::SHA256,
        [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $now = [DateTimeOffset]::UtcNow
    $certificate = $request.CreateSelfSigned($now.AddMinutes(-5), $now.AddYears(10))
    try {
        [Convert]::ToBase64String($certificate.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pkcs12))
    }
    finally { $certificate.Dispose() }
}
finally { $rsa.Dispose() }
```

**OpenSSL**, for example in a Linux or macOS shell:

```shell
openssl req -x509 -newkey rsa:2048 -nodes -keyout dp.key -out dp.crt -days 3650 -subj "/CN=idunno.Bluesky.Labeler.DataProtection"
openssl pkcs12 -export -inkey dp.key -in dp.crt -out dp.pfx -passout pass:
base64 -w0 dp.pfx    # On macOS: base64 -i dp.pfx
rm dp.key dp.crt dp.pfx
```

The [setup wizard](deployment.md#workstation-setup-wizard) also creates one, as
`Labeler__DataProtection__Certificate`, but it creates a new signing key and other settings at the same
time. If you use it for this, copy only the certificate setting into your existing deployment.

Store the value as a **secret** setting, `Labeler__DataProtection__Certificate`, alongside your other
settings, and keep a copy somewhere safe. If you protect the bundle with a password, for example with
`-passout pass:<password>`, also set `Labeler__DataProtection__CertificatePassword`. To replace the
certificate later without signing everyone out, see the Data Protection rows in
[required configuration](deployment.md#required-configuration).

### What happens on first start

The host adds the version 10 website sign-in tables, then deletes every unencrypted Data Protection
key and every saved Xenon sign-in, and logs this warning:

```text
Deleted <count> unencrypted Data Protection keys and invalidated persisted website sign-ins. Users must sign in again.
```

Everyone, including administrators, signs in to Xenon again. Only website sign-ins are removed: labels,
cases, reports, appeals, the team and its local CLI bindings are unchanged, and bots using service
authentication aren't affected. The warning appears only once, because new keys are encrypted.

## Database CA certificates

In 9.x the only way to trust a private database CA was to mount the certificate file in the container
and name it in the connection string, with `Root Certificate` for PostgreSQL or `SslCa` for MySQL.
That still works unchanged.

Version 10 can take the certificate from a setting instead, so you don't need to mount a file:

| Setting | Value |
|---|---|
| `Labeler__DatabaseCaCertificate` | The CA certificate as PEM text, or as a single line of base64 DER. On DigitalOcean App Platform, bind it to the database's `${db.CA_CERT}` variable, replacing `db` with your database component's name. |
| `Labeler__DatabaseCaCertificatePath` | Alternatively, the path of a mounted PEM or DER certificate file. |

With either setting, the host requires TLS and accepts the database server only if its certificate
chains to that CA and matches the server's hostname. To switch:

1. Remove `Root Certificate` (PostgreSQL) or `SslCa` (MySQL) from `Labeler__ConnectionString`. The host
   refuses to start if the CA is configured in both places.
1. Set `Labeler__DatabaseCaCertificate`, or `Labeler__DatabaseCaCertificatePath`, but not both.
1. Redeploy, and remove the mounted certificate file if nothing else uses it.

SQLite hosts don't use a database CA and refuse to start if either setting is present. The
[troubleshooting guide](troubleshooting.md#the-host-doesnt-start) lists each startup message.

## Bots that issue labels

Remote issuance works as it did in 9.x unless you change it: when `LabelerAdministration__IssuanceMode`
isn't set, issuance follows `LabelerAdministration__RemoteMode`, so it's off until that is `Enabled`,
or `WebUiControlled` with the owner's switch turned on, and until then a bot gets an empty 404.

Version 10 adds `LabelerAdministration__IssuanceMode`, which takes the same values and controls bot
issuance on its own. If your bots were the only reason you enabled remote administration, set
`IssuanceMode=Enabled` and `RemoteMode=Disabled`. Version 10 also adds
`LabelerAdministration__PlainHttpIssuanceNetworks`, which lets bots on a private network, such as a
DigitalOcean VPC, call issuance directly over plain HTTP; see
[plain HTTP bot issuance](administration.md#plain-http-bot-issuance-on-a-private-network).

Version 10 adds an authenticated `getIssuanceStatus` query, `GetIssuanceStatus()` in
`idunno.Bluesky.Labeler.Agent`, which reports the bot's team role and which targets the active policy
allows. Have your bot call it, or `getAvailableLabels`, before it issues anything; the
[bot issuance checklist](agent.md#prerequisites-for-label-issuance) explains each prerequisite.

Version 10 also adds an **Issuer** team role for bots. An Issuer can issue labels, negate labels a bot
issued, and use the read-only issuance queries, but can't read reports, cases or the team, can't use
Xenon or Ozone, and can't change a label whose current decision a moderator or administrator made.
Moderator bots keep working unchanged. To reduce a bot to Issuer, run
`labeler-admin team update <bot DID> --role Issuer --reason "Bot only issues labels"`, or change its
role on Xenon's **Team and membership** page; the
[roles table](administration.md#roles-and-persistence) explains the rules. Labels your bot issued
before the upgrade count as moderator decisions, so an Issuer bot can't negate them; a moderator can.
For new installations, `labeler-bootstrap` now enrols a separate issuing account as Issuer rather than
Moderator.

Bots built on `idunno.Bluesky.Labeler.Agent` get a `ModeratorDecision` error when an Issuer's request
is refused for this reason, and `GetIssuanceStatus()` reports the role as `Issuer`. Bots built on the
9.x agent package see it as an unrecognized error.

## Proxies

Hosting platforms such as DigitalOcean App Platform and Azure Container Apps rewrite forwarded headers
in ways the host's default forwarded-header checks reject, which breaks Xenon sign-in and bot issuance
over HTTPS while pages still load. Version 10 adds `Labeler__RequireForwardedHeaderSymmetry`. It
defaults to `true`, the 9.x behavior, so nothing changes unless you set it. Set it to `false` only
together with trusted networks or proxies, such as `Labeler__TrustedNetworks__0`; the host refuses to
start otherwise. The [proxy recipes](troubleshooting.md#the-labeler-is-behind-a-proxy-and-things-break-over-https)
give the settings for each platform.

## Other changes

* **`labeler-bootstrap`** in the images creates the team for new installations. Your team already
  exists, so you don't need it; running it fails with "Initial setup has already been completed" and
  leaves the team unchanged.
* **A SQLite image** is published alongside the PostgreSQL and MySQL images. Changing images doesn't
  move your data between database engines, so keep using the image for your current database.
* **Terms and Privacy pages** for Xenon can come from your own HTML files with `LabelerUI__TermsFile`
  and `LabelerUI__PrivacyFile`. They're optional, but a configured file that's missing, unreadable or
  empty stops the host from starting.
* **`labeler-admin`** can be run with `dnx idunno.Bluesky.Labeler.Cli` on any platform with the .NET 10
  SDK, as well as from the standalone executables and inside the container.

## Upgrade checklist

1. Back up the database and configuration.
1. If Xenon is enabled, create a Data Protection certificate and add `Labeler__DataProtection__Certificate`
   as a secret setting.
1. Optionally, move the database CA from the connection string to `Labeler__DatabaseCaCertificate`.
1. Deploy the version 10 image to every host that shares the database.
1. Check that the root page shows version 10, and, with Xenon, that the log shows the Data Protection
   warning once and you can sign in again.
1. Have your bot call `getIssuanceStatus` or `getAvailableLabels` and confirm it can still issue labels.
1. Optionally, reduce label bots from Moderator to Issuer.
