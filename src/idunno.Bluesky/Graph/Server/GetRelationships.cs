// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.Graph;

using Microsoft.Extensions.Logging;

namespace idunno.Bluesky;

public static partial class BlueskyServer
{
    /// <summary>
    /// Enumerates public relationships between one account, and a list of other accounts.
    /// </summary>
    /// <param name="actor">Primary account requesting relationships for.</param>
    /// <param name="others">List of 'other' accounts to be related back to the primary.</param>
    /// <param name="service">The <see cref="Uri"/> of the service to get relationships from.</param>
    /// <param name="accessCredentials">The <see cref="AccessCredentials"/> used to authenticate to <paramref name="service"/>.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials in the request need updating.</param>
    /// <param name="loggerFactory">An instance of <see cref="ILoggerFactory"/> to use to create a logger.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the response body.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="actor"/>, <paramref name="others"/>, <paramref name="service"/> or <paramref name="httpClient"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="others"/> contains more than 30 identifiers, contains a <see langword="null"/> entry,
    /// or contains an identifier that is neither a <see cref="Handle"/> nor a <see cref="Did"/>.
    /// </exception>
    /// <remarks>
    /// <para>An empty <paramref name="others"/> collection is permitted and sends no <paramref name="others"/> query parameter, which is equivalent to calling
    /// the overload that omits <paramref name="others"/>.</para>
    /// </remarks>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    public static async Task<AtProtoHttpResult<RelationshipMap>> GetRelationships(
        AtIdentifier actor,
        ICollection<AtIdentifier> others,
        Uri service,
        AccessCredentials? accessCredentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ILoggerFactory? loggerFactory = default,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(others);

        return await GetRelationshipsCore(
            actor: actor,
            others: others,
            service: service,
            accessCredentials: accessCredentials,
            httpClient: httpClient,
            onCredentialsUpdated: onCredentialsUpdated,
            loggerFactory: loggerFactory,
            maximumResponseSize: maximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Calls app.bsky.graph.getRelationships for one account without specifying any other accounts to relate it to.
    /// </summary>
    /// <param name="actor">Primary account requesting relationships for.</param>
    /// <param name="service">The <see cref="Uri"/> of the service to get relationships from.</param>
    /// <param name="accessCredentials">The <see cref="AccessCredentials"/> used to authenticate to <paramref name="service"/>.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials in the request need updating.</param>
    /// <param name="loggerFactory">An instance of <see cref="ILoggerFactory"/> to use to create a logger.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the response body.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="actor"/>, <paramref name="service"/> or <paramref name="httpClient"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>The lexicon makes <c>others</c> optional. This overload omits the <c>others</c> query parameter entirely, so the returned
    /// <see cref="RelationshipMap"/> identifies <paramref name="actor"/> and contains no relationships.</para>
    /// </remarks>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    [SuppressMessage(
        "ApiDesign",
        "RS0026:Do not add multiple public overloads with optional parameters",
        Justification = "The shipped overload requires others; this overload exists because the lexicon makes others optional, and the required actor and service parameters keep the overloads unambiguous.")]
    public static async Task<AtProtoHttpResult<RelationshipMap>> GetRelationships(
        AtIdentifier actor,
        Uri service,
        AccessCredentials? accessCredentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ILoggerFactory? loggerFactory = default,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        return await GetRelationshipsCore(
            actor: actor,
            others: null,
            service: service,
            accessCredentials: accessCredentials,
            httpClient: httpClient,
            onCredentialsUpdated: onCredentialsUpdated,
            loggerFactory: loggerFactory,
            maximumResponseSize: maximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Shared implementation of app.bsky.graph.getRelationships for the overloads with and without <paramref name="others"/>.
    /// </summary>
    /// <param name="actor">Primary account requesting relationships for.</param>
    /// <param name="others">
    /// An optional list of accounts to be related back to the primary. When <see langword="null"/> or empty no <paramref name="others"/>
    /// query parameter is sent. Handles are resolved to DIDs before sending, because the server only accepts DIDs.
    /// </param>
    /// <param name="service">The <see cref="Uri"/> of the service to get relationships from.</param>
    /// <param name="accessCredentials">The <see cref="AccessCredentials"/> used to authenticate to <paramref name="service"/>.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials in the request need updating.</param>
    /// <param name="loggerFactory">An instance of <see cref="ILoggerFactory"/> to use to create a logger.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the response body.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <param name="resolveHandle">
    /// Resolves each handle in <paramref name="others"/>. When <see langword="null"/>, handles are resolved through
    /// <paramref name="httpClient"/> with the default redirect policy; agents supply their own resolver so their configured policy applies.
    /// </param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="actor"/>, <paramref name="service"/> or <paramref name="httpClient"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="others"/> contains more than 30 identifiers, contains a <see langword="null"/> entry,
    /// or contains an identifier that is neither a <see cref="Handle"/> nor a <see cref="Did"/>.
    /// </exception>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    internal static async Task<AtProtoHttpResult<RelationshipMap>> GetRelationshipsCore(
        AtIdentifier actor,
        ICollection<AtIdentifier>? others,
        Uri service,
        AccessCredentials? accessCredentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated,
        ILoggerFactory? loggerFactory,
        int maximumResponseSize,
        CancellationToken cancellationToken,
        Func<Handle, CancellationToken, Task<Did?>>? resolveHandle = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (others is not null && others.Count > 30)
        {
            throw new ArgumentException("The collection of others must not contain more than 30 AtIdentifiers.", nameof(others));
        }
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(httpClient);

        others ??= [];
        resolveHandle ??= (handle, token) => AtProtoServer.ResolveHandle(handle, httpClient, loggerFactory, cancellationToken: token);

        StringBuilder queryStringBuilder = new();
        queryStringBuilder.Append(CultureInfo.InvariantCulture, $"actor={Uri.EscapeDataString(actor.ToString())}");

        // The GetRelationships documentation is wrong, and states that others can be an AtIdentifier. However in reality they must be DIDs, so, if needed convert to DIDs.
        // See https://github.com/bluesky-social/atproto/issues/2919
        foreach (AtIdentifier other in others)
        {
            if (other is null)
            {
                throw new ArgumentException("The collection of others must not contain null entries.", nameof(others));
            }
            else if (other is Handle handle)
            {
                Did? did = await resolveHandle(handle, cancellationToken).ConfigureAwait(false);
                if (did is not null)
                {
                    queryStringBuilder.Append(CultureInfo.InvariantCulture, $"&others={Uri.EscapeDataString(did.ToString())}");
                }
                else
                {
                    // We keep an unmappable handle in the list, as the API will return a relationship for it, but it will be <see cref="ActorNotFound"/>.
                    queryStringBuilder.Append(CultureInfo.InvariantCulture, $"&others={Uri.EscapeDataString(handle.ToString())}");
                }
            }
            else if (other is Did did)
            {
                queryStringBuilder.Append(CultureInfo.InvariantCulture, $"&others={Uri.EscapeDataString(did.ToString())}");
            }
            else
            {
                throw new ArgumentException($"The collection of others must only contain Handles or DIDs. Found: {other.GetType().Name}", nameof(others));
            }
        }

        string queryString = queryStringBuilder.ToString();

        BlueskyHttpClient<RelationshipMap> client = new(AppViewProxy, loggerFactory) { MaximumResponseSize = maximumResponseSize };

        AtProtoHttpResult<RelationshipMap> response = await client.Get(
            service: service,
            endpoint: $"/xrpc/app.bsky.graph.getRelationships?{queryString}",
            requestHeaders: null,
            credentials: accessCredentials,
            httpClient: httpClient,
            jsonSerializerOptions: BlueskyJsonSerializerOptions,
            onCredentialsUpdated: onCredentialsUpdated,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (response.Succeeded)
        {
            return new AtProtoHttpResult<RelationshipMap>(
                response.Result with
                {
                    Relationships = WithoutNullEntries(response.Result.Relationships, service, nameof(RelationshipMap.Relationships), loggerFactory)
                },
                response.StatusCode,
                response.HttpResponseHeaders,
                response.AtErrorDetail,
                response.RateLimit);
        }

        return response;
    }
}