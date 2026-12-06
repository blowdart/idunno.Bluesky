// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;

using idunno.AtProto.Repo;
using idunno.AtProto.Sync;

using Microsoft.Extensions.Logging;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Manages cached credentials for reading records in one space.</summary>
/// <remarks>
/// <para>For reads that require space credentials, an authenticated agent's session lazily obtains a delegation
/// and credential on first use. An unauthenticated agent can read spaces that allow public access. The session renews
/// space credentials shortly before expiry, and renews and retries once when that path returns HTTP 401. Concurrent
/// renewal requests are serialized and reuse the resulting credential.</para>
/// <para>Account-backed sessions read the account's own repository directly with account authentication and
/// <c>read_self</c> permission, without acquiring a space credential. Own-record responses use CID checks rather than
/// record MACs; repository synchronization still requires commit MACs. Public-read sessions never forward account
/// credentials.</para>
/// <para>The session owns its credential. Call <see cref="AtProtoAgent.EndSpaceSession(SpaceSession)"/> or
/// <see cref="DisposeAsync"/> when finished. Ending the session rejects new operations, waits for in-flight operations
/// and then disposes its credentials. Disposing an agent or replacing or clearing its account credentials also ends
/// its sessions.</para>
/// </remarks>
public sealed class SpaceSession : IAsyncDisposable
{
#if NET9_0_OR_GREATER
    private readonly Lock _gate = new();
#else
    private readonly object _gate = new();
#endif
    private readonly AtProtoAgent _agent;
    private readonly Did? _accountDid;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _credentialRefreshGate = new(1, 1);
    private readonly Action<SpaceSession> _onEnded;
    private readonly SpaceAtUri _space;
    private readonly SpaceSessionOptions _options;
    private readonly List<SpaceCredential> _retiredCredentials = [];
    private readonly ILogger<SpaceSession> _logger;

    private SpaceCredential? _credential;
    private TaskCompletionSource? _disposeCompletion;
    private int _activeOperations;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="SpaceSession"/> class.</summary>
    /// <param name="agent">The authenticated agent that owns the session.</param>
    /// <param name="space">The space to which this session is scoped.</param>
    /// <param name="accountDid">The authenticated account's DID.</param>
    /// <param name="options">The optional attestation provider and notification registration.</param>
    /// <param name="clock">The agent's clock.</param>
    /// <param name="onEnded">The callback that removes the session from its agent.</param>
    internal SpaceSession(
        AtProtoAgent agent,
        SpaceAtUri space,
        Did? accountDid,
        SpaceSessionOptions options,
        TimeProvider clock,
        Action<SpaceSession> onEnded)
    {
        _agent = agent;
        _space = space;
        _accountDid = accountDid;
        _options = options;
        _clock = clock;
        _onEnded = onEnded;
        _logger = agent.LoggerFactory.CreateLogger<SpaceSession>();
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
    /// <exception cref="SpaceTokenException">The session credential cannot be verified.</exception>
    /// <exception cref="SpaceKemException">The author's KEM key is invalid.</exception>
    /// <exception cref="SpaceMacException">The response MAC cannot be verified.</exception>
    /// <exception cref="SpaceRepoVerificationException">The record identity, value or CID is invalid.</exception>
    /// <remarks>
    /// <para>The endpoint may return <c>InvalidSpaceMac</c>, <c>RecordNotFound</c>, <c>SpaceNotFound</c>,
    /// <c>RepoNotFound</c>, <c>RepoTakendown</c>, <c>RepoSuspended</c> or <c>RepoDeactivated</c>.</para>
    /// <para>For the authenticated account's own repository, account authentication replaces the space credential
    /// and record MAC. The original <paramref name="uri"/>, value and CID are still checked. Other repositories require a record MAC.</para>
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
            if (_accountDid is not null && uri.AuthorDid == _accountDid)
            {
                return await _agent.GetOwnSpaceRecord(uri, cancellationToken).ConfigureAwait(false);
            }

            return await ExecuteWithCredentialRetryAsync(
                credential => _agent.GetSpaceRecord(uri, credential, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ExitOperation();
        }
    }

    /// <summary>Reads a record and deserializes it only after integrity and explicit schema validation succeed.</summary>
    /// <typeparam name="TRecord">The expected collection's record type.</typeparam>
    /// <param name="uri">The full space-record URI.</param>
    /// <param name="schema">The collection's serializer metadata and validator.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The validated typed record and HTTP metadata, or the original HTTP failure.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="uri"/> does not identify a record in the schema's collection and this session's space.</exception>
    /// <exception cref="ValidationException">The record does not pass schema validation.</exception>
    /// <remarks><para>Cryptographic integrity and local schema validity are separate checks. Invalid typed data is
    /// never returned as a successful typed record. The raw <see cref="GetRecord"/> API remains available.</para></remarks>
    public async Task<AtProtoHttpResult<AtProtoRepositoryRecord<TRecord>>> GetRecordData<TRecord>(
        SpaceAtUri uri,
        SpaceRecordSchema<TRecord> schema,
        CancellationToken cancellationToken = default)
        where TRecord : AtProtoRecord
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(schema);
        if (uri.Collection != schema.Collection)
        {
            throw new ArgumentException("The record URI must identify the schema's collection.", nameof(uri));
        }

        AtProtoHttpResult<AtProtoRepositoryRecord> response = await GetRecord(uri, cancellationToken).ConfigureAwait(false);
        if (!response.Succeeded)
        {
            return CopyFailure<AtProtoRepositoryRecord<TRecord>, AtProtoRepositoryRecord>(response);
        }

        JsonElement value = JsonSerializer.SerializeToElement(response.Result.Value, SourceGenerationContext.Default.JsonObject);
        TRecord record = schema.Deserialize(value);
        return CopyResponse(response, new AtProtoRepositoryRecord<TRecord>(uri, response.Result.Cid, record));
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
    /// <exception cref="SpaceTokenException">The session credential cannot be verified.</exception>
    /// <exception cref="SpaceRepoVerificationException">The returned listing has an invalid identity, value or CID.</exception>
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
            if (_accountDid is not null && await _agent.IsOwnSpaceRepository(repo, _accountDid, cancellationToken).ConfigureAwait(false))
            {
                return await _agent.ListOwnSpaceRecords(
                    space: _space,
                    repo: _accountDid,
                    collection: collection,
                    limit: limit,
                    cursor: cursor,
                    excludeValues: excludeValues,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            return await ExecuteWithCredentialRetryAsync(
                credential => _agent.ListSpaceRecords(
                    space: _space,
                    repo: repo,
                    credential: credential,
                    collection: collection,
                    limit: limit,
                    cursor: cursor,
                    excludeValues: excludeValues,
                    cancellationToken: cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ExitOperation();
        }
    }

    /// <summary>Gets the authenticated latest commit for a repository in this session's space.</summary>
    /// <param name="repo">The repository DID or handle.</param>
    /// <param name="cancellationToken">A token that can cancel the operation.</param>
    /// <returns>The authenticated current commit and HTTP response metadata.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="repo"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The session has ended.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent is no longer authenticated as the account that created this session.</exception>
    /// <exception cref="SpaceTokenException">The session credential cannot be verified.</exception>
    /// <exception cref="SpaceKemException">The repository KEM key is invalid.</exception>
    /// <exception cref="SpaceMacException">The response MAC cannot be verified.</exception>
    /// <exception cref="SpaceRepoVerificationException">The commit is invalid or identifies another repository or space.</exception>
    /// <remarks>
    /// <para>The endpoint authenticates the current commit but does not encrypt the response or provide transferable
    /// proof of authorship.</para>
    /// </remarks>
    public async Task<AtProtoHttpResult<SpaceCommit>> GetLatestCommit(
        AtIdentifier repo,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repo);

        EnterOperation();
        try
        {
            if (_accountDid is not null && await _agent.IsOwnSpaceRepository(repo, _accountDid, cancellationToken).ConfigureAwait(false))
            {
                return await _agent.GetOwnSpaceLatestCommit(_space, _accountDid, cancellationToken).ConfigureAwait(false);
            }

            return await ExecuteWithCredentialRetryAsync(
                credential => _agent.GetSpaceLatestCommit(
                    space: _space,
                    repo: repo,
                    credential: credential,
                    cancellationToken: cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ExitOperation();
        }
    }

    /// <summary>Streams and verifies the records in a repository's authenticated snapshot for this session's space.</summary>
    /// <param name="repo">The repository DID or handle.</param>
    /// <param name="cancellationToken">A token that can cancel the operation.</param>
    /// <returns>An owned reader for the authenticated STAR archive.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="repo"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The session has ended.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent is no longer authenticated as the account that created this session.</exception>
    /// <exception cref="SpaceTokenException">The session credential cannot be verified.</exception>
    /// <exception cref="SpaceKemException">The repository KEM key is invalid.</exception>
    /// <exception cref="SpaceMacException">The response MAC cannot be verified.</exception>
    /// <exception cref="StarParseException">The archive framing or metadata is malformed.</exception>
    /// <exception cref="SpaceRepoVerificationException">The repository metadata or commit is invalid.</exception>
    /// <remarks>
    /// <para>The reader owns a live HTTP response and must be disposed. It remains caller-owned if the session ends.
    /// The repository digest is checked only after all records have been read.</para>
    /// </remarks>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Ownership of the reader is transferred to the caller.")]
    public async Task<AtProtoHttpResult<SpaceRepoReader>> GetRepo(
        AtIdentifier repo,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repo);

        EnterOperation();
        try
        {
            if (_accountDid is not null && await _agent.IsOwnSpaceRepository(repo, _accountDid, cancellationToken).ConfigureAwait(false))
            {
                return await _agent.GetOwnSpaceRepo(_space, _accountDid, cancellationToken).ConfigureAwait(false);
            }

            return await ExecuteWithCredentialRetryAsync(
                credential => _agent.GetSpaceRepo(
                    space: _space,
                    repo: repo,
                    credential: credential,
                    cancellationToken: cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ExitOperation();
        }
    }

    /// <summary>Gets one authenticated page of operations for a repository in this session's space.</summary>
    /// <param name="repo">The repository DID or handle.</param>
    /// <param name="since">The optional revision after which to list operations.</param>
    /// <param name="limit">The maximum page size, between 1 and 1000.</param>
    /// <param name="cursor">The optional pagination cursor.</param>
    /// <param name="excludeValues"><see langword="true"/> to omit operation values; otherwise, <see langword="false"/>.</param>
    /// <param name="cancellationToken">A token that can cancel the operation.</param>
    /// <returns>The operation page, its cursor and authenticated current commit.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="repo"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is outside 1 through 1000.</exception>
    /// <exception cref="ObjectDisposedException">The session has ended.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent is no longer authenticated as the account that created this session.</exception>
    /// <exception cref="SpaceTokenException">The session credential cannot be verified.</exception>
    /// <exception cref="SpaceKemException">The repository KEM key is invalid.</exception>
    /// <exception cref="SpaceMacException">The response MAC cannot be verified.</exception>
    /// <exception cref="SpaceRepoVerificationException">The operation page or commit is invalid.</exception>
    /// <remarks>
    /// <para>The endpoint authenticates its current commit, not the individual operations or completeness of the
    /// history. Syncers must compare the SHA-256 digest of the resulting LtHash with the data in a final
    /// authenticated commit.</para>
    /// </remarks>
    public async Task<AtProtoHttpResult<SpaceRepoOpsPage>> ListRepoOps(
        AtIdentifier repo,
        TimestampIdentifier? since = null,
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
            if (_accountDid is not null && await _agent.IsOwnSpaceRepository(repo, _accountDid, cancellationToken).ConfigureAwait(false))
            {
                return await _agent.ListOwnSpaceRepoOps(
                    space: _space,
                    repo: _accountDid,
                    since: since,
                    limit: limit,
                    cursor: cursor,
                    excludeValues: excludeValues,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            return await ExecuteWithCredentialRetryAsync(
                credential => _agent.ListSpaceRepoOps(
                    space: _space,
                    repo: repo,
                    credential: credential,
                    since: since,
                    limit: limit,
                    cursor: cursor,
                    excludeValues: excludeValues,
                    cancellationToken: cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ExitOperation();
        }
    }

    /// <summary>Streams a blob referenced by a repository in this session's space.</summary>
    /// <param name="repo">The repository DID or handle.</param>
    /// <param name="cid">The content identifier of the blob, normally taken from the blob reference in a record read with <see cref="GetRecord"/>.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>A streamed blob whose content and response must be disposed by the caller.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="cid"/> is not a CIDv1 raw-codec SHA-256 identifier.</exception>
    /// <exception cref="ObjectDisposedException">The session has ended.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent is no longer authenticated as the account that created this session.</exception>
    /// <remarks>
    /// <para>The blob bytes are hashed as they are read and checked against <paramref name="cid"/> when the content stream
    /// reaches its end; a mismatch makes that read, and any later read, throw <see cref="SpaceRepoVerificationException"/>.
    /// Bytes are unverified until the stream has been read to its end without an exception. The returned blob is
    /// caller-owned and remains the caller's responsibility to dispose, including after the session ends.</para>
    /// </remarks>
    public async Task<AtProtoHttpResult<BlobContent>> GetBlob(
        AtIdentifier repo,
        Cid cid,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(cid);
        SpaceBlobVerifyingStream.ThrowIfNotBlobCid(cid);

        EnterOperation();
        try
        {
            if (_accountDid is not null && await _agent.IsOwnSpaceRepository(repo, _accountDid, cancellationToken).ConfigureAwait(false))
            {
                return await _agent.GetOwnSpaceBlob(
                    space: _space,
                    repo: _accountDid,
                    cid: cid,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            return await ExecuteWithCredentialRetryAsync(
                credential => _agent.GetSpaceBlob(
                    space: _space,
                    repo: repo,
                    cid: cid,
                    credential: credential,
                    cancellationToken: cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ExitOperation();
        }
    }

    /// <summary>Lists blob CIDs referenced by a repository in this session's space.</summary>
    /// <param name="repo">The repository DID or handle.</param>
    /// <param name="limit">The maximum page size, between 1 and 1000. The server default is 500.</param>
    /// <param name="cursor">The optional pagination cursor.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>A page of blob CIDs and HTTP response metadata.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="repo"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is outside 1 through 1000.</exception>
    /// <exception cref="ObjectDisposedException">The session has ended.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent is no longer authenticated as the account that created this session.</exception>
    /// <remarks><para>The listing is not response-MAC authenticated and does not prove completeness or freshness.</para></remarks>
    public async Task<AtProtoHttpResult<PagedCidCollection>> ListBlobs(
        AtIdentifier repo,
        int? limit = null,
        string? cursor = null,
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
            if (_accountDid is not null && await _agent.IsOwnSpaceRepository(repo, _accountDid, cancellationToken).ConfigureAwait(false))
            {
                return await _agent.ListOwnSpaceBlobs(
                    space: _space,
                    repo: _accountDid,
                    limit: limit,
                    cursor: cursor,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            return await ExecuteWithCredentialRetryAsync(
                credential => _agent.ListSpaceBlobs(
                    space: _space,
                    repo: repo,
                    credential: credential,
                    limit: limit,
                    cursor: cursor,
                    cancellationToken: cancellationToken),
                cancellationToken).ConfigureAwait(false);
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
    /// <para>The result is a <see cref="SpaceWriterPage"/> whose raw entries include unrecognized updates.
    /// The listing is not response-MAC authenticated and does not prove completeness or freshness.</para>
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
            return await ExecuteWithCredentialRetryAsync(
                credential => _agent.ListSpaceWriters(
                    space: _space,
                    credential: credential,
                    limit: limit,
                    cursor: cursor,
                    cancellationToken: cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ExitOperation();
        }
    }

    /// <summary>Enumerates writer-list pages and stops if the service repeats a pagination cursor.</summary>
    /// <param name="limit">The maximum page size, from 1 to 1000, or <see langword="null"/> for the server default of 100.</param>
    /// <param name="cancellationToken">A token that can cancel the operation.</param>
    /// <returns>The writer-list pages, including an unsuccessful page if a request fails.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is outside 1 through 1000.</exception>
    /// <exception cref="ObjectDisposedException">The session has ended.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent is no longer authenticated as the account that created this session.</exception>
    /// <remarks>
    /// <para>Each result retains the normal HTTP-result semantics. Enumeration ends after an unsuccessful result,
    /// a page without a cursor, or a repeated cursor; a repeated cursor can indicate an incomplete listing.</para>
    /// </remarks>
    public async IAsyncEnumerable<AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>>> ListWriterPagesAsync(
        int? limit = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        HashSet<string> cursors = [with(StringComparer.Ordinal)];
        string? cursor = null;
        while (true)
        {
            AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>> page =
                await ListWriters(limit, cursor, cancellationToken).ConfigureAwait(false);
            yield return page;
            if (!page.Succeeded || page.Result.Cursor is not string nextCursor || !cursors.Add(nextCursor))
            {
                yield break;
            }

            cursor = nextCursor;
        }
    }

    /// <summary>Enumerates records from verified snapshots of the space's current writers.</summary>
    /// <param name="concurrency">The maximum number of repository snapshots to read concurrently.</param>
    /// <param name="cancellationToken">A token that can cancel the operation.</param>
    /// <returns>Results pairing each verified repository record with its author's DID.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="concurrency"/> is less than one.</exception>
    /// <exception cref="ObjectDisposedException">The session has ended.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent is no longer authenticated as the account that created this session.</exception>
    /// <exception cref="SpaceMacException">A repository snapshot commit fails authentication.</exception>
    /// <exception cref="SpaceRepoVerificationException">A repository snapshot fails integrity verification.</exception>
    /// <exception cref="InvalidDataException">A writer page contains an update this SDK cannot interpret.</exception>
    /// <remarks>
    /// <para>The latest writer update for each repository determines whether it is included. Repositories that are
    /// missing, taken down, suspended or deactivated are skipped. Other unsuccessful HTTP responses are yielded as a
    /// failed result and end enumeration. Each repository is completely verified before its records are yielded, but
    /// this method does not validate records against a space schema. The writer listing is not authenticated, so the
    /// enumeration does not prove that it includes every current writer. An unrecognized writer update stops enumeration
    /// before any snapshots are fetched, because it may supersede a recognized update.</para>
    /// </remarks>
    public IAsyncEnumerable<AtProtoHttpResult<SpaceAllRecordsItem>> AllRecordsAsync(
        int concurrency = 4,
        CancellationToken cancellationToken = default)
    {
        if (concurrency < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(concurrency), concurrency, "Concurrency must be at least one.");
        }

        return EnumerateAllRecordsAsync(concurrency, cancellationToken);
    }

    /// <summary>Reads verified repository snapshots and yields their records in bounded batches.</summary>
    /// <param name="concurrency">The maximum number of repository snapshots to read concurrently.</param>
    /// <param name="cancellationToken">A token that can cancel the operation.</param>
    /// <returns>Results pairing each verified repository record with its author's DID.</returns>
    private async IAsyncEnumerable<AtProtoHttpResult<SpaceAllRecordsItem>> EnumerateAllRecordsAsync(
        int concurrency,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Dictionary<string, SpaceWriterUpdate> latestWriters = [with(StringComparer.Ordinal)];
        await foreach (AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>> page in
            ListWriterPagesAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            if (!page.Succeeded)
            {
                yield return CopyFailure<SpaceAllRecordsItem, PagedReadOnlyCollection<SpaceWriterUpdate>>(page);
                yield break;
            }

            if (page.Result is SpaceWriterPage { HasUnknownUpdates: true })
            {
                throw new InvalidDataException("The writer listing contains an update this SDK cannot interpret.");
            }

            foreach (SpaceWriterUpdate update in page.Result)
            {
                latestWriters[update.Repo.Value] = update;
            }
        }

        Did[] repos = [.. latestWriters.Values
            .OfType<SpaceRepoWrite>()
            .Select(static writer => writer.Repo)];

        for (int offset = 0; offset < repos.Length; offset += concurrency)
        {
            Did[] batch = [.. repos.Skip(offset).Take(concurrency)];
            AtProtoHttpResult<SpaceRepoSnapshot>[] snapshots = await Task.WhenAll(
                batch.Select(repo => GetRepoSnapshot(repo, cancellationToken))).ConfigureAwait(false);

            for (int repoIndex = 0; repoIndex < snapshots.Length; repoIndex++)
            {
                AtProtoHttpResult<SpaceRepoSnapshot> snapshot = snapshots[repoIndex];
                if (!snapshot.Succeeded)
                {
                    if (IsUnavailableRepo(snapshot))
                    {
                        continue;
                    }

                    yield return CopyFailure<SpaceAllRecordsItem, SpaceRepoSnapshot>(snapshot);
                    yield break;
                }

                foreach (SpaceRepoRecord record in snapshot.Result.Records)
                {
                    SpaceRecordValidation validation = _options.Schema?.Classify(record.Collection, record.Value) ?? SpaceRecordValidation.Unknown;
                    yield return CopyResponse(snapshot, new SpaceAllRecordsItem(batch[repoIndex], record, validation));
                }
            }
        }
    }

    /// <summary>Synchronizes a repository from a previously verified state using its authenticated operation pages.</summary>
    /// <param name="repo">The repository DID or handle.</param>
    /// <param name="headRevision">The revision represented by <paramref name="state"/>.</param>
    /// <param name="state">The persisted LtHash state for the repository.</param>
    /// <param name="lookup">A callback that returns the current CID for a record in the local repository.</param>
    /// <param name="cancellationToken">A token that can cancel the operation.</param>
    /// <returns>The verified commit, updated state and coalesced record changes, or an unsuccessful HTTP result.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="SpaceRepoGapException">The local state does not match the operation history or authenticated commit.</exception>
    /// <exception cref="SpaceRepoVerificationException">An operation value or fetched record fails verification.</exception>
    /// <exception cref="SpaceMacException">An operation-page commit or record response fails authentication.</exception>
    /// <remarks>
    /// <para>The supplied state and lookup must describe the same verified repository revision. Stage the returned
    /// changes until synchronization succeeds. The commit authenticates the resulting state, not the operation history
    /// itself.</para>
    /// </remarks>
    public async Task<AtProtoHttpResult<SpaceRepoSyncResult>> SyncRepo(
        AtIdentifier repo,
        TimestampIdentifier headRevision,
        ReadOnlyMemory<byte> state,
        SpaceRepoCidLookup lookup,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(headRevision);
        ArgumentNullException.ThrowIfNull(lookup);

        SpaceRepoCommit repoCommit = new(state.Span);
        Dictionary<string, SpaceRepoChangeBuilder> changes = [with(StringComparer.Ordinal)];
        HashSet<string> cursors = [with(StringComparer.Ordinal)];
        TimestampIdentifier? lastRevision = null;
        string? cursor = null;
        SpaceCommit? commit = null;
        AtProtoHttpResult<SpaceRepoOpsPage>? lastPage = null;

        while (true)
        {
            AtProtoHttpResult<SpaceRepoOpsPage> page = await ListRepoOps(
                repo: repo,
                since: headRevision,
                cursor: cursor,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!page.Succeeded)
            {
                return CopyFailure<SpaceRepoSyncResult, SpaceRepoOpsPage>(page);
            }

            foreach (SpaceRepoOp operation in page.Result.Ops)
            {
                if (operation.Rev.CompareTo(headRevision) <= 0 ||
                    lastRevision is not null && operation.Rev.CompareTo(lastRevision) < 0)
                {
                    throw new SpaceRepoGapException("Repository operations are out of order or do not follow the supplied revision.");
                }

                lastRevision = operation.Rev;
                string path = SpaceRecordPath.Format(operation.Collection, operation.Rkey);
                changes.TryGetValue(path, out SpaceRepoChangeBuilder? previousChange);
                Cid? current = previousChange is not null
                    ? previousChange.Cid
                    : await lookup(operation.Collection, operation.Rkey, cancellationToken).ConfigureAwait(false);
                if (!EqualityComparer<Cid?>.Default.Equals(current, operation.Prev))
                {
                    throw new SpaceRepoGapException($"The local repository diverges at {path}.");
                }

                if (operation.Value is JsonElement value &&
                    (operation.Cid is null || value.ValueKind != JsonValueKind.Object ||
                     Cid.FromDagCbor(DagCbor.FromJsonElement(value)) != operation.Cid))
                {
                    throw new SpaceRepoVerificationException($"The operation value for {path} does not match its CID.");
                }

                repoCommit.ApplyOp(operation);
                changes[path] = new SpaceRepoChangeBuilder(
                    operation.Collection,
                    operation.Rkey,
                    operation.Cid,
                    previousChange is not null ? previousChange.Prev : operation.Prev,
                    operation.Value?.Clone());
            }

            commit = page.Result.Commit;
            lastPage = page;
            if (page.Result.Cursor is not string nextCursor)
            {
                break;
            }

            if (!cursors.Add(nextCursor))
            {
                throw new SpaceRepoGapException("The repository operation listing repeated a pagination cursor.");
            }

            cursor = nextCursor;
        }

        if (commit is null || lastPage is null || !repoCommit.Matches(commit))
        {
            throw new SpaceRepoGapException("The resulting repository state does not match the authenticated commit.");
        }

        foreach (SpaceRepoChangeBuilder change in changes.Values)
        {
            if (change.Cid is null || change.Value is not null)
            {
                continue;
            }

            SpaceAtUri uri = new(
                spaceDid: _space.SpaceDid,
                spaceType: _space.SpaceType,
                spaceKey: _space.SpaceKey,
                authorDid: commit.Repo,
                collection: change.Collection,
                recordKey: change.Rkey);
            AtProtoHttpResult<AtProtoRepositoryRecord> record = await GetRecord(uri, cancellationToken).ConfigureAwait(false);
            if (!record.Succeeded)
            {
                if (IsRepoNotFound(record) ||
                    string.Equals(record.AtErrorDetail?.Error, "RecordNotFound", StringComparison.Ordinal))
                {
                    throw new SpaceRepoGapException($"The repository changed while fetching {SpaceRecordPath.Format(change.Collection, change.Rkey)}.");
                }

                return CopyFailure<SpaceRepoSyncResult, AtProtoRepositoryRecord>(record);
            }

            if (record.Result.Cid != change.Cid || record.Result.Value is null)
            {
                throw new SpaceRepoGapException($"The repository changed while fetching {SpaceRecordPath.Format(change.Collection, change.Rkey)}.");
            }

            using JsonDocument document = JsonDocument.Parse(record.Result.Value.ToJsonString());
            change.Value = document.RootElement.Clone();
        }

        SpaceRepoChange[] verifiedChanges = [.. changes.Values
            .Where(static change => change.Cid is not null || change.Prev is not null)
            .Select(static change => new SpaceRepoChange(
                change.Collection,
                change.Rkey,
                change.Cid,
                change.Prev,
                change.Value))];
        SpaceRepoSyncResult result = new(commit, repoCommit.SetHash.GetState(), verifiedChanges);
        return CopyResponse(lastPage, result);
    }

    /// <summary>Reads and verifies a complete repository snapshot and its persisted LtHash state.</summary>
    /// <param name="repo">The repository DID or handle.</param>
    /// <param name="cancellationToken">A token that can cancel the operation.</param>
    /// <returns>The authenticated commit, verified records and state, or an unsuccessful HTTP result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="repo"/> is <see langword="null"/>.</exception>
    /// <exception cref="SpaceRepoVerificationException">The snapshot fails complete-state verification.</exception>
    /// <exception cref="SpaceMacException">The snapshot commit fails authentication.</exception>
    /// <remarks><para>The snapshot is returned only after all records have been read and matched to its authenticated commit.</para></remarks>
    public async Task<AtProtoHttpResult<SpaceRepoSnapshot>> GetRepoSnapshot(
        AtIdentifier repo,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repo);
        AtProtoHttpResult<SpaceRepoReader> response = await GetRepo(repo, cancellationToken).ConfigureAwait(false);
        if (!response.Succeeded)
        {
            return CopyFailure<SpaceRepoSnapshot, SpaceRepoReader>(response);
        }

        SpaceRepoReader reader = response.Result;
        await using (reader.ConfigureAwait(false))
        {
            IReadOnlyList<SpaceRepoRecord> records = await reader.ReadAllAsync(cancellationToken).ConfigureAwait(false);
            if (!reader.IsCommitAuthenticated || !reader.IsIntegrityVerified)
            {
                throw new SpaceRepoVerificationException("The complete repository snapshot was not authenticated and verified.");
            }

            SpaceRepoCommit state = SpaceRepoCommit.FromRecords(records);
            SpaceRepoSnapshot snapshot = new(reader.Commit, state.SetHash.GetState(), records);
            return CopyResponse(response, snapshot);
        }
    }

    /// <summary>Brings a repository up to date from a known state, falling back to a verified snapshot when needed.</summary>
    /// <param name="repo">The repository DID or handle.</param>
    /// <param name="headRevision">The known repository revision, or <see langword="null"/> to start with a snapshot.</param>
    /// <param name="state">The known LtHash state when <paramref name="headRevision"/> is supplied.</param>
    /// <param name="lookup">A callback that returns local record CIDs when incremental synchronization is requested.</param>
    /// <param name="cancellationToken">A token that can cancel the operation.</param>
    /// <returns>The resulting changes, full snapshot or empty-repository state, or an unsuccessful HTTP result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="repo"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A known head is supplied without a CID lookup callback.</exception>
    /// <exception cref="SpaceRepoGapException">A fallback snapshot is older than the known repository revision.</exception>
    /// <remarks>
    /// <para>Incremental sync falls back to a snapshot when local state diverges, operation history is incomplete,
    /// or operation verification fails. A repository that the host reports as not found is returned as empty.</para>
    /// </remarks>
    public async Task<AtProtoHttpResult<SpaceRepoPullResult>> PullRepo(
        AtIdentifier repo,
        TimestampIdentifier? headRevision = null,
        ReadOnlyMemory<byte> state = default,
        SpaceRepoCidLookup? lookup = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if (headRevision is not null && lookup is null)
        {
            throw new ArgumentException("A CID lookup callback is required when a known head is supplied.", nameof(lookup));
        }

        if (headRevision is not null)
        {
            try
            {
                AtProtoHttpResult<SpaceRepoSyncResult> changes = await SyncRepo(
                    repo,
                    headRevision,
                    state,
                    lookup!,
                    cancellationToken).ConfigureAwait(false);
                if (changes.Succeeded)
                {
                    return CopyResponse(changes, SpaceRepoPullResult.FromChanges(changes.Result));
                }

                if (IsRepoNotFound(changes))
                {
                    return EmptyRepo(changes);
                }

                return CopyFailure<SpaceRepoPullResult, SpaceRepoSyncResult>(changes);
            }
            catch (Exception exception) when (exception is SpaceRepoGapException or SpaceRepoVerificationException)
            {
                return await PullSnapshotAsync(repo, headRevision, cancellationToken).ConfigureAwait(false);
            }
        }

        return await PullSnapshotAsync(repo, headRevision, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads a fallback snapshot and checks that it is not older than the caller's known revision.</summary>
    private async Task<AtProtoHttpResult<SpaceRepoPullResult>> PullSnapshotAsync(
        AtIdentifier repo,
        TimestampIdentifier? headRevision,
        CancellationToken cancellationToken)
    {
        AtProtoHttpResult<SpaceRepoSnapshot> snapshot = await GetRepoSnapshot(repo, cancellationToken).ConfigureAwait(false);
        if (!snapshot.Succeeded)
        {
            if (IsRepoNotFound(snapshot))
            {
                return EmptyRepo(snapshot);
            }

            return CopyFailure<SpaceRepoPullResult, SpaceRepoSnapshot>(snapshot);
        }

        if (headRevision is not null && snapshot.Result.Commit.Rev.CompareTo(headRevision) < 0)
        {
            throw new SpaceRepoGapException("The repository snapshot is older than the known state.");
        }

        return CopyResponse(snapshot, SpaceRepoPullResult.FromSnapshot(snapshot.Result));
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

    /// <summary>Executes an operation and renews its credential once if the service rejects it.</summary>
    /// <typeparam name="TResult">The operation's result type.</typeparam>
    /// <param name="operation">The operation to execute with a live credential.</param>
    /// <param name="cancellationToken">A token that can cancel the operation.</param>
    /// <returns>The operation result, or the credential acquisition failure.</returns>
    private async Task<AtProtoHttpResult<TResult>> ExecuteWithCredentialRetryAsync<TResult>(
        Func<SpaceCredential, Task<AtProtoHttpResult<TResult>>> operation,
        CancellationToken cancellationToken)
    {
        AtProtoHttpResult<SpaceCredential> credential = await GetCredentialAsync(cancellationToken).ConfigureAwait(false);
        if (!credential.Succeeded)
        {
            return CopyFailure<TResult, SpaceCredential>(credential);
        }

        AtProtoHttpResult<TResult> result = await operation(credential.Result).ConfigureAwait(false);
        if (result.StatusCode != HttpStatusCode.Unauthorized)
        {
            return result;
        }

        AtProtoHttpResult<SpaceCredential> renewedCredential = await RefreshCredentialAfterRejectionAsync(
            credential.Result,
            cancellationToken).ConfigureAwait(false);
        if (!renewedCredential.Succeeded)
        {
            return CopyFailure<TResult, SpaceCredential>(renewedCredential);
        }

        return await operation(renewedCredential.Result).ConfigureAwait(false);
    }

    /// <summary>Reuses a credential another request renewed or obtains a replacement for a rejected credential.</summary>
    /// <param name="rejectedCredential">The credential rejected by the service.</param>
    /// <param name="cancellationToken">A token that can cancel credential renewal.</param>
    /// <returns>The current credential or a failed credential-acquisition result.</returns>
    private async Task<AtProtoHttpResult<SpaceCredential>> RefreshCredentialAfterRejectionAsync(
        SpaceCredential rejectedCredential,
        CancellationToken cancellationToken)
    {
        await _credentialRefreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (_credential is not null &&
                    !ReferenceEquals(_credential, rejectedCredential) &&
                    IsCredentialFresh(_credential))
                {
                    SpaceMetrics.Default.RecordCredentialLookup(SpaceCredentialLookupOutcome.Cached);
                    return new AtProtoHttpResult<SpaceCredential>(_credential, HttpStatusCode.OK, null);
                }
            }

            return await RefreshCredentialAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _credentialRefreshGate.Release();
        }
    }

    /// <summary>Gets a cached credential or refreshes it under the session's single-flight gate.</summary>
    /// <remarks><para>Each lookup is recorded by <see cref="SpaceMetrics"/> as cached, issued, renewed or failed.</para></remarks>
    private async Task<AtProtoHttpResult<SpaceCredential>> GetCredentialAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (IsCredentialFresh(_credential))
            {
                SpaceMetrics.Default.RecordCredentialLookup(SpaceCredentialLookupOutcome.Cached);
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
                    SpaceMetrics.Default.RecordCredentialLookup(SpaceCredentialLookupOutcome.Cached);
                    return new AtProtoHttpResult<SpaceCredential>(_credential, HttpStatusCode.OK, null);
                }
            }

            return await RefreshCredentialAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && RecordCredentialException(ex))
        {
            throw;
        }
        finally
        {
            _credentialRefreshGate.Release();
        }
    }

    /// <summary>
    /// Obtains a new credential while the caller holds the refresh gate, and records the lookup outcome.
    /// </summary>
    /// <param name="cancellationToken">A token that can cancel the operation.</param>
    /// <returns>The new credential, or the failed delegation or authorization result.</returns>
    private async Task<AtProtoHttpResult<SpaceCredential>> RefreshCredentialAsync(CancellationToken cancellationToken)
    {
        if (_accountDid is not null && (!_agent.IsAuthenticated || _agent.Did != _accountDid))
        {
            throw new AuthenticationRequiredException();
        }

        SpaceDelegationToken? delegation = null;
        SpaceAuthorizationProof? proof = null;
        if (_options.AuthorizationProvider is not null)
        {
            proof = await _options.AuthorizationProvider(cancellationToken).ConfigureAwait(false);
            ArgumentNullException.ThrowIfNull(proof);
            delegation = proof.DelegationToken;
        }
        else if (_accountDid is not null)
        {
            AtProtoHttpResult<SpaceDelegationToken> delegationResult = await _agent.GetSpaceDelegationToken(
                space: _space,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!delegationResult.Succeeded)
            {
                RecordCredentialFailure(delegationResult.StatusCode);
                return CopyFailure<SpaceCredential, SpaceDelegationToken>(delegationResult);
            }

            delegation = delegationResult.Result;
        }

        using (delegation)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? clientAttestation = proof?.ClientAttestation;
            if (_options.ClientAttestationProvider is not null)
            {
                clientAttestation = await _options.ClientAttestationProvider(cancellationToken).ConfigureAwait(false);
                ArgumentException.ThrowIfNullOrEmpty(clientAttestation);
            }
            AtProtoHttpResult<SpaceCredential> authorizationResult = await _agent.AuthorizeSpaceSync(
                space: _space,
                delegationToken: delegation,
                clientAttestation: clientAttestation,
                notify: _options.NotificationRegistration,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!authorizationResult.Succeeded)
            {
                RecordCredentialFailure(authorizationResult.StatusCode);
                return authorizationResult;
            }

            string outcome;
            lock (_gate)
            {
                if (_credential is not null)
                {
                    _retiredCredentials.Add(_credential);
                    outcome = SpaceCredentialLookupOutcome.Renewed;
                }
                else
                {
                    outcome = SpaceCredentialLookupOutcome.Issued;
                }

                _credential = authorizationResult.Result;
            }

            SpaceMetrics.Default.RecordCredentialLookup(outcome);
            SpaceLogger.CredentialObtained(_logger, outcome);
            return authorizationResult;
        }
    }

    /// <summary>Creates a successful empty-repository result from a not-found response.</summary>
    private static AtProtoHttpResult<SpaceRepoPullResult> EmptyRepo<TResult>(AtProtoHttpResult<TResult> response) =>
        new(SpaceRepoPullResult.Empty, HttpStatusCode.OK, response.HttpResponseHeaders, rateLimit: response.RateLimit);

    /// <summary>Checks whether an HTTP result reports a repository that does not exist.</summary>
    private static bool IsRepoNotFound<TResult>(AtProtoHttpResult<TResult> response) =>
        string.Equals(response.AtErrorDetail?.Error, "RepoNotFound", StringComparison.Ordinal);

    /// <summary>Checks whether a repository response indicates that its contents are unavailable.</summary>
    private static bool IsUnavailableRepo<TResult>(AtProtoHttpResult<TResult> response) =>
        response.AtErrorDetail?.Error is "RepoNotFound" or "RepoTakendown" or "RepoSuspended" or "RepoDeactivated";

    /// <summary>Copies response metadata while replacing the result payload.</summary>
    private static AtProtoHttpResult<TTarget> CopyResponse<TSource, TTarget>(
        AtProtoHttpResult<TSource> response,
        TTarget result) =>
        new(
            result,
            response.StatusCode,
            response.HttpResponseHeaders,
            response.AtErrorDetail,
            response.RateLimit);

    /// <summary>Holds the latest operation for one record while pages are coalesced.</summary>
    private sealed class SpaceRepoChangeBuilder(
        Nsid collection,
        RecordKey rkey,
        Cid? cid,
        Cid? prev,
        JsonElement? value)
    {
        internal Nsid Collection { get; } = collection;
        internal RecordKey Rkey { get; } = rkey;
        internal Cid? Cid { get; } = cid;
        internal Cid? Prev { get; } = prev;
        internal JsonElement? Value { get; set; } = value;
    }

    /// <summary>Records and logs a credential request that returned an unsuccessful HTTP result.</summary>
    /// <param name="statusCode">The HTTP status code of the failed request.</param>
    private void RecordCredentialFailure(HttpStatusCode statusCode)
    {
        SpaceMetrics.Default.RecordCredentialLookup(SpaceCredentialLookupOutcome.Failed);
        SpaceLogger.CredentialRequestFailed(_logger, statusCode);
    }

    /// <summary>
    /// Records and logs a credential request that threw. Intended for use as an exception filter.
    /// </summary>
    /// <param name="exception">The propagating exception.</param>
    /// <returns>Always <see langword="false"/>, so the exception is never caught.</returns>
    private bool RecordCredentialException(Exception exception)
    {
        SpaceMetrics.Default.RecordCredentialLookup(SpaceCredentialLookupOutcome.Failed);
        SpaceLogger.CredentialRequestThrew(_logger, exception.GetType().Name);
        return false;
    }

    /// <summary>Checks whether the cached credential is outside its renewal window.</summary>
    private bool IsCredentialFresh(SpaceCredential? credential)
    {
        if (credential is null)
        {
            return false;
        }

        TimeSpan lifetime = credential.ExpiresAt - credential.IssuedAt;
        TimeSpan renewalWindow = lifetime < TimeSpan.FromMinutes(2) ? lifetime / 2 : TimeSpan.FromMinutes(1);
        return credential.ExpiresAt - _clock.GetUtcNow() > renewalWindow;
    }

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
