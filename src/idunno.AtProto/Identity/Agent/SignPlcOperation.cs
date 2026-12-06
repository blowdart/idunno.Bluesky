// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Nodes;

using idunno.AtProto.Authentication;

namespace idunno.AtProto;

public partial class AtProtoAgent
{
    /// <summary>
    /// Requests a signed PLC operation from the authenticated account's personal data server.
    /// </summary>
    /// <param name="token">An optional authorization code obtained through <see cref="RequestPlcOperationSignature"/>.</param>
    /// <param name="rotationKeys">An optional replacement collection of rotation keys.</param>
    /// <param name="alsoKnownAs">An optional replacement collection of account aliases.</param>
    /// <param name="verificationMethods">An optional replacement verification-method map.</param>
    /// <param name="services">An optional replacement service map.</param>
    /// <param name="cancellationToken">A cancellation token for the request.</param>
    /// <returns>The result containing the complete signed operation.</returns>
    /// <exception cref="AuthenticationRequiredException">The agent is not authenticated.</exception>
    /// <remarks>
    /// <para>Omitted values use the PDS defaults; supplied empty collections and maps are sent unchanged. Replacements can remove identity keys or services, so preserve existing entries when appropriate.</para>
    /// <para>This signs but does not publish an operation. Retain the returned operation unchanged for <see cref="SubmitPlcOperation"/>.</para>
    /// </remarks>
    public Task<AtProtoHttpResult<JsonElement?>> SignPlcOperation(
        string? token = null,
        IReadOnlyCollection<string>? rotationKeys = null,
        IReadOnlyCollection<string>? alsoKnownAs = null,
        JsonObject? verificationMethods = null,
        JsonObject? services = null,
        CancellationToken cancellationToken = default)
    {
        AccessCredentials credentials = Credentials ?? throw new AuthenticationRequiredException();

        return AtProtoServer.SignPlcOperation(
            service: Service,
            accessCredentials: credentials,
            httpClient: HttpClient,
            token: token,
            rotationKeys: rotationKeys,
            alsoKnownAs: alsoKnownAs,
            verificationMethods: verificationMethods,
            services: services,
            onCredentialsUpdated: InternalOnCredentialsUpdatedCallBack,
            loggerFactory: LoggerFactory,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken);
    }
}
