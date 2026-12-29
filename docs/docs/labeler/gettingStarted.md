# Getting started with a labeler

This page takes you from nothing to a running labeler that has issued its first label. You run a setup
wizard on your computer, deploy a ready-made container, and then label something from a few lines of
C#. You don't need to write anything else until you want your own bot to decide what to label.

## Before you start

You'll need:

* **A Bluesky account to be the labeler.** People subscribe to this account, and setup changes its
  DID document, so use an account dedicated to the labeler rather than your personal one.
* **An account to administer it.** Use your own account rather than the labeler account; the
  [handover section](#4-hand-administration-to-your-own-account) explains why.
* **An account for your bot** to issue labels with. It can be the labeler account, but a separate
  account keeps the labeler's credentials out of your bot.
* **A domain name** for the labeler, such as `labeler.example`. Apps reach your labeler at this
  address.
* **Somewhere to run a container** that serves the labeler over HTTPS on that domain. For example,
  DigitalOcean App Platform, Azure Container Apps, or a Docker host behind a reverse proxy such as
  Caddy.
* **A database.** SQLite is the simplest, but needs a single host with a persistent volume. Otherwise,
  use PostgreSQL 17 or later, or MySQL 8.4 or later.
* **The .NET 10 SDK or later** on your computer, to run the setup wizard. On Windows and Linux you can
  use a [standalone executable](cli.md#standalone-executables) instead.

## A word of warning

* **Labels you publish are permanent.** Bluesky and other apps keep the labels they've seen, even if
  you delete your database. To take a label back, [negate it](issuance.md#withdraw-a-decision).
* **Try it out with a test account first.** Once everything works, run setup again with the real
  labeler account.
* **Keep one database per labeler, and back it up.** Your labels are numbered in a stream that
  subscribers follow. An empty database starts numbering again at 1, and Bluesky ignores or refuses
  labels with numbers it has already seen. If you lose the database, read
  [if you lose or reset the label database](troubleshooting.md#if-you-lose-or-reset-the-label-database)
  before you issue any labels from a new one.
* **To stop running a labeler, retire it.** [Retirement](retirement.md) withdraws it properly;
  deleting the database or the account doesn't.

## 1. Run the setup wizard

On your computer, run:

```text
dnx idunno.Bluesky.Labeler.Cli -- setup
```

The first time, `dnx` asks you to confirm downloading the tool. A setup page then opens in your browser.
It's served only on your computer, and the signing key and certificate it creates never leave it.

Fill in:

* **Labeler:** the labeler account's handle (the wizard looks up its DID) and the HTTPS address it
  will run at, such as `https://labeler.example`.
* **Team:** the first administrator and the account your bot will issue labels with. Use your own
  account as the administrator; the wizard warns you if you enter the labeler account, because it
  would become the owner. The bot's account defaults to the labeler account, and is enrolled as an
  Issuer, which can only issue labels. You can use a separate bot account instead.
* **Database:** the provider and connection string.
* **Labels:** a value, name, description and default setting for each label. The value is what your
  bot uses, such as `beans`; the name and description are what Bluesky users see.
* **Allowed targets:** whether labels can apply to whole accounts, individual records such as posts,
  or both.
* **Remote access:** two choices.
  * **Bot issuance** is selected by default. Leave it selected: your bot needs it to issue labels, even
    on the same machine, because it calls the labeler's web address. Requests still need a signed-in
    team member and are limited to that member's role.
  * **Remote administration** isn't selected. Select it to manage the team, policy and keys with
    `labeler-admin` from your own computer, or to connect Ozone. Without it, administer the labeler
    from inside the container or with Xenon. You can turn it on later.

Select **Build deployment checklist**.

## 2. Follow the checklist

The wizard shows a numbered checklist. Each step says who does it, where and why, and how to check it
worked. In short:

1. Save the settings in your hosting platform, marking the secret ones as secret. You can download them
   all as a `labeler.env` file. It contains your signing key, so keep it safe.
1. Download the labeler declaration, which describes your labels to Bluesky.
1. Deploy the container image, and tell the labeler which proxy to trust.
1. Run `labeler-bootstrap` once inside the container to create the team.
1. Publish the labeler's signing key in its DID document.
1. Publish the labeler declaration. The labeler's Bluesky profile then shows a **Subscribe** button.
1. Let your bot issue labels.

Keep the checklist open until you've saved the settings: it's the only copy of your signing key, and
running setup again creates new keys. If a step doesn't work, see
[troubleshooting a deployment](troubleshooting.md).

## 3. Issue your first label

Create a console app and add the labeler client package:

```text
dotnet new console -o FirstLabel
cd FirstLabel
dotnet add package idunno.Bluesky.Labeler.Agent
```

Replace `Program.cs` with the following, using your labeler's address and DID, your bot's handle, the
DID of the account to label and one of your label values. Put the bot's
[app password](https://bsky.app/settings/app-passwords) in the `BOT_APP_PASSWORD` environment variable
rather than in the code.

```csharp
using idunno.AtProto;
using idunno.Bluesky.Labeler;
using idunno.Bluesky.Labeler.Agent;

string password = Environment.GetEnvironmentVariable("BOT_APP_PASSWORD")
    ?? throw new InvalidOperationException("Set BOT_APP_PASSWORD to the bot's app password.");

using LabelerAgent labeler = LabelerAgentBuilder.Create()
    .WithLabelerService(new Uri("https://labeler.example/"), new Did("did:plc:yourlabeler"))
    .Build();

AtProtoHttpResult<bool> login = await labeler.AccountAgent.Login(identifier: "bot.example", password: password);
if (!login.Succeeded)
{
    Console.WriteLine($"Sign-in failed: {login.StatusCode}");
    return;
}

// Read-only: confirms the bot can reach the labeler and is on its team.
AtProtoHttpResult<IReadOnlyList<string>> available = await labeler.GetAvailableLabels();
if (!available.Succeeded)
{
    Console.WriteLine($"Can't read available labels: {available.StatusCode} {available.AtErrorDetail?.Error}");
    return;
}

Console.WriteLine($"Available labels: {string.Join(", ", available.Result)}");

AtProtoHttpResult<LabelOperationReceipt> issued = await labeler.IssueLabel(
    target: LabelTarget.Account(new Did("did:plc:someone")),
    value: "beans",
    reason: "Talks about beans.");
Console.WriteLine(issued.Succeeded
    ? $"Label issued. Changed: {issued.Result.Changed}"
    : $"Issuing failed: {issued.StatusCode} {issued.AtErrorDetail?.Error}");
```

Run it with `dotnet run`. If `GetAvailableLabels` fails, the
[issuance troubleshooting table](agent.md#troubleshoot-issuance-responses) explains each response.
Labeling an account only works if you allowed account labels in the wizard; for a post, use
`LabelTarget.Record` with the post's AT URI.

To see the result, open the labeled account's profile in Bluesky while signed in as an account that
subscribes to your labeler.

## 4. Hand administration to your own account

If you entered your own account as the first administrator, you can skip this step. If you entered the
labeler account, it's now the labeler's **owner**: an Administrator that can't be removed, suspended
or demoted. That's convenient while you set up, but once everything works, hand ownership to your own
account and reduce the labeler account to Issuer, or remove it if your bot uses a separate account.

### Why

* **Whoever controls the labeler account controls the labeler's identity.** Its DID document says
  which key signs labels and where the labeler runs, and its declaration lists the labels. If that
  account is also the owner, one stolen password gives an attacker the identity and the team.
* **The owner can't be locked out, by design.** That protection stops another administrator taking
  over the labeler, but it also means nobody can remove a compromised owner. Give it to the account
  you protect most carefully, with a strong password and two-factor authentication, that you don't
  use for automation.
* **Bots need only the Issuer role.** If your bot signs in as the labeler account, its password sits
  in your bot's configuration on a server. Reducing that account to Issuer means a leaked password
  can't change the team, policy or signing keys, can't read reports or cases, and can't override
  labels your moderators applied or removed; it can only issue labels and negate labels a bot issued. A separate bot
  account is better still, because it keeps the labeler's identity out of the bot entirely.
* **The audit log shows who did what.** Team and policy changes are recorded against the account that
  made them, so changes made as yourself are attributable to you rather than to a shared account.

### How

You need [remote administration](#1-run-the-setup-wizard) turned on (`LabelerAdministration__RemoteMode=Enabled`;
you can turn it off again afterwards), your own account's DID (shown by
`labeler-admin team list` once you're added) and a terminal in the labeler container. Steps 1 and 2 run
inside the container, where `labeler-bootstrap` gave its user the first administrator's access; on
platforms without `docker exec`, use the platform's console, as you did for bootstrap. Each command
asks you to confirm.

1. Add your own account as an Administrator:

   ```text
   docker exec -it <container> labeler-admin team add you.example --role Administrator --local-endpoint /run/labeler/admin.sock --reason "Add personal administrator"
   ```

1. Transfer ownership to it. Only the current owner can do this:

   ```text
   docker exec -it <container> labeler-admin team update did:plc:you --action TransferOwnership --local-endpoint /run/labeler/admin.sock --reason "Hand ownership to a personal account"
   ```

1. On your computer, signed in as yourself, give your account the container's local access, so you
   can still administer the labeler from inside the container if remote administration is ever off. Only the
   owner can do this, which is why it comes after the transfer. The container runs as `uid:1654`;
   if you ran bootstrap as another user, use the number `docker exec <container> id -u` prints.

   ```text
   dnx idunno.Bluesky.Labeler.Cli -- team update did:plc:you --action BindLocal --credential uid:1654 --labeler-url https://labeler.example --admin-handle you.example --reason "Move container administration to the owner"
   ```

1. Reduce the labeler account to Issuer, or, if your bot uses a separate account, remove it:

   ```text
   dnx idunno.Bluesky.Labeler.Cli -- team update did:plc:yourlabeler --role Issuer --labeler-url https://labeler.example --admin-handle you.example --reason "Labeler account only issues labels"
   ```

   You can also do this from Xenon's **Team and membership** page.

To check, run `dnx idunno.Bluesky.Labeler.Cli -- team list --labeler-url https://labeler.example --admin-handle you.example`
and confirm the roles, then run your bot's `GetAvailableLabels` check again. The
[administration guide](administration.md) describes ownership and the other team protections.

## Next steps

* [Remote labeler client for bots](agent.md): retries, negating labels and querying them.
* [Standalone deployment and updates](deployment.md): every setting, updates and backups.
* [Administration CLI](cli.md): managing the team, policies and signing keys.
* [Optional Xenon moderation](moderation.md): reports, review queues and a web UI.
