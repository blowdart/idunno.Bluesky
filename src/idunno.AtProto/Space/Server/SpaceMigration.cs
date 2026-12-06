// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;

using idunno.AtProto.Authentication;

using Microsoft.Extensions.Logging;

namespace idunno.AtProto;

public static partial class AtProtoServer
{
    /// <summary>
    /// The media type of the STAR archives exchanged by space migration endpoints.
    /// </summary>
    private const string StarMediaType = "application/vnd.dasl.star";

    /// <summary>
    /// Exports a space's state, such as its policy and member list, as a STAR archive for account migration.
    /// </summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="service">The personal data server of the space authority.</param>
    /// <param name="accessCredentials">The space authority's credentials for <paramref name="service"/>.</param>
    /// <param name="httpClient">The HTTP client used to make the request.</param>
    /// <param name="serviceProxy">The service proxy, if any.</param>
    /// <param name="onCredentialsUpdated">The callback for updated credentials.</param>
    /// <param name="loggerFactory">The logger factory used to create a logger.</param>
    /// <param name="maximumResponseSize">The maximum buffered error response size.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>A stream over the STAR archive and HTTP response metadata.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="space"/> addresses a record rather than a space.</exception>
    /// <exception cref="AccessTokenException">The credentials are not valid for <paramref name="service"/>.</exception>
    /// <remarks>
    /// <para>The caller must be the space authority. The returned stream owns the HTTP response and must be disposed.
    /// The archive is returned as received and is not verified; pass it unchanged to
    /// <see cref="ImportSpaceMeta(ReadOnlyMemory{byte}, Uri, AccessCredentials, HttpClient, string?, Func{AtProtoCredential, CancellationToken, Task}?, ILoggerFactory?, int, CancellationToken)"/>
    /// on the destination server.</para>
    /// <para>The endpoint may return <c>SpaceNotFound</c> or <c>NotAuthorized</c>.</para>
    /// </remarks>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "The response is a stream and error responses are registered in SourceGenerationContext.")]
    [UnconditionalSuppressMessage(
        "AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "The response is a stream and error responses are registered in SourceGenerationContext.")]
    public static async Task<AtProtoHttpResult<Stream>> ExportSpaceMeta(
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
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(accessCredentials);
        ArgumentNullException.ThrowIfNull(httpClient);

        ValidateSpaceReference(space);
        EnsureCredentialsMatchService(service, accessCredentials);

        AtProtoHttpClient<Stream> client = CreateClient<Stream>(serviceProxy, loggerFactory, maximumResponseSize);

        return await client.Get(
            service: service,
            endpoint: $"/xrpc/com.atproto.space.exportSpaceMeta?space={Uri.EscapeDataString(space.ToString())}",
            credentials: accessCredentials,
            httpClient: httpClient,
            jsonSerializerOptions: AtProtoJsonSerializerOptions,
            onCredentialsUpdated: onCredentialsUpdated,
            requestHeaders: [new NameValueHeaderValue("Accept", StarMediaType)],
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Imports a space's state from a STAR archive produced by
    /// <see cref="ExportSpaceMeta(SpaceAtUri, Uri, AccessCredentials, HttpClient, string?, Func{AtProtoCredential, CancellationToken, Task}?, ILoggerFactory?, int, CancellationToken)"/>,
    /// for account migration.
    /// </summary>
    /// <param name="archive">The STAR archive contents.</param>
    /// <param name="service">The destination personal data server of the space authority.</param>
    /// <param name="accessCredentials">The space authority's credentials for <paramref name="service"/>.</param>
    /// <param name="httpClient">The HTTP client used to make the request.</param>
    /// <param name="serviceProxy">The service proxy, if any.</param>
    /// <param name="onCredentialsUpdated">The callback for updated credentials.</param>
    /// <param name="loggerFactory">The logger factory used to create a logger.</param>
    /// <param name="maximumResponseSize">The maximum response body size.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The HTTP response metadata.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="archive"/> is empty.</exception>
    /// <exception cref="AccessTokenException">The credentials are not valid for <paramref name="service"/>.</exception>
    /// <remarks>
    /// <para>The caller must be the space authority. Import the space's state before importing the authority's space repository with
    /// <see cref="ImportSpaceRepo(ReadOnlyMemory{byte}, Uri, AccessCredentials, HttpClient, string?, Func{AtProtoCredential, CancellationToken, Task}?, ILoggerFactory?, int, CancellationToken)"/>.</para>
    /// <para>The endpoint may return <c>NotAuthorized</c>, <c>UnsupportedPolicy</c> or <c>InvalidSpaceMeta</c>.</para>
    /// </remarks>
    public static Task<AtProtoHttpResult<EmptyResponse>> ImportSpaceMeta(
        ReadOnlyMemory<byte> archive,
        Uri service,
        AccessCredentials accessCredentials,
        HttpClient httpClient,
        string? serviceProxy = null,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ILoggerFactory? loggerFactory = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(accessCredentials);
        ArgumentNullException.ThrowIfNull(httpClient);

        if (archive.IsEmpty)
        {
            throw new ArgumentException("The archive cannot be empty.", nameof(archive));
        }

        EnsureCredentialsMatchService(service, accessCredentials);

        return PostStarArchive(
            endpoint: "/xrpc/com.atproto.space.importSpaceMeta",
            archive: archive,
            service: service,
            accessCredentials: accessCredentials,
            httpClient: httpClient,
            serviceProxy: serviceProxy,
            onCredentialsUpdated: onCredentialsUpdated,
            loggerFactory: loggerFactory,
            maximumResponseSize: maximumResponseSize,
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Imports the authenticated account's space repository from a STAR archive, for account migration.
    /// </summary>
    /// <param name="archive">The STAR archive contents.</param>
    /// <param name="service">The destination personal data server.</param>
    /// <param name="accessCredentials">The credentials for <paramref name="service"/>.</param>
    /// <param name="httpClient">The HTTP client used to make the request.</param>
    /// <param name="serviceProxy">The service proxy, if any.</param>
    /// <param name="onCredentialsUpdated">The callback for updated credentials.</param>
    /// <param name="loggerFactory">The logger factory used to create a logger.</param>
    /// <param name="maximumResponseSize">The maximum response body size.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The HTTP response metadata.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="archive"/> is empty.</exception>
    /// <exception cref="AccessTokenException">The credentials are not valid for <paramref name="service"/>.</exception>
    /// <remarks>
    /// <para>The archive identifies the space and must contain the authenticated account's repository. If the account is the space
    /// authority, first import the space's state with
    /// <see cref="ImportSpaceMeta(ReadOnlyMemory{byte}, Uri, AccessCredentials, HttpClient, string?, Func{AtProtoCredential, CancellationToken, Task}?, ILoggerFactory?, int, CancellationToken)"/>.</para>
    /// <para>Importing replaces the account's existing repository in that space, including records absent from the archive.</para>
    /// <para>The endpoint may return <c>SpaceNotFound</c>, <c>InvalidRepoFile</c> or <c>RepoMismatch</c>.</para>
    /// </remarks>
    public static Task<AtProtoHttpResult<EmptyResponse>> ImportSpaceRepo(
        ReadOnlyMemory<byte> archive,
        Uri service,
        AccessCredentials accessCredentials,
        HttpClient httpClient,
        string? serviceProxy = null,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ILoggerFactory? loggerFactory = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(accessCredentials);
        ArgumentNullException.ThrowIfNull(httpClient);

        if (archive.IsEmpty)
        {
            throw new ArgumentException("The archive cannot be empty.", nameof(archive));
        }

        EnsureCredentialsMatchService(service, accessCredentials);

        return PostStarArchive(
            endpoint: "/xrpc/com.atproto.space.importRepo",
            archive: archive,
            service: service,
            accessCredentials: accessCredentials,
            httpClient: httpClient,
            serviceProxy: serviceProxy,
            onCredentialsUpdated: onCredentialsUpdated,
            loggerFactory: loggerFactory,
            maximumResponseSize: maximumResponseSize,
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Posts a validated, non-empty STAR archive as the raw request body of a space migration procedure.
    /// </summary>
    /// <param name="endpoint">The XRPC endpoint path.</param>
    /// <param name="archive">The non-empty archive contents.</param>
    /// <param name="service">The service, already checked against <paramref name="accessCredentials"/>.</param>
    /// <param name="accessCredentials">The credentials for <paramref name="service"/>.</param>
    /// <param name="httpClient">The HTTP client used to make the request.</param>
    /// <param name="serviceProxy">The service proxy, if any.</param>
    /// <param name="onCredentialsUpdated">The callback for updated credentials.</param>
    /// <param name="loggerFactory">The logger factory used to create a logger.</param>
    /// <param name="maximumResponseSize">The maximum response body size.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The HTTP response metadata.</returns>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "The request is raw bytes and error responses are registered in SourceGenerationContext.")]
    [UnconditionalSuppressMessage(
        "AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "The request is raw bytes and error responses are registered in SourceGenerationContext.")]
    private static async Task<AtProtoHttpResult<EmptyResponse>> PostStarArchive(
        string endpoint,
        ReadOnlyMemory<byte> archive,
        Uri service,
        AccessCredentials accessCredentials,
        HttpClient httpClient,
        string? serviceProxy,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated,
        ILoggerFactory? loggerFactory,
        int maximumResponseSize,
        CancellationToken cancellationToken)
    {
        AtProtoHttpClient<EmptyResponse> client = CreateClient<EmptyResponse>(serviceProxy, loggerFactory, maximumResponseSize);

        return await client.PostBlob(
            service: service,
            endpoint: endpoint,
            blob: archive,
            requestHeaders: null,
            contentHeaders: [new NameValueHeaderValue("Content-Type", StarMediaType)],
            credentials: accessCredentials,
            httpClient: httpClient,
            jsonSerializerOptions: AtProtoJsonSerializerOptions,
            onCredentialsUpdated: onCredentialsUpdated,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
