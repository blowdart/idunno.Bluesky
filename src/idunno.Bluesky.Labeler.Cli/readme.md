# idunno.Bluesky.Labeler.Cli

## About

`labeler-admin` is a command-line tool for setting up and administering an AT Protocol labeler.
It is published as a .NET tool package, as signed standalone Windows and Linux executables, and in the labeler host container.

## Key Features

* Protected local access through Windows named pipes or Linux Unix sockets
* Authenticated remote access through Bluesky sign-in
* Label issuance and removal, team management and audit inspection
* Policy publication, signing-key management and labeler retirement
* Verified executable updates and container deployment helpers

## Version History

A full [version history](https://github.com/blowdart/idunno.Bluesky/blob/main/CHANGELOG.md) can be found on the project's
[GitHub](https://github.com/blowdart/idunno.Bluesky/) repository.

## How to Use

With the .NET 10 SDK or later, run it without installing it, on Windows, Linux or macOS:

```text
dnx idunno.Bluesky.Labeler.Cli -- --help
```

Or install it as a global tool:

```text
dotnet tool install --global idunno.Bluesky.Labeler.Cli
labeler-admin --help
```

Without .NET, download and verify the standalone executable for your platform from the project's
[releases](https://github.com/blowdart/idunno.Bluesky/releases).

Administration commands need a running labeler host and an authorized local identity or team account.
Remote access must also be enabled on the host when connecting over HTTPS.

The host container includes the CLI as `labeler-admin`:

```text
docker exec <container> labeler-admin --help
```

## Related Packages

* [idunno.Bluesky.AspNet.Labeler](https://www.nuget.org/packages/idunno.Bluesky.AspNet.Labeler) provides ASP.NET Core hosting and administration.
* [idunno.Bluesky.AspNet.Labeler.UI](https://www.nuget.org/packages/idunno.Bluesky.AspNet.Labeler.UI) provides the optional Xenon web UI.
* [idunno.Bluesky.Labeler.Agent](https://www.nuget.org/packages/idunno.Bluesky.Labeler.Agent) provides a client library for issuing and removing labels.

## Documentation

See the [CLI guide](https://bluesky.idunno.dev/docs/labeler/cli.html) for installation,
commands and permissions, and the [deployment guide](https://bluesky.idunno.dev/docs/labeler/deployment.html)
for host setup.
