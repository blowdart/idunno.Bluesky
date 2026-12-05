// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.Feed;
using idunno.Bluesky.Feed.Model;
using idunno.Bluesky.Unspecced;

using Microsoft.Extensions.Logging;

namespace idunno.Bluesky;

public static partial class BlueskyServer
{
    /// <summary>
    /// Gets suggested feeds and the identifier for the recommendation which produced them.
    /// </summary>
    /// <param name="limit">The maximum number of feeds to return.</param>
    /// <param name="service">The service to query.</param>
    /// <param name="accessCredentials">Optional credentials for <paramref name="service"/>.</param>
    /// <param name="httpClient">The HTTP client used to make the request.</param>
    /// <param name="onCredentialsUpdated">An optional callback for updated credentials.</param>
    /// <param name="loggerFactory">An optional factory for creating loggers.</param>
    /// <param name="subscribedLabelers">An optional collection of labeler DIDs to accept labels from.</param>
    /// <param name="maximumResponseSize">The maximum response body size.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The suggested feeds and their optional recommendation identifier.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="service"/> or <paramref name="httpClient"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is less than 1 or greater than 25.</exception>
    /// <remarks>
    /// <para>This calls <c>app.bsky.unspecced.getSuggestedFeeds</c>, not <c>app.bsky.feed.getSuggestedFeeds</c>.</para>
    /// </remarks>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "The response type and nested feed views are registered in the source-generation context.")]
    [UnconditionalSuppressMessage(
        "AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "The response type and nested feed views are registered in the source-generation context.")]
    [Experimental("BSKYUnspecced", UrlFormat = "https://bluesky.idunno.dev/docs/unspecced.html")]
    public static async Task<AtProtoHttpResult<RecommendationReadOnlyCollection<GeneratorView>>> GetSuggestedFeedsWithRecommendation(
        int? limit,
        Uri service,
        AccessCredentials? accessCredentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ILoggerFactory? loggerFactory = null,
        IEnumerable<Did>? subscribedLabelers = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ValidateRecommendationLimit(limit);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(httpClient);

        string query = limit is null
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $"?limit={limit}");

        BlueskyHttpClient<GetSuggestedFeedsResponse> client = new(AppViewProxy, loggerFactory)
        {
            MaximumResponseSize = maximumResponseSize
        };

        AtProtoHttpResult<GetSuggestedFeedsResponse> response = await client.Get(
            service,
            $"/xrpc/app.bsky.unspecced.getSuggestedFeeds{query}",
            credentials: accessCredentials,
            httpClient: httpClient,
            jsonSerializerOptions: BlueskyJsonSerializerOptions,
            onCredentialsUpdated: onCredentialsUpdated,
            subscribedLabelers: subscribedLabelers,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (response.Succeeded)
        {
            return new AtProtoHttpResult<RecommendationReadOnlyCollection<GeneratorView>>(
                new RecommendationReadOnlyCollection<GeneratorView>(
                    WithoutNullEntries(response.Result.Feeds, service, nameof(response.Result.Feeds), loggerFactory),
                    response.Result.RecIdStr),
                statusCode: response.StatusCode,
                httpResponseHeaders: response.HttpResponseHeaders,
                atErrorDetail: response.AtErrorDetail,
                rateLimit: response.RateLimit);
        }

        return new AtProtoHttpResult<RecommendationReadOnlyCollection<GeneratorView>>(
            null,
            statusCode: response.StatusCode,
            httpResponseHeaders: response.HttpResponseHeaders,
            atErrorDetail: response.AtErrorDetail,
            rateLimit: response.RateLimit);
    }
}
