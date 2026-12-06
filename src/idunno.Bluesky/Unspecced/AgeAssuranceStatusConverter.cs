// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace idunno.Bluesky.Unspecced;

/// <summary>
/// Converts an <see cref="AgeAssuranceStatus"/> to and from its JSON representation, mapping any status which is
/// not known to <see cref="AgeAssuranceStatus.Unknown"/>.
/// </summary>
/// <remarks>
/// <para>The lexicon definition of an age assurance status is an open list of known values, so the set of statuses
/// is decided by the service, not by this library. Unknown statuses are surfaced as <see cref="AgeAssuranceStatus.Unknown"/> so
/// the rest of the response can still be read.</para>
/// <para>This lexicon is unspecced, and so changes upstream more often than most.</para>
/// <para><see cref="AgeAssuranceStatus.Unknown"/> is written as <c>unknown</c>, a value the Lexicon itself defines.</para>
/// <para>Types that must round-trip unrecognized values store the wire string and project it through
/// <see cref="FromWireValue(string)"/> and <see cref="ToWireValue(AgeAssuranceStatus)"/> rather than serializing the enum directly.</para>
/// </remarks>
internal sealed class AgeAssuranceStatusConverter : JsonConverter<AgeAssuranceStatus>
{
    /// <summary>
    /// Maps a wire value to its <see cref="AgeAssuranceStatus"/>, returning <see cref="AgeAssuranceStatus.Unknown"/> for unrecognized values.
    /// </summary>
    /// <param name="value">The wire value.</param>
    /// <returns>The matching enumeration member, or <see cref="AgeAssuranceStatus.Unknown"/>.</returns>
    internal static AgeAssuranceStatus FromWireValue(string? value) => value switch
    {
        "unknown" => AgeAssuranceStatus.Unknown,
        "pending" => AgeAssuranceStatus.Pending,
        "assured" => AgeAssuranceStatus.Assured,
        "blocked" => AgeAssuranceStatus.Blocked,
        _ => AgeAssuranceStatus.Unknown
    };

    /// <summary>
    /// Maps a <see cref="AgeAssuranceStatus"/> to its wire value.
    /// </summary>
    /// <param name="value">The enumeration member.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="JsonException"><paramref name="value"/> is not a defined member.</exception>
    internal static string ToWireValue(AgeAssuranceStatus value) => value switch
    {
        AgeAssuranceStatus.Unknown => "unknown",
        AgeAssuranceStatus.Pending => "pending",
        AgeAssuranceStatus.Assured => "assured",
        AgeAssuranceStatus.Blocked => "blocked",
        _ => throw new JsonException($"The {nameof(AgeAssuranceStatus)} value '{value}' is not supported.")
    };

    /// <summary>
    /// Reads a value, mapping unrecognized strings to <see cref="AgeAssuranceStatus.Unknown"/>.
    /// </summary>
    /// <param name="reader">The JSON reader positioned at the value.</param>
    /// <param name="typeToConvert">The type being converted.</param>
    /// <param name="options">The serializer options in use.</param>
    /// <returns>The value that was read.</returns>
    /// <exception cref="JsonException">The value is not a JSON string.</exception>
    public override AgeAssuranceStatus Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType is not JsonTokenType.String)
        {
            throw new JsonException($"Expected a string when reading an {nameof(AgeAssuranceStatus)}, found {reader.TokenType}.");
        }

        return FromWireValue(reader.GetString());
    }

    /// <summary>
    /// Writes a value that has a wire representation.
    /// </summary>
    /// <param name="writer">The JSON writer.</param>
    /// <param name="value">The value to write.</param>
    /// <param name="options">The serializer options in use.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException"><paramref name="value"/> is not a defined member.</exception>
    public override void Write(Utf8JsonWriter writer, AgeAssuranceStatus value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteStringValue(ToWireValue(value));
    }
}
