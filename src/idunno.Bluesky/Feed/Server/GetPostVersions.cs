// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.Feed;
using idunno.Bluesky.Feed.Model;

using Microsoft.Extensions.Logging;

namespace idunno.Bluesky;

public static partial class BlueskyServer
{
    /// <summary>
    /// Gets the version history of a post.
    /// </summary>
    /// <param name="uri">The AT URI of the post.</param>
    /// <param name="service">The service to query.</param>
    /// <param name="accessCredentials">Optional credentials for <paramref name="service"/>.</param>
    /// <param name="httpClient">The HTTP client used to make the request.</param>
    /// <param name="onCredentialsUpdated">The callback for updated credentials.</param>
    /// <param name="loggerFactory">The logger factory used to create a logger.</param>
    /// <param name="subscribedLabelers">An optional collection of labeler DIDs to accept labels from.</param>
    /// <param name="maximumResponseSize">The maximum response body size.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The post version history and HTTP response metadata.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>The endpoint may return <see cref="NotFound"/>.</para>
    /// <para>The target AppView may not implement this endpoint.</para>
    /// </remarks>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "The response type and all nested post views are registered in the source-generation context.")]
    [UnconditionalSuppressMessage(
        "AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "The response type and all nested post views are registered in the source-generation context.")]
    public static async Task<AtProtoHttpResult<PostVersions>> GetPostVersions(
        AtUri uri,
        Uri service,
        AccessCredentials? accessCredentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ILoggerFactory? loggerFactory = null,
        IEnumerable<Did>? subscribedLabelers = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(httpClient);

        BlueskyHttpClient<GetPostVersionsResponse> client = new(AppViewProxy, loggerFactory)
        {
            MaximumResponseSize = maximumResponseSize
        };

        AtProtoHttpResult<GetPostVersionsResponse> response = await client.Get(
            service,
            $"/xrpc/app.bsky.feed.getPostVersions?uri={Uri.EscapeDataString(uri.ToString())}",
            credentials: accessCredentials,
            httpClient: httpClient,
            onCredentialsUpdated: onCredentialsUpdated,
            jsonSerializerOptions: BlueskyJsonSerializerOptions,
            subscribedLabelers: subscribedLabelers,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (response.Succeeded)
        {
            return new AtProtoHttpResult<PostVersions>(
                new PostVersions(
                    response.Result.Uri,
                    WithoutNullEntries(response.Result.Versions, service, nameof(response.Result.Versions), loggerFactory)),
                response.StatusCode,
                response.HttpResponseHeaders,
                response.AtErrorDetail,
                response.RateLimit);
        }

        return new AtProtoHttpResult<PostVersions>(
            null,
            response.StatusCode,
            response.HttpResponseHeaders,
            response.AtErrorDetail,
            response.RateLimit);
    }
}
