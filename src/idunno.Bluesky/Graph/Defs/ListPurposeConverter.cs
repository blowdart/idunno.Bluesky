// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.Bluesky.Graph;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Converts a <see cref="ListPurpose"/> to and from its JSON representation, mapping any purpose which is not
/// known to <see cref="ListPurpose.Unknown"/>.
/// </summary>
/// <remarks>
/// <para>The lexicon definition of a list purpose is an open string set, so the set of purposes is decided by the
/// service, not by this library. A purpose added upstream would otherwise make every list carrying it fail to
/// deserialize. Unknown purposes are surfaced as <see cref="ListPurpose.Unknown"/> so the rest of the list can
/// still be read.</para>
/// </remarks>
public sealed class ListPurposeConverter : JsonConverter<ListPurpose>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ListPurposeConverter"/> class.
    /// </summary>
    public ListPurposeConverter()
    {
    }

    /// <summary>
    /// Reads a list purpose, mapping unrecognized values to <see cref="ListPurpose.Unknown"/>.
    /// </summary>
    /// <param name="reader">The JSON reader positioned at the purpose.</param>
    /// <param name="typeToConvert">The type being converted.</param>
    /// <param name="options">The serializer options in use.</param>
    /// <returns>The list purpose that was read.</returns>
    /// <exception cref="JsonException">The purpose is not a JSON string.</exception>
    public override ListPurpose Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException($"Expected a string when reading a {nameof(ListPurpose)}, found {reader.TokenType}.");
        }

        return FromWireValue(reader.GetString()!);
    }

    internal static ListPurpose FromWireValue(string value) => value switch
    {
        "app.bsky.graph.defs#modlist" => ListPurpose.ModList,
        "app.bsky.graph.defs#curatelist" => ListPurpose.CurateList,
        "app.bsky.graph.defs#referencelist" => ListPurpose.ReferenceList,
        _ => ListPurpose.Unknown
    };

    internal static string ToWireValue(ListPurpose value) => value switch
    {
        ListPurpose.ModList => "app.bsky.graph.defs#modlist",
        ListPurpose.CurateList => "app.bsky.graph.defs#curatelist",
        ListPurpose.ReferenceList => "app.bsky.graph.defs#referencelist",
        _ => throw new JsonException("An unknown list purpose requires its original wire value.")
    };

    /// <summary>
    /// Writes a recognized list purpose.
    /// </summary>
    /// <param name="writer">The JSON writer.</param>
    /// <param name="value">The purpose to write.</param>
    /// <param name="options">The serializer options in use.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">The purpose is not a recognized value.</exception>
    public override void Write(Utf8JsonWriter writer, ListPurpose value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteStringValue(ToWireValue(value));
    }
}
