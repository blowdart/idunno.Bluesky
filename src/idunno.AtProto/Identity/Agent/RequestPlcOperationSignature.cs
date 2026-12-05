// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto.Authentication;

namespace idunno.AtProto;

public partial class AtProtoAgent
{
    /// <summary>
    /// Requests an email code authorizing a PLC operation signed by the account's personal data server.
    /// </summary>
    /// <param name="cancellationToken">A cancellation token for the request.</param>
    /// <returns>The result of requesting the authorization code.</returns>
    /// <exception cref="AuthenticationRequiredException">The agent is not authenticated.</exception>
    public async Task<AtProtoHttpResult<EmptyResponse>> RequestPlcOperationSignature(
        CancellationToken cancellationToken = default)
    {
        AccessCredentials credentials = Credentials ?? throw new AuthenticationRequiredException();

        return await AtProtoServer.RequestPlcOperationSignature(
            service: Service,
            accessCredentials: credentials,
            httpClient: HttpClient,
            onCredentialsUpdated: InternalOnCredentialsUpdatedCallBack,
            loggerFactory: LoggerFactory,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
