// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

using idunno.AtProto.Authentication;

using Microsoft.Extensions.Logging;

namespace idunno.AtProto;

public static partial class AtProtoServer
{
    /// <summary>
    /// Requests an email code authorizing a PLC operation signed by the account's personal data server.
    /// </summary>
    /// <param name="service">The account's personal data server.</param>
    /// <param name="accessCredentials">The account's access credentials for <paramref name="service"/>.</param>
    /// <param name="httpClient">An HTTP client for the request.</param>
    /// <param name="onCredentialsUpdated">An optional callback for updated credentials.</param>
    /// <param name="loggerFactory">An optional logger factory.</param>
    /// <param name="maximumResponseSize">The maximum number of response bytes to buffer.</param>
    /// <param name="cancellationToken">A cancellation token for the request.</param>
    /// <returns>The result of requesting the authorization code.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="AccessTokenException">The credentials are not valid for <paramref name="service"/>.</exception>
    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "EmptyResponse metadata is provided by the AT Protocol source-generation context.")]
    [UnconditionalSuppressMessage("AOT", "IL3050",
        Justification = "EmptyResponse metadata is provided by the AT Protocol source-generation context.")]
    public static async Task<AtProtoHttpResult<EmptyResponse>> RequestPlcOperationSignature(
        Uri service,
        AccessCredentials accessCredentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ILoggerFactory? loggerFactory = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(accessCredentials);
        ArgumentNullException.ThrowIfNull(httpClient);
        if (service != accessCredentials.Service)
        {
            throw new AccessTokenException("Credentials not valid for the specified service.");
        }

        AtProtoHttpClient<EmptyResponse> client = new(loggerFactory) { MaximumResponseSize = maximumResponseSize };

        return await client.Post(
            service: service,
            endpoint: "/xrpc/com.atproto.identity.requestPlcOperationSignature",
            credentials: accessCredentials,
            httpClient: httpClient,
            jsonSerializerOptions: AtProtoJsonSerializerOptions,
            onCredentialsUpdated: onCredentialsUpdated,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
