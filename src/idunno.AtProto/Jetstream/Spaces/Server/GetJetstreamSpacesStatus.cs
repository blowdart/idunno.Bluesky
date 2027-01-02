// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

using idunno.AtProto.Jetstream;
using idunno.AtProto.Jetstream.Spaces;

using Microsoft.Extensions.Logging;

namespace idunno.AtProto;

public static partial class AtProtoServer
{
    /// <summary>
    /// The largest page of sources a <c>jetstream-spaces</c> sidecar returns from its status endpoint.
    /// </summary>
    internal const int MaximumJetstreamSpacesStatusLimit = 1000;

    /// <summary>
    /// Gets the archive lifecycle and coverage of a <c>jetstream-spaces</c> sidecar, with its current source failures.
    /// </summary>
    /// <param name="service">The HTTP or WebSocket URI of the sidecar's private listener.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="limit">The maximum number of sources to return, from 1 through 1000. The sidecar defaults to 100.</param>
    /// <param name="cursor">An optional cursor from a previous page.</param>
    /// <param name="loggerFactory">An instance of <see cref="ILoggerFactory"/> to use to create a logger.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the response body.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="service"/> or <paramref name="httpClient"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="limit"/> is not between 1 and 1000.</exception>
    /// <remarks>
    /// <para>
    /// The endpoint, <c>network.bsky.jetstream.spaces.getStatus</c>, is only served on the sidecar's private listener and
    /// takes no credentials. Applications can use it for diagnostics and health checks. The status contains no credentials,
    /// authorization proofs or record contents.
    /// </para>
    /// <para>The sidecar is pre-release, so the shape of its status may change.</para>
    /// </remarks>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    public static async Task<AtProtoHttpResult<JetstreamSpacesStatus>> GetJetstreamSpacesStatus(
        Uri service,
        HttpClient httpClient,
        int? limit = null,
        string? cursor = null,
        ILoggerFactory? loggerFactory = default,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(httpClient);

        if (limit is int pageLimit)
        {
            ValidateJetstreamSpacesStatusLimit(pageLimit);
        }

        StringBuilder endpoint = new("/xrpc/network.bsky.jetstream.spaces.getStatus");
        char separator = '?';
        if (limit is not null)
        {
            endpoint.Append(CultureInfo.InvariantCulture, $"{separator}limit={limit.Value}");
            separator = '&';
        }

        if (cursor is not null)
        {
            endpoint.Append(CultureInfo.InvariantCulture, $"{separator}cursor={Uri.EscapeDataString(cursor)}");
        }

        AtProtoHttpClient<JetstreamSpacesStatus> request = new(loggerFactory) { MaximumResponseSize = maximumResponseSize };

        return await request.Get(
            service: AtProtoJetstream.ToHttpUri(service),
            endpoint: endpoint.ToString(),
            credentials: null,
            httpClient: httpClient,
            jsonSerializerOptions: AtProtoJsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Checks a status page limit is one the sidecar accepts.
    /// </summary>
    /// <param name="limit">The page limit.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="limit"/> is not between 1 and 1000.</exception>
    private static void ValidateJetstreamSpacesStatusLimit(int limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaximumJetstreamSpacesStatusLimit);
    }
}
