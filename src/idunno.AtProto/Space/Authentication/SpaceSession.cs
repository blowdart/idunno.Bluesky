// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Net;

using idunno.AtProto.Repo;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Manages cached credentials for reading records in one space.</summary>
/// <remarks>
/// <para>The session lazily obtains a delegation and space credential on first use, then renews the credential
/// shortly before it expires. Concurrent renewal requests are serialized and reuse the resulting credential.</para>
/// <para>The session owns its credential. Call <see cref="AtProtoAgent.EndSpaceSession(SpaceSession)"/> or
/// <see cref="DisposeAsync"/> when finished. Ending the session rejects new operations, waits for in-flight operations
/// and then disposes its credentials. Disposing an agent or replacing or clearing its account credentials also ends
/// its sessions.</para>
/// </remarks>
[Experimental("BSKYSpaces", UrlFormat = "https://bluesky.idunno.dev/docs/spaces.html")]
public sealed class SpaceSession : IAsyncDisposable
{
    private static readonly TimeSpan s_renewalWindow = TimeSpan.FromMinutes(1);

#if NET9_0_OR_GREATER
    private readonly Lock _gate = new();
#else
    private readonly object _gate = new();
#endif
    private readonly AtProtoAgent _agent;
    private readonly Did _accountDid;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _credentialRefreshGate = new(1, 1);
    private readonly Action<SpaceSession> _onEnded;
    private readonly SpaceAtUri _space;
    private readonly List<SpaceCredential> _retiredCredentials = [];

    private SpaceCredential? _credential;
    private TaskCompletionSource? _disposeCompletion;
    private int _activeOperations;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="SpaceSession"/> class.</summary>
    /// <param name="agent">The authenticated agent that owns the session.</param>
    /// <param name="space">The space to which this session is scoped.</param>
    /// <param name="accountDid">The authenticated account's DID.</param>
    /// <param name="clock">The agent's clock.</param>
    /// <param name="onEnded">The callback that removes the session from its agent.</param>
    internal SpaceSession(
        AtProtoAgent agent,
        SpaceAtUri space,
        Did accountDid,
        TimeProvider clock,
        Action<SpaceSession> onEnded)
    {
        _agent = agent;
        _space = space;
        _accountDid = accountDid;
        _clock = clock;
        _onEnded = onEnded;
    }

    /// <summary>Gets the space to which this session is scoped.</summary>
    /// <value>The space reference used to create the session.</value>
    /// <exception cref="ObjectDisposedException">The session has ended.</exception>
    public SpaceAtUri Space
    {
        get
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _space;
            }
        }
    }

    /// <summary>Gets a value that indicates whether this session has ended.</summary>
    /// <value><see langword="true"/> if the session has ended; otherwise, <see langword="false"/>.</value>
    /// <remarks><para>The value becomes <see langword="true"/> as soon as shutdown begins. Another thread can end the
    /// session after this value is read.</para></remarks>
    public bool IsDisposed
    {
        get
        {
            lock (_gate)
            {
                return _disposed;
            }
        }
    }

    /// <summary>Gets an authenticated record from this session's space.</summary>
    /// <param name="uri">The full space-record URI.</param>
    /// <param name="cancellationToken">A token that can cancel the operation.</param>
    /// <returns>The authenticated record and HTTP response metadata.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="uri"/> does not identify a record in this session's space.</exception>
    /// <exception cref="ObjectDisposedException">The session has ended.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent is no longer authenticated as the account that created this session.</exception>
    /// <exception cref="InvalidDataException">The response MAC, author KEM key, record identity or CID is invalid.</exception>
    /// <remarks>
    /// <para>The endpoint may return <c>InvalidSpaceMac</c>, <c>RecordNotFound</c>, <c>SpaceNotFound</c>,
    /// <c>RepoNotFound</c>, <c>RepoTakendown</c>, <c>RepoSuspended</c> or <c>RepoDeactivated</c>.</para>
    /// </remarks>
    public async Task<AtProtoHttpResult<AtProtoRepositoryRecord>> GetRecord(
        SpaceAtUri uri,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsRecord)
        {
            throw new ArgumentException("A full space-record URI is required.", nameof(uri));
        }

        if (new SpaceAtUri(uri.SpaceDid, uri.SpaceType, uri.SpaceKey) != _space)
        {
            throw new ArgumentException("The record belongs to another space.", nameof(uri));
        }

        EnterOperation();
        try
        {
            AtProtoHttpResult<SpaceCredential> credential = await GetCredentialAsync(cancellationToken).ConfigureAwait(false);
            if (!credential.Succeeded)
            {
                return CopyFailure<AtProtoRepositoryRecord, SpaceCredential>(credential);
            }

            return await _agent.GetSpaceRecord(uri, credential.Result, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ExitOperation();
        }
    }

    /// <summary>Lists records in a repository in this session's space.</summary>
    /// <param name="repo">The author's DID or handle.</param>
    /// <param name="collection">The optional collection filter.</param>
    /// <param name="limit">The maximum page size, between 1 and 1000. The server default is 50.</param>
    /// <param name="cursor">The optional pagination cursor.</param>
    /// <param name="excludeValues"><see langword="true"/> to omit record values; otherwise, <see langword="false"/>.</param>
    /// <param name="cancellationToken">A token that can cancel the operation.</param>
    /// <returns>The page of records and HTTP response metadata.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="repo"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is outside 1 through 1000.</exception>
    /// <exception cref="ObjectDisposedException">The session has ended.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent is no longer authenticated as the account that created this session.</exception>
    /// <exception cref="InvalidDataException">The returned listing has an invalid identity, value or CID.</exception>
    /// <remarks>
    /// <para>The listing has no response-MAC profile and does not authenticate completeness or authorship.
    /// Authenticate individual returned records with <see cref="GetRecord"/>.</para>
    /// </remarks>
    public async Task<AtProtoHttpResult<PagedReadOnlyCollection<AtProtoRepositoryRecord>>> ListRecords(
        AtIdentifier repo,
        Nsid? collection = null,
        int? limit = null,
        string? cursor = null,
        bool excludeValues = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if (limit is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "The limit must be between 1 and 1000.");
        }

        EnterOperation();
        try
        {
            AtProtoHttpResult<SpaceCredential> credential = await GetCredentialAsync(cancellationToken).ConfigureAwait(false);
            if (!credential.Succeeded)
            {
                return CopyFailure<PagedReadOnlyCollection<AtProtoRepositoryRecord>, SpaceCredential>(credential);
            }

            return await _agent.ListSpaceRecords(
                space: _space,
                repo: repo,
                credential: credential.Result,
                collection: collection,
                limit: limit,
                cursor: cursor,
                excludeValues: excludeValues,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ExitOperation();
        }
    }

    /// <summary>Lists the latest updates to repositories in this session's space.</summary>
    /// <param name="limit">The maximum page size, from 1 to 1000, or <see langword="null"/> for the server default of 100.</param>
    /// <param name="cursor">An optional space revision from which to continue.</param>
    /// <param name="cancellationToken">A token that can cancel the operation.</param>
    /// <returns>A page of writer updates and HTTP response metadata.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is outside 1 through 1000.</exception>
    /// <exception cref="ObjectDisposedException">The session has ended.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent is no longer authenticated as the account that created this session.</exception>
    /// <exception cref="InvalidDataException">The service returned an invalid writer list.</exception>
    /// <remarks>
    /// <para>The listing is not response-MAC authenticated and does not prove completeness or freshness.</para>
    /// </remarks>
    public async Task<AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>>> ListWriters(
        int? limit = null,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "The limit must be between 1 and 1000.");
        }

        EnterOperation();
        try
        {
            AtProtoHttpResult<SpaceCredential> credential = await GetCredentialAsync(cancellationToken).ConfigureAwait(false);
            if (!credential.Succeeded)
            {
                return CopyFailure<PagedReadOnlyCollection<SpaceWriterUpdate>, SpaceCredential>(credential);
            }

            return await _agent.ListSpaceWriters(
                space: _space,
                credential: credential.Result,
                limit: limit,
                cursor: cursor,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ExitOperation();
        }
    }

    /// <summary>Ends the session and releases its cached credentials after active operations finish.</summary>
    /// <returns>A task that completes when the session's credentials have been released.</returns>
    /// <remarks>
    /// <para>This operation is idempotent. It is also called by <see cref="AtProtoAgent.EndSpaceSession(SpaceSession)"/>
    /// and <see cref="DisposeAsync"/>.</para>
    /// </remarks>
    public ValueTask DisposeAsync() => new(BeginEnd());

    /// <summary>Starts shutdown and returns the shared completion task.</summary>
    internal Task EndAsync() => BeginEnd();

    /// <summary>Ends the session when its owning agent is invalidated.</summary>
    internal void InvalidateFromAgent() => BeginEnd();

    /// <summary>Returns whether this session belongs to <paramref name="agent"/>.</summary>
    internal bool BelongsTo(AtProtoAgent agent) => ReferenceEquals(_agent, agent);

    /// <summary>Starts shutdown and safely shares its completion among concurrent callers.</summary>
    private Task BeginEnd()
    {
        SpaceCredential[] credentials = [];
        Task completion;
        TaskCompletionSource? completionSource = null;

        lock (_gate)
        {
            if (_disposed)
            {
                return _disposeCompletion!.Task;
            }

            _disposed = true;
            _disposeCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            completion = _disposeCompletion.Task;

            if (_activeOperations == 0)
            {
                credentials = TakeAllCredentials();
                completionSource = _disposeCompletion;
            }
        }

        _onEnded(this);

        DisposeCredentials(credentials);
        completionSource?.TrySetResult();
        return completion;
    }

    /// <summary>Enters an operation before session shutdown begins.</summary>
    private void EnterOperation()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _activeOperations++;
        }
    }

    /// <summary>Releases an operation and performs deferred disposal when it was the last active operation.</summary>
    private void ExitOperation()
    {
        SpaceCredential[] credentials = [];
        TaskCompletionSource? completionSource = null;

        lock (_gate)
        {
            _activeOperations--;
            if (_activeOperations == 0)
            {
                if (_disposed)
                {
                    credentials = TakeAllCredentials();
                    completionSource = _disposeCompletion;
                }
                else if (_retiredCredentials.Count > 0)
                {
                    credentials = [.. _retiredCredentials];
                    _retiredCredentials.Clear();
                }
            }
        }

        DisposeCredentials(credentials);
        completionSource?.TrySetResult();
    }

    /// <summary>Gets a cached credential or refreshes it under the session's single-flight gate.</summary>
    private async Task<AtProtoHttpResult<SpaceCredential>> GetCredentialAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (IsCredentialFresh(_credential))
            {
                return new AtProtoHttpResult<SpaceCredential>(_credential, HttpStatusCode.OK, null);
            }
        }

        await _credentialRefreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (IsCredentialFresh(_credential))
                {
                    return new AtProtoHttpResult<SpaceCredential>(_credential, HttpStatusCode.OK, null);
                }
            }

            if (!_agent.IsAuthenticated || _agent.Did != _accountDid)
            {
                throw new AuthenticationRequiredException();
            }

            AtProtoHttpResult<SpaceDelegationToken> delegationResult = await _agent.GetSpaceDelegationToken(
                space: _space,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!delegationResult.Succeeded)
            {
                return CopyFailure<SpaceCredential, SpaceDelegationToken>(delegationResult);
            }

            using SpaceDelegationToken delegation = delegationResult.Result;
            AtProtoHttpResult<SpaceCredential> authorizationResult = await _agent.AuthorizeSpaceSync(
                space: _space,
                delegationToken: delegation,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!authorizationResult.Succeeded)
            {
                return authorizationResult;
            }

            lock (_gate)
            {
                if (_credential is not null)
                {
                    _retiredCredentials.Add(_credential);
                }

                _credential = authorizationResult.Result;
            }

            return authorizationResult;
        }
        finally
        {
            _credentialRefreshGate.Release();
        }
    }

    /// <summary>Checks whether the cached credential is outside its renewal window.</summary>
    private bool IsCredentialFresh(SpaceCredential? credential) =>
        credential is not null &&
        credential.ExpiresAt - _clock.GetUtcNow() > s_renewalWindow;

    /// <summary>Takes all credentials owned by this session while holding its gate.</summary>
    private SpaceCredential[] TakeAllCredentials()
    {
        List<SpaceCredential> credentials = [.. _retiredCredentials];
        _retiredCredentials.Clear();
        if (_credential is not null)
        {
            credentials.Add(_credential);
            _credential = null;
        }

        _credentialRefreshGate.Dispose();
        return [.. credentials];
    }

    /// <summary>Disposes the specified credentials outside the session gate.</summary>
    private static void DisposeCredentials(IEnumerable<SpaceCredential> credentials)
    {
        foreach (SpaceCredential credential in credentials)
        {
            credential.Dispose();
        }
    }

    /// <summary>Copies an unsuccessful response into another result type.</summary>
    private static AtProtoHttpResult<TResult> CopyFailure<TResult, TSource>(AtProtoHttpResult<TSource> result) =>
        new(
            result: default,
            statusCode: result.StatusCode,
            httpResponseHeaders: result.HttpResponseHeaders,
            atErrorDetail: result.AtErrorDetail,
            rateLimit: result.RateLimit);
}
