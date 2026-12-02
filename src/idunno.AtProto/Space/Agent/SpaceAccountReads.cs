// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto.Repo;
using idunno.AtProto.Space;
using idunno.AtProto.Sync;

namespace idunno.AtProto;

public partial class AtProtoAgent
{
    /// <summary>Resolves a handle before deciding whether a session can use the account-only read path.</summary>
    internal async Task<bool> IsOwnSpaceRepository(AtIdentifier repo, Did accountDid, CancellationToken cancellationToken)
    {
        Did did = repo is Did identifier ? identifier : (await ResolveSyncRepo(repo, cancellationToken).ConfigureAwait(false)).Did;
        return did == accountDid;
    }

    /// <summary>Reads an account-owned record without requesting space delegation or a record MAC.</summary>
    internal Task<AtProtoHttpResult<AtProtoRepositoryRecord>> GetOwnSpaceRecord(SpaceAtUri uri, CancellationToken cancellationToken)
    {
        if (!uri.IsRecord)
        {
            throw new ArgumentException("A full space-record URI is required.", nameof(uri));
        }

        SpaceAccountRead account = GetSpaceAccountRead(uri.AuthorDid);
        return ObserveOwnSpaceRead(
            () => AtProtoServer.GetSpaceRecordCore(
                uri: uri,
                credential: null,
                service: Service,
                httpClient: HttpClient,
                loggerFactory: LoggerFactory,
                maximumResponseSize: MaximumResponseSize,
                plcDirectory: Options?.PlcDirectoryServer,
                cancellationToken: cancellationToken,
                account: account),
            SpaceOperation.GetRecord);
    }

    /// <summary>Lists account-owned records with account authentication and the ordinary CID checks.</summary>
    internal Task<AtProtoHttpResult<PagedReadOnlyCollection<AtProtoRepositoryRecord>>> ListOwnSpaceRecords(
        SpaceAtUri space,
        Did repo,
        Nsid? collection,
        int? limit,
        string? cursor,
        bool excludeValues,
        CancellationToken cancellationToken) =>
        ObserveOwnSpaceRead(
            () => AtProtoServer.ListSpaceRecordsCore(
                space: space,
                repo: repo,
                credential: null,
                service: Service,
                httpClient: HttpClient,
                collection: collection,
                limit: limit,
                cursor: cursor,
                excludeValues: excludeValues,
                loggerFactory: LoggerFactory,
                maximumResponseSize: MaximumResponseSize,
                cancellationToken: cancellationToken,
                account: GetSpaceAccountRead(repo)),
            SpaceOperation.ListRecords);

    /// <summary>Reads the account's current commit while retaining its commit MAC.</summary>
    internal Task<AtProtoHttpResult<SpaceCommit>> GetOwnSpaceLatestCommit(SpaceAtUri space, Did repo, CancellationToken cancellationToken) =>
        ObserveOwnSpaceRead(
            () => AtProtoServer.GetSpaceLatestCommitCore(
                space: space,
                repo: repo,
                credential: null,
                service: Service,
                httpClient: HttpClient,
                loggerFactory: LoggerFactory,
                maximumResponseSize: MaximumResponseSize,
                plcDirectory: Options?.PlcDirectoryServer,
                cancellationToken: cancellationToken,
                account: GetSpaceAccountRead(repo)),
            SpaceOperation.GetLatestCommit);

    /// <summary>Streams the account's snapshot while retaining its commit MAC and complete-repository digest checks.</summary>
    internal async Task<AtProtoHttpResult<SpaceRepoReader>> GetOwnSpaceRepo(SpaceAtUri space, Did repo, CancellationToken cancellationToken)
    {
        AtProtoHttpResult<SpaceRepoReader> response = await ObserveOwnSpaceRead(
            () => AtProtoServer.GetSpaceRepoCore(
                space: space,
                repo: repo,
                credential: null,
                service: Service,
                httpClient: HttpClient,
                maximumResponseSize: MaximumResponseSize,
                plcDirectory: Options?.PlcDirectoryServer,
                cancellationToken: cancellationToken,
                account: GetSpaceAccountRead(repo)),
            SpaceOperation.GetRepo).ConfigureAwait(false);
        if (response.Succeeded)
        {
            response.Result.SetLogger(_logger);
        }

        return response;
    }

    /// <summary>Reads account-owned operations while retaining commit authentication and operation-value checks.</summary>
    internal Task<AtProtoHttpResult<SpaceRepoOpsPage>> ListOwnSpaceRepoOps(
        SpaceAtUri space,
        Did repo,
        TimestampIdentifier? since,
        int? limit,
        string? cursor,
        bool excludeValues,
        CancellationToken cancellationToken) =>
        ObserveOwnSpaceRead(
            () => AtProtoServer.ListSpaceRepoOpsCore(
                space: space,
                repo: repo,
                credential: null,
                service: Service,
                httpClient: HttpClient,
                since: since,
                limit: limit,
                cursor: cursor,
                excludeValues: excludeValues,
                loggerFactory: LoggerFactory,
                maximumResponseSize: MaximumResponseSize,
                plcDirectory: Options?.PlcDirectoryServer,
                cancellationToken: cancellationToken,
                account: GetSpaceAccountRead(repo)),
            SpaceOperation.ListRepoOps);

    /// <summary>Streams an account-owned blob while retaining end-of-stream CID verification.</summary>
    internal async Task<AtProtoHttpResult<BlobContent>> GetOwnSpaceBlob(SpaceAtUri space, Did repo, Cid cid, CancellationToken cancellationToken)
    {
        AtProtoHttpResult<BlobContent> response = await ObserveOwnSpaceRead(
            () => AtProtoServer.GetSpaceBlobCore(
                space: space,
                repo: repo,
                cid: cid,
                credential: null,
                service: Service,
                httpClient: HttpClient,
                maximumResponseSize: MaximumResponseSize,
                cancellationToken: cancellationToken,
                account: GetSpaceAccountRead(repo)),
            SpaceOperation.GetBlob).ConfigureAwait(false);
        if (response.Result?.Content is SpaceBlobVerifyingStream verifyingStream)
        {
            verifyingStream.SetLogger(_logger);
        }

        return response;
    }

    /// <summary>Lists account-owned blob references without acquiring a space credential.</summary>
    internal Task<AtProtoHttpResult<PagedCidCollection>> ListOwnSpaceBlobs(
        SpaceAtUri space,
        Did repo,
        int? limit,
        string? cursor,
        CancellationToken cancellationToken) =>
        AtProtoServer.ListSpaceBlobsCore(
                space: space,
                repo: repo,
                credential: null,
                service: Service,
                httpClient: HttpClient,
                limit: limit,
                cursor: cursor,
                loggerFactory: LoggerFactory,
                maximumResponseSize: MaximumResponseSize,
                cancellationToken: cancellationToken,
                account: GetSpaceAccountRead(repo));

    /// <summary>Requires the current account identity before taking the account-only read path.</summary>
    private SpaceAccountRead GetSpaceAccountRead(Did repo)
    {
        if (!IsAuthenticated || Credentials.Did != repo)
        {
            throw new AuthenticationRequiredException();
        }

        return new SpaceAccountRead(Credentials, InternalOnCredentialsUpdatedCallBack);
    }

    /// <summary>Retains verification telemetry for the account-only route without converting local failures into HTTP successes.</summary>
    private async Task<AtProtoHttpResult<T>> ObserveOwnSpaceRead<T>(Func<Task<AtProtoHttpResult<T>>> read, string operation)
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (SpaceException exception) when (SpaceMetrics.Default.RecordVerificationFailure(operation, exception, _logger))
        {
            throw;
        }
        catch (StarParseException exception) when (SpaceMetrics.Default.RecordVerificationFailure(operation, exception, _logger))
        {
            throw;
        }
    }
}
