# idunno.Bluesky.AspNet.Authentication.SQLite

## About

A SQLite implementation of the backing stores for the [idunno.Bluesky.AspNet.Authentication](https://github.com/blowdart/idunno.Bluesky/tree/main/src/idunno.Bluesky.AspNet.Authentication) library.

## Version History

A full [version history](https://github.com/blowdart/idunno.Bluesky/blob/main/CHANGELOG.md) can be found on the project's
[GitHub](https://github.com/blowdart/idunno.Bluesky/) repository.

## How to Use

The stores create or upgrade the database schema the first time they are used, applying the versioned scripts in the package's `Migrations` folder, if the database account in the connection string is allowed to change the schema. Otherwise upgrade it by running the `schema.sql` file included in the package; until it is at the version the package needs, store operations throw `AuthenticationStoreSchemaException`. Then configure the authentication options with stores that use your SQLite connection string.

```c#
string connectionString = builder.Configuration.GetConnectionString("BlueskyAuthentication")!;

builder.Services
    .AddAuthentication()
    .AddBluesky(options =>
    {
        options.IdentityStore = new SqliteIdentityStore(connectionString);
        options.CorrelationCache = new SqliteCorrelationStateCache(connectionString);
    });
```

The identity store uses a seven-day sliding expiration by default. Refresh locks expire after 90 seconds, and correlation state expires after 15 minutes. Alternate lifetimes can be supplied to the constructors.

Expired rows are deleted by the store which wrote them, at most once every five minutes per store instance, so the tables stay bounded without an operator scheduling anything. Pass `expiredEntrySweepInterval` to change how often that happens, or `TimeSpan.Zero` to turn it off and reclaim the rows yourself. Expiry is enforced on read either way, so an unswept row authenticates nobody.

Use a file-backed database for application storage. In-memory SQLite databases do not persist across the separate connections used for store operations.

The package also includes a PowerShell script that creates a new database and applies the schema. The database is created in the current directory unless `-OutputDirectory` is specified.

```powershell
.\New-AuthenticationDatabase.ps1 -OutputDirectory C:\data
```

The script requires the `sqlite3` command-line tool on `PATH` and creates `idunno.Bluesky.AspNet.Authentication.db`. It refuses to overwrite an existing database.

You can install the latest version of the SQLite command-line tool via winget

```powershell
winget install -e --id SQLite.SQLite
```

## Documentation
[Documentation](https://bluesky.idunno.dev/) is available, including API references.
