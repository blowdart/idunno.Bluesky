// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

using idunno.AtProto.Authentication;
using idunno.AtProto.Identity.Model;

using Microsoft.Extensions.Logging;

namespace idunno.AtProto;

public static partial class AtProtoServer
{
    /// <summary>
    /// Submits a signed PLC operation through the account's personal data server.
    /// </summary>
    /// <param name="signedOperation">The complete signed PLC operation, including its signature.</param>
    /// <param name="service">The account's personal data server.</param>
    /// <param name="accessCredentials">The account's access credentials for <paramref name="service"/>.</param>
    /// <param name="httpClient">An HTTP client for the request.</param>
    /// <param name="onCredentialsUpdated">An optional callback for updated credentials.</param>
    /// <param name="loggerFactory">An optional logger factory.</param>
    /// <param name="maximumResponseSize">The maximum number of response bytes to buffer.</param>
    /// <param name="cancellationToken">A cancellation token for the request.</param>
    /// <returns>The result of submitting the signed operation.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="signedOperation"/> is not a JSON object.</exception>
    /// <exception cref="AccessTokenException">The credentials are not valid for <paramref name="service"/>.</exception>
    /// <remarks>
    /// <para>This publishes an identity change. Forward the complete operation without modifying signed fields. The PDS and PLC directory validate its contents and signature.</para>
    /// <para>Resolve the current identity before retrying an ambiguous failure; publication may already have succeeded.</para>
    /// </remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "PLC request and EmptyResponse metadata is provided by the AT Protocol source-generation context.")]
    [UnconditionalSuppressMessage("AOT", "IL3050",
        Justification = "PLC request and EmptyResponse metadata is provided by the AT Protocol source-generation context.")]
    public static async Task<AtProtoHttpResult<EmptyResponse>> SubmitPlcOperation(
        JsonElement signedOperation,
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
        if (signedOperation.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("A signed PLC operation object is required.", nameof(signedOperation));
        }

        if (service != accessCredentials.Service)
        {
            throw new AccessTokenException("Credentials not valid for the specified service.");
        }

        AtProtoHttpClient<EmptyResponse> client = new(loggerFactory) { MaximumResponseSize = maximumResponseSize };

        return await client.Post(
            service: service,
            endpoint: "/xrpc/com.atproto.identity.submitPlcOperation",
            record: new SubmitPlcOperationRequest(signedOperation),
            credentials: accessCredentials,
            httpClient: httpClient,
            jsonSerializerOptions: AtProtoJsonSerializerOptions,
            onCredentialsUpdated: onCredentialsUpdated,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
