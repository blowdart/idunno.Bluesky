// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;

using idunno.AtProto.Authentication;
using idunno.AtProto.Identity.Model;

using Microsoft.Extensions.Logging;

namespace idunno.AtProto;

public static partial class AtProtoServer
{
    /// <summary>
    /// Requests a signed PLC operation from the account's personal data server without publishing it.
    /// </summary>
    /// <param name="service">The account's personal data server.</param>
    /// <param name="accessCredentials">The account's access credentials for <paramref name="service"/>.</param>
    /// <param name="httpClient">An HTTP client for the request.</param>
    /// <param name="token">An optional authorization code obtained through <see cref="RequestPlcOperationSignature"/>.</param>
    /// <param name="rotationKeys">An optional replacement collection of rotation keys.</param>
    /// <param name="alsoKnownAs">An optional replacement collection of account aliases.</param>
    /// <param name="verificationMethods">An optional replacement verification-method map.</param>
    /// <param name="services">An optional replacement service map.</param>
    /// <param name="onCredentialsUpdated">An optional callback for updated credentials.</param>
    /// <param name="loggerFactory">An optional logger factory.</param>
    /// <param name="maximumResponseSize">The maximum number of response bytes to buffer.</param>
    /// <param name="cancellationToken">A cancellation token for the request.</param>
    /// <returns>The result containing the complete signed operation, including fields unknown to the SDK.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="AccessTokenException">The credentials are not valid for <paramref name="service"/>.</exception>
    /// <remarks>
    /// <para>Omitted values use the PDS defaults. Supplied empty collections or maps are sent unchanged and can remove keys, aliases or services. Preserve existing identity entries when appropriate.</para>
    /// </remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "PLC request and response metadata is provided by the AT Protocol source-generation context.")]
    [UnconditionalSuppressMessage("AOT", "IL3050",
        Justification = "PLC request and response metadata is provided by the AT Protocol source-generation context.")]
    public static async Task<AtProtoHttpResult<JsonElement?>> SignPlcOperation(
        Uri service,
        AccessCredentials accessCredentials,
        HttpClient httpClient,
        string? token = null,
        IReadOnlyCollection<string>? rotationKeys = null,
        IReadOnlyCollection<string>? alsoKnownAs = null,
        JsonObject? verificationMethods = null,
        JsonObject? services = null,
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

        AtProtoHttpClient<SignPlcOperationResponse> client = new(loggerFactory) { MaximumResponseSize = maximumResponseSize };

        AtProtoHttpResult<SignPlcOperationResponse> response = await client.Post(
            service: service,
            endpoint: "/xrpc/com.atproto.identity.signPlcOperation",
            record: new SignPlcOperationRequest(
                Token: token,
                RotationKeys: rotationKeys,
                AlsoKnownAs: alsoKnownAs,
                VerificationMethods: verificationMethods,
                Services: services),
            credentials: accessCredentials,
            httpClient: httpClient,
            jsonSerializerOptions: AtProtoJsonSerializerOptions,
            onCredentialsUpdated: onCredentialsUpdated,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        JsonElement? operation = null;
        AtErrorDetail? error = response.AtErrorDetail;
        if (response.Succeeded)
        {
            if (response.Result.Operation.ValueKind == JsonValueKind.Object)
            {
                operation = response.Result.Operation;
            }
            else
            {
                error = new InvalidPlcOperationResponseError(response.Result.Operation.ValueKind)
                {
                    Instance = new Uri(service, "/xrpc/com.atproto.identity.signPlcOperation"),
                    HttpMethod = HttpMethod.Post
                };
            }
        }
        else if (error is null && (int)response.StatusCode is >= 200 and < 300)
        {
            error = new AtErrorDetail("InvalidResponse", "The PDS returned an unexpected status or no signed PLC operation.")
            {
                Instance = new Uri(service, "/xrpc/com.atproto.identity.signPlcOperation"),
                HttpMethod = HttpMethod.Post
            };
        }

        return new AtProtoHttpResult<JsonElement?>(
            result: operation,
            statusCode: response.StatusCode,
            httpResponseHeaders: response.HttpResponseHeaders,
            atErrorDetail: error,
            rateLimit: response.RateLimit);
    }
}
