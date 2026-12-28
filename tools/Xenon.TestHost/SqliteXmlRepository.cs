// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Xml;
using System.Xml.Linq;

using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Data.Sqlite;

namespace Xenon.TestHost;

/// <summary>Retains the test host's append-only Data Protection key ring in its SQLite database.</summary>
internal sealed class SqliteXmlRepository(string database) : IXmlRepository
{
    private readonly string _connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = database,
        Pooling = false
    }.ToString();

    /// <summary>Creates the repository and imports the previous file-backed key ring once, in one transaction.</summary>
    internal void Initialize(string directory, ILoggerFactory loggerFactory)
    {
        using SqliteConnection connection = new(_connectionString);
        connection.Open();
        using SqliteTransaction transaction = connection.BeginTransaction();
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'xenon_data_protection_keys'";
        if (Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 0)
        {
            command.CommandText = """
                CREATE TABLE xenon_data_protection_keys (
                    id INTEGER PRIMARY KEY,
                    friendly_name TEXT,
                    xml TEXT NOT NULL
                )
                """;
            command.ExecuteNonQuery();
            FileSystemXmlRepository previous = new(new DirectoryInfo(directory), loggerFactory);
            foreach (XElement element in previous.GetAllElements())
            {
                Insert(connection: connection, transaction: transaction, element: element, friendlyName: null);
            }
        }

        transaction.Commit();
        DeleteLegacyUnencryptedKeys(directory);
    }

    /// <inheritdoc/>
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using SqliteConnection connection = new(_connectionString);
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT xml FROM xenon_data_protection_keys ORDER BY id";
        using SqliteDataReader reader = command.ExecuteReader();
        List<XElement> elements = [];
        while (reader.Read())
        {
            using StringReader text = new(reader.GetString(0));
            using XmlReader xml = XmlReader.Create(text, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            });
            elements.Add(XElement.Load(xml));
        }

        return elements.AsReadOnly();
    }

    /// <summary>Deletes plaintext keys and invalidates persisted sign-ins that depend on the old key ring.</summary>
    /// <param name="cancellationToken">The cancellation token for deletion.</param>
    /// <returns>The number of plaintext keys deleted.</returns>
    internal async Task<int> DeleteUnencryptedKeysAsync(CancellationToken cancellationToken)
    {
        await using SqliteConnection connection = new(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using SqliteTransaction transaction = connection.BeginTransaction();
        List<long> ids = [];
        await using (SqliteCommand select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = "SELECT id, xml FROM xenon_data_protection_keys ORDER BY id";
            await using SqliteDataReader reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                using StringReader text = new(reader.GetString(1));
                using XmlReader xml = XmlReader.Create(text, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null
                });
                if (IsUnencryptedKey(XElement.Load(xml)))
                {
                    ids.Add(reader.GetInt64(0));
                }
            }
        }

        if (ids.Count == 0)
        {
            transaction.Commit();
            return 0;
        }

        await using (SqliteCommand delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM xenon_data_protection_keys WHERE id = $id";
            SqliteParameter idParameter = delete.Parameters.Add("$id", SqliteType.Integer);
            foreach (long id in ids)
            {
                idParameter.Value = id;
                await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        await using SqliteCommand invalidate = connection.CreateCommand();
        invalidate.Transaction = transaction;
        invalidate.CommandText = """DELETE FROM "idunno_bluesky_sign_in_records" """;
        await invalidate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        invalidate.CommandText = """DELETE FROM "idunno_bluesky_record_refresh_locks" """;
        await invalidate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        invalidate.CommandText = """DELETE FROM "idunno_bluesky_identities" """;
        await invalidate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        invalidate.CommandText = """DELETE FROM "idunno_bluesky_refresh_locks" """;
        await invalidate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        invalidate.CommandText = """DELETE FROM "idunno_bluesky_correlation_states" """;
        await invalidate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        transaction.Commit();
        return ids.Count;
    }

    /// <inheritdoc/>
    public void StoreElement(XElement element, string friendlyName)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (IsUnencryptedKey(element))
        {
            throw new InvalidOperationException("Data Protection keys must be encrypted before they are stored.");
        }
        using SqliteConnection connection = new(_connectionString);
        connection.Open();
        Insert(connection: connection, transaction: null, element: element, friendlyName: friendlyName);
    }

    /// <summary>Identifies key XML that contains a plaintext master key instead of an encrypted secret.</summary>
    private static bool IsUnencryptedKey(XElement element) =>
        element.Name.LocalName == "key" &&
        (element.Descendants().Any(child => child.Name.LocalName == "masterKey") ||
         !element.Descendants().Any(child => child.Name.LocalName == "encryptedSecret"));

    /// <summary>Removes legacy plaintext key files after their unencrypted database copies are purged.</summary>
    private static void DeleteLegacyUnencryptedKeys(string directory)
    {
        foreach (string file in Directory.EnumerateFiles(directory, "*.xml", SearchOption.TopDirectoryOnly))
        {
            XElement element;
            using (FileStream stream = File.OpenRead(file))
            using (XmlReader xml = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            }))
            {
                element = XElement.Load(xml);
            }

            if (IsUnencryptedKey(element))
            {
                File.Delete(file);
            }
        }
    }

    /// <summary>Appends an XML element without replacing existing keys or revocation records.</summary>
    private static void Insert(SqliteConnection connection, SqliteTransaction? transaction, XElement element, string? friendlyName)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO xenon_data_protection_keys (friendly_name, xml) VALUES ($name, $xml)";
        command.Parameters.AddWithValue("$name", (object?)friendlyName ?? DBNull.Value);
        command.Parameters.AddWithValue("$xml", element.ToString(SaveOptions.DisableFormatting));
        command.ExecuteNonQuery();
    }
}
