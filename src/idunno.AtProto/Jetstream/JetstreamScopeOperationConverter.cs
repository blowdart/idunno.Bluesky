// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace idunno.AtProto.Jetstream;

/// <summary>
/// Converts a jetstream scope operation to and from its JSON representation, mapping any operation which is not
/// known to <see cref="JetstreamScopeOperation.Unknown"/>.
/// </summary>
internal sealed class JetstreamScopeOperationConverter : JsonConverter<JetstreamScopeOperation>
{
    public override JetstreamScopeOperation Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException($"Expected a string when reading a {nameof(JetstreamScopeOperation)}, found {reader.TokenType}.");
        }

        return JetstreamSpaceCoordinates.ParseOperation(reader.GetString());
    }

    public override void Write(Utf8JsonWriter writer, JetstreamScopeOperation value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteStringValue(value switch
        {
            JetstreamScopeOperation.RepoRemoved => "repoRemoved",
            JetstreamScopeOperation.SpaceDeleted => "spaceDeleted",
            _ => "unknown"
        });
    }
}
