// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace idunno.Bluesky.AgeAssurance;

/// <summary>
/// Converts an <see cref="AgeAssuranceAccess"/> to and from its JSON representation.
/// </summary>
/// <remarks>
/// <para>The Lexicon defines access as an open string set, so values added upstream are surfaced as <see cref="AgeAssuranceAccess.Unknown"/>.</para>
/// <para><see cref="AgeAssuranceAccess.Unknown"/> is written as <c>unknown</c>, a value the Lexicon itself defines.</para>
/// <para>Types that must round-trip unrecognized values store the wire string and project it through
/// <see cref="FromWireValue(string)"/> and <see cref="ToWireValue(AgeAssuranceAccess)"/> rather than serializing the enum directly.</para>
/// </remarks>
internal sealed class AgeAssuranceAccessConverter : JsonConverter<AgeAssuranceAccess>
{
    /// <summary>
    /// Maps a wire value to its <see cref="AgeAssuranceAccess"/>, returning <see cref="AgeAssuranceAccess.Unknown"/> for unrecognized values.
    /// </summary>
    /// <param name="value">The wire value.</param>
    /// <returns>The matching enumeration member, or <see cref="AgeAssuranceAccess.Unknown"/>.</returns>
    internal static AgeAssuranceAccess FromWireValue(string? value) => value switch
    {
        "unknown" => AgeAssuranceAccess.Unknown,
        "none" => AgeAssuranceAccess.None,
        "safe" => AgeAssuranceAccess.Safe,
        "full" => AgeAssuranceAccess.Full,
        _ => AgeAssuranceAccess.Unknown
    };

    /// <summary>
    /// Maps a <see cref="AgeAssuranceAccess"/> to its wire value.
    /// </summary>
    /// <param name="value">The enumeration member.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="JsonException"><paramref name="value"/> is not a defined member.</exception>
    internal static string ToWireValue(AgeAssuranceAccess value) => value switch
    {
        AgeAssuranceAccess.Unknown => "unknown",
        AgeAssuranceAccess.None => "none",
        AgeAssuranceAccess.Safe => "safe",
        AgeAssuranceAccess.Full => "full",
        _ => throw new JsonException($"The {nameof(AgeAssuranceAccess)} value '{value}' is not supported.")
    };

    /// <summary>
    /// Reads a value, mapping unrecognized strings to <see cref="AgeAssuranceAccess.Unknown"/>.
    /// </summary>
    /// <param name="reader">The JSON reader positioned at the value.</param>
    /// <param name="typeToConvert">The type being converted.</param>
    /// <param name="options">The serializer options in use.</param>
    /// <returns>The value that was read.</returns>
    /// <exception cref="JsonException">The value is not a JSON string.</exception>
    public override AgeAssuranceAccess Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType is not JsonTokenType.String)
        {
            throw new JsonException($"Expected a string when reading an {nameof(AgeAssuranceAccess)}, found {reader.TokenType}.");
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
    public override void Write(Utf8JsonWriter writer, AgeAssuranceAccess value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteStringValue(ToWireValue(value));
    }
}
