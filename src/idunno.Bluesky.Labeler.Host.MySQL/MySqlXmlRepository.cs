// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Xml;
using System.Xml.Linq;

using Microsoft.AspNetCore.DataProtection.Repositories;

using MySqlConnector;

namespace idunno.Bluesky.Labeler.Host.MySQL;

/// <summary>Retains the host's append-only Data Protection keys and revocations in its external MySQL database.</summary>
internal sealed class MySqlXmlRepository(MySqlDataSource dataSource) : IXmlRepository, ILabelerHostAuthenticationPersistence
{
    /// <summary>Creates authentication tables and the key repository before serving requests.</summary>
    [SuppressMessage("Security", "CA2100", Justification = "The SQL is a trusted embedded authentication schema, with no external input.")]
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        using Stream schema = typeof(Program).Assembly.GetManifestResourceStream("Labeler.AuthenticationSchema.sql")
            ?? throw new InvalidOperationException("The MySQL authentication schema is missing.");
        using StreamReader reader = new(schema);
        string sql = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        using MySqlConnection connection = dataSource.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using MySqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS `labeler_data_protection_keys` (
                `id` BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
                `friendly_name` TEXT NOT NULL,
                `xml` LONGTEXT NOT NULL
            ) ENGINE = InnoDB;
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<int> DeleteUnencryptedKeysAsync(CancellationToken cancellationToken)
    {
        using MySqlConnection connection = dataSource.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using MySqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        List<long> ids = [];
        using (MySqlCommand select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = "SELECT `id`, `xml` FROM `labeler_data_protection_keys` ORDER BY `id` FOR UPDATE";
            using MySqlDataReader reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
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
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }

        using (MySqlCommand delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM `labeler_data_protection_keys` WHERE `id` = @id";
            MySqlParameter idParameter = delete.Parameters.Add("@id", MySqlDbType.Int64);
            foreach (long id in ids)
            {
                idParameter.Value = id;
                await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        using MySqlCommand invalidate = connection.CreateCommand();
        invalidate.Transaction = transaction;
        invalidate.CommandText = "DELETE FROM `idunno_bluesky_sign_in_records`";
        await invalidate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        invalidate.CommandText = "DELETE FROM `idunno_bluesky_record_refresh_locks`";
        await invalidate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        invalidate.CommandText = "DELETE FROM `idunno_bluesky_identities`";
        await invalidate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        invalidate.CommandText = "DELETE FROM `idunno_bluesky_refresh_locks`";
        await invalidate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        invalidate.CommandText = "DELETE FROM `idunno_bluesky_correlation_states`";
        await invalidate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ids.Count;
    }

    /// <inheritdoc/>
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using MySqlConnection connection = dataSource.CreateConnection();
        connection.Open();
        using MySqlCommand command = connection.CreateCommand();
        command.CommandText = "SELECT `xml` FROM `labeler_data_protection_keys` ORDER BY `id`";
        using MySqlDataReader reader = command.ExecuteReader();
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

    /// <inheritdoc/>
    public void StoreElement(XElement element, string friendlyName)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (IsUnencryptedKey(element))
        {
            throw new InvalidOperationException("Data Protection keys must be encrypted before they are stored.");
        }
        using MySqlConnection connection = dataSource.CreateConnection();
        connection.Open();
        using MySqlCommand command = connection.CreateCommand();
        command.CommandText = "INSERT INTO `labeler_data_protection_keys` (`friendly_name`, `xml`) VALUES (@name, @xml)";
        command.Parameters.AddWithValue("@name", friendlyName);
        command.Parameters.AddWithValue("@xml", element.ToString(SaveOptions.DisableFormatting));
        command.ExecuteNonQuery();
    }

    /// <summary>Identifies key XML that contains a plaintext master key instead of an encrypted secret.</summary>
    private static bool IsUnencryptedKey(XElement element) =>
        element.Name.LocalName == "key" &&
        (element.Descendants().Any(child => child.Name.LocalName == "masterKey") ||
         !element.Descendants().Any(child => child.Name.LocalName == "encryptedSecret"));
}
