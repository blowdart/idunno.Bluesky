// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using idunno.AtProto;

namespace idunno.Bluesky.AspNet.Labeler;

/// <summary>Looks up verified post versions through the public AppView.</summary>
internal static class ModerationPostVersions
{
    /// <summary>Gets the fixed public read-only AppView origin.</summary>
    private static readonly Uri s_appView = new("https://public.api.bsky.app");

    /// <summary>Bounds the untrusted post-history response before parsing it.</summary>
    private const int MaximumResponseSize = 4 * 1024 * 1024;

    /// <summary>Finds a requested post version without allowing caller data to select the AppView service.</summary>
    internal static async Task<HistoricalPostVersion?> FindAsync(
        HttpClient httpClient,
        AtUri uri,
        Cid cid,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(cid);

        if (uri.Repo is not Did || uri.Collection?.ToString() != "app.bsky.feed.post" || uri.RecordKey is null)
        {
            return null;
        }

        Uri requestUri = new(
            s_appView,
            $"/xrpc/app.bsky.feed.getPostVersions?uri={Uri.EscapeDataString(uri.ToString())}");
        using HttpRequestMessage request = new(HttpMethod.Get, requestUri);
        using HttpResponseMessage response = await httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        byte[] body = await ReadBoundedAsync(response.Content, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            if (IsNotFoundError(body))
            {
                return null;
            }

            throw new HttpRequestException(
                "The AppView post-version lookup failed.",
                null,
                response.StatusCode);
        }

        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !TryGetStringProperty(root, "uri", out string? responseUri) ||
            responseUri != uri.ToString() ||
            !root.TryGetProperty("versions", out JsonElement versions) ||
            versions.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("The AppView returned an invalid post-version history.");
        }

        JsonTypeInfo<Post> postType = (JsonTypeInfo<Post>)BlueskyServer.BlueskyJsonSerializerOptions.GetTypeInfo(typeof(Post));
        foreach (JsonElement version in versions.EnumerateArray())
        {
            if (version.ValueKind != JsonValueKind.Object ||
                !TryGetStringProperty(version, "uri", out string? versionUri) ||
                !TryGetStringProperty(version, "cid", out string? versionCid) ||
                !version.TryGetProperty("record", out JsonElement value) ||
                value.ValueKind != JsonValueKind.Object ||
                !version.TryGetProperty("indexedAt", out JsonElement indexedAt) ||
                indexedAt.ValueKind != JsonValueKind.String ||
                !indexedAt.TryGetDateTimeOffset(out DateTimeOffset indexedAtValue))
            {
                throw new JsonException("The AppView returned an invalid post version.");
            }

            if (versionUri != uri.ToString() || versionCid != cid.ToString())
            {
                continue;
            }

            Post? post;
            try
            {
                post = value.Deserialize(postType);
            }
            catch (ArgumentException exception)
            {
                throw new JsonException("The AppView returned a post version with invalid record values.", exception);
            }

            if (post is null)
            {
                throw new JsonException("The AppView returned a post version with an invalid record type.");
            }

            return new(
                cid,
                value.Clone(),
                indexedAtValue);
        }

        return null;
    }

    /// <summary>Reads a string property only when the JSON object contains a string value.</summary>
    private static bool TryGetStringProperty(JsonElement element, string propertyName, out string? value)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(propertyName, out JsonElement property) &&
            property.ValueKind == JsonValueKind.String)
        {
            value = property.GetString();

            return value is not null;
        }

        value = null;

        return false;
    }

    /// <summary>Reports whether the AppView history contains the requested version.</summary>
    internal static async Task<bool> ExistsAsync(
        HttpClient httpClient,
        AtUri uri,
        Cid cid,
        CancellationToken cancellationToken) =>
        await FindAsync(httpClient, uri, cid, cancellationToken).ConfigureAwait(false) is not null;

    /// <summary>Identifies an AppView error payload that explicitly reports a missing record.</summary>
    private static bool IsNotFoundError(ReadOnlyMemory<byte> body)
    {
        try
        {
            using JsonDocument error = JsonDocument.Parse(body);
            JsonElement root = error.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("error", out JsonElement errorCode) &&
                errorCode.ValueKind == JsonValueKind.String &&
                errorCode.GetString() is "NotFound" or "RecordNotFound";
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Reads an untrusted response body while enforcing the post-history size limit.</summary>
    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        using Stream source = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using MemoryStream buffer = new();
        byte[] chunk = new byte[81920];
        while (true)
        {
            int read = await source.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return buffer.ToArray();
            }

            if (buffer.Length + read > MaximumResponseSize)
            {
                throw new JsonException("The AppView post-version response exceeded the size limit.");
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>Pairs a verified post record with its exact JSON value and AppView indexing time.</summary>
internal sealed record HistoricalPostVersion(Cid Cid, JsonElement Value, DateTimeOffset IndexedAt);
