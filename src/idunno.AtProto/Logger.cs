// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;

using idunno.AtProto.Repo;

using Microsoft.Extensions.Logging;

namespace idunno.AtProto;

internal static partial class Logger
{
    // Create session logging
    [LoggerMessage(1, LogLevel.Debug, "CreateSession called for {identifier} on {service}")]
    internal static partial void CreateSessionCalled(ILogger logger, string identifier, Uri service);

    [LoggerMessage(2, LogLevel.Debug, "CreateSession API returned {statusCode}")]
    internal static partial void CreateSessionReturned(ILogger logger, HttpStatusCode statusCode);

    [LoggerMessage(3, LogLevel.Error, "CreateSession JWT validation failed")]
    internal static partial void CreateSessionJwtValidationFailed(ILogger logger);

    [LoggerMessage(4, LogLevel.Error, "CreateSession failed {statusCode}")]
    internal static partial void CreateSessionFailed(ILogger logger, HttpStatusCode statusCode);

    [LoggerMessage(5, LogLevel.Debug, "CreateSession for {loginIdentifier} created session #{sessionIdentifier} on {service}")]
    internal static partial void SessionCreated(ILogger logger, string loginIdentifier, Guid sessionIdentifier, Uri service);

    [LoggerMessage(6, LogLevel.Debug, "CreateSession with GetSession succeeded with access token for {did} on {service}")]
    internal static partial void SessionCreatedFromOAuthLogin(ILogger logger, string did, Uri service);

    [LoggerMessage(7, LogLevel.Error, "CreateSession with GetSession failed with access token for {did} on {service}, {statusCode} {error} {message}")]
    internal static partial void SessionCreatedFromOAuthLoginFailed(ILogger logger, string did, Uri service, HttpStatusCode statusCode, string? error, string? message);

    [LoggerMessage(8, LogLevel.Debug, "Login() called with OAuthCredentials for {did} on {service}.")]
    internal static partial void AgentAuthenticatedWithOAuthCredentials(ILogger logger, string did, Uri service);

    [LoggerMessage(9, LogLevel.Debug, "Login() called with DPoP bound OAuthCredentials for {did} on {service}.")]
    internal static partial void AgentAuthenticatedWithDPoPOAuthCredentials(ILogger logger, string did, Uri service);

    // Delete session logging
    [LoggerMessage(10, LogLevel.Debug, "Logout called for {did} on {service}")]
    internal static partial void LogoutCalled(ILogger logger, Did? did, Uri service);

    [LoggerMessage(11, LogLevel.Debug, "Logout API returned {statusCode} for {did} on {service}")]
    internal static partial void LogoutFailed(ILogger logger, Did? did, Uri service, HttpStatusCode statusCode);

    [LoggerMessage(12, LogLevel.Debug, "OAuth revoke returned {statusCode} for {tokenType} belonging to {did} on {service}")]
    internal static partial void RevokeFailed(ILogger logger, Did? did, Uri service, HttpStatusCode statusCode, string tokenType);

    // Token refresh logging
    [LoggerMessage(20, LogLevel.Debug, "Token refresh timer started, will raise refresh event in {interval} milliseconds")]
    internal static partial void TokenRefreshTimerStarted(ILogger logger, double interval);

    [LoggerMessage(21, LogLevel.Debug, "Token refresh timer stopped")]
    internal static partial void TokenRefreshTimerStopped(ILogger logger);

    [LoggerMessage(22, LogLevel.Information, "Background token refresh fired")]
    internal static partial void BackgroundTokenRefreshFired(ILogger logger);

    [LoggerMessage(23, LogLevel.Error, "StartTokenRefreshTimer() called but token refresh is disabled")]
    internal static partial void TokenRefreshTimerStartCalledButRefreshDisabled(ILogger logger);

    [LoggerMessage(24, LogLevel.Error, "RefreshToken API call threw")]
    internal static partial void TokenRefreshApiThrew(ILogger logger, Exception e);

    [LoggerMessage(25, LogLevel.Information, "StartTokenRefreshTimer called. AccessToken expires in {expiresIn}")]
    internal static partial void RefreshTimerStartedAccessTokenExpiresIn(ILogger logger, TimeSpan expiresIn);

    [LoggerMessage(26, LogLevel.Warning, "StartTokenRefreshTimer is immediately refreshing the token")]
    internal static partial void RefreshTimerCallingRefreshSession(ILogger logger);

    // Restore Session logging
    [LoggerMessage(30, LogLevel.Debug, "RestoreSession called for {did} on {service}")]
    internal static partial void RestoreSessionCalled(ILogger logger, Did did, Uri service);

    [LoggerMessage(31, LogLevel.Error, "RestoreSession failed DID validation, expected {expected}, found {actual}")]
    internal static partial void RestoreSessionDidValidationFailed(ILogger logger, Did expected, Did actual);

    [LoggerMessage(32, LogLevel.Debug, "RestoreSession succeeded for {did} on {service}")]
    internal static partial void RestoreSessionSucceeded(ILogger logger, Did did, Uri service);

    // Refresh Session logging
    [LoggerMessage(40, LogLevel.Debug, "RefreshSessionIssuedCredentials called on {service} with token #{tokenHash}")]
    internal static partial void RefreshSessionIssuedCredentialsCalled(ILogger logger, Uri service, string tokenHash);

    [LoggerMessage(41, LogLevel.Error, "RefreshCredentials called without an authenticated session")]
    internal static partial void RefreshCredentialsFailedNoSession(ILogger logger);

    [LoggerMessage(42, LogLevel.Error, "RefreshSession API failed for #{tokenHash} on {service} with {statusCode}")]
    internal static partial void RefreshSessionApiCallFailed(ILogger logger, Uri service, string tokenHash, HttpStatusCode statusCode);

    [LoggerMessage(43, LogLevel.Error, "RefreshSessionIssuedCredentials token validation failed for {did} on {service}")]
    internal static partial void RefreshSessionIssuedCredentialsTokenValidationFailed(ILogger logger, Did did, Uri service);

    [LoggerMessage(44, LogLevel.Debug, "RefreshSessionIssuedCredentials succeeded for {did} on {service}")]
    internal static partial void RefreshSessionIssuedCredentialsSucceeded(ILogger logger, Did did, Uri service);

    // Refresh OAuth Issued Token logging

    [LoggerMessage(45, LogLevel.Debug, "RefreshOAuthIssuedCredentials called on {service} with token #{tokenHash}")]
    internal static partial void RefreshOAuthIssuedCredentialsCalled(ILogger logger, Uri service, string tokenHash);

    [LoggerMessage(46, LogLevel.Error, "RefreshSessionIssuedCredentials token validation failed for {did} on {service}")]
    internal static partial void RefreshOAuthIssuedCredentialsTokenValidationFailed(ILogger logger, Did did, Uri service);

    [LoggerMessage(47, LogLevel.Debug, "RefreshSessionIssuedCredentials succeeded for {did} on {service}")]
    internal static partial void RefreshOAuthIssuedCredentialsSucceeded(ILogger logger, Did did, Uri service);

    [LoggerMessage(1121, LogLevel.Error, "RefreshOAuthIssuedCredentials was refreshing {expectedDid} on {service} but the authorization server issued a token for {issuedDid}")]
    internal static partial void RefreshOAuthIssuedCredentialsReturnedUnexpectedDid(ILogger logger, Did expectedDid, Did issuedDid, Uri service);

    [LoggerMessage(1125, LogLevel.Error, "RefreshSessionIssuedCredentials was refreshing {expectedDid} on {service} but the server issued a session for {issuedDid}")]
    internal static partial void RefreshSessionIssuedCredentialsReturnedUnexpectedDid(ILogger logger, Did expectedDid, Did issuedDid, Uri service);

    [LoggerMessage(48, LogLevel.Debug, "Refresh token #{tokenHash} has already been exchanged by another caller, skipping refresh")]
    internal static partial void RefreshTokenAlreadyExchanged(ILogger logger, string tokenHash);

    [LoggerMessage(62, LogLevel.Error, "Refresh token #{tokenHash} was exchanged but the agent credentials did not change, so the exchange did not complete")]
    internal static partial void RefreshTokenExchangedButCredentialsUnchanged(ILogger logger, string tokenHash);

    [LoggerMessage(1122, LogLevel.Warning, "Credentials refreshed for {did} on {service} were discarded because the agent credentials were replaced whilst the refresh was in flight")]
    internal static partial void RefreshedCredentialsDiscardedAsAgentCredentialsChanged(ILogger logger, Did did, Uri service);

    [LoggerMessage(1124, LogLevel.Warning, "Credentials refreshed for {did} were discarded because the agent is authenticated as {currentDid}")]
    internal static partial void RefreshedCredentialsDiscardedAsTheyAreForADifferentActor(ILogger logger, Did did, Did currentDid);

    [LoggerMessage(49, LogLevel.Error, "Background token refresh failed, the refresh timer has been restarted to retry in {retryIn}ms")]
    internal static partial void BackgroundTokenRefreshFailed(ILogger logger, double retryIn, Exception? ex);

    [LoggerMessage(1126, LogLevel.Error, "Background token refresh stopped with outcome {status}")]
    internal static partial void BackgroundTokenRefreshStopped(ILogger logger, CredentialRefreshStatus status, Exception? ex);

    [LoggerMessage(1127, LogLevel.Error, "Background token refresh or its notification threw")]
    internal static partial void BackgroundTokenRefreshThrew(ILogger logger, Exception exception);

    // Resolution methods logging
    [LoggerMessage(50, LogLevel.Debug, "ResolveHandle called for {handle}")]
    internal static partial void ResolveHandleCalled(ILogger logger, string handle);

    [LoggerMessage(51, LogLevel.Error, "ResolveHandle could not resolve {handle} to a DID")]
    internal static partial void CouldNotResolveHandleToDid(ILogger logger, string handle);

    [LoggerMessage(52, LogLevel.Debug, "ResolveHandle resolved {handle} to {did}")]
    internal static partial void ResolveHandleToDid(ILogger logger, string handle, Did did);

    [LoggerMessage(53, LogLevel.Debug, "ResolveHandle DNS lookup for {handle} threw an exception")]
    internal static partial void ErrorResolvingHandleViaDNS(ILogger logger, Handle handle, Exception ex);

    [LoggerMessage(54, LogLevel.Debug, "ResolveHandle HTTP request for {handle} to {didUri} threw an exception")]
    internal static partial void ErrorResolvingHandleViaHttp(ILogger logger, Handle handle, Uri didUri, Exception ex);

    [LoggerMessage(55, LogLevel.Debug, "VerifyHandle called for {handle} and {did}")]
    internal static partial void VerifyHandleCalled(ILogger logger, Handle handle, Did did);

    [LoggerMessage(56, LogLevel.Debug, "ResolveVerifiedHandle called for {did}")]
    internal static partial void ResolveVerifiedHandleCalled(ILogger logger, Did did);

    [LoggerMessage(57, LogLevel.Warning, "The DID document for {did} does not declare {handle} in alsoKnownAs")]
    internal static partial void HandleNotDeclaredByDidDocument(ILogger logger, Handle handle, Did did);

    [LoggerMessage(58, LogLevel.Warning, "{handle} resolved to {resolvedDid}, which does not match the expected {did}")]
    internal static partial void HandleDidNotResolveToDid(ILogger logger, Handle handle, Did did, Did? resolvedDid);

    [LoggerMessage(59, LogLevel.Debug, "{handle} and {did} were verified to resolve to each other")]
    internal static partial void HandleVerified(ILogger logger, Handle handle, Did did);

    [LoggerMessage(60, LogLevel.Debug, "ResolveDidDocument called for {did}")]
    internal static partial void ResolveDidDocumentCalled(ILogger logger, Did did);

    [LoggerMessage(61, LogLevel.Error, "ResolveDidDocument failed for {did} {statusCode}")]
    internal static partial void ResolveDidDocumentFailed(ILogger logger, Did did, HttpStatusCode statusCode);

    [LoggerMessage(70, LogLevel.Debug, "ResolvePds called for {did}")]
    internal static partial void ResolvePdsCalled(ILogger logger, Did did);

    [LoggerMessage(71, LogLevel.Error, "ResolvePdsFailed failed for {did}")]
    internal static partial void ResolvePdsFailed(ILogger logger, Did did);

    [LoggerMessage(72, LogLevel.Error, "ResolvePds rejected the unsupported service endpoint {serviceEndpoint} for {did}")]
    internal static partial void UnsupportedPdsUri(ILogger logger, Did did, Uri serviceEndpoint);

    [LoggerMessage(80, LogLevel.Debug, "ResolveAuthorizationServer called for {pds}")]
    internal static partial void ResolveAuthorizationServerCalled(ILogger logger, Uri pds);

    [LoggerMessage(81, LogLevel.Debug, "ResolveAuthorizationServer resolved {service} for {pds}")]
    internal static partial void ResolveAuthorizationServerDiscovered(ILogger logger, Uri pds, Uri service);

    [LoggerMessage(82, LogLevel.Error, "ResolveAuthorizationServer could not resolve for {pds}")]
    internal static partial void ResolveAuthorizationServerFailed(ILogger logger, Uri pds);

    [LoggerMessage(83, LogLevel.Warning, "ResolveAuthorizationServer ignored the authorization server entry {serverUri} advertised by {pds} as it is not a valid, appropriately secured absolute uri")]
    internal static partial void ResolveAuthorizationServerSkippedEntry(ILogger logger, Uri pds, string serverUri);

    // Repo Operations logging
    [LoggerMessage(90, LogLevel.Debug, "CreateRecord succeeded, created {uri} {cid} in {collection} on {service}")]
    internal static partial void CreateRecordSucceeded(ILogger logger, AtUri uri, Cid? cid, Nsid collection, Uri service);

    [LoggerMessage(91, LogLevel.Error, "CreateRecord on {service} succeeded but the result was null")]
    internal static partial void CreateRecordSucceededButNullResult(ILogger logger, Uri service);

    [LoggerMessage(92, LogLevel.Error, "CreateRecord into {collection} failed with status code {status}, \"{error}\" \"{message}\" on {service}")]
    internal static partial void CreateRecordFailed(ILogger logger, HttpStatusCode status, Nsid collection, string? error, string? message, Uri service);

    [LoggerMessage(93, LogLevel.Error, "CreatedRecord failed as current session is not authenticated.")]
    internal static partial void CreateRecordFailedAsSessionIsAnonymous(ILogger logger);

    [LoggerMessage(100, LogLevel.Error, "DeleteRecord failed as current session is not authenticated.")]
    internal static partial void DeleteRecordFailedAsSessionIsAnonymous(ILogger logger);

    [LoggerMessage(101, LogLevel.Debug, "DeleteRecord succeeded, deleted {repo} {collection} {rKey} on {service}. Commit: {commit}")]
    internal static partial void DeleteRecordSucceeded(ILogger logger, AtIdentifier repo, Nsid collection, RecordKey rKey, Uri service, Commit? commit);

    [LoggerMessage(102, LogLevel.Error, "DeleteRecord failed with {statusCode} / {error} {message} against {repo} {collection} {rKey} on {service}.")]
    internal static partial void DeleteRecordFailed(ILogger logger, HttpStatusCode statusCode, string? error, string? message, AtIdentifier repo, Nsid collection, RecordKey rKey, Uri service);

    [LoggerMessage(110, LogLevel.Debug, "GetRecord {repo} {collection} {rKey} on {service}.")]
    internal static partial void GetRecordCalled(ILogger logger, AtIdentifier repo, Nsid collection, RecordKey rKey, Uri service);

    [LoggerMessage(111, LogLevel.Error, "GetRecord failed with with {statusCode}, \"{error}\" \"{message}\" against at://{repo}/{collection}/{rKey} on {service}.")]
    internal static partial void GetRecordFailed(ILogger logger, HttpStatusCode statusCode, AtIdentifier repo, Nsid collection, RecordKey rKey, string? error, string? message, Uri service);

    [LoggerMessage(112, LogLevel.Error, "GetRecord succeeded but returned a null record against at://{repo}/{collection}/{rKey} on {service}.")]
    internal static partial void GetRecordSucceededButReturnedNullResult(ILogger logger, AtIdentifier repo, Nsid collection, RecordKey rKey, Uri service);

    [LoggerMessage(120, LogLevel.Debug, "ListRecords {repo} {collection} on {service}.")]
    internal static partial void ListRecordsCalled(ILogger logger, AtIdentifier repo, Nsid collection, Uri service);

    [LoggerMessage(121, LogLevel.Error, "ListRecords failed with with {statusCode}, \"{error}\" \"{message}\" against {repo} {collection} on {service}.")]
    internal static partial void ListRecordsFailed(ILogger logger, HttpStatusCode statusCode, AtIdentifier repo, Nsid collection, string? error, string? message, Uri service);

    [LoggerMessage(122, LogLevel.Error, "ListRecords succeeded but returned a null result against {repo} {collection} on {service}.")]
    internal static partial void ListRecordsSucceededButReturnedNullResult(ILogger logger, AtIdentifier repo, Nsid collection, Uri service);

    [LoggerMessage(123, LogLevel.Warning, "ListRecords skipped the record {uri} in {collection} on {service} as it could not be deserialized.")]
    internal static partial void ListRecordsSkippedUndeserializableRecord(ILogger logger, string? uri, Nsid collection, Uri service, Exception exception);

    [LoggerMessage(124, LogLevel.Warning, "ListRecords skipped a null record in {collection} on {service}.")]
    internal static partial void ListRecordsSkippedNullRecord(ILogger logger, Nsid collection, Uri service);

    [LoggerMessage(125, LogLevel.Warning, "{caller} skipped {skipped} null entries in {collection} returned by {service}")]
    internal static partial void SkippedNullCollectionEntries(ILogger logger, string caller, int skipped, string collection, Uri service);

    [LoggerMessage(130, LogLevel.Error, "UploadBlob to {service} failed as current session is not authenticated.")]
    internal static partial void UploadBlobFailedAsSessionIsAnonymous(ILogger logger, Uri service);

    [LoggerMessage(131, LogLevel.Error, "UploadBlob to {service} failed as blob is length is zero.")]
    internal static partial void UploadBlobFailedAsBlobLengthIsZero(ILogger logger, Uri service);

    [LoggerMessage(132, LogLevel.Error, "UploadBlob to {service} threw.")]
    internal static partial void UploadBlobThrewHttpRequestException(ILogger logger, Uri service, Exception ex);

    [LoggerMessage(133, LogLevel.Error, "UploadBlob to {service} failed as file {fileName} length is zero.")]
    internal static partial void UploadBlobFailedAsFileLengthIsZero(ILogger logger, Uri service, string fileName);

    [LoggerMessage(150, LogLevel.Debug, "ApplyWrites succeeded, commit id {cid}, revision {revision}  on {service}")]
    internal static partial void ApplyWritesSucceeded(ILogger logger, Cid cid, string revision, Uri service);

    [LoggerMessage(1123, LogLevel.Debug, "ApplyWrites succeeded on {service}, but the service did not return the commit the writes landed in")]
    internal static partial void ApplyWritesSucceededWithNoCommit(ILogger logger, Uri service);

    [LoggerMessage(151, LogLevel.Error, "ApplyWrites failed as current session is not authenticated.")]
    internal static partial void ApplyWritesFailedAsSessionIsAnonymous(ILogger logger);

    [LoggerMessage(152, LogLevel.Error, "ApplyWrites failed with status code {statusCode}, Error:\"{error}\" Message:\"{message}\" on {service}.")]
    internal static partial void ApplyWritesApiCallFailed(ILogger logger, HttpStatusCode statusCode, string? error, string? message, Uri service);

    [LoggerMessage(160, LogLevel.Debug, "Put succeeded, updated or created {uri} {cid} in {collection} on {service}")]
    internal static partial void PutRecordSucceeded(ILogger logger, AtUri uri, Cid cid, Nsid collection, Uri service);

    [LoggerMessage(161, LogLevel.Error, "PutRecord on {service} succeeded but the result was null")]
    internal static partial void PutRecordSucceededButNullResult(ILogger logger, Uri service);

    [LoggerMessage(162, LogLevel.Error, "PutRecord into {collection} with {recordKey}, failed with status code {status}, \"{error}\" \"{message}\" on {service}")]
    internal static partial void PutRecordFailed(ILogger logger, HttpStatusCode status, Nsid collection, RecordKey recordKey, string? error, string? message, Uri service);

    [LoggerMessage(163, LogLevel.Error, "PutRecord failed as current session is not authenticated.")]
    internal static partial void PutRecordFailedAsSessionIsAnonymous(ILogger logger);

    [LoggerMessage(170, LogLevel.Error, "GetServiceAuth failed for {service} as current session is not authenticated.")]
    internal static partial void GetServiceAuthFailedAsSessionIsAnonymous(ILogger logger, Uri service);

    [LoggerMessage(180, LogLevel.Error, "GetSession failed for {service} as current session is not authenticated.")]
    internal static partial void GetSessionFailedAsSessionIsAnonymous(ILogger logger, Uri service);

    [LoggerMessage(199, LogLevel.Debug, "Agent is authenticated from {credentialUri} but is making request to {service}. Credentials were not forwarded.")]
    internal static partial void CredentialsNotForwarded(ILogger logger, Uri credentialUri, Uri service);

    // AtProtoClient logging
    [LoggerMessage(200, LogLevel.Debug, "{method} request to {requestUri} succeeded.")]
    internal static partial void AtProtoClientRequestSucceeded(ILogger logger, Uri requestUri, HttpMethod method);

    [LoggerMessage(201, LogLevel.Error, "{method} request to {requestUri} failed with status code {status}, \"{error}\" \"{message}\"")]
    internal static partial void AtProtoClientRequestFailed(ILogger logger, Uri requestUri, HttpMethod method, HttpStatusCode status, string? error, string? message);

    [LoggerMessage(202, LogLevel.Debug, "{method} request to {requestUri} cancelled.")]
    internal static partial void AtProtoClientRequestCancelled(ILogger logger, Uri requestUri, HttpMethod method);

    [LoggerMessage(203, LogLevel.Debug, "DPoP nonce changed on {method} call to {requestUri}")]
    internal static partial void AtProtoClientDetectedDPoPNonceChanged(ILogger logger, Uri requestUri, HttpMethod method);

    [LoggerMessage(207, LogLevel.Error, "AtProtoHttpClient could not deserialize the error body from a {method} call to {requestUri}. The error will be reported without its title or message.")]
    internal static partial void AtProtoClientErrorBodyDeserializationFailed(ILogger logger, Uri requestUri, HttpMethod method, Exception exception);

    [LoggerMessage(204, LogLevel.Error, "AtProtoHttpClient threw when deserializing the response from {method} call to {requestUri}")]
    internal static partial void AtProtoClientResponseDeserializationThrew(ILogger logger, Uri requestUri, HttpMethod method, Exception exception);

    [LoggerMessage(206, LogLevel.Error, "AtProtoHttpClient rejected the response from {method} call to {requestUri} as it exceeded the maximum response size of {maximumResponseSize} bytes")]
    internal static partial void AtProtoClientResponseTooLarge(ILogger logger, Uri requestUri, HttpMethod method, int maximumResponseSize);

    [LoggerMessage(205, LogLevel.Error, "DPoP nonce error encountered on {method} to {service} but no DPoP nonce header was found")]
    internal static partial void AtProtoClientEncounteredDPoPNonceErrorWithoutANonceHeader(ILogger logger, Uri service, HttpMethod method);

    // Service Auth logging
    [LoggerMessage(250, LogLevel.Debug, "Requesting {lxm} service token from {endpoint} for {audience} with a validity of {expires}")]
    internal static partial void RequestingServiceAuthToken(ILogger logger, Uri endpoint, Did audience, string expires, Nsid lxm);

    [LoggerMessage(255, LogLevel.Debug,     "Acquired service token for {audience}/{lxm} from {endpoint}, requested lifetime {requestedLifetime}")]
        internal static partial void ServiceAuthTokenAcquired(ILogger logger, Uri endpoint, Did audience, string requestedLifetime, Nsid lxm);

    [LoggerMessage(260, LogLevel.Error, "Service token acquisition failed for user {user}, for {audience}/{lxm} from {endpoint} with status code {status}, \"{error}\" \"{message}\" ")]
    internal static partial void ServiceAuthTokenAcquisitionFailed(ILogger logger, Uri endpoint, Did? user, Did audience, Nsid lxm, HttpStatusCode status, string? error, string? message);

    [LoggerMessage(300, LogLevel.Debug, "Agent credentials updated via OnCredentialsUpdatedCallBack().")]
    internal static partial void OnCredentialUpdatedCallbackCalled(ILogger logger);

    [LoggerMessage(301, LogLevel.Error, "Agent credentials update via OnCredentialsUpdatedCallBack() ignored, unexpected credentials type.")]
    internal static partial void OnCredentialUpdatedCallbackCalledWithUnexpectedCredentialType(ILogger logger);

    [LoggerMessage(302, LogLevel.Error, "A credentials updated handler threw whilst being notified of credentials a refresh had already committed.")]
    internal static partial void CommittedCredentialsNotificationThrew(ILogger logger, Exception ex);

    [LoggerMessage(303, LogLevel.Error, "A session event subscriber threw whilst being notified of a session starting or ending which had been deferred from a credentials updated handler.")]
    internal static partial void DeferredSessionEventThrew(ILogger logger, Exception ex);

    [LoggerMessage(304, LogLevel.Error, "An unauthenticated subscriber threw whilst being notified of a session which had already ended.")]
    internal static partial void SessionEndedNotificationThrew(ILogger logger, Exception ex);

    // AtProtoServer logging

    // AtProtoServer Identity Logging
    [LoggerMessage(500, LogLevel.Debug, "Resolving {handle} via DNS, looking for {txtRecord}")]
    internal static partial void ResolvingHandleViaDNS(ILogger logger, Handle handle, string txtRecord);

    [LoggerMessage(501, LogLevel.Debug, "Resolved {handle} via DNS to {did}")]
    internal static partial void ResolvedHandleToDidViaDNS(ILogger logger, Handle handle, Did did);

    [LoggerMessage(502, LogLevel.Debug, "Resolving {handle} via HTTP, requesting {uri}")]
    internal static partial void ResolvingHandleViaHttp(ILogger logger, Handle handle, Uri uri);

    [LoggerMessage(503, LogLevel.Debug, "HTTP resolution request for {handle} returned {response}")]
    internal static partial void HttpHandleResolutionReturned(ILogger logger, Handle handle, string response);

    [LoggerMessage(504, LogLevel.Debug, "Resolved {handle} via HTTP to {did}")]
    internal static partial void ResolvedHandleToDidViaHttp(ILogger logger, Handle handle, Did did);

    [LoggerMessage(505, LogLevel.Error, "HTTP request for {handle} from {Uri} did not parse as a DID")]
    internal static partial void HttpHandleResolutionParseFailed(ILogger logger, Handle handle, Uri uri);

    [LoggerMessage(506, LogLevel.Error, "HTTP request for {handle} to {Uri} failed with HTTP status code of {statusCode}")]
    internal static partial void HttpHandleResolutionRequestFailed(ILogger logger, Handle handle, Uri uri, HttpStatusCode statusCode);

    [LoggerMessage(507, LogLevel.Error, "DNS resolution for {handle} returned {recordCount} conflicting did text records in {txtRecord}, which is ambiguous, so {handle} cannot be resolved")]
    internal static partial void MultipleDidTextRecordsFound(ILogger logger, Handle handle, string txtRecord, int recordCount);

    [LoggerMessage(508, LogLevel.Error, "DNS record {txtRecord} for {handle} did not parse as a DID")]
    internal static partial void DnsHandleResolutionParseFailed(ILogger logger, Handle handle, string txtRecord);

    [LoggerMessage(509, LogLevel.Error, "HTTP request for {handle} to {Uri} returned more than {maximumLength} bytes")]
    internal static partial void HttpHandleResolutionResponseTooLarge(ILogger logger, Handle handle, Uri uri, int maximumLength);

    [LoggerMessage(510, LogLevel.Debug, "HTTP request for {handle} to {Uri} redirected to {target}, following redirect {redirectNumber} of {maximumRedirects}")]
    internal static partial void HttpHandleResolutionRedirectFollowed(ILogger logger, Handle handle, Uri uri, Uri target, int redirectNumber, int maximumRedirects);

    [LoggerMessage(511, LogLevel.Error, "HTTP request for {handle} to {Uri} redirected to {target}, which exceeds the limit of {maximumRedirects} redirects")]
    internal static partial void HttpHandleResolutionRedirectLimitExceeded(ILogger logger, Handle handle, Uri uri, Uri target, int maximumRedirects);

    [LoggerMessage(512, LogLevel.Error, "HTTP request for {handle} to {Uri} redirected to {target}, which is not HTTPS, so the redirect was rejected")]
    internal static partial void HttpHandleResolutionRedirectDowngradeRejected(ILogger logger, Handle handle, Uri uri, Uri target);

    [LoggerMessage(513, LogLevel.Error, "HTTP request for {handle} to {Uri} redirected to {target}, which is a different origin from {origin}, so the redirect was rejected")]
    internal static partial void HttpHandleResolutionRedirectCrossOriginRejected(ILogger logger, Handle handle, Uri uri, Uri target, Uri origin);

    [LoggerMessage(514, LogLevel.Error, "HTTP request for {handle} to {Uri} returned a redirect with a missing or invalid location, so the redirect was rejected")]
    internal static partial void HttpHandleResolutionRedirectLocationInvalid(ILogger logger, Handle handle, Uri uri);

    [LoggerMessage(515, LogLevel.Error, "HTTP request for {handle} to {Uri} redirected to {target}, but the HTTP client sends credential, cookie or host headers by default, so the redirect was rejected")]
    internal static partial void HttpHandleResolutionRedirectUnsafeClientHeaders(ILogger logger, Handle handle, Uri uri, Uri target);

    // AtProtoServer auth logging
    [LoggerMessage(600, LogLevel.Debug, "Generated oauth login {loginUri} for {authority}, correlation {correlation}")]
    internal static partial void OAuthLoginUriGenerated(ILogger logger, Uri authority, Uri loginUri, Guid correlation);

    [LoggerMessage(601, LogLevel.Debug, "OAuth login completed, correlation {correlation}")]
    internal static partial void OAuthLoginCompleted(ILogger logger, Guid correlation);

    [LoggerMessage(602, LogLevel.Error, "OAuth login processing failed {error} {errorDescription}, correlation {correlation}")]
    internal static partial void OAuthLoginFailed(ILogger logger, Guid correlation, string? error, string? errorDescription);

    [LoggerMessage(603, LogLevel.Error, "DPoP header is already present on request to {host}/{path}")]
    internal static partial void DPoPHeaderAlreadyPresent(ILogger logger, string? host, string? path);

    [LoggerMessage(604, LogLevel.Information, "DPoP header added to request to {host}/{path}")]
    internal static partial void DPoPHeaderAddedToTokenRequest(ILogger logger, string? host, string? path);

    [LoggerMessage(605, LogLevel.Error, "OAuth login access token scope did not contain atproto or begin with ref:, correlation {correlation}")]
    internal static partial void OAuthTokenScopeDoesNotContainAtProtoOrBeginWithReference(ILogger logger, Guid correlation);

    [LoggerMessage(606, LogLevel.Error, "OAuth login access token issuer {actual} did not match the expected {expected}, correlation {correlation}")]
    internal static partial void OAuthTokenHasMismatchedAuthority(ILogger logger, Uri actual, Uri expected, Guid correlation);

    [LoggerMessage(607, LogLevel.Warning, "OAuth authorization server did not grant the requested scope {requestedScope}, it granted \"{grantedScopes}\", correlation {correlation}")]
    internal static partial void OAuthScopeNotGranted(ILogger logger, Guid correlation, string requestedScope, string grantedScopes);

    [LoggerMessage(608, LogLevel.Warning, "Granted space scope authority {authority} may be misinterpreted when the server decodes percent escapes; space requests may fail, correlation {correlation}")]
    internal static partial void OAuthSpaceScopeAuthorityEncoding(ILogger logger, string authority, Guid correlation);

    [LoggerMessage(610, LogLevel.Debug, "OAuthClient refresh called for token issued by {service} against authority {authority}")]
    internal static partial void OAuthClientRefreshCalled(ILogger logger, Uri service, Uri authority);

    [LoggerMessage(611, LogLevel.Error, "OAuthClient refresh failed with {error} {errorDescription}")]
    internal static partial void OAuthClientRefreshFailedByAuthority(ILogger logger, string error, string errorDescription);

    [LoggerMessage(612, LogLevel.Debug, "OAuthClient refresh succeeded, token issued by authority {authority}")]
    internal static partial void OAuthClientRefreshSucceeded(ILogger logger, Uri authority);

    [LoggerMessage(613, LogLevel.Warning, "OAuth session client signing key {keyId} is not configured, using the active client signing key {activeKeyId}")]
    internal static partial void OAuthClientSigningKeyNotFound(ILogger logger, string keyId, string activeKeyId);

    // Agent flow logging
    [LoggerMessage(750, LogLevel.Debug, "Agent disposing")]
    internal static partial void AgentDisposing(ILogger logger);

    [LoggerMessage(751, LogLevel.Debug, "Stopping session refresh timer")]
    internal static partial void AgentDisposeStoppingRefreshTimer(ILogger logger);

    [LoggerMessage(800, LogLevel.Warning, "AtProtoHttpClient is making a call to {endpoint} but no atproxy-header was supplied")]
    internal static partial void AtProtoHttpClientMakingCallToNoneComAtProtoEndpointWithoutProxyHeader(ILogger logger, string endpoint);

    [LoggerMessage(900, LogLevel.Error, "Background task threw an exception")]
    internal static partial void BackgroundTaskThrew(ILogger logger, Exception ex);

    [LoggerMessage(1000, LogLevel.Error, "Received a message size ({messageSize}) larger than the configured maximum message size ({maximumMessageSize}).")]
    internal static partial void ReceivedMessageTooLarge(ILogger logger, int messageSize, int maximumMessageSize);

    [LoggerMessage(1001, LogLevel.Error, "Received more than {maximumConsecutiveEmptyFragments} consecutive empty fragments whilst reading a message.")]
    internal static partial void ReceivedTooManyEmptyFragments(ILogger logger, int maximumConsecutiveEmptyFragments);

    [LoggerMessage(1100, LogLevel.Error, "{uri} is unsafe")]
    internal static partial void UnsafeUri(ILogger logger, Uri uri);

    [LoggerMessage(1101, LogLevel.Error, "{ipAddress} for {uri} is unsafe")]
    internal static partial void UnsafeIpAddress(ILogger logger, Uri uri, IPAddress ipAddress);

    [LoggerMessage(1102, LogLevel.Error, "{uri} does not resolve to any IP addresses")]
    internal static partial void UriDoesNotResolve(ILogger logger, Uri uri);

    [LoggerMessage(1120, LogLevel.Error, "Cannot GetServiceAuth, could not get serviceDescription for {service}")]
    internal static partial void GetServiceAuthCannotGetServiceDescription(ILogger logger, Uri service);
}
