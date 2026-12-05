// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace idunno.Bluesky.AgeAssurance;

/// <summary>
/// Converts an <see cref="AdditionalVerificationMethod"/> to and from its JSON representation.
/// </summary>
/// <remarks>
/// <para>The Lexicon defines verification methods as an open string set, so values added upstream are surfaced as <see cref="AdditionalVerificationMethod.Unknown"/>.</para>
/// <para><see cref="AdditionalVerificationMethod.Unknown"/> has no wire value; owning types keep the original string in a raw string property.</para>
/// <para>Types that must round-trip unrecognized values store the wire string and project it through
/// <see cref="FromWireValue(string)"/> and <see cref="ToWireValue(AdditionalVerificationMethod)"/> rather than serializing the enum directly.</para>
/// </remarks>
internal sealed class AdditionalVerificationMethodConverter : JsonConverter<AdditionalVerificationMethod>
{
    /// <summary>
    /// Maps a wire value to its <see cref="AdditionalVerificationMethod"/>, returning <see cref="AdditionalVerificationMethod.Unknown"/> for unrecognized values.
    /// </summary>
    /// <param name="value">The wire value.</param>
    /// <returns>The matching enumeration member, or <see cref="AdditionalVerificationMethod.Unknown"/>.</returns>
    internal static AdditionalVerificationMethod FromWireValue(string? value) => value switch
    {
        "device" => AdditionalVerificationMethod.Device,
        _ => AdditionalVerificationMethod.Unknown
    };

    /// <summary>
    /// Maps a <see cref="AdditionalVerificationMethod"/> to its wire value.
    /// </summary>
    /// <param name="value">The enumeration member.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="JsonException"><paramref name="value"/> is <see cref="AdditionalVerificationMethod.Unknown"/> or not a defined member.</exception>
    internal static string ToWireValue(AdditionalVerificationMethod value) => value switch
    {
        AdditionalVerificationMethod.Device => "device",
        _ => throw new JsonException($"{nameof(AdditionalVerificationMethod)}.{value} has no wire value. Use the owning type's raw string property to retain a service-defined value.")
    };

    /// <summary>
    /// Reads a value, mapping unrecognized strings to <see cref="AdditionalVerificationMethod.Unknown"/>.
    /// </summary>
    /// <param name="reader">The JSON reader positioned at the value.</param>
    /// <param name="typeToConvert">The type being converted.</param>
    /// <param name="options">The serializer options in use.</param>
    /// <returns>The value that was read.</returns>
    /// <exception cref="JsonException">The value is not a JSON string.</exception>
    public override AdditionalVerificationMethod Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType is not JsonTokenType.String)
        {
            throw new JsonException($"Expected a string when reading an {nameof(AdditionalVerificationMethod)}, found {reader.TokenType}.");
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
    /// <exception cref="JsonException"><paramref name="value"/> is <see cref="AdditionalVerificationMethod.Unknown"/> or not a defined member.</exception>
    public override void Write(Utf8JsonWriter writer, AdditionalVerificationMethod value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteStringValue(ToWireValue(value));
    }
}
