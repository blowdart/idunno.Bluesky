// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

#if NET10_0_OR_GREATER
using idunno.AtProto.Json;
#endif

namespace idunno.AtProto.Space.Models;

/// <summary>Contains a space and repository for writer-management procedures.</summary>
internal sealed record SpaceWriterRequest(
    [property: JsonRequired] SpaceAtUri Space,
    [property: JsonRequired] Did Repo);

/// <summary>Contains a page of writer-set updates.</summary>
[JsonConverter(typeof(ListSpaceWritersResponseConverter))]
internal sealed record ListSpaceWritersResponse(
    [property: JsonRequired] List<SpaceWriterUpdate?>? Repos,
    string? Cursor,
    List<JsonElement> RawRepos);

/// <summary>Deserializes known writer updates while retaining the original entries.</summary>
internal sealed class ListSpaceWritersResponseConverter : JsonConverter<ListSpaceWritersResponse>
{
    /// <summary>Reads a writer page and skips entries whose discriminator is not recognized.</summary>
    /// <param name="reader">The JSON reader positioned at the response object.</param>
    /// <param name="typeToConvert">The response type.</param>
    /// <param name="options">The serializer options.</param>
    /// <returns>A response containing the writer updates understood by this SDK version.</returns>
    public override ListSpaceWritersResponse Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        JsonElement root = document.RootElement;
#if NET10_0_OR_GREATER
        if (!options.AllowDuplicateProperties)
        {
            TolerantPolymorphicConverter.ValidateNoDuplicateProperties(root);
        }
#endif
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("repos", out JsonElement reposElement) ||
            reposElement.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("The writer response must contain a repos array.");
        }

        List<SpaceWriterUpdate?> repos = [];
        List<JsonElement> rawRepos = [];
        foreach (JsonElement entry in reposElement.EnumerateArray())
        {
            rawRepos.Add(entry.Clone());
            if (entry.ValueKind == JsonValueKind.Null)
            {
                repos.Add(null);
                continue;
            }

            if (entry.ValueKind != JsonValueKind.Object ||
                !entry.TryGetProperty("$type", out JsonElement typeElement) ||
                typeElement.ValueKind != JsonValueKind.String)
            {
                throw new JsonException("A writer update must be an object with a string $type discriminator.");
            }

            SpaceWriterUpdate? update = typeElement.GetString() switch
            {
                "com.atproto.space.defs#repoWrite" => JsonSerializer.Deserialize(
                    entry,
                    (JsonTypeInfo<SpaceRepoWrite>)options.GetTypeInfo(typeof(SpaceRepoWrite))),
                "com.atproto.space.defs#repoRemoved" => JsonSerializer.Deserialize(
                    entry,
                    (JsonTypeInfo<SpaceRepoRemoved>)options.GetTypeInfo(typeof(SpaceRepoRemoved))),
                _ => null
            };

            if (update is not null)
            {
                repos.Add(update);
            }
        }

        string? cursor = null;
        if (root.TryGetProperty("cursor", out JsonElement cursorElement))
        {
            cursor = cursorElement.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => cursorElement.GetString(),
                _ => throw new JsonException("The writer response cursor must be a string or null.")
            };
        }

        return new ListSpaceWritersResponse(repos, cursor, rawRepos);
    }

    /// <summary>Writes a writer response using its original entries.</summary>
    /// <param name="writer">The JSON writer.</param>
    /// <param name="value">The response to write.</param>
    /// <param name="options">The serializer options.</param>
    public override void Write(Utf8JsonWriter writer, ListSpaceWritersResponse value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("repos");
        writer.WriteStartArray();
        foreach (JsonElement entry in value.RawRepos)
        {
            entry.WriteTo(writer);
        }

        writer.WriteEndArray();
        if (value.Cursor is not null)
        {
            writer.WriteString("cursor", value.Cursor);
        }

        writer.WriteEndObject();
    }
}
