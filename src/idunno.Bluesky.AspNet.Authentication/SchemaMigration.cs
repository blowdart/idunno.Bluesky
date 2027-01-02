// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

namespace idunno.Bluesky.AspNet.Authentication;

/// <summary>
/// A numbered script which moves a SQL authentication store's database from the previous schema version to <see cref="Version"/>.
/// </summary>
/// <param name="Version">The schema version the script produces.</param>
/// <param name="Name">The script's file name, used in log messages and exceptions so an operator can find it.</param>
/// <param name="Sql">The script.</param>
/// <remarks>
/// <para>
///   Every migration must be safe to run against a database it has already been applied to, because applications such as the
///   Labeler hosts run the cumulative <c>schema.sql</c>, which is the concatenation of every migration, on each start. Each migration
///   records its own version in <see cref="StoreSchemaInitializer.VersionTable"/>, ignoring a version that is already recorded.
/// </para>
/// </remarks>
internal sealed partial record SchemaMigration(int Version, string Name, string Sql)
{
    /// <summary>
    /// Loads the migrations embedded in <paramref name="assembly"/> whose resource names start with <paramref name="resourcePrefix"/>.
    /// </summary>
    /// <param name="assembly">The provider assembly the migrations are embedded in.</param>
    /// <param name="resourcePrefix">
    ///   The resource name prefix. Each resource name must continue with a four digit version, an underscore and a description,
    ///   for example <c>0002_sign_in_records.sql</c>.
    /// </param>
    /// <returns>The migrations, in version order.</returns>
    /// <exception cref="InvalidOperationException">The migrations are not numbered contiguously from 1.</exception>
    internal static IReadOnlyList<SchemaMigration> Load(Assembly assembly, string resourcePrefix)
    {
        List<SchemaMigration> migrations = [];

        foreach (string resourceName in assembly.GetManifestResourceNames().Where(name => name.StartsWith(resourcePrefix, StringComparison.Ordinal)))
        {
            string name = resourceName[resourcePrefix.Length..];
            Match match = MigrationNamePattern().Match(name);
            if (!match.Success)
            {
                throw new InvalidOperationException($"The embedded migration '{resourceName}' is not named <version>_<description>.sql.");
            }

            using Stream stream = assembly.GetManifestResourceStream(resourceName)!;
            using StreamReader reader = new(stream);
            migrations.Add(new SchemaMigration(int.Parse(match.Groups["version"].Value, NumberStyles.None, CultureInfo.InvariantCulture), name, reader.ReadToEnd()));
        }

        migrations.Sort((x, y) => x.Version.CompareTo(y.Version));
        for (int i = 0; i < migrations.Count; i++)
        {
            if (migrations[i].Version != i + 1)
            {
                throw new InvalidOperationException($"The embedded migrations under '{resourcePrefix}' are not numbered contiguously from 1.");
            }
        }

        return migrations;
    }

    /// <summary>
    /// Gets the migration's statements, without comments, each paired with the table it creates, indexes or inserts into when that can be identified.
    /// </summary>
    internal IReadOnlyList<(string? Table, string Sql)> Statements { get; } = SplitStatements(Sql);

    /// <summary>
    /// Gets the tables the migration creates.
    /// </summary>
    [SuppressMessage("Critical Code Smell", "S2365:Properties should not make collection or array copies", Justification = "Needs to stay a copy to avoid mutations")]
    internal IReadOnlyList<string> CreatedTables => [.. Statements
        .Where(statement => statement.Table is not null && CreateTablePattern().IsMatch(statement.Sql))
        .Select(statement => statement.Table!)];

    private static List<(string? Table, string Sql)> SplitStatements(string sql)
    {
        string withoutComments = LineCommentPattern().Replace(sql, string.Empty);

        return [.. withoutComments
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(statement => (TargetTablePattern().Match(statement) is { Success: true } match ? match.Groups["table"].Value : null, statement))];
    }

    [GeneratedRegex(@"\A(?<version>\d{4})_[\w\-]+\.sql\z", RegexOptions.CultureInvariant)]
    private static partial Regex MigrationNamePattern();

    [GeneratedRegex(@"--[^\r\n]*", RegexOptions.CultureInvariant)]
    private static partial Regex LineCommentPattern();

    [GeneratedRegex(@"\A\s*CREATE\s+TABLE\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CreateTablePattern();

    [GeneratedRegex(
        @"\A\s*(?:CREATE\s+(?:TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?|(?:UNIQUE\s+)?INDEX\s+.*?\bON\s+)|INSERT\s+(?:OR\s+IGNORE\s+|IGNORE\s+)?INTO\s+)[""`]?(?<table>\w+)[""`]?",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex TargetTablePattern();
}
