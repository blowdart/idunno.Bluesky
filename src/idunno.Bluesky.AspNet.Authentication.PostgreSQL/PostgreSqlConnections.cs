// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using Npgsql;

namespace idunno.Bluesky.AspNet.Authentication.PostgreSQL;

/// <summary>
/// Creates the connection factories the PostgreSQL stores use, so both stores accept either a connection string or a data source.
/// </summary>
internal static class PostgreSqlConnections
{
    /// <summary>
    /// Validates <paramref name="connectionString"/> once and returns a factory for new, unopened connections that use it.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is empty or invalid.</exception>
    public static Func<NpgsqlConnection> Create(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        string normalized = new NpgsqlConnectionStringBuilder(connectionString).ConnectionString;
        return () => new NpgsqlConnection(normalized);
    }

    /// <summary>
    /// Returns a factory for new, unopened connections from <paramref name="dataSource"/>, which the caller continues to own.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="dataSource"/> is <see langword="null"/>.</exception>
    public static Func<NpgsqlConnection> Create(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);

        return dataSource.CreateConnection;
    }
}
