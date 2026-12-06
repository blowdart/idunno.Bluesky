// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

using idunno.AtProto.Authentication;

namespace idunno.AtProto;

public partial class AtProtoAgent
{
    /// <summary>
    /// Submits a signed PLC operation through the authenticated account's personal data server.
    /// </summary>
    /// <param name="signedOperation">The complete signed PLC operation, including its signature.</param>
    /// <param name="cancellationToken">A cancellation token for the request.</param>
    /// <returns>The result of submitting the signed operation.</returns>
    /// <exception cref="ArgumentException"><paramref name="signedOperation"/> is not a JSON object.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent is not authenticated.</exception>
    /// <remarks>
    /// <para>This publishes an identity change. The operation must remain unchanged after signing. The PDS and PLC directory validate its contents and signature.</para>
    /// <para>Resolve the current identity before retrying an ambiguous submission failure; the operation may already have been published.</para>
    /// </remarks>
    public Task<AtProtoHttpResult<EmptyResponse>> SubmitPlcOperation(
        JsonElement signedOperation,
        CancellationToken cancellationToken = default)
    {
        AccessCredentials credentials = Credentials ?? throw new AuthenticationRequiredException();

        return AtProtoServer.SubmitPlcOperation(
            signedOperation: signedOperation,
            service: Service,
            accessCredentials: credentials,
            httpClient: HttpClient,
            onCredentialsUpdated: InternalOnCredentialsUpdatedCallBack,
            loggerFactory: LoggerFactory,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken);
    }
}
