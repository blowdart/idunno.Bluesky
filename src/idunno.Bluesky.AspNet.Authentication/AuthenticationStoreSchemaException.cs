// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.Bluesky.AspNet.Authentication;

/// <summary>
/// Indicates that an authentication store's database is not at the schema version the store requires, and that the store could not upgrade it.
/// </summary>
/// <remarks>
/// <para>
///   The SQL identity stores and correlation state caches check their database's schema version the first time they connect to it.
///   When the database is older than the store requires, the store applies the numbered migrations its package ships. This exception is
///   thrown when that fails, usually because the database account the application uses is not allowed to change the schema.
/// </para>
/// <para>
///   To resolve it, run the migrations newer than <see cref="DatabaseVersion"/> from the store's package against the database, or grant
///   the application's database account permission to change the schema. The store checks again on its next use, so the application
///   does not need to be restarted.
/// </para>
/// <para>
///   The message describes the database and can include the database error, so do not show it to the users of your application.
/// </para>
/// </remarks>
public sealed class AuthenticationStoreSchemaException : InvalidOperationException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AuthenticationStoreSchemaException"/> class.
    /// </summary>
    public AuthenticationStoreSchemaException() : base("The authentication database is not at the required schema version, and it could not be upgraded.")
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AuthenticationStoreSchemaException"/> class with a specified error message.
    /// </summary>
    /// <param name="message">The message that describes the error.</param>
    public AuthenticationStoreSchemaException(string message) : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AuthenticationStoreSchemaException"/> class with a specified error message and the exception that caused it.
    /// </summary>
    /// <param name="message">The message that describes the error.</param>
    /// <param name="innerException">The exception that caused the current exception.</param>
    public AuthenticationStoreSchemaException(string message, Exception innerException) : base(message, innerException)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AuthenticationStoreSchemaException"/> class with a specified error message, the database's
    /// schema version, the version the store requires, and the exception that caused it.
    /// </summary>
    /// <param name="message">The message that describes the error.</param>
    /// <param name="databaseVersion">The database's schema version.</param>
    /// <param name="requiredVersion">The schema version the store requires.</param>
    /// <param name="innerException">The exception that caused the current exception.</param>
    public AuthenticationStoreSchemaException(string message, int databaseVersion, int requiredVersion, Exception? innerException) : base(message, innerException)
    {
        DatabaseVersion = databaseVersion;
        RequiredVersion = requiredVersion;
    }

    /// <summary>
    /// Gets the database's schema version.
    /// </summary>
    /// <value>
    ///   The highest migration applied to the database, or 0 when the database has none of the store's tables. A database created before schema
    ///   versioning reports the version its tables correspond to. 0 when it is not known.
    /// </value>
    public int DatabaseVersion { get; }

    /// <summary>
    /// Gets the schema version the store requires.
    /// </summary>
    /// <value>The version of the newest migration the store's package ships, or 0 when it is not known.</value>
    public int RequiredVersion { get; }
}
