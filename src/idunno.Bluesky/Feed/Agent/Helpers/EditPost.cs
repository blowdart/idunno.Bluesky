// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.AtProto.Repo;
using idunno.Bluesky.Feed;
using idunno.Bluesky.RichText;

namespace idunno.Bluesky;

public partial class BlueskyAgent
{
    private static readonly TimeSpan s_postEditIndexingAllowance = TimeSpan.FromSeconds(20);

    /// <summary>Gets the editability of a post owned by the authenticated account.</summary>
    /// <param name="uri">The DID-based AT URI of the post.</param>
    /// <param name="cancellationToken">A token that can cancel the lookup.</param>
    /// <returns>A point-in-time comparison of the repository and AppView records.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="uri"/> does not identify a post in the authenticated account's repository.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent does not have credentials that identify an account.</exception>
    /// <remarks><para>The result cannot guarantee that a subsequent edit will be indexed.</para></remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "The overloads have distinct required argument types.")]
    public async Task<AtProtoHttpResult<PostEditStatus>> GetPostEditStatus(AtUri uri, CancellationToken cancellationToken = default)
    {
        (Did repo, RecordKey key, AccessCredentials credentials) = GetOwnedPostTarget(uri);
        (AtProtoHttpResult<AtProtoRepositoryRecord> record, AtProtoHttpResult<IReadOnlyCollection<PostView>> views, DateTimeOffset serverTime) =
            await FetchPostEditState(uri: uri, repo: repo, key: key, credentials: credentials, cancellationToken: cancellationToken).ConfigureAwait(false);

        return EvaluatePostEditState(uri, record, views, serverTime);
    }

    /// <summary>Gets the editability of a specific version of a post owned by the authenticated account.</summary>
    /// <param name="post">The post URI and expected current CID.</param>
    /// <param name="cancellationToken">A token that can cancel the lookup.</param>
    /// <returns>A point-in-time comparison, or an invalid swap error if the record is no longer current.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="post"/> is <see langword="null"/>.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent does not have credentials that identify an account.</exception>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "The overloads have distinct required argument types.")]
    public async Task<AtProtoHttpResult<PostEditStatus>> GetPostEditStatus(StrongReference post, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);
        AtProtoHttpResult<PostEditStatus> status = await GetPostEditStatus(post.Uri, cancellationToken).ConfigureAwait(false);
        if (status.Succeeded && status.Result.RecordCid is Cid cid && cid != post.Cid)
        {
            return StalePostEditResult<PostEditStatus>();
        }

        return status;
    }

    /// <summary>Edits the text of a post owned by the authenticated account.</summary>
    /// <param name="uri">The DID-based AT URI of the post.</param>
    /// <param name="text">The replacement post text.</param>
    /// <param name="verifyWithAppView"><see langword="true" /> to check the AppView before writing; otherwise, <see langword="false" />.</param>
    /// <param name="cancellationToken">A token that can cancel the edit.</param>
    /// <returns>The repository write result, which does not guarantee AppView acceptance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> or <paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent does not have credentials that identify an account.</exception>
    /// <remarks><para>When <paramref name="verifyWithAppView"/> is <see langword="false" />, the five-minute deadline is estimated locally from the post's <c>createdAt</c>. This best-effort check cannot guarantee that the request reaches the repository before its edit deadline.</para></remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "The overloads have distinct required argument types.")]
    public Task<AtProtoHttpResult<PutRecordResult>> EditPost(
        AtUri uri,
        string text,
        bool verifyWithAppView = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);

        return EditPost(uri: uri, edit: post => post.Text = text, verifyWithAppView: verifyWithAppView, cancellationToken: cancellationToken);
    }

    /// <summary>Applies changes to the current version of a post owned by the authenticated account.</summary>
    /// <param name="uri">The DID-based AT URI of the post.</param>
    /// <param name="edit">The action that changes the post.</param>
    /// <param name="verifyWithAppView"><see langword="true" /> to check the AppView before writing; otherwise, <see langword="false" />.</param>
    /// <param name="extractFacets"><see langword="true" /> to re-extract facets when only text changed; otherwise, <see langword="false" />.</param>
    /// <param name="cancellationToken">A token that can cancel the edit.</param>
    /// <returns>The repository write result, which does not guarantee AppView acceptance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> or <paramref name="edit"/> is <see langword="null"/>.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent does not have credentials that identify an account.</exception>
    /// <remarks><para>When <paramref name="verifyWithAppView"/> is <see langword="false" />, the five-minute deadline is estimated locally from the post's <c>createdAt</c>. This best-effort check cannot guarantee that the request reaches the repository before its edit deadline.</para></remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "The overloads have distinct required argument types.")]
    public Task<AtProtoHttpResult<PutRecordResult>> EditPost(
        AtUri uri,
        Action<Post> edit,
        bool verifyWithAppView = false,
        bool extractFacets = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);

        return EditPostCore(
            uri: uri,
            expectedCid: null,
            replacement: null,
            edit: edit,
            verifyWithAppView: verifyWithAppView,
            extractFacets: extractFacets,
            cancellationToken: cancellationToken);
    }

    /// <summary>Edits the text of a specific version of a post owned by the authenticated account.</summary>
    /// <param name="post">The post URI and expected current CID.</param>
    /// <param name="text">The replacement post text.</param>
    /// <param name="verifyWithAppView"><see langword="true" /> to check the AppView before writing; otherwise, <see langword="false" />.</param>
    /// <param name="cancellationToken">A token that can cancel the edit.</param>
    /// <returns>The repository write result, which does not guarantee AppView acceptance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="post"/> or <paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent does not have credentials that identify an account.</exception>
    /// <remarks><para>When <paramref name="verifyWithAppView"/> is <see langword="false" />, the five-minute deadline is estimated locally from the post's <c>createdAt</c>. This best-effort check cannot guarantee that the request reaches the repository before its edit deadline.</para></remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "The overloads have distinct required argument types.")]
    public Task<AtProtoHttpResult<PutRecordResult>> EditPost(
        StrongReference post,
        string text,
        bool verifyWithAppView = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);

        return EditPost(post: post, edit: value => value.Text = text, verifyWithAppView: verifyWithAppView, cancellationToken: cancellationToken);
    }

    /// <summary>Applies changes to a specific version of a post owned by the authenticated account.</summary>
    /// <param name="post">The post URI and expected current CID.</param>
    /// <param name="edit">The action that changes the post.</param>
    /// <param name="verifyWithAppView"><see langword="true" /> to check the AppView before writing; otherwise, <see langword="false" />.</param>
    /// <param name="extractFacets"><see langword="true" /> to re-extract facets when only text changed; otherwise, <see langword="false" />.</param>
    /// <param name="cancellationToken">A token that can cancel the edit.</param>
    /// <returns>The repository write result, which does not guarantee AppView acceptance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="post"/> or <paramref name="edit"/> is <see langword="null"/>.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent does not have credentials that identify an account.</exception>
    /// <remarks><para>When <paramref name="verifyWithAppView"/> is <see langword="false" />, the five-minute deadline is estimated locally from the post's <c>createdAt</c>. This best-effort check cannot guarantee that the request reaches the repository before its edit deadline.</para></remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "The overloads have distinct required argument types.")]
    public Task<AtProtoHttpResult<PutRecordResult>> EditPost(
        StrongReference post,
        Action<Post> edit,
        bool verifyWithAppView = false,
        bool extractFacets = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(edit);

        return EditPostCore(
            uri: post.Uri,
            expectedCid: post.Cid,
            replacement: null,
            edit: edit,
            verifyWithAppView: verifyWithAppView,
            extractFacets: extractFacets,
            cancellationToken: cancellationToken);
    }

    /// <summary>Edits a post fetched from the authenticated account's repository.</summary>
    /// <param name="record">The fetched post with the desired changes applied, still carrying its original CID.</param>
    /// <param name="verifyWithAppView"><see langword="true" /> to check the AppView before writing; otherwise, <see langword="false" />.</param>
    /// <param name="extractFacets"><see langword="true" /> to re-extract facets when only text changed; otherwise, <see langword="false" />.</param>
    /// <param name="cancellationToken">A token that can cancel the edit.</param>
    /// <returns>The repository write result, which does not guarantee AppView acceptance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="record"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="record"/> does not carry its original CID.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent does not have credentials that identify an account.</exception>
    /// <remarks><para>When <paramref name="verifyWithAppView"/> is <see langword="false" />, the five-minute deadline is estimated locally from the post's <c>createdAt</c>. This best-effort check cannot guarantee that the request reaches the repository before its edit deadline.</para></remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "The overloads have distinct required argument types.")]
    public Task<AtProtoHttpResult<PutRecordResult>> EditPost(
        AtProtoRepositoryRecord<Post> record,
        bool verifyWithAppView = false,
        bool extractFacets = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!record.HasCid)
        {
            throw new ArgumentException("The original post CID is required.", nameof(record));
        }

        Cid cid = record.Cid;
        return EditPostCore(
            uri: record.Uri,
            expectedCid: cid,
            replacement: record.Value,
            edit: null,
            verifyWithAppView: verifyWithAppView,
            extractFacets: extractFacets,
            cancellationToken: cancellationToken);
    }

    /// <summary>Binds a DID-based post URI to one snapshot of the account credentials.</summary>
    private (Did Repo, RecordKey Key, AccessCredentials Credentials) GetOwnedPostTarget(AtUri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        AccessCredentials? credentials = Credentials;
        if (credentials?.Did is not Did accountDid)
        {
            throw new AuthenticationRequiredException();
        }

        if (uri.IsSpaceUri || uri.Repo is not Did repo || repo != accountDid || uri.Collection != CollectionNsid.Post || uri.RecordKey is not RecordKey key)
        {
            throw new ArgumentException("The URI must identify a post in the authenticated account's repository.", nameof(uri));
        }

        return (repo, key, credentials);
    }

    /// <summary>Fetches the current PDS record and the AppView snapshot without serializing the lookups.</summary>
    private async Task<(AtProtoHttpResult<AtProtoRepositoryRecord> Record, AtProtoHttpResult<IReadOnlyCollection<PostView>> Views, DateTimeOffset ServerTime)> FetchPostEditState(
        AtUri uri,
        Did repo,
        RecordKey key,
        AccessCredentials credentials,
        CancellationToken cancellationToken)
    {
        Task<AtProtoHttpResult<AtProtoRepositoryRecord>> recordTask =
            FetchPostForEdit(repo: repo, key: key, credentials: credentials, cancellationToken: cancellationToken);
        Task<(AtProtoHttpResult<IReadOnlyCollection<PostView>> Views, long Receipt)> viewTask = FetchAppViewForEdit(uri, credentials, cancellationToken);
        await Task.WhenAll(recordTask, viewTask).ConfigureAwait(false);
        (AtProtoHttpResult<IReadOnlyCollection<PostView>> views, long requestStarted) = await viewTask.ConfigureAwait(false);
        AtProtoHttpResult<AtProtoRepositoryRecord> record = await recordTask.ConfigureAwait(false);
        DateTimeOffset serverTime = views.HttpResponseHeaders?.Date is DateTimeOffset date
            ? date + RecordTimeProvider.GetElapsedTime(requestStarted)
            : RecordTimeProvider.GetUtcNow();

        return (record, views, serverTime);
    }

    /// <summary>Fetches the latest record from the authenticated PDS with its original JSON values.</summary>
    private Task<AtProtoHttpResult<AtProtoRepositoryRecord>> FetchPostForEdit(
        Did repo,
        RecordKey key,
        AccessCredentials credentials,
        CancellationToken cancellationToken) =>
        AtProtoServer.GetRecord(
            repo: repo,
            collection: CollectionNsid.Post,
            rKey: key,
            cid: null,
            service: credentials.Service,
            accessCredentials: credentials,
            httpClient: HttpClient,
            onCredentialsUpdated: InternalOnCredentialsUpdatedCallBack,
            loggerFactory: LoggerFactory,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken);

    /// <summary>Records when the AppView request starts so response time includes the lookup duration.</summary>
    private async Task<(AtProtoHttpResult<IReadOnlyCollection<PostView>> Views, long RequestStarted)> FetchAppViewForEdit(
        AtUri uri,
        AccessCredentials credentials,
        CancellationToken cancellationToken)
    {
        long requestStarted = RecordTimeProvider.GetTimestamp();
        AtProtoHttpResult<IReadOnlyCollection<PostView>> views = await BlueskyServer.GetPosts(
            uris: [uri],
            service: credentials.Service,
            accessCredentials: credentials,
            httpClient: HttpClient,
            onCredentialsUpdated: InternalOnCredentialsUpdatedCallBack,
            loggerFactory: LoggerFactory,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return (views, requestStarted);
    }

    /// <summary>Evaluates AppView eligibility only when both services agree on the current record.</summary>
    private static AtProtoHttpResult<PostEditStatus> EvaluatePostEditState(
        AtUri uri,
        AtProtoHttpResult<AtProtoRepositoryRecord> record,
        AtProtoHttpResult<IReadOnlyCollection<PostView>> views,
        DateTimeOffset serverTime)
    {
        if (!record.Succeeded && record.AtErrorDetail is not RecordNotFound)
        {
            return CopyPostEditFailure<PostEditStatus, AtProtoRepositoryRecord>(record);
        }

        if (!views.Succeeded)
        {
            return CopyPostEditFailure<PostEditStatus, IReadOnlyCollection<PostView>>(views);
        }

        PostView? view = views.Result.FirstOrDefault(post => post.Uri == uri);
        Cid? cid = record.Result is { HasCid: true } currentRecord ? currentRecord.Cid : null;
        PostEditabilityState state = (record.AtErrorDetail, cid, view) switch
        {
            (RecordNotFound, _, _) => PostEditabilityState.NotFound,
            (_, null, _) => PostEditabilityState.Unknown,
            (_, _, null) => PostEditabilityState.NotIndexed,
            _ when view.Cid != cid => PostEditabilityState.CidMismatch,
            _ when view.EditedAt.HasValue => PostEditabilityState.AlreadyEdited,
            _ when serverTime > view.IndexedAt.AddMinutes(5) => PostEditabilityState.WindowExpired,
            _ when view.IndexedAt.AddMinutes(5) - serverTime <= s_postEditIndexingAllowance => PostEditabilityState.InsufficientTime,
            _ => PostEditabilityState.Editable
        };

        return new(
            new PostEditStatus(uri: uri, state: state, recordCid: cid, view: view, serverTime: serverTime),
            views.StatusCode,
            views.HttpResponseHeaders,
            rateLimit: views.RateLimit);
    }

    /// <summary>Verifies the baseline and writes only the intended changes to the original wire record.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "AtProtoRecord and its JSON extension data are registered in the source generation context.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "AtProtoRecord and its JSON extension data are registered in the source generation context.")]
    private async Task<AtProtoHttpResult<PutRecordResult>> EditPostCore(
        AtUri uri,
        Cid? expectedCid,
        Post? replacement,
        Action<Post>? edit,
        bool verifyWithAppView,
        bool extractFacets,
        CancellationToken cancellationToken)
    {
        (Did repo, RecordKey key, AccessCredentials credentials) = GetOwnedPostTarget(uri);
        AtProtoHttpResult<AtProtoRepositoryRecord> record;
        DateTimeOffset? verifiedDeadline = null;
        DateTimeOffset verifiedTime = default;
        long verifiedTimestamp = 0;
        if (verifyWithAppView)
        {
            (record, AtProtoHttpResult<IReadOnlyCollection<PostView>> views, DateTimeOffset serverTime) =
                await FetchPostEditState(uri: uri, repo: repo, key: key, credentials: credentials, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (expectedCid is not null &&
                record.Result is { HasCid: true } currentRecord &&
                currentRecord.Cid != expectedCid)
            {
                return StalePostEditResult<PutRecordResult>();
            }

            AtProtoHttpResult<PostEditStatus> status = EvaluatePostEditState(uri, record, views, serverTime);
            if (!status.Succeeded)
            {
                return CopyPostEditFailure<PutRecordResult, PostEditStatus>(status);
            }

            if (status.Result.State != PostEditabilityState.Editable)
            {
                return status.Result.State switch
                {
                    PostEditabilityState.AlreadyEdited => RejectPostEdit(PostEditLimitReachedError.ErrorTitle, "The AppView has already indexed an edit."),
                    PostEditabilityState.WindowExpired => RejectPostEdit(PostEditWindowExpiredError.ErrorTitle, "The AppView edit deadline has passed."),
                    PostEditabilityState.InsufficientTime => RejectPostEdit(PostEditWindowExpiredError.ErrorTitle, "There is not enough time before the AppView deadline to submit a verified edit."),
                    PostEditabilityState.NotFound => CopyPostEditFailure<PutRecordResult, AtProtoRepositoryRecord>(record),
                    _ => new(null, HttpStatusCode.BadRequest, null, new PostEditStateUnknownError(
                        new(PostEditStateUnknownError.ErrorTitle, $"Cannot verify editability: {status.Result.State}."),
                        status.Result.State))
                };
            }

            verifiedDeadline = status.Result.EditDeadline;
            verifiedTime = serverTime;
            verifiedTimestamp = RecordTimeProvider.GetTimestamp();
        }
        else
        {
            record = await FetchPostForEdit(repo: repo, key: key, credentials: credentials, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        if (!record.Succeeded)
        {
            return CopyPostEditFailure<PutRecordResult, AtProtoRepositoryRecord>(record);
        }

        if (!record.Result.HasCid || record.Result.Value is not JsonObject original || record.Result.Uri != uri)
        {
            return new(null, HttpStatusCode.BadGateway, record.HttpResponseHeaders, new("InvalidResponse", "The repository did not return the requested post and CID."), record.RateLimit);
        }

        Cid cid = record.Result.Cid;
        if (expectedCid is not null && expectedCid != cid)
        {
            return StalePostEditResult<PutRecordResult>();
        }

        JsonTypeInfo<Post> postType = (JsonTypeInfo<Post>)BlueskyServer.BlueskyJsonSerializerOptions.GetTypeInfo(typeof(Post));
        Post baseline;
        try
        {
            baseline = original.Deserialize(postType) ?? throw new JsonException("The repository record was not a post.");
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            return new(null, HttpStatusCode.BadGateway, record.HttpResponseHeaders, new("InvalidResponse", "The repository record could not be decoded as a post."), record.RateLimit);
        }

        string originalText = baseline.Text ?? string.Empty;
        if (!verifyWithAppView && RecordTimeProvider.GetUtcNow() > baseline.CreatedAt.AddMinutes(5))
        {
            return RejectPostEdit(PostEditWindowExpiredError.ErrorTitle, "The estimated edit deadline based on the post creation time has passed.");
        }

        JsonObject before = ProjectPost(baseline, postType);
        if (replacement is null)
        {
            replacement = baseline;
            edit?.Invoke(replacement);
        }

        JsonObject after = ProjectPost(replacement, postType);
        if (!JsonNode.DeepEquals(before["text"], after["text"]) &&
            replacement.Text is { } updatedText &&
            (updatedText.GetUtf8Length() > Maximum.PostLengthInBytes ||
                updatedText.GetGraphemeLength() > Maximum.PostLengthInGraphemes))
        {
            return RejectPostEdit(
                InvalidPostEditError.ErrorTitle,
                $"Text must not exceed {Maximum.PostLengthInBytes} UTF-8 bytes or {Maximum.PostLengthInGraphemes} graphemes.");
        }

        if (extractFacets && !JsonNode.DeepEquals(before["text"], after["text"]) && JsonNode.DeepEquals(before["facets"], after["facets"]))
        {
            IList<Facet> facets = await FacetExtractor.ExtractFacets(replacement.Text ?? string.Empty, cancellationToken: cancellationToken).ConfigureAwait(false);
            List<Facet>? preservedFacets = PreserveExistingFacetTargets(baseline, originalText, replacement.Text ?? string.Empty, facets);
            if (preservedFacets is null)
            {
                return RejectPostEdit(
                    InvalidPostEditError.ErrorTitle,
                    "Text with an existing link, mention or tag must remain present exactly once when editing a post so its facet target can be preserved.");
            }

            if (preservedFacets.Count == 0)
            {
                after.Remove("facets");
            }
            else
            {
                after["facets"] = JsonSerializer.SerializeToNode(
                    preservedFacets,
                    (JsonTypeInfo<List<Facet>>)BlueskyServer.BlueskyJsonSerializerOptions.GetTypeInfo(typeof(List<Facet>)));
            }
        }

        JsonObject updated = (JsonObject)original.DeepClone();
        if (!PostEditPatch.IsAllowed(before, after))
        {
            return RejectPostEdit(InvalidPostEditError.ErrorTitle, "Bluesky edits cannot change fields other than text, languages, facet positions, alt text and added self-labels.");
        }

        PostEditPatch.Apply(before, after, updated);
        if (!PostEditPatch.IsAllowed(original, updated) || JsonNode.DeepEquals(original, updated))
        {
            return RejectPostEdit(InvalidPostEditError.ErrorTitle, "The edit has no changes or changes fields the AppView does not allow.");
        }

        try
        {
            Post validated = updated.Deserialize(postType) ?? throw new JsonException("The edited post could not be deserialized.");
            ValidationResult? invalid = ((IRecordValidatable)validated).ValidateRecord().FirstOrDefault();
            if (invalid is not null)
            {
                return RejectPostEdit(InvalidPostEditError.ErrorTitle, invalid.ErrorMessage ?? "The edited post is invalid.");
            }
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            return RejectPostEdit(InvalidPostEditError.ErrorTitle, "The edited post is invalid.");
        }

        AtProtoRecord wireRecord = new()
        {
            ExtensionData = updated.ToDictionary(property => property.Key, property => JsonSerializer.SerializeToElement(
                property.Value, SourceGenerationContext.Default.JsonNode))
        };

        if (verifiedDeadline is DateTimeOffset deadline &&
            deadline - verifiedTime - RecordTimeProvider.GetElapsedTime(verifiedTimestamp) <= s_postEditIndexingAllowance)
        {
            return RejectPostEdit(PostEditWindowExpiredError.ErrorTitle, "There is not enough time before the AppView deadline to submit a verified edit.");
        }

        if (!verifyWithAppView && RecordTimeProvider.GetUtcNow() > baseline.CreatedAt.AddMinutes(5))
        {
            return RejectPostEdit(PostEditWindowExpiredError.ErrorTitle, "The estimated edit deadline based on the post creation time has passed.");
        }

        AccessCredentials? writeCredentials = Credentials;
        if (writeCredentials is null || writeCredentials.Did != repo || writeCredentials.Service != credentials.Service)
        {
            throw new AuthenticationRequiredException("The account or its service changed during the post edit.");
        }

        return await AtProtoServer.PutRecord(
            record: wireRecord,
            jsonSerializerOptions: BlueskyServer.BlueskyJsonSerializerOptions,
            collection: CollectionNsid.Post,
            creator: repo,
            rKey: key,
            validate: true,
            swapCommit: null,
            swapRecord: cid,
            service: writeCredentials.Service,
            accessCredentials: writeCredentials,
            httpClient: HttpClient,
            onCredentialsUpdated: InternalOnCredentialsUpdatedCallBack,
            loggerFactory: LoggerFactory,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Serializes a post for change detection, not for submission to the repository.</summary>
    private static JsonObject ProjectPost(Post post, JsonTypeInfo<Post> postType) =>
        JsonSerializer.SerializeToNode(post, postType) as JsonObject ?? throw new JsonException("The post did not serialize as an object.");

    /// <summary>Moves existing facets to uniquely matching display text without changing their targets or order.</summary>
    private static List<Facet>? PreserveExistingFacetTargets(Post baseline, string originalText, string updatedText, IList<Facet> extractedFacets)
    {
        if (baseline.Facets is not { Count: > 0 })
        {
            return [.. extractedFacets];
        }

        List<Facet> existingTargetFacets = [.. baseline.Facets
            .Where(facet => facet.Features.Any(feature => feature is LinkFacetFeature or MentionFacetFeature or TagFacetFeature))];
        if (existingTargetFacets.Count == 0)
        {
            return [.. extractedFacets];
        }

        byte[] originalTextBytes = Encoding.UTF8.GetBytes(originalText);
        List<Facet> facets = [.. extractedFacets];
        List<Facet> preservedFacets = [];
        foreach (Facet originalFacet in existingTargetFacets)
        {
            if (originalFacet.Index.ByteStart < 0 ||
                originalFacet.Index.ByteStart > int.MaxValue ||
                originalFacet.Index.ByteEnd > originalTextBytes.Length ||
                originalFacet.Index.ByteEnd <= originalFacet.Index.ByteStart)
            {
                return null;
            }

            int byteStart = (int)originalFacet.Index.ByteStart;
            int byteLength = (int)(originalFacet.Index.ByteEnd - originalFacet.Index.ByteStart);
            string displayText = Encoding.UTF8.GetString(originalTextBytes, byteStart, byteLength);
            if (displayText.Length == 0 || Encoding.UTF8.GetByteCount(displayText) != byteLength)
            {
                return null;
            }

            int characterStart = updatedText.IndexOf(displayText, StringComparison.Ordinal);
            if (characterStart < 0 || updatedText.LastIndexOf(displayText, StringComparison.Ordinal) != characterStart)
            {
                return null;
            }

            ByteSlice index = new(
                updatedText.GetUtf8BytePosition(characterStart),
                updatedText.GetUtf8BytePosition(characterStart + displayText.Length));
            facets.RemoveAll(facet => facet.Index.ByteStart < index.ByteEnd && index.ByteStart < facet.Index.ByteEnd);
            preservedFacets.Add(originalFacet with { Index = index });
        }

        preservedFacets.AddRange(facets);
        return preservedFacets;
    }

    /// <summary>Preserves the HTTP details of a failed lookup when returning a different result type.</summary>
    private static AtProtoHttpResult<TResult> CopyPostEditFailure<TResult, TSource>(AtProtoHttpResult<TSource> source)
        where TResult : class
        where TSource : class =>
        new(null, source.StatusCode, source.HttpResponseHeaders, source.AtErrorDetail, source.RateLimit);

    /// <summary>Rejects an edit or status request pinned to a record version that is no longer current.</summary>
    private static AtProtoHttpResult<TResult> StalePostEditResult<TResult>() where TResult : class =>
        new(null, HttpStatusCode.BadRequest, null, new InvalidSwap(new("InvalidSwap", "The post changed since it was fetched.")));

    /// <summary>Returns a rejected edit without issuing a repository write.</summary>
    private static AtProtoHttpResult<PutRecordResult> RejectPostEdit(string error, string message) =>
        new(null, HttpStatusCode.BadRequest, null, BlueskyError.Map(new(error, message)));
}
