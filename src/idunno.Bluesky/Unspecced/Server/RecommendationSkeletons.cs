// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.Unspecced;
using idunno.Bluesky.Unspecced.Model;

using Microsoft.Extensions.Logging;

namespace idunno.Bluesky;

public static partial class BlueskyServer
{
    /// <summary>
    /// Gets AT URIs of starter packs suggested for onboarding.
    /// </summary>
    /// <param name="viewer">The DID of the requesting viewer, if any.</param>
    /// <param name="limit">The maximum number of starter packs to return.</param>
    /// <param name="service">The service to query.</param>
    /// <param name="accessCredentials">Optional credentials for <paramref name="service"/>.</param>
    /// <param name="httpClient">The HTTP client used to make the request.</param>
    /// <param name="onCredentialsUpdated">The callback for updated credentials.</param>
    /// <param name="loggerFactory">The logger factory used to create a logger.</param>
    /// <param name="maximumResponseSize">The maximum response body size.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The suggested starter pack AT URIs and optional recommendation identifier.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="service"/> or <paramref name="httpClient"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is less than 1 or greater than 25.</exception>
    /// <remarks>
    /// <para>The target AppView may not expose this recommendation skeleton endpoint.</para>
    /// </remarks>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "The response type is registered in the source-generation context.")]
    [UnconditionalSuppressMessage(
        "AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "The response type is registered in the source-generation context.")]
    [Experimental("BSKYUnspecced", UrlFormat = "https://bluesky.idunno.dev/docs/unspecced.html")]
    public static async Task<AtProtoHttpResult<RecommendationReadOnlyCollection<AtUri>>> GetOnboardingSuggestedStarterPacksSkeleton(
        Did? viewer,
        int? limit,
        Uri service,
        AccessCredentials? accessCredentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ILoggerFactory? loggerFactory = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ValidateRecommendationLimit(limit);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(httpClient);

        string query = BuildRecommendationQueryString(viewer, limit);
        BlueskyHttpClient<GetStarterPacksSkeletonResponse> client = new(AppViewProxy, loggerFactory)
        {
            MaximumResponseSize = maximumResponseSize
        };

        AtProtoHttpResult<GetStarterPacksSkeletonResponse> response = await client.Get(
            service,
            $"/xrpc/app.bsky.unspecced.getOnboardingSuggestedStarterPacksSkeleton{query}",
            credentials: accessCredentials,
            httpClient: httpClient,
            jsonSerializerOptions: BlueskyJsonSerializerOptions,
            onCredentialsUpdated: onCredentialsUpdated,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return CreateStarterPackSkeletonResult(response, service, loggerFactory);
    }

    /// <summary>
    /// Gets AT URIs of feeds suggested for a viewer.
    /// </summary>
    /// <param name="viewer">The DID of the requesting viewer, if any.</param>
    /// <param name="limit">The maximum number of feeds to return.</param>
    /// <param name="service">The service to query.</param>
    /// <param name="accessCredentials">Optional credentials for <paramref name="service"/>.</param>
    /// <param name="httpClient">The HTTP client used to make the request.</param>
    /// <param name="onCredentialsUpdated">The callback for updated credentials.</param>
    /// <param name="loggerFactory">The logger factory used to create a logger.</param>
    /// <param name="maximumResponseSize">The maximum response body size.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The suggested feed AT URIs and optional recommendation identifier.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="service"/> or <paramref name="httpClient"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is less than 1 or greater than 25.</exception>
    /// <remarks>
    /// <para>The target AppView may not expose this recommendation skeleton endpoint.</para>
    /// </remarks>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "The response type is registered in the source-generation context.")]
    [UnconditionalSuppressMessage(
        "AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "The response type is registered in the source-generation context.")]
    [Experimental("BSKYUnspecced", UrlFormat = "https://bluesky.idunno.dev/docs/unspecced.html")]
    public static async Task<AtProtoHttpResult<RecommendationReadOnlyCollection<AtUri>>> GetSuggestedFeedsSkeleton(
        Did? viewer,
        int? limit,
        Uri service,
        AccessCredentials? accessCredentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ILoggerFactory? loggerFactory = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ValidateRecommendationLimit(limit);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(httpClient);

        string query = BuildRecommendationQueryString(viewer, limit);
        BlueskyHttpClient<GetSuggestedFeedsSkeletonResponse> client = new(AppViewProxy, loggerFactory)
        {
            MaximumResponseSize = maximumResponseSize
        };

        AtProtoHttpResult<GetSuggestedFeedsSkeletonResponse> response = await client.Get(
            service,
            $"/xrpc/app.bsky.unspecced.getSuggestedFeedsSkeleton{query}",
            credentials: accessCredentials,
            httpClient: httpClient,
            jsonSerializerOptions: BlueskyJsonSerializerOptions,
            onCredentialsUpdated: onCredentialsUpdated,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (response.Succeeded)
        {
            return new AtProtoHttpResult<RecommendationReadOnlyCollection<AtUri>>(
                new RecommendationReadOnlyCollection<AtUri>(
                    WithoutNullEntries(response.Result.Feeds, service, nameof(response.Result.Feeds), loggerFactory),
                    response.Result.RecIdStr),
                response.StatusCode,
                response.HttpResponseHeaders,
                response.AtErrorDetail,
                response.RateLimit);
        }

        return new AtProtoHttpResult<RecommendationReadOnlyCollection<AtUri>>(
            null,
            response.StatusCode,
            response.HttpResponseHeaders,
            response.AtErrorDetail,
            response.RateLimit);
    }

    /// <summary>
    /// Gets AT URIs of suggested starter packs.
    /// </summary>
    /// <param name="viewer">The DID of the requesting viewer, if any.</param>
    /// <param name="limit">The maximum number of starter packs to return.</param>
    /// <param name="service">The service to query.</param>
    /// <param name="accessCredentials">Optional credentials for <paramref name="service"/>.</param>
    /// <param name="httpClient">The HTTP client used to make the request.</param>
    /// <param name="onCredentialsUpdated">The callback for updated credentials.</param>
    /// <param name="loggerFactory">The logger factory used to create a logger.</param>
    /// <param name="maximumResponseSize">The maximum response body size.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The suggested starter pack AT URIs and optional recommendation identifier.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="service"/> or <paramref name="httpClient"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is less than 1 or greater than 25.</exception>
    /// <remarks>
    /// <para>The target AppView may not expose this recommendation skeleton endpoint.</para>
    /// </remarks>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "The response type is registered in the source-generation context.")]
    [UnconditionalSuppressMessage(
        "AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "The response type is registered in the source-generation context.")]
    [Experimental("BSKYUnspecced", UrlFormat = "https://bluesky.idunno.dev/docs/unspecced.html")]
    public static async Task<AtProtoHttpResult<RecommendationReadOnlyCollection<AtUri>>> GetSuggestedStarterPacksSkeleton(
        Did? viewer,
        int? limit,
        Uri service,
        AccessCredentials? accessCredentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ILoggerFactory? loggerFactory = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ValidateRecommendationLimit(limit);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(httpClient);

        string query = BuildRecommendationQueryString(viewer, limit);
        BlueskyHttpClient<GetStarterPacksSkeletonResponse> client = new(AppViewProxy, loggerFactory)
        {
            MaximumResponseSize = maximumResponseSize
        };

        AtProtoHttpResult<GetStarterPacksSkeletonResponse> response = await client.Get(
            service,
            $"/xrpc/app.bsky.unspecced.getSuggestedStarterPacksSkeleton{query}",
            credentials: accessCredentials,
            httpClient: httpClient,
            jsonSerializerOptions: BlueskyJsonSerializerOptions,
            onCredentialsUpdated: onCredentialsUpdated,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return CreateStarterPackSkeletonResult(response, service, loggerFactory);
    }

    /// <summary>
    /// Maps a starter pack skeleton response to its public collection result.
    /// </summary>
    /// <param name="response">The skeleton response to map.</param>
    /// <param name="service">The service that supplied the response.</param>
    /// <param name="loggerFactory">The logger factory used to create a logger.</param>
    /// <returns>The response and HTTP metadata.</returns>
#pragma warning disable BSKYUnspecced
    private static AtProtoHttpResult<RecommendationReadOnlyCollection<AtUri>> CreateStarterPackSkeletonResult(
        AtProtoHttpResult<GetStarterPacksSkeletonResponse> response,
        Uri service,
        ILoggerFactory? loggerFactory)
    {
        if (response.Succeeded)
        {
            return new AtProtoHttpResult<RecommendationReadOnlyCollection<AtUri>>(
                new RecommendationReadOnlyCollection<AtUri>(
                    WithoutNullEntries(response.Result.StarterPacks, service, nameof(response.Result.StarterPacks), loggerFactory),
                    response.Result.RecIdStr),
                response.StatusCode,
                response.HttpResponseHeaders,
                response.AtErrorDetail,
                response.RateLimit);
        }

        return new AtProtoHttpResult<RecommendationReadOnlyCollection<AtUri>>(
            null,
            response.StatusCode,
            response.HttpResponseHeaders,
            response.AtErrorDetail,
            response.RateLimit);
    }
#pragma warning restore BSKYUnspecced

    /// <summary>
    /// Builds the query string shared by recommendation skeleton endpoints.
    /// </summary>
    /// <param name="viewer">The optional viewer DID.</param>
    /// <param name="limit">The optional page limit.</param>
    /// <returns>An escaped query string, or an empty string when no parameters are supplied.</returns>
    private static string BuildRecommendationQueryString(Did? viewer, int? limit)
    {
        StringBuilder query = new();

        if (viewer is not null)
        {
            query.Append(CultureInfo.InvariantCulture, $"viewer={Uri.EscapeDataString(viewer.ToString())}");
        }

        if (limit is not null)
        {
            query.Append(CultureInfo.InvariantCulture, $"{(query.Length is 0 ? string.Empty : "&")}limit={limit}");
        }

        return query.Length is 0 ? string.Empty : $"?{query}";
    }
}
