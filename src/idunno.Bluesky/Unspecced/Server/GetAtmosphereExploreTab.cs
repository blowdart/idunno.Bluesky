// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using System.Text;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.Unspecced;

using Microsoft.Extensions.Logging;

namespace idunno.Bluesky;

public static partial class BlueskyServer
{
    /// <summary>
    /// Gets curated Atmosphere Explore content.
    /// </summary>
    /// <param name="languages">The preferred languages for article and photo gallery recommendations. The service ignores these when algorithmic recommendations are disabled.</param>
    /// <param name="countryCode">The optional ISO 3166-1 country code, sent in the <c>x-atproto-bsky-geo-country</c> request header.</param>
    /// <param name="regionCode">The optional ISO 3166-2 region code, sent in the <c>x-atproto-bsky-geo-region</c> request header.</param>
    /// <param name="service">The AppView service.</param>
    /// <param name="accessCredentials">The optional credentials for viewer-specific state.</param>
    /// <param name="httpClient">The HTTP client.</param>
    /// <param name="onCredentialsUpdated">The credential update callback.</param>
    /// <param name="loggerFactory">The logger factory.</param>
    /// <param name="subscribedLabelers">The optional labeler identifiers.</param>
    /// <param name="maximumResponseSize">The maximum response size in bytes.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The curated Explore content result.</returns>
    /// <exception cref="ArgumentNullException">The service, HTTP client or a language entry is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The country or region code contains characters, such as carriage returns or line feeds, that cannot appear in an HTTP header value.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The maximum response size is not positive.</exception>
    /// <remarks>
    /// <para>The country and region codes are sent in the <c>x-atproto-bsky-geo-country</c> and <c>x-atproto-bsky-geo-region</c>
    /// request headers, which the AppView uses to select curated content. They are not query parameters. An empty code is treated as absent.</para>
    /// </remarks>
    [Experimental("BSKYUnspecced", UrlFormat = "https://bluesky.idunno.dev/docs/unspecced.html")]
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "AtmosphereExploreTab and its reachable modality views are registered in the source-generated context; AtmosphereExploreTests exercises this HTTP path with reflection disabled.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "AtmosphereExploreTab and its reachable modality views are registered in the source-generated context; AtmosphereExploreTests exercises this HTTP path with reflection disabled.")]
    public static async Task<AtProtoHttpResult<AtmosphereExploreTab>> GetAtmosphereExploreTab(
        IEnumerable<string>? languages,
        string? countryCode,
        string? regionCode,
        Uri service,
        AccessCredentials? accessCredentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ILoggerFactory? loggerFactory = default,
        IEnumerable<Did>? subscribedLabelers = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(httpClient);

        StringBuilder query = new();
        if (languages is not null)
        {
            foreach (string language in languages)
            {
                ArgumentNullException.ThrowIfNull(language);
                query.Append("langs=").Append(Uri.EscapeDataString(language)).Append('&');
            }
        }

        // The lexicon declares only langs as a query parameter. The AppView selects curated content from the
        // x-atproto-bsky-geo-country and x-atproto-bsky-geo-region request headers and ignores query parameters
        // with those names, so the location must be sent as headers. The AppView treats an empty value as absent, and
        // HttpClient does not transmit empty header values, so empty codes are not sent.
        List<NameValueHeaderValue> requestHeaders = [];
        if (!string.IsNullOrEmpty(countryCode))
        {
            requestHeaders.Add(CreateGeoHeader(GeoCountryHeaderName, countryCode, nameof(countryCode)));
        }

        if (!string.IsNullOrEmpty(regionCode))
        {
            requestHeaders.Add(CreateGeoHeader(GeoRegionHeaderName, regionCode, nameof(regionCode)));
        }

        BlueskyHttpClient<AtmosphereExploreTab> request = new(AppViewProxy, loggerFactory) { MaximumResponseSize = maximumResponseSize };
        AtProtoHttpResult<AtmosphereExploreTab> response = await request.Get(
            service,
            $"/xrpc/app.bsky.unspecced.getAtmosphereExploreTab{BuildQueryString(query)}",
            credentials: accessCredentials,
            httpClient: httpClient,
            requestHeaders: requestHeaders.Count == 0 ? null : requestHeaders,
            jsonSerializerOptions: BlueskyJsonSerializerOptions,
            onCredentialsUpdated: onCredentialsUpdated,
            subscribedLabelers: subscribedLabelers,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return response;
    }

    /// <summary>
    /// The request header the AppView reads the caller's ISO 3166-1 country code from when curating Atmosphere Explore content.
    /// </summary>
    private const string GeoCountryHeaderName = "x-atproto-bsky-geo-country";

    /// <summary>
    /// The request header the AppView reads the caller's ISO 3166-2 region code from when curating Atmosphere Explore content.
    /// </summary>
    private const string GeoRegionHeaderName = "x-atproto-bsky-geo-region";

    /// <summary>
    /// Creates a location request header, rejecting values that cannot appear in an HTTP header value.
    /// </summary>
    /// <param name="headerName">The header name.</param>
    /// <param name="value">The country or region code to send.</param>
    /// <param name="parameterName">The name of the caller's parameter, reported if <paramref name="value"/> is invalid.</param>
    /// <returns>The request header.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> contains characters, such as carriage returns or line feeds, that cannot appear in an HTTP header value.</exception>
    /// <remarks>
    /// <para>The AppView does not validate these values, so this method only rejects the control characters that
    /// <see cref="NameValueHeaderValue"/> refuses. That stops a caller-supplied value injecting additional headers.</para>
    /// </remarks>
    private static NameValueHeaderValue CreateGeoHeader(string headerName, string value, string parameterName)
    {
        try
        {
            return new NameValueHeaderValue(headerName, value);
        }
        catch (FormatException ex)
        {
            throw new ArgumentException($"'{value}' is not a valid country or region code.", parameterName, ex);
        }
    }
}
