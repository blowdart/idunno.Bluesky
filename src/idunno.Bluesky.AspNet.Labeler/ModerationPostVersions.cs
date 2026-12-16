// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;
using System.Text.Json;

using idunno.AtProto;
using idunno.Bluesky.Feed;

namespace idunno.Bluesky.AspNet.Labeler;

/// <summary>Looks up verified post versions through the public AppView.</summary>
internal static class ModerationPostVersions
{
    /// <summary>Gets the fixed public read-only AppView origin.</summary>
    private static readonly Uri s_appView = new("https://public.api.bsky.app");

    /// <summary>Finds a requested post version without allowing caller data to select the AppView service.</summary>
    internal static async Task<PostView?> FindAsync(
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

        AtProtoHttpResult<PostVersions> response = await BlueskyServer.GetPostVersions(
            uri: uri,
            service: s_appView,
            accessCredentials: null,
            httpClient: httpClient,
            maximumResponseSize: 4 * 1024 * 1024,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!response.Succeeded)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            throw new HttpRequestException(
                "The AppView post-version lookup failed.",
                null,
                response.StatusCode);
        }

        if (response.Result.Uri != uri)
        {
            throw new JsonException("The AppView returned a different post identity.");
        }

        PostView? version = response.Result.Versions.FirstOrDefault(candidate =>
            candidate.Uri == uri && candidate.Cid == cid);
        if (version is not null && !version.TryGetPost(out _))
        {
            throw new JsonException("The AppView returned a post version with an invalid record type.");
        }

        return version;
    }

    /// <summary>Reports whether the AppView history contains the requested version.</summary>
    internal static async Task<bool> ExistsAsync(
        HttpClient httpClient,
        AtUri uri,
        Cid cid,
        CancellationToken cancellationToken) =>
        await FindAsync(httpClient, uri, cid, cancellationToken).ConfigureAwait(false) is not null;
}
