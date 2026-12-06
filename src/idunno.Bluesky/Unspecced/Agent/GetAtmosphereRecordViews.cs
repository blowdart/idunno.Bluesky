// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

using idunno.AtProto;
using idunno.Bluesky.Unspecced;

namespace idunno.Bluesky;

public partial class BlueskyAgent
{
    /// <summary>
    /// Gets hydrated views of up to 25 Atmosphere records, such as Standard.site articles or Grain galleries.
    /// </summary>
    /// <param name="records">The records to retrieve views for. Must contain between 1 and 25 entries.</param>
    /// <param name="subscribedLabelers">An optional list of labeler <see cref="Did"/>s to accept labels from.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="records"/> is <see langword="null"/> or contains a <see langword="null"/> entry.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="records"/> contains fewer than 1 or more than 25 entries.</exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the current agent is not authenticated.</exception>
    /// <remarks>
    /// <para>Each result is an <see cref="AtmosphereRecordView"/>, in request order; a record that is missing or not visible to the viewer
    /// produces an empty view.</para>
    /// </remarks>
    [Experimental("BSKYUnspecced", UrlFormat = "https://bluesky.idunno.dev/docs/unspecced.html")]
    public async Task<AtProtoHttpResult<IReadOnlyCollection<AtmosphereRecordView>>> GetAtmosphereRecordViews(
        IEnumerable<AtmosphereRecordReference> records,
        IEnumerable<Did>? subscribedLabelers = null,
        CancellationToken cancellationToken = default)
    {
        if (!IsAuthenticated)
        {
            throw new AuthenticationRequiredException();
        }

        ArgumentNullException.ThrowIfNull(records);

#pragma warning disable BSKYUnspecced
        return await BlueskyServer.GetAtmosphereRecordViews(
            records: records,
            service: Service,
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
