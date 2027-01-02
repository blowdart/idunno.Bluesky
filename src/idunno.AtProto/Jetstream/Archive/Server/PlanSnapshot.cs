// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

#pragma warning disable IDE0005 // Using directive is unnecessary
using System.Net.Http.Json;
#pragma warning restore IDE0005 // Using directive is unnecessary

using idunno.AtProto.Jetstream.Archive;

namespace idunno.AtProto;

public static partial class AtProtoServer
{
    /// <summary>
    /// Plans a page of the sealed Jetstream archive.
    /// </summary>
    /// <param name="request">The event selection and sequence bounds.</param>
    /// <param name="service">The HTTP or WebSocket URI of the Jetstream service.</param>
    /// <param name="apiKey">The raw archive API key.</param>
    /// <param name="httpClient">An optional HTTP client. Warning: supplied clients must enforce SSRF protection and disable automatic redirects.</param>
    /// <param name="httpClientOptions">Configuration for a default client; ignored when <paramref name="httpClient"/> is supplied.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The planned snapshot page or an HTTP error.</returns>
    /// <exception cref="ArgumentException">An API key is missing or the service URI is invalid or insecure for a non-loopback host.</exception>
    /// <remarks><para>The archive requires a v2 Jetstream host. Collection and DID filters are approximate at plan time;
    /// consumers must filter the decoded rows again. The default client uses the agent's SSRF-protected transport.
    /// Warning: a supplied client can bypass those protections and follow redirects before the SDK validates them.</para></remarks>
    public static async Task<AtProtoHttpResult<SnapshotPlan>> PlanSnapshot(
        SnapshotRequest request,
        Uri service,
        string apiKey,
        HttpClient? httpClient = null,
        HttpClientOptions? httpClientOptions = null,
        CancellationToken cancellationToken = default) =>
        await PlanSnapshotCore(request, service, new ArchiveAccess(apiKey, Spaces: false), httpClient, httpClientOptions,
            cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Plans a page of the sealed archive of the public Jetstream or of a Spaces sidecar.
    /// </summary>
    /// <param name="request">The event selection and sequence bounds. Space types are never sent.</param>
    /// <param name="service">The HTTP or WebSocket URI of the Jetstream service.</param>
    /// <param name="access">The archive API to call and its credential.</param>
    /// <param name="httpClient">An optional HTTP client.</param>
    /// <param name="httpClientOptions">Configuration for a default client; ignored when <paramref name="httpClient"/> is supplied.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The planned snapshot page or an HTTP error.</returns>
    internal static async Task<AtProtoHttpResult<SnapshotPlan>> PlanSnapshotCore(
        SnapshotRequest request,
        Uri service,
        ArchiveAccess access,
        HttpClient? httpClient,
        HttpClientOptions? httpClientOptions,
        CancellationToken cancellationToken)
    {
        using HttpClient? configuredClient = httpClient is null && httpClientOptions is not null
            ? CreateArchiveClient(httpClientOptions) : null;
        ArgumentNullException.ThrowIfNull(request);
        using HttpRequestMessage message = CreateArchiveRequest(
            HttpMethod.Post, service, "planSnapshot", access);
        message.Content = JsonContent.Create(request, SourceGenerationContext.Default.SnapshotRequest);
        return await SendArchiveJson<SnapshotPlan>(
            message, httpClient ?? configuredClient ?? s_archiveClient,
            SourceGenerationContext.Default.SnapshotPlan, cancellationToken).ConfigureAwait(false);
    }
}
