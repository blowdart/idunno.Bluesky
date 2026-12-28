# idunno.Bluesky.AspNet.Authentication.PostgreSQL

## About

A PostgreSQL implementation of the backing stores for the [idunno.Bluesky.AspNet.Authentication](https://github.com/blowdart/idunno.Bluesky/tree/main/src/idunno.Bluesky.AspNet.Authentication) library.

## Version History

A full [version history](https://github.com/blowdart/idunno.Bluesky/blob/main/CHANGELOG.md) can be found on the project's
[GitHub](https://github.com/blowdart/idunno.Bluesky/) repository.

## How to Use

The stores create or upgrade the database schema the first time they are used, applying the versioned scripts in the package's `Migrations` folder, if the database account in the connection string is allowed to change the schema. Otherwise upgrade it by running the `schema.sql` file included in the package; until it is at the version the package needs, store operations throw `AuthenticationStoreSchemaException`. Then configure the authentication options with stores that use your PostgreSQL connection string.

```c#
string connectionString = builder.Configuration.GetConnectionString("BlueskyAuthentication")!;

builder.Services
    .AddAuthentication()
    .AddBluesky(options =>
    {
        options.IdentityStore = new PostgreSqlIdentityStore(connectionString);
        options.CorrelationStateCache = new PostgreSqlCorrelationStateCache(connectionString);
    });
```

The identity store uses a seven-day sliding expiration by default. Refresh locks expire after 90 seconds, and correlation state expires after 15 minutes. Alternate lifetimes can be supplied to the constructors.

To configure the connection in code, for example to trust a database CA certificate loaded from configuration rather than a file, build a `NpgsqlDataSource` with `NpgsqlDataSourceBuilder` and pass it to the `PostgreSqlIdentityStore` and `PostgreSqlCorrelationStateCache` constructors instead of a connection string. Your application owns, and disposes, the data source.

Expired rows are deleted by the store which wrote them, at most once every five minutes per store instance, so the tables stay bounded without an operator scheduling anything. Pass `expiredEntrySweepInterval` to change how often that happens, or `TimeSpan.Zero` to turn it off and reclaim the rows yourself. Expiry is enforced on read either way, so an unswept row authenticates nobody.

## Documentation
[Documentation](https://bluesky.idunno.dev/) is available, including API references.
