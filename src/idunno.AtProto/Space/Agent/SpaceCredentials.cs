// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto.Space;

namespace idunno.AtProto;

public partial class AtProtoAgent
{
    /// <summary>Verifies and imports a delegation proof received from a trusted application backend.</summary>
    /// <param name="space">The expected space reference, not a record URI.</param>
    /// <param name="token">The fresh delegation JWT received over an authenticated, confidential channel.</param>
    /// <param name="issuer">An expected account DID, or <see langword="null"/> to verify against the token's declared issuer.</param>
    /// <param name="cancellationToken">A token that can cancel issuer resolution.</param>
    /// <returns>A verified, single-use delegation token owned by the caller.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="space"/> addresses a record.</exception>
    /// <exception cref="ObjectDisposedException">The agent has been disposed.</exception>
    /// <exception cref="SpaceTokenException">The token fails signature, type, issuer, space, audience or lifetime verification.</exception>
    /// <exception cref="SpaceException">The delegation proof fails verification.</exception>
    /// <remarks>
    /// <para>This method needs no account session and never sends account credentials during DID resolution.
    /// An untrusted issuer claim selects a verification key only; it is not evidence of membership or an OAuth grant.
    /// The authority still decides whether to issue a credential. Import does not consume the proof at the authority
    /// or prevent another process importing the same JWT; the application owns cross-process replay prevention.</para>
    /// </remarks>
    public async Task<SpaceDelegationToken> ImportSpaceDelegationToken(
        SpaceAtUri space,
        string token,
        Did? issuer = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(token);
        ObjectDisposedException.ThrowIf(_atProtoAgentDisposed, this);
        if (space.IsRecord)
        {
            throw new ArgumentException("A space reference is required.", nameof(space));
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            Did tokenIssuer = issuer ?? SpaceToken.ReadIssuer(token);
            (_, DateTimeOffset expires, _) = await SpaceToken.Verify(
                token: token,
                space: space,
                issuer: tokenIssuer,
                credentialKey: null,
                httpClient: HttpClient,
                clock: Clock,
                plcDirectory: Options?.PlcDirectoryServer,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return new SpaceDelegationToken(
                token: token,
                space: space,
                issuer: tokenIssuer,
                expiresAt: expires,
                clock: Clock);
        }
        catch (SpaceException ex) when (SpaceMetrics.Default.RecordVerificationFailure(SpaceOperation.ImportDelegationToken, ex, _logger))
        {
            throw;
        }
    }

    /// <summary>Obtains a verified, single-use delegation token using the account session.</summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="serviceProxy">The service proxy, if any.</param>
    /// <param name="cancellationToken">A token that can cancel the operation.</param>
    /// <returns>The verified delegation token owned by the caller, and HTTP response metadata.</returns>
    /// <exception cref="ArgumentNullException">The space is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The URI addresses a record rather than a space.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent is not authenticated.</exception>
    /// <exception cref="SpaceTokenException">The returned token cannot be verified.</exception>
    /// <exception cref="SpaceException">A Spaces response fails verification.</exception>
    /// <remarks>
    /// <para>The delegation is not a membership grant. The token expires after at most one minute and can be
    /// passed to <see cref="AuthorizeSpaceSync"/> only once. Dispose a successful token when no longer needed.</para>
    /// </remarks>
    public async Task<AtProtoHttpResult<SpaceDelegationToken>> GetSpaceDelegationToken(
        SpaceAtUri space,
        string? serviceProxy = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);
        if (!IsAuthenticated)
        {
            throw new AuthenticationRequiredException();
        }

        try
        {
            return await AtProtoServer.GetSpaceDelegationTokenCore(
                space: space,
                service: Service,
                accessCredentials: Credentials,
                httpClient: HttpClient,
                serviceProxy: serviceProxy,
                onCredentialsUpdated: InternalOnCredentialsUpdatedCallBack,
                loggerFactory: LoggerFactory,
                maximumResponseSize: MaximumResponseSize,
                clock: Clock,
                plcDirectory: Options?.PlcDirectoryServer,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (SpaceException ex) when (SpaceMetrics.Default.RecordVerificationFailure(SpaceOperation.GetDelegationToken, ex, _logger))
        {
            throw;
        }
    }

    /// <summary>Discovers the space authority and obtains a fresh, verified credential for space reads.</summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="delegationToken">The optional user delegation token, consumed when the request is prepared and owned by the caller.</param>
    /// <param name="clientAttestation">The optional application-signed client-attestation JWT.</param>
    /// <param name="notify">The optional notification registration.</param>
    /// <param name="cancellationToken">A token that can cancel the operation.</param>
    /// <returns>The verified credential owned by the caller, and HTTP response metadata.</returns>
    /// <exception cref="ArgumentNullException">The space is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The URI addresses a record or the authority cannot be discovered.</exception>
    /// <exception cref="ObjectDisposedException">The delegation token has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The delegation is expired or has already been consumed.</exception>
    /// <exception cref="SpaceTokenException">The issued credential cannot be verified.</exception>
    /// <exception cref="SpaceException">A Spaces response fails verification.</exception>
    /// <remarks>
    /// <para>The endpoint may return <c>SpaceNotFound</c>, <c>SpaceDeleted</c>, <c>AccountNotAuthorized</c>,
    /// <c>AppNotAuthorized</c>, <c>NotAuthorized</c>, <c>InvalidDelegationToken</c>, <c>InvalidClientAttestation</c>,
    /// <c>RegistrationNotConfirmed</c>, <c>RepoTakendown</c> or <c>RepoDeactivated</c>.</para>
    /// <para>This method does not require an account session and never forwards one to the authority.
    /// The caller retains ownership of the delegation token. Dispose successful credentials when finished.
    /// Authorize again to renew; every authorization uses a new key.</para>
    /// </remarks>
    public async Task<AtProtoHttpResult<SpaceCredential>> AuthorizeSpaceSync(
        SpaceAtUri space,
        SpaceDelegationToken? delegationToken = null,
        string? clientAttestation = null,
        SpaceNotificationRegistration? notify = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);
        if (space.IsRecord)
        {
            throw new ArgumentException("A space reference is required.", nameof(space));
        }

        (_, Uri service) = await ResolveSyncRepo(space.SpaceDid, cancellationToken).ConfigureAwait(false);
        try
        {
            return await AtProtoServer.AuthorizeSpaceSyncCore(
                space: space,
                service: service,
                httpClient: HttpClient,
                delegationToken: delegationToken,
                clientAttestation: clientAttestation,
                notify: notify,
                loggerFactory: LoggerFactory,
                maximumResponseSize: MaximumResponseSize,
                clock: Clock,
                plcDirectory: Options?.PlcDirectoryServer,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (SpaceException ex) when (SpaceMetrics.Default.RecordVerificationFailure(SpaceOperation.AuthorizeSync, ex, _logger))
        {
            throw;
        }
    }
}
