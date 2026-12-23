// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;

using idunno.AtProto;
using idunno.Bluesky.Labeler.Issuance;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;

namespace idunno.Bluesky.Labeler.Test;

/// <summary>Verifies record-version resolution against account servers that cannot serve a requested CID.</summary>
public class LabelTargetResolverTests
{
    private const string OtherCid = "bafyreievgu2ty7qbiaaom5zhmkznsnajuzideek3lo7e65dwqlrvrxnmo4";

    private static readonly AtUri s_post = new($"at://{TargetResolutionHandler.SubjectDid}/app.bsky.feed.post/post-key");

    [Fact]
    public async Task VersionedLookupRejectionFallsBackToCurrentRecordWithMatchingCid()
    {
        TargetResolutionHandler handler = new() { RejectVersionedRecordLookups = true };
        using HttpClient httpClient = new(handler);
        using FakeLoggerProvider provider = new();
        using LoggerFactory loggerFactory = new([provider]);
        LabelTargetResolver resolver = new(httpClient, loggerFactory);
        LabelTarget target = LabelTarget.Record(s_post, new Cid(TargetResolutionHandler.RecordCid));

        LabelServiceResult<LabelTarget> result = await resolver.ResolveAsync(target, TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(target.Cid, result.Result.Cid);
        Assert.Equal(s_post, result.Result.RecordUri);
        Assert.Equal(2, handler.RecordQueries.Count);
        Assert.Equal(target.Cid!.ToString(), handler.RecordQueries[0]["cid"]);
        Assert.False(handler.RecordQueries[1].ContainsKey("cid"));
        Assert.Contains(
            provider.Collector.GetSnapshot(),
            record => record.Id.Id == 2 && record.Category == typeof(LabelTargetResolver).FullName);
    }

    [Fact]
    public async Task VersionedLookupRejectionDoesNotAcceptADifferentCurrentVersion()
    {
        TargetResolutionHandler handler = new() { RejectVersionedRecordLookups = true, Cid = OtherCid };
        using HttpClient httpClient = new(handler);
        LabelTargetResolver resolver = new(httpClient, NullLoggerFactory.Instance);

        LabelServiceResult<LabelTarget> result = await resolver.ResolveAsync(
            LabelTarget.Record(s_post, new Cid(TargetResolutionHandler.RecordCid)),
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(LabelServiceErrorCode.CidMismatch, result.Error!.Code);
        Assert.Equal(2, handler.RecordQueries.Count);
    }

    [Fact]
    public async Task VersionedLookupRejectionStillAcceptsAnIndexedHistoricalVersion()
    {
        TargetResolutionHandler handler = new() { RejectVersionedRecordLookups = true, Cid = OtherCid };
        using HttpClient httpClient = new(handler);
        Cid requested = new(TargetResolutionHandler.RecordCid);
        LabelTargetResolver resolver = new(
            httpClient,
            NullLoggerFactory.Instance,
            (uri, cid, _) => Task.FromResult(uri == s_post && cid == requested));

        LabelServiceResult<LabelTarget> result = await resolver.ResolveAsync(
            LabelTarget.Record(s_post, requested),
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(requested, result.Result.Cid);
    }

    [Fact]
    public async Task VersionedLookupRejectionReportsAnAbsentCurrentRecordAsNotFound()
    {
        TargetResolutionHandler handler = new() { RejectVersionedRecordLookups = true, RecordNotFound = true };
        using HttpClient httpClient = new(handler);
        LabelTargetResolver resolver = new(httpClient, NullLoggerFactory.Instance);

        LabelServiceResult<LabelTarget> result = await resolver.ResolveAsync(
            LabelTarget.Record(s_post, new Cid(TargetResolutionHandler.RecordCid)),
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(LabelServiceErrorCode.TargetNotFound, result.Error!.Code);
        Assert.Equal(2, handler.RecordQueries.Count);
    }

    [Theory]
    [InlineData(true, HttpStatusCode.BadRequest, "InvalidRequest", 2, LabelServiceErrorCode.TargetResolutionFailed)]
    [InlineData(false, HttpStatusCode.BadRequest, "InvalidRequest", 1, LabelServiceErrorCode.TargetResolutionFailed)]
    [InlineData(true, HttpStatusCode.BadRequest, "InvalidSwap", 1, LabelServiceErrorCode.TargetResolutionFailed)]
    [InlineData(true, HttpStatusCode.InternalServerError, "InvalidRequest", 1, LabelServiceErrorCode.TargetResolutionFailed)]
    [InlineData(true, HttpStatusCode.BadRequest, "RecordNotFound", 1, LabelServiceErrorCode.TargetNotFound)]
    public async Task OnlyAVersionedInvalidRequestTriggersTheUnversionedLookup(
        bool pinned,
        HttpStatusCode status,
        string error,
        int expectedLookups,
        LabelServiceErrorCode expectedCode)
    {
        TargetResolutionHandler handler = new() { RecordErrorStatus = status, RecordError = error };
        using HttpClient httpClient = new(handler);
        LabelTargetResolver resolver = new(httpClient, NullLoggerFactory.Instance);
        LabelTarget target = pinned ? LabelTarget.Record(s_post, new Cid(TargetResolutionHandler.RecordCid)) : LabelTarget.Record(s_post);

        LabelServiceResult<LabelTarget> result = await resolver.ResolveAsync(target, TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(expectedCode, result.Error!.Code);
        Assert.Equal(status, result.Error.StatusCode);
        Assert.Equal(expectedLookups, handler.RecordQueries.Count);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.NotFound, LabelServiceErrorCode.TargetAccountDeleted)]
    [InlineData(false, HttpStatusCode.Gone, LabelServiceErrorCode.TargetAccountDeleted)]
    [InlineData(false, HttpStatusCode.ServiceUnavailable, LabelServiceErrorCode.TargetResolutionFailed)]
    [InlineData(true, HttpStatusCode.Gone, LabelServiceErrorCode.TargetAccountDeleted)]
    [InlineData(true, HttpStatusCode.TooManyRequests, LabelServiceErrorCode.TargetResolutionFailed)]
    public async Task OnlyAnUnregisteredOrTombstonedPlcDidIsADeletedAccount(
        bool record,
        HttpStatusCode directoryStatus,
        LabelServiceErrorCode expectedCode)
    {
        TargetResolutionHandler handler = new() { DirectoryStatus = directoryStatus };
        using HttpClient httpClient = new(handler);
        LabelTargetResolver resolver = new(httpClient, NullLoggerFactory.Instance);
        LabelTarget target = record
            ? LabelTarget.Record(s_post, new Cid(TargetResolutionHandler.RecordCid))
            : LabelTarget.Account(new Did(TargetResolutionHandler.SubjectDid));

        LabelServiceResult<LabelTarget> result = await resolver.ResolveAsync(target, TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(expectedCode, result.Error!.Code);
        Assert.Empty(handler.RecordQueries);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.BadRequest, """{"error":"RepoNotFound","message":"Could not find repo for DID: did:plc:label-test-subject"}""", LabelServiceErrorCode.TargetAccountDeleted)]
    [InlineData(true, HttpStatusCode.OK, """{"did":"did:plc:label-test-subject","active":false,"status":"deleted"}""", LabelServiceErrorCode.TargetAccountDeleted)]
    [InlineData(false, HttpStatusCode.OK, """{"did":"did:plc:label-test-subject","active":false,"status":"deactivated"}""", LabelServiceErrorCode.TargetAccountUnavailable)]
    [InlineData(true, HttpStatusCode.OK, """{"did":"did:plc:label-test-subject","active":false,"status":"takendown"}""", LabelServiceErrorCode.TargetAccountUnavailable)]
    [InlineData(false, HttpStatusCode.OK, """{"did":"did:plc:label-test-subject","active":false,"status":"suspended"}""", LabelServiceErrorCode.TargetAccountUnavailable)]
    [InlineData(false, HttpStatusCode.OK, """{"did":"did:plc:label-test-subject","active":false,"status":"desynchronized"}""", LabelServiceErrorCode.TargetResolutionFailed)]
    [InlineData(false, HttpStatusCode.OK, """{"did":"did:plc:label-test-subject","active":false,"status":"throttled"}""", LabelServiceErrorCode.TargetResolutionFailed)]
    [InlineData(false, HttpStatusCode.OK, """{"did":"did:plc:label-test-subject","active":false,"status":"archived"}""", LabelServiceErrorCode.TargetResolutionFailed)]
    [InlineData(false, HttpStatusCode.OK, """{"did":"did:plc:label-test-subject","active":true}""", LabelServiceErrorCode.TargetResolutionFailed)]
    [InlineData(false, HttpStatusCode.OK, """{"did":"did:plc:someone-else","active":false,"status":"deleted"}""", LabelServiceErrorCode.TargetResolutionFailed)]
    [InlineData(false, HttpStatusCode.ServiceUnavailable, """{"error":"RepoNotFound"}""", LabelServiceErrorCode.TargetResolutionFailed)]
    [InlineData(false, HttpStatusCode.OK, "not json", LabelServiceErrorCode.TargetResolutionFailed)]
    public async Task RepositoryStatusClassifiesAGenericRecordRefusal(
        bool pinned,
        HttpStatusCode repoStatusCode,
        string repoStatusBody,
        LabelServiceErrorCode expectedCode)
    {
        TargetResolutionHandler handler = new()
        {
            RecordErrorStatus = HttpStatusCode.BadRequest,
            RecordError = "InvalidRequest",
            RepoStatusCode = repoStatusCode,
            RepoStatusBody = repoStatusBody
        };
        using HttpClient httpClient = new(handler);
        LabelTargetResolver resolver = new(httpClient, NullLoggerFactory.Instance);
        LabelTarget target = pinned ? LabelTarget.Record(s_post, new Cid(TargetResolutionHandler.RecordCid)) : LabelTarget.Record(s_post);

        LabelServiceResult<LabelTarget> result = await resolver.ResolveAsync(target, TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(expectedCode, result.Error!.Code);
        Assert.Equal(HttpStatusCode.BadRequest, result.Error.StatusCode);
        Assert.Equal("InvalidRequest", result.Error.AtErrorDetail?.Error);
        Assert.Equal(1, handler.RepoStatusRequests);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "InvalidRequest", LabelServiceErrorCode.TargetResolutionFailed)]
    [InlineData(HttpStatusCode.BadRequest, "RecordNotFound", LabelServiceErrorCode.TargetNotFound)]
    [InlineData(HttpStatusCode.NotFound, "NotFound", LabelServiceErrorCode.TargetNotFound)]
    public async Task AbsenceAndServerErrorsDoNotCheckRepositoryStatus(
        HttpStatusCode status,
        string error,
        LabelServiceErrorCode expectedCode)
    {
        TargetResolutionHandler handler = new()
        {
            RecordErrorStatus = status,
            RecordError = error,
            RepoStatusBody = """{"did":"did:plc:label-test-subject","active":false,"status":"deleted"}"""
        };
        using HttpClient httpClient = new(handler);
        LabelTargetResolver resolver = new(httpClient, NullLoggerFactory.Instance);

        LabelServiceResult<LabelTarget> result = await resolver.ResolveAsync(LabelTarget.Record(s_post), TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(expectedCode, result.Error!.Code);
        Assert.Equal(0, handler.RepoStatusRequests);
    }

    [Fact]
    public async Task AccountTargetsDoNotCheckRepositoryStatus()
    {
        TargetResolutionHandler handler = new()
        {
            RepoStatusBody = """{"did":"did:plc:label-test-subject","active":false,"status":"takendown"}"""
        };
        using HttpClient httpClient = new(handler);
        LabelTargetResolver resolver = new(httpClient, NullLoggerFactory.Instance);

        LabelServiceResult<LabelTarget> result = await resolver.ResolveAsync(
            LabelTarget.Account(new Did(TargetResolutionHandler.SubjectDid)),
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(0, handler.RepoStatusRequests);
    }
}
