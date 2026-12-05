// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

using idunno.AtProto;
using idunno.Bluesky.Feed;
using idunno.Bluesky.Unspecced;

namespace idunno.Bluesky;

public partial class BlueskyAgent
{
    /// <summary>
    /// Gets suggested feeds and the identifier for the recommendation which produced them.
    /// </summary>
    /// <param name="limit">The maximum number of feeds to return.</param>
    /// <param name="subscribedLabelers">An optional collection of labeler DIDs to accept labels from.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The suggested feeds and their optional recommendation identifier.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is less than 1 or greater than 25.</exception>
    /// <remarks>
    /// <para>This calls <c>app.bsky.unspecced.getSuggestedFeeds</c>, which is distinct from the endpoint used by
    /// <see cref="GetSuggestedFeeds(IEnumerable{Did}?, CancellationToken)"/>.</para>
    /// </remarks>
    [Experimental("BSKYUnspecced", UrlFormat = "https://bluesky.idunno.dev/docs/unspecced.html")]
    public async Task<AtProtoHttpResult<RecommendationReadOnlyCollection<GeneratorView>>> GetSuggestedFeedsWithRecommendation(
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
        return await BlueskyServer.GetSuggestedFeedsWithRecommendation(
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
}
