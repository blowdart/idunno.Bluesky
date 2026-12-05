// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

using idunno.AtProto;
using idunno.Bluesky.Unspecced;

namespace idunno.Bluesky;

public partial class BlueskyAgent
{
    /// <summary>
    /// Gets curated Atmosphere Explore content with optional viewer-specific state.
    /// </summary>
    /// <param name="languages">The preferred languages for article and photo gallery recommendations. The service ignores these when algorithmic recommendations are disabled.</param>
    /// <param name="countryCode">The optional ISO 3166-1 country code, sent in the <c>x-atproto-bsky-geo-country</c> request header.</param>
    /// <param name="regionCode">The optional ISO 3166-2 region code, sent in the <c>x-atproto-bsky-geo-region</c> request header.</param>
    /// <param name="subscribedLabelers">The optional labeler identifiers.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The curated Explore content result.</returns>
    /// <exception cref="ArgumentNullException">A language entry is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The country or region code contains characters, such as carriage returns or line feeds, that cannot appear in an HTTP header value.</exception>
    [Experimental("BSKYUnspecced", UrlFormat = "https://bluesky.idunno.dev/docs/unspecced.html")]
    public async Task<AtProtoHttpResult<AtmosphereExploreTab>> GetAtmosphereExploreTab(
        IEnumerable<string>? languages = null,
        string? countryCode = null,
        string? regionCode = null,
        IEnumerable<Did>? subscribedLabelers = null,
        CancellationToken cancellationToken = default)
    {
#pragma warning disable BSKYUnspecced
        return await BlueskyServer.GetAtmosphereExploreTab(
            languages,
            countryCode,
            regionCode,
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
