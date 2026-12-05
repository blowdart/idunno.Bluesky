// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

using idunno.AtProto;
using idunno.Bluesky.Graph;
using idunno.Bluesky.Unspecced;

namespace idunno.Bluesky;

public partial class BlueskyAgent
{
    /// <summary>
    /// Gets starter packs suggested for onboarding.
    /// </summary>
    /// <param name="limit">The maximum number of starter packs to return.</param>
    /// <param name="subscribedLabelers">An optional collection of labeler DIDs to accept labels from.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The suggested starter packs and optional recommendation identifier.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is less than 1 or greater than 25.</exception>
    [Experimental("BSKYUnspecced", UrlFormat = "https://bluesky.idunno.dev/docs/unspecced.html")]
    public async Task<AtProtoHttpResult<RecommendationReadOnlyCollection<StarterPackView>>> GetOnboardingSuggestedStarterPacks(
        int? limit = null,
        IEnumerable<Did>? subscribedLabelers = null,
        CancellationToken cancellationToken = default)
    {
        if (limit is not null)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(limit.Value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(limit.Value, Maximum.SuggestedStarterPacks);
        }

#pragma warning disable BSKYUnspecced
        return await BlueskyServer.GetOnboardingSuggestedStarterPacks(
            limit,
            service: IsAuthenticated ? Service : ReadOnlyServiceUri,
            accessCredentials: Credentials,
            httpClient: HttpClient,
            onCredentialsUpdated: InternalOnCredentialsUpdatedCallBack,
            loggerFactory: LoggerFactory,
            subscribedLabelers: subscribedLabelers,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
#pragma warning restore BSKYUnspecced
    }

    /// <summary>
    /// Gets AT URIs of starter packs suggested for onboarding.
    /// </summary>
    /// <param name="viewer">The DID of the requesting viewer, if any.</param>
    /// <param name="limit">The maximum number of starter packs to return.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The suggested starter pack AT URIs and optional recommendation identifier.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is less than 1 or greater than 25.</exception>
    /// <remarks>
    /// <para>The target AppView may not expose this recommendation skeleton endpoint.</para>
    /// </remarks>
    [Experimental("BSKYUnspecced", UrlFormat = "https://bluesky.idunno.dev/docs/unspecced.html")]
    public async Task<AtProtoHttpResult<RecommendationReadOnlyCollection<AtUri>>> GetOnboardingSuggestedStarterPacksSkeleton(
        Did? viewer = null,
        int? limit = null,
        CancellationToken cancellationToken = default)
    {
        if (limit is not null)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(limit.Value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(limit.Value, Maximum.SuggestedStarterPacks);
        }

#pragma warning disable BSKYUnspecced
        return await BlueskyServer.GetOnboardingSuggestedStarterPacksSkeleton(
            viewer,
            limit,
            service: IsAuthenticated ? Service : ReadOnlyServiceUri,
            accessCredentials: Credentials,
            httpClient: HttpClient,
            onCredentialsUpdated: InternalOnCredentialsUpdatedCallBack,
            loggerFactory: LoggerFactory,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
#pragma warning restore BSKYUnspecced
    }

    /// <summary>
    /// Gets AT URIs of feeds suggested for a viewer.
    /// </summary>
    /// <param name="viewer">The DID of the requesting viewer, if any.</param>
    /// <param name="limit">The maximum number of feeds to return.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The suggested feed AT URIs and optional recommendation identifier.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is less than 1 or greater than 25.</exception>
    /// <remarks>
    /// <para>The target AppView may not expose this recommendation skeleton endpoint.</para>
    /// </remarks>
    [Experimental("BSKYUnspecced", UrlFormat = "https://bluesky.idunno.dev/docs/unspecced.html")]
    public async Task<AtProtoHttpResult<RecommendationReadOnlyCollection<AtUri>>> GetSuggestedFeedsSkeleton(
        Did? viewer = null,
        int? limit = null,
        CancellationToken cancellationToken = default)
    {
        if (limit is not null)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(limit.Value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(limit.Value, Maximum.SuggestedStarterPacks);
        }

#pragma warning disable BSKYUnspecced
        return await BlueskyServer.GetSuggestedFeedsSkeleton(
            viewer,
            limit,
            service: IsAuthenticated ? Service : ReadOnlyServiceUri,
            accessCredentials: Credentials,
            httpClient: HttpClient,
            onCredentialsUpdated: InternalOnCredentialsUpdatedCallBack,
            loggerFactory: LoggerFactory,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
#pragma warning restore BSKYUnspecced
    }

    /// <summary>
    /// Gets AT URIs of suggested starter packs.
    /// </summary>
    /// <param name="viewer">The DID of the requesting viewer, if any.</param>
    /// <param name="limit">The maximum number of starter packs to return.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The suggested starter pack AT URIs and optional recommendation identifier.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is less than 1 or greater than 25.</exception>
    /// <remarks>
    /// <para>The target AppView may not expose this recommendation skeleton endpoint.</para>
    /// </remarks>
    [Experimental("BSKYUnspecced", UrlFormat = "https://bluesky.idunno.dev/docs/unspecced.html")]
    public async Task<AtProtoHttpResult<RecommendationReadOnlyCollection<AtUri>>> GetSuggestedStarterPacksSkeleton(
        Did? viewer = null,
        int? limit = null,
        CancellationToken cancellationToken = default)
    {
        if (limit is not null)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(limit.Value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(limit.Value, Maximum.SuggestedStarterPacks);
        }

#pragma warning disable BSKYUnspecced
        return await BlueskyServer.GetSuggestedStarterPacksSkeleton(
            viewer,
            limit,
            service: IsAuthenticated ? Service : ReadOnlyServiceUri,
            accessCredentials: Credentials,
            httpClient: HttpClient,
            onCredentialsUpdated: InternalOnCredentialsUpdatedCallBack,
            loggerFactory: LoggerFactory,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
#pragma warning restore BSKYUnspecced
    }
}
