// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

using idunno.AtProto.Authentication;
using idunno.AtProto.Space;
using idunno.AtProto.Space.Models;

using Microsoft.Extensions.Logging;

namespace idunno.AtProto;

public static partial class AtProtoServer
{
    /// <summary>Lists the latest updates to repositories in a space's writer set.</summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="credential">The live credential for the space.</param>
    /// <param name="service">The space authority's personal data server.</param>
    /// <param name="httpClient">The HTTP client.</param>
    /// <param name="limit">The maximum page size, from 1 to 1000, or <see langword="null"/> for the server default of 100.</param>
    /// <param name="cursor">An optional space revision from which to continue.</param>
    /// <param name="loggerFactory">An optional logger factory.</param>
    /// <param name="maximumResponseSize">The maximum response size.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>A page of writer updates and HTTP metadata.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The space addresses a record or the credential has another scope.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The limit is outside 1 through 1000.</exception>
    /// <exception cref="InvalidOperationException">The credential has expired.</exception>
    /// <exception cref="ObjectDisposedException">The credential has been disposed.</exception>
    /// <exception cref="InvalidDataException">The service returned an invalid writer list.</exception>
    /// <remarks>
    /// <para>The endpoint may return <c>SpaceNotFound</c>, <c>RepoTakendown</c> or <c>RepoDeactivated</c>.</para>
    /// <para>Removed writers can be forgotten after 72 hours; restart without a cursor if the last revision is older.
    /// Unknown update types are omitted from the typed collection but retained in <see cref="SpaceWriterPage.RawUpdates"/>.
    /// The listing is not response-MAC authenticated and does not prove completeness or freshness.
    /// Disable automatic redirects in the client.</para>
    /// </remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The response is registered in SpaceSourceGenerationContext.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The response is registered in SpaceSourceGenerationContext.")]
    public static async Task<AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>>> ListSpaceWriters(
        SpaceAtUri space,
        SpaceCredential credential,
        Uri service,
        HttpClient httpClient,
        int? limit = null,
        string? cursor = null,
        ILoggerFactory? loggerFactory = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(httpClient);
        ValidateSpaceReference(space);
        credential.EnsureUsable(space);
        if (limit is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "The limit must be between 1 and 1000.");
        }

        StringBuilder endpoint = new($"/xrpc/com.atproto.space.listWriters?space={Uri.EscapeDataString(space.ToString())}");
        if (limit is not null)
        {
            endpoint.Append("&limit=").Append(limit.Value.ToString(CultureInfo.InvariantCulture));
        }

        if (cursor is not null)
        {
            endpoint.Append("&cursor=").Append(Uri.EscapeDataString(cursor));
        }

        AtProtoHttpClient<ListSpaceWritersResponse> client = CreateClient<ListSpaceWritersResponse>(null, loggerFactory, maximumResponseSize);
        client.OnSendingRequest = (request, _) =>
        {
            credential.SignRequest(request, space, space.SpaceDid);
            return Task.CompletedTask;
        };
        AtProtoHttpResult<ListSpaceWritersResponse> response = await client.Get(
            service: service,
            endpoint: endpoint.ToString(),
            credentials: null,
            httpClient: httpClient,
            jsonSerializerOptions: AtProtoJsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        List<SpaceWriterUpdate> updates = [];
        if (response.Succeeded)
        {
            if (response.Result.Repos is null || response.Result.RawRepos.Count > (limit ?? 100))
            {
                throw new InvalidDataException("The writer listing contains missing or invalid updates.");
            }

            foreach (SpaceWriterUpdate? update in response.Result.Repos)
            {
                if (update is null || update.Repo is null || update.SpaceRev is null ||
                    update is SpaceRepoWrite write && (write.RepoRev is null || write.Data is null))
                {
                    throw new InvalidDataException("The writer listing contains missing or invalid updates.");
                }

                updates.Add(update);
            }
        }

        return new AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>>(
            result: response.Succeeded ? new SpaceWriterPage(updates, response.Result.RawRepos, response.Result.Cursor) : null,
            statusCode: response.StatusCode,
            httpResponseHeaders: response.HttpResponseHeaders,
            atErrorDetail: response.AtErrorDetail,
            rateLimit: response.RateLimit);
    }

    /// <summary>Removes a repository from a space's writer set as the space authority.</summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="repo">The repository DID to remove.</param>
    /// <param name="service">The authority's personal data server.</param>
    /// <param name="accessCredentials">The authority's account credentials.</param>
    /// <param name="httpClient">The HTTP client.</param>
    /// <param name="serviceProxy">An optional service proxy.</param>
    /// <param name="onCredentialsUpdated">An optional credential update callback.</param>
    /// <param name="loggerFactory">An optional logger factory.</param>
    /// <param name="maximumResponseSize">The maximum response size.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The endpoint response and HTTP metadata.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The space addresses a record.</exception>
    /// <exception cref="AccessTokenException">The credentials do not match the service.</exception>
    /// <remarks><para>The endpoint may return <c>SpaceNotFound</c> or <c>NotAuthorized</c>. A subsequent authorized write adds the repository back. Removing a writer does not delete its records.</para></remarks>
    public static async Task<AtProtoHttpResult<EmptyResponse>> RemoveSpaceWriter(
        SpaceAtUri space,
        Did repo,
        Uri service,
        AccessCredentials accessCredentials,
        HttpClient httpClient,
        string? serviceProxy = null,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ILoggerFactory? loggerFactory = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repo);
        return await SendSpaceWriterRequest(
            space: space,
            repo: repo,
            endpoint: "/xrpc/com.atproto.space.removeWriter",
            service: service,
            accessCredentials: accessCredentials,
            httpClient: httpClient,
            serviceProxy: serviceProxy,
            onCredentialsUpdated: onCredentialsUpdated,
            loggerFactory: loggerFactory,
            maximumResponseSize: maximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes the authenticated account's records in a space.</summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="service">The account's personal data server.</param>
    /// <param name="accessCredentials">The account credentials.</param>
    /// <param name="httpClient">The HTTP client.</param>
    /// <param name="serviceProxy">An optional service proxy.</param>
    /// <param name="onCredentialsUpdated">An optional credential update callback.</param>
    /// <param name="loggerFactory">An optional logger factory.</param>
    /// <param name="maximumResponseSize">The maximum response size.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The endpoint response and HTTP metadata.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The space addresses a record.</exception>
    /// <exception cref="AccessTokenException">The credentials do not match the service.</exception>
    /// <exception cref="AuthenticationRequiredException">The credentials do not identify an account.</exception>
    /// <remarks><para>In the authority's repository, published space configuration records are retained. This operation does not remove other writers' records.</para></remarks>
    public static async Task<AtProtoHttpResult<EmptyResponse>> ClearSpaceRecords(
        SpaceAtUri space,
        Uri service,
        AccessCredentials accessCredentials,
        HttpClient httpClient,
        string? serviceProxy = null,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ILoggerFactory? loggerFactory = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accessCredentials);
        Did did = accessCredentials.Did ?? throw new AuthenticationRequiredException();

        return await SendSpaceWriterRequest(
            space: space,
            repo: did,
            endpoint: "/xrpc/com.atproto.space.clearRecords",
            service: service,
            accessCredentials: accessCredentials,
            httpClient: httpClient,
            serviceProxy: serviceProxy,
            onCredentialsUpdated: onCredentialsUpdated,
            loggerFactory: loggerFactory,
            maximumResponseSize: maximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends an authenticated writer-management procedure to the account's PDS.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The request is registered in SpaceSourceGenerationContext.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The request is registered in SpaceSourceGenerationContext.")]
    private static async Task<AtProtoHttpResult<EmptyResponse>> SendSpaceWriterRequest(
        SpaceAtUri space,
        Did repo,
        string endpoint,
        Uri service,
        AccessCredentials accessCredentials,
        HttpClient httpClient,
        string? serviceProxy,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated,
        ILoggerFactory? loggerFactory,
        int maximumResponseSize,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(accessCredentials);
        ArgumentNullException.ThrowIfNull(httpClient);
        ValidateSpaceReference(space);
        EnsureCredentialsMatchService(service, accessCredentials);
        AtProtoHttpClient<EmptyResponse> client = CreateClient<EmptyResponse>(serviceProxy, loggerFactory, maximumResponseSize);
        return await client.Post(
            service: service,
            endpoint: endpoint,
            record: new SpaceWriterRequest(space, repo),
            credentials: accessCredentials,
            httpClient: httpClient,
            onCredentialsUpdated: onCredentialsUpdated,
            jsonSerializerOptions: AtProtoJsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
