// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

using idunno.AtProto;
using idunno.AtProto.Repo;
using idunno.Bluesky.Actor;
using idunno.Bluesky.Feed;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;

namespace idunno.Bluesky.AspNet.Labeler.UI;

/// <summary>Reads anonymous repository content through the hardened client, independently of moderator block relationships.</summary>
internal sealed partial class SubjectPreviewService(
    IHttpClientFactory clients,
    ILoggerFactory loggerFactory,
    IDataProtectionProvider protection,
    TimeProvider clock)
{
    /// <summary>Gets the named client used for bounded public AppView and allowlisted CDN requests.</summary>
    internal const string ClientName = "Xenon.PublicPreviews";

    /// <summary>Separates expiring media references from other protected application data.</summary>
    internal const string VideoPurpose = "Xenon.PreviewVideo.v1";

    /// <summary>Gets the fixed public read-only AppView origin; report data never selects the service.</summary>
    private static readonly Uri s_appView = new("https://public.api.bsky.app");

    /// <summary>Formats bounded JSON node content without reflection-based model serialization.</summary>
    private static readonly JsonSerializerOptions s_recordJsonOptions = new() { WriteIndented = true };

    /// <summary>Reads the current version of an authorized canonical record through the bounded, SSRF-protected client.</summary>
    internal async Task<(string? Cid, string? Error)> LookupRecordCidAsync(string target, CancellationToken cancellationToken)
    {
        if (!AtUri.TryParse(target, out AtUri? uri) || uri.Repo is not Did did ||
            uri.Collection is null || uri.RecordKey is null)
        {
            return (null, "Enter a complete content address before looking up its current version.");
        }

        using HttpClient client = clients.CreateClient(ClientName);
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            Uri? pds = await ResolvePersonalDataServerAsync(client, did, deadline.Token).ConfigureAwait(false);
            if (pds is null)
            {
                return (null, "The server storing this account's data could not be found.");
            }
            AtProtoHttpResult<AtProtoRepositoryRecord> record = await AtProtoServer.GetRecord(
                repo: did,
                collection: uri.Collection,
                rKey: uri.RecordKey,
                cid: null,
                service: pds,
                accessCredentials: null,
                httpClient: client,
                loggerFactory: loggerFactory,
                maximumResponseSize: 524_288,
                cancellationToken: deadline.Token).ConfigureAwait(false);
            if (!record.Succeeded || record.Result.Uri != uri || !record.Result.HasCid)
            {
                return (null, "The current content version could not be loaded from the account server.");
            }
            return (record.Result.Cid.ToString(), null);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            PreviewUnavailable(loggerFactory.CreateLogger<SubjectPreviewService>(), "Record version", "The current content version lookup timed out.", exception);
            return (null, "The content version lookup timed out. Try again.");
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            PreviewUnavailable(loggerFactory.CreateLogger<SubjectPreviewService>(), "Record version", "The current content version lookup failed.", exception);
            return (null, "The current content version could not be loaded. Try again.");
        }
    }

    /// <summary>Loads current public content after the caller has been authorized to inspect the report or case.</summary>
    internal async Task<SubjectPreview> LoadAsync(JsonElement subject, CancellationToken cancellationToken, bool inspectRecord = false)
    {
        string? target = subject.TryGetProperty("uri", out JsonElement uriValue) ? uriValue.GetString() : null;
        AtUri? uri = null;
        Did? did;
        bool post = false;
        string kind = "Profile";
        if (target is not null)
        {
            if (!AtUri.TryParse(target, out uri) || uri.Repo is not Did recordDid)
            {
                return new("Record", null, Error: "This record does not have a supported public preview.");
            }

            did = recordDid;
            post = uri.Collection?.ToString() == "app.bsky.feed.post" && uri.RecordKey is not null;
            kind = uri.Collection?.ToString() switch
            {
                "app.bsky.feed.post" when post => "Post",
                "app.bsky.actor.profile" when uri.RecordKey?.ToString() == "self" => "Profile",
                "app.bsky.graph.list" when uri.RecordKey is not null => "List",
                "app.bsky.graph.starterpack" when uri.RecordKey is not null => "Starter pack",
                _ => "Record"
            };
            if (kind == "Record" && !inspectRecord)
            {
                return new("Record", null, Error: "Public previews are available only for Bluesky posts, profiles, lists and starter packs.");
            }
        }
        else if (!Did.TryParse(subject.GetProperty("did").GetString()!, out did))
        {
            return new("Profile", null, Error: "The report does not contain a valid profile address.");
        }

        string url = $"https://bsky.app/profile/{did.Value}";
        if (kind is "Post" or "List")
        {
            url += $"/{(post ? "post" : "lists")}/{Uri.EscapeDataString(uri!.RecordKey!.ToString())}";
        }
        else if (kind == "Starter pack")
        {
            url = $"https://bsky.app/starter-pack/{did.Value}/{Uri.EscapeDataString(uri!.RecordKey!.ToString())}";
        }

        using HttpClient client = clients.CreateClient(ClientName);
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            Uri? pds = await ResolvePersonalDataServerAsync(client, did, deadline.Token).ConfigureAwait(false);
            if (pds is null)
            {
                return Unavailable(kind, url, "The server storing this account's data could not be found.");
            }

            AtUri recordUri = uri ?? new($"at://{did}/app.bsky.actor.profile/self");
            AtProtoHttpResult<AtProtoRepositoryRecord> record = await AtProtoServer.GetRecord(
                repo: did,
                collection: recordUri.Collection!,
                rKey: recordUri.RecordKey!,
                cid: null,
                service: pds,
                accessCredentials: null,
                httpClient: client,
                loggerFactory: loggerFactory,
                maximumResponseSize: 524_288,
                cancellationToken: deadline.Token).ConfigureAwait(false);
            if (!record.Succeeded || record.Result.Uri != recordUri || !record.Result.HasCid || record.Result.Value is not { } value ||
                Text(value, "$type") != recordUri.Collection!.ToString() || post && Text(value, "text") is null ||
                kind is "List" or "Starter pack" && Text(value, "name") is null)
            {
                return Unavailable(kind, url, "The content is unavailable, or the account server returned content that does not match this report.");
            }

            string? reportedCid = subject.TryGetProperty("cid", out JsonElement cid) ? cid.GetString() : null;
            JsonObject? profileRecord = kind switch
            {
                "Post" => await ReadAuthorProfileAsync(client: client, did: did, pds: pds, token: deadline.Token).ConfigureAwait(false),
                "Profile" => value,
                _ => null
            };
            PreviewImage? avatar = null;
            PreviewImage? banner = null;
            if (kind == "Profile")
            {
                foreach (string field in new[] { "avatar", "banner" })
                {
                    if (profileRecord?[field] is JsonObject blob)
                    {
                        PreviewImage image = await LoadBlobImageAsync(
                            client: client,
                            did: did,
                            pds: pds,
                            blob: blob,
                            alt: "Profile " + field,
                            token: deadline.Token).ConfigureAwait(false);
                        if (field == "avatar")
                        {
                            avatar = image;
                        }
                        else
                        {
                            banner = image;
                        }
                    }
                }
            }

            PostPreviewMedia? media = post
                ? await LoadPostMediaAsync(client: client, did: did, pds: pds, embed: value["embed"] as JsonObject, token: deadline.Token).ConfigureAwait(false)
                : null;

            // AppView metadata is supplementary: it must never gate repository content.
            ProfileViewDetailed? identity = await ReadIdentityAsync(client, did, cancellationToken).ConfigureAwait(false);
            (string[] warnings, bool moderationUnavailable, string[] mediaLabels, string[] currentLabels, string[] accountLabels) = await ReadMediaWarningsAsync(
                client: client,
                did: did,
                recordUri: recordUri,
                recordCid: record.Result.Cid,
                record: value,
                token: cancellationToken).ConfigureAwait(false);
            PostVersionPreview[]? versions = null;
            string? versionHistoryError = null;
            if (post && reportedCid is not null)
            {
                try
                {
                    AtProtoHttpResult<PostVersions> history = await BlueskyServer.GetPostVersions(
                        uri: recordUri,
                        service: s_appView,
                        accessCredentials: null,
                        httpClient: client,
                        loggerFactory: loggerFactory,
                        maximumResponseSize: 4 * 1024 * 1024,
                        cancellationToken: deadline.Token).ConfigureAwait(false);
                    if (history.Succeeded && history.Result.Uri == recordUri)
                    {
                        List<PostVersionPreview> historyEntries = [];
                        bool loadedEarlierMedia = false;
                        foreach (PostView version in history.Result.Versions.Take(20).OrderByDescending(version => version.Cid.ToString() == reportedCid))
                        {
                            if (version.Uri == recordUri && version.TryGetPost(out Post? historicalPost))
                            {
                                string recordJson = JsonSerializer.Serialize(historicalPost, BlueskyJsonSerializerOptions.Default);
                                PostPreviewMedia? earlierMedia = null;
                                if (version.Cid != record.Result.Cid && !loadedEarlierMedia)
                                {
                                    // Bound blob retrieval to one historical revision, giving reported evidence priority.
                                    loadedEarlierMedia = true;
                                    if (JsonNode.Parse(recordJson) is JsonObject historicalRecord)
                                    {
                                        earlierMedia = await LoadPostMediaAsync(
                                            client: client,
                                            did: did,
                                            pds: pds,
                                            embed: historicalRecord["embed"] as JsonObject,
                                            token: deadline.Token).ConfigureAwait(false);
                                    }
                                }
                                historyEntries.Add(new(
                                    Cid: version.Cid.ToString(),
                                    IndexedAt: version.IndexedAt,
                                    EditedAt: version.EditedAt,
                                    Text: historicalPost.Text,
                                    IsReported: version.Cid.ToString() == reportedCid,
                                    RecordJson: recordJson,
                                    Media: earlierMedia));
                            }
                        }
                        versions = [.. historyEntries];
                    }
                    else
                    {
                        versionHistoryError = history.StatusCode == HttpStatusCode.NotFound
                            ? "The public AppView does not expose version history for this post."
                            : "The post's version history could not be loaded from the public AppView.";
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    versionHistoryError = "The post's version history lookup timed out.";
                }
                catch (Exception exception) when (exception is HttpRequestException or JsonException)
                {
                    PreviewUnavailable(loggerFactory.CreateLogger<SubjectPreviewService>(), "Post history", "The public post-version history could not be loaded.", exception);
                    versionHistoryError = "The post's version history could not be loaded from the public AppView.";
                }
            }

            return new(
                Kind: kind,
                Url: url,
                DisplayName: kind is "List" or "Starter pack" ? Text(value, "name") : Text(profileRecord, "displayName"),
                Handle: identity?.Handle.Value ?? did.Value,
                Text: Text(value, post ? "text" : "description"),
                CreatedAt: post && DateTimeOffset.TryParse(Text(value, "createdAt"), CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset created) ? created : null,
                Cid: record.Result.Cid.ToString(),
                DifferentVersion: reportedCid is not null && reportedCid != record.Result.Cid.ToString(),
                Media: media,
                Verified: identity?.Verification?.VerifiedStatus == VerificationStatus.Valid,
                Avatar: avatar,
                Banner: banner,
                Followers: identity?.FollowersCount,
                Following: identity?.FollowsCount,
                Posts: identity?.PostsCount,
                MediaWarnings: warnings,
                MediaLabels: mediaLabels,
                ModerationUnavailable: moderationUnavailable,
                MatchesReportedVersion: reportedCid is not null && reportedCid == record.Result.Cid.ToString(),
                RecordJson: inspectRecord ? value.ToJsonString(s_recordJsonOptions) : null,
                Standalone: inspectRecord,
                CurrentLabels: inspectRecord ? currentLabels : null,
                AccountLabels: inspectRecord ? accountLabels : null,
                Versions: versions,
                VersionHistoryError: versionHistoryError);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            return Unavailable(kind, url, "The public preview request timed out. Reload to try again.", exception);
        }
        catch (HttpRequestException exception)
        {
            return Unavailable(kind, url, "The public preview service could not be reached. Reload to try again.", exception);
        }
        catch (JsonException exception)
        {
            return Unavailable(kind, url, "The public preview service returned an invalid response.", exception);
        }
    }

    /// <summary>Accepts an HTTPS PDS only from a matching supported DID document; the HTTP handler fences resolved destination addresses.</summary>
    internal static async Task<Uri?> ResolvePersonalDataServerAsync(HttpClient client, Did did, CancellationToken token)
    {
        if (did.Method is not ("plc" or "web"))
        {
            return null;
        }

        DidDocument? document = await IdentityResolution.ResolveDidDocumentAsync(
            did: did,
            httpClient: client,
            maximumResponseSize: 524_288,
            cancellationToken: token).ConfigureAwait(false);
        if (document is null || document.Id != did)
        {
            return null;
        }

        Uri? pds = document.Services.FirstOrDefault(service => service.Id == "#atproto_pds")?.ServiceEndpoint;
        return pds is { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0, Query.Length: 0, Fragment.Length: 0 } ? pds : null;
    }

    /// <summary>Reads optional author text without making post availability depend on a profile record.</summary>
    private async Task<JsonObject?> ReadAuthorProfileAsync(
        HttpClient client,
        Did did,
        Uri pds,
        CancellationToken token)
    {
        try
        {
            AtProtoHttpResult<AtProtoRepositoryRecord> record = await AtProtoServer.GetRecord(
                repo: did,
                collection: new("app.bsky.actor.profile"),
                rKey: new("self"),
                cid: null,
                service: pds,
                accessCredentials: null,
                httpClient: client,
                loggerFactory: loggerFactory,
                maximumResponseSize: 524_288,
                cancellationToken: token).ConfigureAwait(false);
            if (record.Succeeded && record.Result.Uri == new AtUri($"at://{did}/app.bsky.actor.profile/self") &&
                Text(record.Result.Value, "$type") == "app.bsky.actor.profile")
            {
                return record.Result.Value;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException)
        {
            PreviewUnavailable(loggerFactory.CreateLogger<SubjectPreviewService>(), "Author", "The optional author profile record could not be loaded.", exception);
        }

        PreviewUnavailable(loggerFactory.CreateLogger<SubjectPreviewService>(), "Author", "The optional author profile record is unavailable.", null);
        return null;
    }

    /// <summary>Fetches anonymous verification metadata separately, retaining the PDS preview when AppView refuses or omits it.</summary>
    private async Task<ProfileViewDetailed?> ReadIdentityAsync(HttpClient client, Did did, CancellationToken token)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            AtProtoHttpResult<ProfileViewDetailed> response = await BlueskyServer.GetProfile(
                actor: did,
                service: s_appView,
                accessCredentials: null,
                httpClient: client,
                loggerFactory: loggerFactory,
                maximumResponseSize: 524_288,
                cancellationToken: deadline.Token).ConfigureAwait(false);
            if (response.Succeeded && response.Result.Did == did)
            {
                return response.Result;
            }
        }
        catch (OperationCanceledException exception) when (!token.IsCancellationRequested)
        {
            PreviewUnavailable(loggerFactory.CreateLogger<SubjectPreviewService>(), "Identity", "Optional AppView metadata timed out.", exception);
        }
        catch (HttpRequestException exception)
        {
            PreviewUnavailable(loggerFactory.CreateLogger<SubjectPreviewService>(), "Identity", "Optional AppView metadata could not be reached.", exception);
        }
        catch (JsonException exception)
        {
            PreviewUnavailable(loggerFactory.CreateLogger<SubjectPreviewService>(), "Identity", "Optional AppView metadata was invalid.", exception);
        }

        PreviewUnavailable(loggerFactory.CreateLogger<SubjectPreviewService>(), "Identity", "Handle and verification metadata are unavailable; displaying the repository DID.", null);
        return null;
    }

    /// <summary>Reads only string-shaped remote fields; other shapes are not interpreted as text.</summary>
    private static string? Text(JsonObject? value, string name) =>
        value?[name] is JsonValue field && field.TryGetValue(out string? text) ? text : null;

    /// <summary>Accepts only canonical blob references declared by a repository record.</summary>
    private static Cid? BlobCid(JsonObject blob) =>
        Text(blob["ref"] as JsonObject, "$link") is { } value && Cid.TryParse(value, out Cid? cid) ? cid : null;

    /// <summary>Previews only media referenced by this revision, using the author's PDS for bounded blob requests.</summary>
    private async Task<PostPreviewMedia?> LoadPostMediaAsync(
        HttpClient client,
        Did did,
        Uri pds,
        JsonObject? embed,
        CancellationToken token)
    {
        if (embed is null)
        {
            return null;
        }

        string? embedType = Text(embed, "$type");
        JsonObject? media = embedType == "app.bsky.embed.recordWithMedia" ? embed["media"] as JsonObject : embed;
        string? mediaType = Text(media, "$type");
        List<PreviewImage> photos = [];
        if (mediaType == "app.bsky.embed.images" && media?["images"] is JsonArray images)
        {
            foreach (JsonObject image in images.OfType<JsonObject>().Take(4))
            {
                photos.Add(await LoadBlobImageAsync(
                    client: client,
                    did: did,
                    pds: pds,
                    blob: image["image"] as JsonObject,
                    alt: Text(image, "alt") ?? "",
                    token: token).ConfigureAwait(false));
            }
        }
        if (mediaType == "app.bsky.embed.gallery" && media?["items"] is JsonArray items)
        {
            foreach (JsonObject image in items.OfType<JsonObject>().Where(item => Text(item, "$type") == "app.bsky.embed.gallery#image").Take(20))
            {
                photos.Add(await LoadBlobImageAsync(
                    client: client,
                    did: did,
                    pds: pds,
                    blob: image["image"] as JsonObject,
                    alt: Text(image, "alt") ?? "",
                    token: token).ConfigureAwait(false));
            }
        }

        string? videoToken = null;
        int? videoWidth = null;
        int? videoHeight = null;
        if (mediaType == "app.bsky.embed.video" &&
            media?["video"] is JsonObject video && Text(video, "mimeType") == "video/mp4" &&
            BlobCid(video) is { } videoCid)
        {
            videoToken = protection.CreateProtector(VideoPurpose).ToTimeLimitedDataProtector()
                .Protect($"{did.Value}\n{videoCid}", TimeSpan.FromMinutes(10));
            if (media["aspectRatio"] is JsonObject ratio &&
                ratio["width"] is JsonValue widthValue && widthValue.TryGetValue(out int width) &&
                ratio["height"] is JsonValue heightValue && heightValue.TryGetValue(out int height) &&
                width is > 0 and <= 1_000_000 && height is > 0 and <= 1_000_000)
            {
                videoWidth = width;
                videoHeight = height;
            }
        }

        return new(
            Images: [.. photos],
            Gallery: mediaType == "app.bsky.embed.gallery",
            Notice: embedType is not ("app.bsky.embed.images" or "app.bsky.embed.gallery") &&
                (embedType != "app.bsky.embed.video" || videoToken is null)
                ? "Additional media, quoted posts or external cards in this version are not expanded here."
                : null,
            VideoToken: videoToken,
            VideoAlt: Text(media, "alt"),
            VideoWidth: videoWidth,
            VideoHeight: videoHeight);
    }

    /// <summary>Fetches a record-referenced raster blob from the author's PDS, never a record-selected media URL.</summary>
    private async Task<PreviewImage> LoadBlobImageAsync(
        HttpClient client,
        Did did,
        Uri pds,
        JsonObject? blob,
        string alt,
        CancellationToken token)
    {
        if (blob is null || BlobCid(blob) is not { } cid || Text(blob, "mimeType") is not ("image/jpeg" or "image/png" or "image/webp" or "image/gif"))
        {
            PreviewUnavailable(loggerFactory.CreateLogger<SubjectPreviewService>(), "Image", "The record contains an unsupported image reference.", null);
            return new(null, alt, "Image unavailable: the record contains an unsupported image reference.");
        }

        Uri url = new(pds, $"/xrpc/com.atproto.sync.getBlob?did={Uri.EscapeDataString(did.Value)}&cid={Uri.EscapeDataString(cid.ToString())}");
        return await LoadImageAsync(client: client, uri: url, alt: alt, cancellationToken: token).ConfigureAwait(false);
    }

    /// <summary>Reads at most ten MiB of raster data through the SSRF-protected client, never trusting a remote content length.</summary>
    private async Task<PreviewImage> LoadImageAsync(
        HttpClient client,
        Uri uri,
        string alt,
        CancellationToken cancellationToken)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0)
        {
            PreviewUnavailable(loggerFactory.CreateLogger<SubjectPreviewService>(), "Image", "The PDS image URL is not HTTPS.", null);
            return new(null, alt, "Image unavailable: the account server must have a secure HTTPS address.");
        }

        try
        {
            using HttpResponseMessage response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!response.IsSuccessStatusCode || mediaType is not ("image/jpeg" or "image/png" or "image/webp" or "image/gif"))
            {
                PreviewUnavailable(loggerFactory.CreateLogger<SubjectPreviewService>(), "Image", "The PDS did not return a supported raster image.", null);
                return new(null, alt, "Image unavailable: the account server did not return a supported image.");
            }

            using Stream content = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using MemoryStream bytes = new();
            byte[] buffer = new byte[8192];
            int count;
            while ((count = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
            {
                if (bytes.Length + count > 10_485_760)
                {
                    PreviewUnavailable(loggerFactory.CreateLogger<SubjectPreviewService>(), "Image", "The preview image exceeds the size limit.", null);
                    return new(null, alt, "This image is too large to preview. The limit is 10 MiB.");
                }

                await bytes.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            }

            return new($"data:{mediaType};base64,{Convert.ToBase64String(bytes.ToArray())}", alt);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException)
        {
            PreviewUnavailable(loggerFactory.CreateLogger<SubjectPreviewService>(), "Image", "The PDS image transfer failed or timed out.", exception);
            return new(null, alt, "Image unavailable: the transfer from the account server failed or timed out.");
        }
    }

    /// <summary>Records a classified preview failure without exposing server responses or treating it as a moderation failure.</summary>
    private SubjectPreview Unavailable(string kind, string url, string reason, Exception? exception = null)
    {
        PreviewUnavailable(loggerFactory.CreateLogger<SubjectPreviewService>(), kind, reason, exception);
        return new(kind, url, Error: reason);
    }

    /// <summary>Records an unavailable public preview while retaining the authorized moderation page.</summary>
    [LoggerMessage(1, LogLevel.Warning, "Xenon {Kind} preview unavailable: {Reason}")]
    private static partial void PreviewUnavailable(ILogger logger, string kind, string reason, Exception? exception);
}
