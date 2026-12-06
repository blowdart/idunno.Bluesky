// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace idunno.Bluesky.Feed;

/// <summary>
/// Converts a <see cref="GeneratorContentMode"/> to and from its JSON representation.
/// </summary>
public sealed class GeneratorContentModeConverter : JsonConverter<GeneratorContentMode>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="GeneratorContentModeConverter"/> class.
    /// </summary>
    public GeneratorContentModeConverter()
    {
    }

    /// <summary>
    /// Maps a wire value to its <see cref="GeneratorContentMode"/>, returning <see cref="GeneratorContentMode.Unknown"/> for unrecognized values.
    /// </summary>
    /// <param name="value">The wire value.</param>
    /// <returns>The matching enumeration member, or <see cref="GeneratorContentMode.Unknown"/>.</returns>
    internal static GeneratorContentMode FromWireValue(string? value) => value switch
    {
        "app.bsky.feed.defs#contentModeUnspecified" => GeneratorContentMode.Unspecified,
        "app.bsky.feed.defs#contentModeVideo" => GeneratorContentMode.Video,
        _ => GeneratorContentMode.Unknown
    };

    /// <summary>
    /// Maps a recognized <see cref="GeneratorContentMode"/> to its wire value.
    /// </summary>
    /// <param name="value">The enumeration member.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="JsonException"><paramref name="value"/> is <see cref="GeneratorContentMode.Unknown"/> or not a defined member.</exception>
    /// <remarks>
    /// <para><see cref="GeneratorContentMode.Unknown"/> has no wire value. Owning types keep the original string in a raw string property
    /// so that unrecognized values still round-trip.</para>
    /// </remarks>
    internal static string ToWireValue(GeneratorContentMode value) => value switch
    {
        GeneratorContentMode.Unspecified => "app.bsky.feed.defs#contentModeUnspecified",
        GeneratorContentMode.Video => "app.bsky.feed.defs#contentModeVideo",
        _ => throw new JsonException(
            $"{nameof(GeneratorContentMode)}.{nameof(GeneratorContentMode.Unknown)} cannot be serialized. It only exists to carry a value this library does not recognize.")
    };

    /// <summary>
    /// Reads a generator content mode, mapping unrecognized values to <see cref="GeneratorContentMode.Unknown"/>.
    /// </summary>
    /// <param name="reader">The JSON reader positioned at the content mode.</param>
    /// <param name="typeToConvert">The type being converted.</param>
    /// <param name="options">The serializer options in use.</param>
    /// <returns>The content mode that was read.</returns>
    /// <exception cref="JsonException">The content mode is not a JSON string.</exception>
    public override GeneratorContentMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException($"Expected a string when reading a {nameof(GeneratorContentMode)}, found {reader.TokenType}.");
        }

        return FromWireValue(reader.GetString());
    }

    /// <summary>
    /// Writes a recognized generator content mode.
    /// </summary>
    /// <param name="writer">The JSON writer.</param>
    /// <param name="value">The content mode to write.</param>
    /// <param name="options">The serializer options in use.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">The content mode is not a recognized value.</exception>
    public override void Write(Utf8JsonWriter writer, GeneratorContentMode value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteStringValue(ToWireValue(value));
    }
}
