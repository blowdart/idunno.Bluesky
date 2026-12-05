// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.Labeler;
using idunno.Bluesky.Labeler.Model;

using Microsoft.Extensions.Logging;

namespace idunno.Bluesky;

public static partial class BlueskyServer
{
    /// <summary>
    /// Gets information about the labeller services identified by the specified <paramref name="dids"/>.
    /// </summary>
    /// <param name="dids">A collection of <see cref="Did"/>s for the labellers whose service views should be returned</param>
    /// <param name="getDetailedViews">Flag indicating whether a detailed view for each service should be returned.</param>
    /// <param name="service">The <see cref="Uri"/> of the service to retrieve the profile from.</param>
    /// <param name="accessCredentials">Optional <see cref="AccessCredentials"/> used to authenticate to <paramref name="service"/>.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials in the request need updating.</param>
    /// <param name="loggerFactory">An instance of <see cref="ILoggerFactory"/> to use to create a logger.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the response body.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when any of <paramref name="dids"/>, <paramref name="service"/> or <paramref name="httpClient"/> are <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="dids"/> is empty.</exception>
    /// <remarks>
    /// <para>The result is a <see cref="LabelerViewCollection"/>. Views whose type this SDK does not recognise are not
    /// included in the collection itself but are retained in <see cref="LabelerViewCollection.UnknownViews"/>.</para>
    /// <para>The underlying endpoint does not require authentication. Calls to an appview, such as
    /// <see cref="DefaultServiceUris.PublicAppViewUri"/>, succeed when <paramref name="accessCredentials"/> is
    /// <see langword="null"/>, whereas a personal data server requires credentials before it will proxy the request.</para>
    /// </remarks>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    public static async Task<AtProtoHttpResult<ICollection<LabelerView>>> GetLabelerServices(
        IEnumerable<Did> dids,
        bool getDetailedViews,
        Uri service,
        AccessCredentials? accessCredentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ILoggerFactory? loggerFactory = default,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dids);

        // The collection is enumerated more than once below, so materialize it to keep a lazy or single
        // pass sequence from being evaluated repeatedly.
        List<Did> didList = [.. dids];

        if (didList.Count == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dids), "At least one Did must be specified.");
        }

        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(httpClient);

        string queryString = string.Join("&", didList.Select(did => $"dids={Uri.EscapeDataString(did.ToString())}"));

        if (getDetailedViews)
        {
            queryString += "&detailed=true";
        }

        BlueskyHttpClient<GetServicesResponse> request = new(AppViewProxy, loggerFactory) { MaximumResponseSize = maximumResponseSize };
        AtProtoHttpResult<GetServicesResponse> response = await request.Get(
            service,
            $"/xrpc/app.bsky.labeler.getServices?{queryString}",
            credentials: accessCredentials,
            httpClient: httpClient,
            jsonSerializerOptions: BlueskyJsonSerializerOptions,
            onCredentialsUpdated: onCredentialsUpdated,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (response.Succeeded)
        {
            List<LabelerView> labelerViews = [];
            List<View> unknownViews = [];
            foreach (View view in WithoutNullEntries(response.Result.Views, service, nameof(response.Result.Views), loggerFactory))
            {
                if (view is LabelerView labelerView)
                {
                    labelerViews.Add(labelerView);
                }
                else
                {
                    unknownViews.Add(view);
                }
            }

            return new AtProtoHttpResult<ICollection<LabelerView>>(
                result: new LabelerViewCollection(labelerViews, unknownViews),
                statusCode: response.StatusCode,
                httpResponseHeaders: response.HttpResponseHeaders,
                atErrorDetail: response.AtErrorDetail,
                rateLimit: response.RateLimit);
        }
        else
        {
            return new AtProtoHttpResult<ICollection<LabelerView>>(
                result: default,
                statusCode: response.StatusCode,
                httpResponseHeaders: response.HttpResponseHeaders,
                atErrorDetail: response.AtErrorDetail,
                rateLimit: response.RateLimit);
        }
    }
}