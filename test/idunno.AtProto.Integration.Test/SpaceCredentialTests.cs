// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using idunno.AtProto.Authentication;
using idunno.AtProto.Repo;
using idunno.AtProto.Space;
using idunno.AtProto.Space.Models;
using idunno.AtProto.Sync;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Time.Testing;

namespace idunno.AtProto.Integration.Test;

public class SpaceCredentialTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DelegationsCanBeHandedOffWithoutSharingAccountCredentials(bool bindIssuer)
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent account = fixture.CreateAgent(true);
        using AtProtoAgent daemon = fixture.CreateAgent(false);
        using SpaceDelegationToken original = Assert.IsType<SpaceDelegationToken>((await account.GetSpaceDelegationToken(
            s_space,
            cancellationToken: TestContext.Current.CancellationToken)).Result);

        string wireToken = original.Export();
        Assert.True(original.IsUsed);
        Assert.Throws<InvalidOperationException>(() => original.Export());
        using SpaceDelegationToken imported = await daemon.ImportSpaceDelegationToken(
            space: s_space,
            token: wireToken,
            issuer: bindIssuer ? s_user : null,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(s_user, imported.Issuer);
        Assert.Equal(s_space, imported.Space);
        AtProtoHttpResult<SpaceCredential> result = await daemon.AuthorizeSpaceSync(
            space: s_space,
            delegationToken: imported,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Succeeded);
        using SpaceCredential credential = result.Result;
        Assert.True(imported.IsUsed);
        Assert.True(fixture.DelegationProvided);
        Assert.False(daemon.HasCredentials);
    }

    [Theory]
    [InlineData("delegation-audience", "BadJwtAudience")]
    [InlineData("delegation-binding", "BadJwtCnf")]
    [InlineData("issuer", "BadJwtIss")]
    [InlineData("space", "BadJwtSub")]
    [InlineData("expired", "JwtExpired")]
    [InlineData("type", "BadJwtType")]
    [InlineData("signature", "BadJwtSignature")]
    public async Task ImportedDelegationsMustPassTheSameVerificationAsPdsResponses(string mutation, string code)
    {
        using MetricCollector<long> failures = new(SpaceMetrics.Default.VerificationFailures);
        using SpaceTestServer fixture = new() { TokenMutation = mutation == "type" ? null : mutation };
        using SpaceTestServer otherIssuer = new();
        using AtProtoAgent daemon = fixture.CreateAgent(false);
        string token = mutation switch
        {
            "type" => fixture.SignToken(new Did("did:key:unused")),
            "signature" => otherIssuer.SignToken(null),
            _ => fixture.SignToken(null)
        };
        if (mutation == "expired")
        {
            fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        SpaceTokenException exception = await Assert.ThrowsAsync<SpaceTokenException>(() => daemon.ImportSpaceDelegationToken(
            space: mutation == "space" ? new SpaceAtUri("at:space/did:plc:owner/app.bsky.bookmark/other") : s_space,
            token: token,
            issuer: mutation == "issuer" ? s_author : null,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(code, exception.Code);
        Assert.Equal(0, fixture.Authorizations);
        Assert.Contains(failures.GetMeasurementSnapshot(), failure =>
            failure.Value == 1 &&
            failure.Tags.Any(tag => tag.Key == "operation" && Equals(tag.Value, "import_delegation_token")) &&
            failure.Tags.Any(tag => tag.Key == "code" && Equals(tag.Value, code)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-jwt")]
    [InlineData("a.e30.c")]
    [InlineData("a.W10.c")]
    public async Task ImportRejectsMalformedProofsBeforeDidResolution(string token)
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent daemon = fixture.CreateAgent(false);

        await Assert.ThrowsAsync<SpaceTokenException>(() => daemon.ImportSpaceDelegationToken(
            space: s_space,
            token: token,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.Requests);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    public async Task ExternalAuthorizationRenewsPairedProofsWithoutUsingTheAgentsAccount(int rejections, int initialProofs)
    {
        using SpaceTestServer fixture = new() { RejectSpaceCredentialRequests = rejections };
        using AtProtoAgent daemon = fixture.CreateAgent(false);
        daemon.Credentials = new AccessCredentials(
            service: TestServerBuilder.DefaultUri,
            authenticationType: AuthenticationType.UsernamePassword,
            accessToken: JwtBuilder.CreateJwt(s_author, timeProvider: fixture.Clock),
            refreshToken: "refresh",
            did: s_author);
        List<SpaceDelegationToken> proofs = [];
        SpaceSessionOptions options = new()
        {
            AuthorizationProvider = async cancellationToken =>
            {
                SpaceDelegationToken delegation = await daemon.ImportSpaceDelegationToken(
                    space: s_space,
                    token: fixture.SignToken(null),
                    cancellationToken: cancellationToken);
                proofs.Add(delegation);
                return new SpaceAuthorizationProof(delegation, $"attestation-{proofs.Count}");
            }
        };
        await using SpaceSession session = daemon.BeginSpaceSession(s_space, options);

        Assert.True((await session.GetRecord(s_record, TestContext.Current.CancellationToken)).Succeeded);
        Assert.Equal(initialProofs, proofs.Count);
        Assert.Equal($"attestation-{initialProofs}", fixture.LastClientAttestation);
        Assert.All(proofs, proof => Assert.True(proof.IsDisposed));
        fixture.Clock.Advance(TimeSpan.FromMinutes(9));
        Assert.True((await session.GetRecord(s_record, TestContext.Current.CancellationToken)).Succeeded);
        Assert.Equal(initialProofs + 1, proofs.Count);
        Assert.Equal($"attestation-{proofs.Count}", fixture.LastClientAttestation);
        Assert.All(proofs, proof => Assert.True(proof.IsDisposed));
        Assert.Equal(proofs.Count, fixture.Authorizations);
        Assert.True(fixture.DelegationProvided);
    }

    [Fact]
    public async Task ExternalAuthorizationFailureNeverFallsBackToPublicOrAccountAuthorization()
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent daemon = fixture.CreateAgent(true);
        InvalidOperationException failure = new("The application has no eligible grant.");
        await using SpaceSession session = daemon.BeginSpaceSession(s_space, new SpaceSessionOptions
        {
            AuthorizationProvider = _ => Task.FromException<SpaceAuthorizationProof>(failure)
        });

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.ListWriters(cancellationToken: TestContext.Current.CancellationToken)));
        Assert.Equal(0, fixture.Requests);
    }

    [Fact]
    public async Task ExternalProofIsDisposedWhenTheAuthorityRefusesAuthorization()
    {
        using SpaceTestServer fixture = new() { ErrorEndpoint = "authorizeSpaceSync", Error = "AccountNotAuthorized" };
        using AtProtoAgent daemon = fixture.CreateAgent(false);
        SpaceDelegationToken proof = await daemon.ImportSpaceDelegationToken(
            space: s_space,
            token: fixture.SignToken(null),
            cancellationToken: TestContext.Current.CancellationToken);
        await using SpaceSession session = daemon.BeginSpaceSession(s_space, new SpaceSessionOptions
        {
            AuthorizationProvider = _ => Task.FromResult(new SpaceAuthorizationProof(proof))
        });

        AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>> result = await session.ListWriters(
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(result.Succeeded);
        Assert.Equal("AccountNotAuthorized", result.AtErrorDetail?.Error);
        Assert.True(proof.IsDisposed);
        Assert.Equal(1, fixture.Authorizations);
    }

    [Fact]
    public async Task CancellationAfterAnExternalHandoffStillDisposesTheProof()
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent daemon = fixture.CreateAgent(false);
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        SpaceDelegationToken proof = await daemon.ImportSpaceDelegationToken(
            space: s_space,
            token: fixture.SignToken(null),
            cancellationToken: cancellation.Token);
        await using SpaceSession session = daemon.BeginSpaceSession(s_space, new SpaceSessionOptions
        {
            AuthorizationProvider = _ =>
            {
                cancellation.Cancel();
                return Task.FromResult(new SpaceAuthorizationProof(proof));
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.ListWriters(cancellationToken: cancellation.Token));
        Assert.True(proof.IsDisposed);
        Assert.Equal(0, fixture.Authorizations);
    }

    [Fact]
    public void ExternalAuthorizationCannotBeCombinedWithAnIndependentAttestationProvider()
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent daemon = fixture.CreateAgent(false);

        Assert.Throws<ArgumentException>(() => daemon.BeginSpaceSession(s_space, new SpaceSessionOptions
        {
            AuthorizationProvider = _ => throw new InvalidOperationException("The provider must not be invoked."),
            ClientAttestationProvider = _ => Task.FromResult("attestation")
        }));
        Assert.Equal(0, fixture.Requests);
    }

    [Fact]
    public async Task AccountOwnedReadsDoNotAcquireSpaceCredentialsAndRetainCommitAndBlobVerification()
    {
        using SpaceTestServer fixture = new() { OwnAccountAuth = true, InvalidKemKey = false };
        using AtProtoAgent agent = fixture.CreateAgent(true);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);

        Assert.True((await session.GetRecord(s_record, TestContext.Current.CancellationToken)).Succeeded);
        Assert.Empty(fixture.KeyShares);
        Assert.True((await session.ListRecords(s_author, cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        Assert.True((await session.GetLatestCommit(s_author, TestContext.Current.CancellationToken)).Succeeded);
        AtProtoHttpResult<SpaceRepoSnapshot> snapshot = await session.GetRepoSnapshot(s_author, TestContext.Current.CancellationToken);
        Assert.True(snapshot.Succeeded);
        Assert.Empty(snapshot.Result.Records);
        Assert.True((await session.ListRepoOps(s_author, cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        Assert.Equal(3, fixture.SyncKeyShares.Count);
        AtProtoHttpResult<BlobContent> blob = await session.GetBlob(s_author, s_blobCid, TestContext.Current.CancellationToken);
        Assert.True(blob.Succeeded);
        using (blob.Result)
        {
            using MemoryStream content = new();
            await blob.Result.Content.CopyToAsync(content, TestContext.Current.CancellationToken);
            Assert.Equal(s_blobBytes, content.ToArray());
        }

        Assert.True((await session.ListBlobs(s_author, cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        Assert.Equal(0, fixture.Authorizations);
    }

    [Fact]
    public async Task PublicReadSessionsNeverUseOwnAccountCredentials()
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent agent = fixture.CreateAgent(false);
        agent.Credentials = new AccessCredentials(
            service: TestServerBuilder.DefaultUri,
            authenticationType: AuthenticationType.UsernamePassword,
            accessToken: JwtBuilder.CreateJwt(s_author, timeProvider: fixture.Clock),
            refreshToken: "refresh",
            did: s_author);
        await using SpaceSession session = agent.BeginSpaceSession(s_space, new SpaceSessionOptions { UseAccountDelegation = false });

        Assert.True((await session.GetRecord(s_record, TestContext.Current.CancellationToken)).Succeeded);
        Assert.Equal(1, fixture.Authorizations);
        Assert.False(fixture.DelegationProvided);
        Assert.Single(fixture.KeyShares);
    }

    [Fact]
    public async Task OwnRecordNeedsNoKemKeyButStillRejectsTamperedValues()
    {
        using SpaceTestServer fixture = new() { OwnAccountAuth = true, InvalidKemKey = true, RecordMutation = "body" };
        using AtProtoAgent agent = fixture.CreateAgent(true);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);

        await Assert.ThrowsAsync<SpaceRepoVerificationException>(() => session.GetRecord(s_record, TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.Authorizations);
    }

    [Fact]
    public async Task OwnCommitStillRequiresResponseMac()
    {
        using SpaceTestServer fixture = new() { OwnAccountAuth = true, SyncMutation = "missing-mac" };
        using AtProtoAgent agent = fixture.CreateAgent(true);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);

        await Assert.ThrowsAsync<SpaceMacException>(() => session.GetLatestCommit(s_author, TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.Authorizations);
    }

    [Fact]
    public async Task OwnAccountHttpRejectionDoesNotFallBackToSpaceAuthorization()
    {
        using SpaceTestServer fixture = new() { OwnAccountAuth = true, RejectSpaceCredentialRequests = 1 };
        using AtProtoAgent agent = fixture.CreateAgent(true);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);

        Assert.Equal(HttpStatusCode.Unauthorized, (await session.GetRecord(s_record, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(0, fixture.Authorizations);
    }

    [Fact]
    public async Task TypedSpaceReadsValidateTheOriginalDiscriminatorAndReturnTypedValues()
    {
        using SpaceTestServer fixture = new() { OwnAccountAuth = true, RecordMutation = "typed" };
        using AtProtoAgent agent = fixture.CreateAgent(true);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);
        SpaceRecordSchema<AtProtoRecord> schema = new(
            collection: s_record.Collection!,
            typeInfo: SourceGenerationContext.Default.AtProtoRecord,
            validate: record => record.ExtensionData?["text"].GetString() == "plan" ? [] : [new ValidationResult("Unexpected text.")]);

        AtProtoHttpResult<AtProtoRepositoryRecord<AtProtoRecord>> response = await session.GetRecordData(
            s_record, schema, TestContext.Current.CancellationToken);
        Assert.True(response.Succeeded);
        Assert.Equal("plan", response.Result.Value.ExtensionData!["text"].GetString());
        SpaceRecordSchema<AtProtoRecord> rejecting = new(
            collection: s_record.Collection!,
            typeInfo: SourceGenerationContext.Default.AtProtoRecord,
            validate: _ => [new ValidationResult("Rejected by lexicon validator.")]);
        await Assert.ThrowsAsync<ValidationException>(() => session.GetRecordData(s_record, rejecting, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(30)]
    [InlineData(90)]
    public async Task ShortLivedCredentialsAreReusedUntilTheirHalfLife(int lifetimeSeconds)
    {
        using SpaceTestServer fixture = new() { CredentialLifetimeSeconds = lifetimeSeconds };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);

        Assert.True((await session.GetRecord(s_record, TestContext.Current.CancellationToken)).Succeeded);
        Assert.True((await session.GetRecord(s_record, TestContext.Current.CancellationToken)).Succeeded);
        fixture.Clock.Advance(TimeSpan.FromSeconds(lifetimeSeconds / 2 - 1));
        Assert.True((await session.GetRecord(s_record, TestContext.Current.CancellationToken)).Succeeded);
        Assert.Equal(1, fixture.Authorizations);
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True((await session.GetRecord(s_record, TestContext.Current.CancellationToken)).Succeeded);
        Assert.Equal(2, fixture.Authorizations);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(null, 101)]
    public async Task OperationPagesCannotExceedRequestedOrDefaultLimits(int? limit, int count)
    {
        using SpaceTestServer fixture = new() { OperationCount = count };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);

        await Assert.ThrowsAsync<SpaceRepoVerificationException>(() => session.ListRepoOps(
            repo: s_author,
            limit: limit,
            cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(null, 501)]
    public async Task BlobPagesCannotExceedRequestedOrDefaultLimits(int? limit, int count)
    {
        using SpaceTestServer fixture = new()
        {
            BlobListing = JsonSerializer.Serialize(new { cids = Enumerable.Repeat(s_blobCid.Value, count) })
        };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);

        await Assert.ThrowsAsync<InvalidDataException>(() => session.ListBlobs(
            repo: s_author,
            limit: limit,
            cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WholeSpaceEnumerationClassifiesInvalidKnownRecordsWithoutDroppingThem()
    {
        SpaceRecordSchema<AtProtoRecord> schema = new(
            collection: s_record.Collection!,
            typeInfo: SourceGenerationContext.Default.AtProtoRecord,
            validate: _ => []);
        using SpaceTestServer fixture = new()
        {
            SyncMutation = "star-valid-record",
            WriterListing = """{"repos":[{"$type":"com.atproto.space.defs#repoWrite","repo":"did:plc:writer","repoRev":"3k4duaz5vfs2b","data":{"$bytes":"AQID"},"spaceRev":"3k4duaz5vfs2b"}]}"""
        };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        await using SpaceSession session = agent.BeginSpaceSession(s_space, new SpaceSessionOptions { Schema = new SpaceSchema(schema) });
        List<SpaceAllRecordsItem> records = [];
        await foreach (AtProtoHttpResult<SpaceAllRecordsItem> result in session.AllRecordsAsync(cancellationToken: TestContext.Current.CancellationToken))
        {
            Assert.True(result.Succeeded);
            records.Add(result.Result);
        }

        SpaceAllRecordsItem record = Assert.Single(records);
        Assert.Equal(SpaceRecordValidity.Invalid, record.Validation.Validity);
        Assert.NotEmpty(record.Validation.Errors);
        Assert.Equal("plan", record.Record.Value.GetProperty("text").GetString());
    }

    private static readonly Did s_user = new("did:plc:user");
    private static readonly Did s_author = new("did:plc:writer");
    private static readonly SpaceAtUri s_space = new("at:space/did:plc:owner/app.bsky.bookmark/test");
    private static readonly SpaceAtUri s_record = new(
        spaceDid: s_space.SpaceDid,
        spaceType: s_space.SpaceType,
        spaceKey: s_space.SpaceKey,
        authorDid: s_author,
        collection: new Nsid("app.bsky.bookmark"),
        recordKey: new RecordKey("record"));
    private static readonly Cid s_cid = Cid.FromDagCbor(Convert.FromHexString("A1647465787464706C616E"));
    private static readonly byte[] s_blobBytes = [0x89, 0x50, 0x4E, 0x47];
    private static readonly Cid s_blobCid = new(1, 0x55, [0x12, 0x20, .. SHA256.HashData(s_blobBytes)]);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task DelegationAuthorizationAndAuthenticatedReadsDoNotForwardAccountCredentials(
        bool useDefaultDirectory,
        bool authenticatedReader)
    {
        using SpaceTestServer fixture = new() { UseDefaultDirectory = useDefaultDirectory };
        using AtProtoAgent account = fixture.CreateAgent(true);
        using AtProtoAgent reader = fixture.CreateAgent(authenticatedReader);
        AtProtoHttpResult<SpaceDelegationToken> delegation = await account.GetSpaceDelegationToken(s_space, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(delegation.Succeeded);
        using SpaceDelegationToken token = delegation.Result;
        Assert.Equal(s_user, token.Issuer);
        AtProtoHttpResult<SpaceCredential> authorized = await reader.AuthorizeSpaceSync(
            space: s_space,
            delegationToken: token,
            clientAttestation: "client-assertion",
            notify: new SpaceNotificationRegistration(new Uri("https://app.example/notify"), "notification-secret"),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(authorized.Succeeded);
        using SpaceCredential credential = authorized.Result;
        Assert.True(token.IsUsed);
        Assert.Equal(authenticatedReader, reader.HasCredentials);
        Assert.Equal(fixture.Clock.GetUtcNow().AddMinutes(10), credential.ExpiresAt);
        Assert.Equal("client-assertion", fixture.LastClientAttestation);

        for (int read = 0; read < 2; read++)
        {
            AtProtoHttpResult<AtProtoRepositoryRecord> record = await reader.GetSpaceRecord(s_record, credential, TestContext.Current.CancellationToken);
            Assert.True(record.Succeeded);
            Assert.Equal(s_record, record.Result.Uri);
            Assert.Equal(s_cid, record.Result.Cid);
            Assert.Equal("plan", record.Result.Value!["text"]!.GetValue<string>());
        }

        Assert.Equal(2, fixture.KeyShares.Distinct().Count());
        AtProtoHttpResult<PagedReadOnlyCollection<AtProtoRepositoryRecord>> list = await reader.ListSpaceRecords(
            space: s_space,
            repo: s_author,
            credential: credential,
            collection: new Nsid("app.bsky.bookmark"),
            limit: 1,
            cursor: "before &/record",
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(list.Succeeded);
        Assert.Equal(s_record, Assert.Single(list.Result).Uri);
        Assert.Equal("next &/record", list.Result.Cursor);
        Assert.Equal("before &/record", fixture.LastCursor);
    }

    [Fact]
    public async Task AuthenticatedSpaceSyncReadsVerifyCommitsOperationsAndCompleteSnapshots()
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent agent = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await agent.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);

        AtProtoHttpResult<SpaceCommit> latest = await agent.GetSpaceLatestCommit(
            space: s_space,
            repo: s_author,
            credential: credential,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(latest.Succeeded);
        Assert.Equal(s_author, latest.Result.Repo);
        Assert.Equal(s_space, latest.Result.Space);

        AtProtoHttpResult<SpaceRepoOpsPage> operations = await agent.ListSpaceRepoOps(
            space: s_space,
            repo: s_author,
            credential: credential,
            since: new TimestampIdentifier("3k4duaz5vfs2b"),
            limit: 1,
            cursor: "after &/operation",
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(operations.Succeeded);
        SpaceRepoOp operation = Assert.Single(operations.Result.Ops);
        Assert.Equal(s_record.Collection, operation.Collection);
        Assert.Equal(s_record.RecordKey, operation.Rkey);
        Assert.Equal(s_cid, operation.Cid);
        Assert.Equal("plan", operation.Value?.GetProperty("text").GetString());
        Assert.Equal("after &/operation", fixture.LastSyncCursor);
        Assert.Equal("3k4duaz5vfs2b", fixture.LastSyncSince);
        Assert.Equal("1", fixture.LastSyncLimit);

        AtProtoHttpResult<SpaceRepoReader> snapshot = await agent.GetSpaceRepo(
            space: s_space,
            repo: s_author,
            credential: credential,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(snapshot.Succeeded);
        await using SpaceRepoReader reader = snapshot.Result;
        Assert.Empty(await ReadAll(reader, TestContext.Current.CancellationToken));
        Assert.True(reader.IsIntegrityVerified);
        Assert.Equal(s_author, reader.Commit.Repo);
        Assert.Equal(3, fixture.SyncKeyShares.Count);
    }

    [Fact]
    public async Task SpaceSyncRejectsInvalidCommitMacBeforeReturningResponse()
    {
        using SpaceTestServer fixture = new() { SyncMutation = "mac" };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await agent.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);

        SpaceMacException exception = await Assert.ThrowsAsync<SpaceMacException>(() => agent.GetSpaceLatestCommit(
            space: s_space,
            repo: s_author,
            credential: credential,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("InvalidSpaceMac", exception.Code);
    }

    [Fact]
    public async Task SpaceRepoRejectsAnInvalidMacBeforeExposingTheReader()
    {
        using SpaceTestServer fixture = new() { SyncMutation = "mac" };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await agent.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);

        SpaceMacException exception = await Assert.ThrowsAsync<SpaceMacException>(() => agent.GetSpaceRepo(
            space: s_space,
            repo: s_author,
            credential: credential,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("InvalidSpaceMac", exception.Code);
    }

    [Fact]
    public async Task SpaceRepoDoesNotTrustSnapshotUntilTheFinalDigestMatches()
    {
        using SpaceTestServer fixture = new() { SyncMutation = "star-digest" };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await agent.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);

        AtProtoHttpResult<SpaceRepoReader> snapshot = await agent.GetSpaceRepo(
            space: s_space,
            repo: s_author,
            credential: credential,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(snapshot.Succeeded);
        await using SpaceRepoReader reader = snapshot.Result;
        SpaceRepoVerificationException exception = await Assert.ThrowsAsync<SpaceRepoVerificationException>(
            () => ReadAll(reader, TestContext.Current.CancellationToken));
        Assert.Equal("InvalidSpaceRepo", exception.Code);
        Assert.False(reader.IsIntegrityVerified);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SpaceRepoVerifiesNonEmptySnapshotsOnlyAfterFullEnumeration(bool complete)
    {
        using SpaceTestServer fixture = new() { SyncMutation = "star-valid-record" };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await agent.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        AtProtoHttpResult<SpaceRepoReader> snapshot = await agent.GetSpaceRepo(
            space: s_space,
            repo: s_author,
            credential: credential,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(snapshot.Succeeded);
        await using SpaceRepoReader reader = snapshot.Result;
        Assert.True(reader.IsCommitAuthenticated);
        if (complete)
        {
            List<SpaceRepoRecord> records = await ReadAll(reader, TestContext.Current.CancellationToken);
            Assert.Equal(s_cid, Assert.Single(records).Cid);
            Assert.True(reader.IsIntegrityVerified);
            Assert.True(SpaceRepoCommit.FromRecords(records).Matches(reader.Commit));
        }
        else
        {
            await foreach (SpaceRepoRecord record in reader.ReadRecordsAsync(TestContext.Current.CancellationToken))
            {
                Assert.Equal(s_cid, record.Cid);
                break;
            }

            Assert.False(reader.IsIntegrityVerified);
        }
    }

    [Theory]
    [InlineData("star-magic")]
    [InlineData("star-truncated")]
    [InlineData("star-metadata")]
    [InlineData("star-missing-type")]
    public async Task SpaceRepoRejectsMalformedStarHeadersBeforeReturningAReader(string mutation)
    {
        using SpaceTestServer fixture = new() { SyncMutation = mutation };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await agent.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);

        await Assert.ThrowsAsync<StarParseException>(() => agent.GetSpaceRepo(
            space: s_space,
            repo: s_author,
            credential: credential,
            cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SpaceRepoRejectsAnUnsupportedArchiveProfileAsARepositoryError()
    {
        using SpaceTestServer fixture = new() { SyncMutation = "star-profile" };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await agent.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);

        SpaceRepoVerificationException exception = await Assert.ThrowsAsync<SpaceRepoVerificationException>(() => agent.GetSpaceRepo(
            space: s_space,
            repo: s_author,
            credential: credential,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("InvalidSpaceRepo", exception.Code);
    }

    [Theory]
    [InlineData("star-control")]
    [InlineData("star-trailing")]
    public async Task SpaceRepoRejectsMalformedRecordFramingDuringEnumeration(string mutation)
    {
        using SpaceTestServer fixture = new() { SyncMutation = mutation };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await agent.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        AtProtoHttpResult<SpaceRepoReader> snapshot = await agent.GetSpaceRepo(
            space: s_space,
            repo: s_author,
            credential: credential,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(snapshot.Succeeded);
        await using SpaceRepoReader reader = snapshot.Result;
        await Assert.ThrowsAsync<StarParseException>(() => ReadAll(reader, TestContext.Current.CancellationToken));
        Assert.False(reader.IsIntegrityVerified);
    }

    [Theory]
    [InlineData("star-bad-collection")]
    [InlineData("star-bad-rkey")]
    [InlineData("star-bad-utf8")]
    [InlineData("star-bad-value")]
    [InlineData("star-not-map")]
    [InlineData("star-duplicate")]
    public async Task SpaceRepoRejectsInvalidRecordsWithoutVerifyingTheSnapshot(string mutation)
    {
        using SpaceTestServer fixture = new() { SyncMutation = mutation };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await agent.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        AtProtoHttpResult<SpaceRepoReader> snapshot = await agent.GetSpaceRepo(
            space: s_space,
            repo: s_author,
            credential: credential,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(snapshot.Succeeded);
        await using SpaceRepoReader reader = snapshot.Result;
        SpaceRepoVerificationException exception = await Assert.ThrowsAsync<SpaceRepoVerificationException>(
            () => ReadAll(reader, TestContext.Current.CancellationToken));
        Assert.Equal("InvalidSpaceRepo", exception.Code);
        if (mutation is "star-bad-collection" or "star-bad-rkey" or "star-bad-utf8" or "star-bad-value")
        {
            Assert.NotNull(exception.InnerException);
        }

        Assert.False(reader.IsIntegrityVerified);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecordAndCommitReadsReportAnInvalidKemKey(bool commit)
    {
        using SpaceTestServer fixture = new() { InvalidKemKey = true };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await agent.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        Func<Task> read = commit
            ? () => agent.GetSpaceLatestCommit(
                space: s_space,
                repo: s_author,
                credential: credential,
                cancellationToken: TestContext.Current.CancellationToken)
            : () => agent.GetSpaceRecord(s_record, credential, TestContext.Current.CancellationToken);

        SpaceKemException exception = await Assert.ThrowsAsync<SpaceKemException>(read);
        Assert.Equal("InvalidKemKey", exception.Code);
        Assert.IsType<InvalidDataException>(exception.InnerException);
    }

    [Theory]
    [InlineData("operation-cid")]
    [InlineData("operation-null-rev")]
    [InlineData("operation-null-collection")]
    [InlineData("operation-null-rkey")]
    public async Task SpaceSyncRejectsOperationsWithInvalidIdentityOrValue(string mutation)
    {
        using SpaceTestServer fixture = new() { SyncMutation = mutation };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await agent.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);

        SpaceRepoVerificationException exception = await Assert.ThrowsAsync<SpaceRepoVerificationException>(() => agent.ListSpaceRepoOps(
            space: s_space,
            repo: s_author,
            credential: credential,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("InvalidSpaceRepo", exception.Code);
    }

    private static async Task<List<SpaceRepoRecord>> ReadAll(SpaceRepoReader reader, CancellationToken cancellationToken)
    {
        List<SpaceRepoRecord> records = [];
        await foreach (SpaceRepoRecord record in reader.ReadRecordsAsync(cancellationToken))
        {
            records.Add(record);
        }

        return records;
    }

    [Fact]
    public async Task SpaceSessionAcquiresCredentialLazilyAndReusesItForReads()
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent agent = fixture.CreateAgent(true);
        SpaceSession session = agent.BeginSpaceSession(s_space);

        Assert.False(session.IsDisposed);
        Assert.Equal(s_space, session.Space);
        Assert.Equal(0, fixture.Authorizations);

        AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>> writers = await session.ListWriters(
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(writers.Succeeded);
        Assert.True(fixture.DelegationProvided);

        AtProtoHttpResult<PagedReadOnlyCollection<AtProtoRepositoryRecord>> records = await session.ListRecords(
            repo: s_author,
            collection: new Nsid("app.bsky.bookmark"),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(records.Succeeded);
        Assert.Equal(s_record, Assert.Single(records.Result).Uri);

        AtProtoHttpResult<BlobContent> blob = await session.GetBlob(
            repo: s_author,
            cid: s_blobCid,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(blob.Succeeded);
        await using BlobContent content = blob.Result;
        using MemoryStream bytes = new();
        await content.Content.CopyToAsync(bytes, TestContext.Current.CancellationToken);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], bytes.ToArray());

        AtProtoHttpResult<PagedCidCollection> blobs = await session.ListBlobs(
            repo: s_author,
            limit: 20,
            cursor: "before &/blob",
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(blobs.Succeeded);
        Assert.Equal(s_cid, Assert.Single(blobs.Result));
        Assert.Equal("next &/blob", blobs.Result.Cursor);
        Assert.Equal("20", fixture.LastBlobLimit);
        Assert.Equal("before &/blob", fixture.LastBlobCursor);

        AtProtoHttpResult<AtProtoRepositoryRecord> record = await session.GetRecord(
            s_record,
            TestContext.Current.CancellationToken);
        Assert.True(record.Succeeded);
        Assert.Equal(s_record, record.Result.Uri);

        AtProtoHttpResult<SpaceCommit> latest = await session.GetLatestCommit(
            s_author,
            TestContext.Current.CancellationToken);
        Assert.True(latest.Succeeded);
        Assert.True((await session.ListRepoOps(
            s_author,
            cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        AtProtoHttpResult<SpaceRepoReader> snapshot = await session.GetRepo(
            s_author,
            TestContext.Current.CancellationToken);
        Assert.True(snapshot.Succeeded);
        await using SpaceRepoReader snapshotReader = snapshot.Result;
        int snapshotRecordCount = 0;
        await foreach (SpaceRepoRecord repoRecord in snapshotReader.ReadRecordsAsync(TestContext.Current.CancellationToken))
        {
            _ = repoRecord;
            snapshotRecordCount++;
        }

        Assert.Equal(0, snapshotRecordCount);
        Assert.True(snapshotReader.IsIntegrityVerified);
        Assert.Equal(1, fixture.Authorizations);

        await agent.EndSpaceSession(session);
        Assert.True(session.IsDisposed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.ListWriters(cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SpaceSessionAllowsPublicReadsAndRenewsClientAttestation()
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent agent = fixture.CreateAgent(true);
        int attestations = 0;
        SpaceSessionOptions options = new()
        {
            UseAccountDelegation = false,
            ClientAttestationProvider = _ => Task.FromResult($"attestation-{++attestations}"),
            NotificationRegistration = new SpaceNotificationRegistration(
                new Uri("https://app.example/notify"),
                "notification-secret")
        };
        await using SpaceSession session = agent.BeginSpaceSession(s_space, options);

        Assert.True((await session.ListWriters(cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        Assert.False(fixture.DelegationProvided);
        Assert.Equal("attestation-1", fixture.LastClientAttestation);

        fixture.Clock.Advance(TimeSpan.FromMinutes(9));
        Assert.True((await session.ListWriters(cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        Assert.Equal(2, attestations);
        Assert.Equal("attestation-2", fixture.LastClientAttestation);
        Assert.Equal(2, fixture.Authorizations);
    }

    [Fact]
    public async Task SpaceSessionWriterPageEnumerationStopsOnRepeatedCursor()
    {
        using SpaceTestServer fixture = new()
        {
            WriterListing = """
                {"repos":[{"$type":"com.atproto.space.defs#repoWrite","repo":"did:plc:writer","repoRev":"3k4duaz5vfs2b","data":{"$bytes":"AQID"},"spaceRev":"3k4duaz5vfs2b"}],"cursor":"repeat"}
                """
        };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);
        int pageCount = 0;

        await foreach (AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>> page in session.ListWriterPagesAsync(
            cancellationToken: TestContext.Current.CancellationToken))
        {
            Assert.True(page.Succeeded);
            pageCount++;
        }

        Assert.Equal(2, pageCount);
        Assert.Equal(2, fixture.WriterListRequests);
    }

    [Fact]
    public async Task SpaceSessionAllRecordsReturnsRecordsFromVerifiedWriterSnapshots()
    {
        using SpaceTestServer fixture = new() { SyncMutation = "star-valid-record" };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);
        List<AtProtoHttpResult<SpaceAllRecordsItem>> records = [];

        await foreach (AtProtoHttpResult<SpaceAllRecordsItem> result in session.AllRecordsAsync(
            cancellationToken: TestContext.Current.CancellationToken))
        {
            Assert.True(result.Succeeded);
            records.Add(result);
        }

        SpaceAllRecordsItem item = Assert.IsType<SpaceAllRecordsItem>(Assert.Single(records).Result);
        Assert.Equal(s_author, item.Repo);
        Assert.Equal(s_record.Collection, item.Record.Collection);
        Assert.Equal(s_record.RecordKey, item.Record.Rkey);
        Assert.Equal(s_cid, item.Record.Cid);
        Assert.Equal("plan", item.Record.Value.GetProperty("text").GetString());
    }

    [Fact]
    public async Task SpaceSessionAllRecordsUsesTheLatestWriterUpdate()
    {
        using SpaceTestServer fixture = new()
        {
            SyncMutation = "star-valid-record",
            WriterListing = """
                {"repos":[{"$type":"com.atproto.space.defs#repoWrite","repo":"did:plc:writer","repoRev":"3k4duaz5vfs2b","data":{"$bytes":"AQID"},"spaceRev":"3k4duaz5vfs2b"},{"$type":"com.atproto.space.defs#repoRemoved","repo":"did:plc:writer","spaceRev":"3k4duaz5vfs2c"}]}
                """
        };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);

        await foreach (AtProtoHttpResult<SpaceAllRecordsItem> _ in session.AllRecordsAsync(
            cancellationToken: TestContext.Current.CancellationToken))
        {
            Assert.Fail("A removed writer must not be read.");
        }

        Assert.Empty(fixture.SyncKeyShares);
    }

    [Fact]
    public async Task SpaceSessionAllRecordsReturnsWriterListingFailureAsTheFinalResult()
    {
        using SpaceTestServer fixture = new() { ErrorEndpoint = "listWriters", Error = "SpaceNotFound" };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);
        List<AtProtoHttpResult<SpaceAllRecordsItem>> results = [];

        await foreach (AtProtoHttpResult<SpaceAllRecordsItem> result in session.AllRecordsAsync(
            cancellationToken: TestContext.Current.CancellationToken))
        {
            results.Add(result);
        }

        AtProtoHttpResult<SpaceAllRecordsItem> failure = Assert.Single(results);
        Assert.False(failure.Succeeded);
        Assert.Equal("SpaceNotFound", failure.AtErrorDetail?.Error);
        Assert.Empty(fixture.SyncKeyShares);
    }

    [Theory]
    [InlineData("RepoNotFound")]
    [InlineData("RepoTakendown")]
    [InlineData("RepoSuspended")]
    [InlineData("RepoDeactivated")]
    public async Task SpaceSessionAllRecordsSkipsUnavailableRepositories(string error)
    {
        using SpaceTestServer fixture = new() { ErrorEndpoint = "getRepo", Error = error };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);
        int resultCount = 0;

        await foreach (AtProtoHttpResult<SpaceAllRecordsItem> _ in session.AllRecordsAsync(
            cancellationToken: TestContext.Current.CancellationToken))
        {
            resultCount++;
        }

        Assert.Equal(0, resultCount);
    }

    [Fact]
    public async Task SpaceSessionSyncRepoFetchesMissingValuesAndVerifiesFinalState()
    {
        using SpaceTestServer fixture = new() { SyncMutation = "sync-record" };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);
        SpaceRepoCommit initialState = new();

        AtProtoHttpResult<SpaceRepoSyncResult> result = await session.SyncRepo(
            repo: s_author,
            headRevision: new TimestampIdentifier("3k4duaz5vfs2a"),
            state: initialState.SetHash.GetState(),
            lookup: static (_, _, _) => Task.FromResult<Cid?>(null),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        SpaceRepoChange change = Assert.Single(result.Result.Changes);
        Assert.Equal(s_record.Collection, change.Collection);
        Assert.Equal(s_record.RecordKey, change.Rkey);
        Assert.Equal(s_cid, change.Cid);
        Assert.Equal("plan", change.Value?.GetProperty("text").GetString());
        Assert.True(new SpaceRepoCommit(result.Result.State.Span).Matches(result.Result.Commit));
        Assert.Single(fixture.KeyShares);
    }

    [Fact]
    public async Task SpaceSessionPullRepoFallsBackToVerifiedSnapshotAfterOperationVerificationFailure()
    {
        using SpaceTestServer fixture = new() { SyncMutation = "operation-cid" };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);
        SpaceRepoCommit initialState = new();

        AtProtoHttpResult<SpaceRepoPullResult> result = await session.PullRepo(
            repo: s_author,
            headRevision: new TimestampIdentifier("3k4duaz5vfs2a"),
            state: initialState.SetHash.GetState(),
            lookup: static (_, _, _) => Task.FromResult<Cid?>(null),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(SpaceRepoPullKind.Snapshot, result.Result.Kind);
        Assert.NotNull(result.Result.Snapshot);
        Assert.Empty(result.Result.Snapshot.Records);
    }

    [Fact]
    public async Task SpaceSessionSyncRepoRetainsTheOriginalCidAcrossCoalescedOperations()
    {
        using SpaceTestServer fixture = new() { SyncMutation = "sync-record-double" };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);
        SpaceRepoCommit initialState = new();

        AtProtoHttpResult<SpaceRepoSyncResult> result = await session.SyncRepo(
            repo: s_author,
            headRevision: new TimestampIdentifier("3k4duaz5vfs2a"),
            state: initialState.SetHash.GetState(),
            lookup: static (_, _, _) => Task.FromResult<Cid?>(null),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        SpaceRepoChange change = Assert.Single(result.Result.Changes);
        Assert.Null(change.Prev);
        Assert.Equal(s_cid, change.Cid);
    }

    [Fact]
    public async Task SpaceSessionPullRepoReportsMissingRepositoriesAsEmpty()
    {
        using SpaceTestServer fixture = new() { ErrorEndpoint = "getRepo", Error = "RepoNotFound" };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);

        AtProtoHttpResult<SpaceRepoPullResult> result = await session.PullRepo(
            s_author,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(SpaceRepoPullKind.Empty, result.Result.Kind);
        Assert.Null(result.Result.Changes);
        Assert.Null(result.Result.Snapshot);
    }

    [Fact]
    public async Task SpaceSessionRenewsCredentialBeforeExpiry()
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent agent = fixture.CreateAgent(true);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);

        Assert.True((await session.ListWriters(cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        fixture.Clock.Advance(TimeSpan.FromMinutes(9));
        Assert.True((await session.ListWriters(cancellationToken: TestContext.Current.CancellationToken)).Succeeded);

        Assert.Equal(2, fixture.Authorizations);
    }

    [Fact]
    public async Task SpaceSessionRenewsAndRetriesOnceAfterCredentialRejection()
    {
        using SpaceTestServer fixture = new() { RejectSpaceCredentialRequests = 1 };
        using AtProtoAgent agent = fixture.CreateAgent(true);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);

        AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>> result = await session.ListWriters(
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(2, fixture.Authorizations);
        Assert.Equal(1, fixture.RejectedSpaceCredentialRequests);
    }

    [Fact]
    public async Task SpaceSessionDoesNotRetryMoreThanOnceAfterCredentialRejection()
    {
        using SpaceTestServer fixture = new() { RejectSpaceCredentialRequests = 2 };
        using AtProtoAgent agent = fixture.CreateAgent(true);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);

        AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>> result = await session.ListWriters(
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(HttpStatusCode.Unauthorized, result.StatusCode);
        Assert.Equal(2, fixture.Authorizations);
        Assert.Equal(2, fixture.RejectedSpaceCredentialRequests);
    }

    [Fact]
    public async Task ConcurrentSpaceSessionReadsShareOneCredentialRefresh()
    {
        TaskCompletionSource authorizationReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseAuthorization = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using SpaceTestServer fixture = new()
        {
            OnAuthorizationReceived = async cancellationToken =>
            {
                authorizationReceived.TrySetResult();
                await releaseAuthorization.Task.WaitAsync(cancellationToken);
            }
        };
        using AtProtoAgent agent = fixture.CreateAgent(true);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);

        Task<AtProtoHttpResult<PagedReadOnlyCollection<AtProtoRepositoryRecord>>> records = session.ListRecords(
            repo: s_author,
            cancellationToken: TestContext.Current.CancellationToken);
        await authorizationReceived.Task.WaitAsync(TestContext.Current.CancellationToken);
        Task<AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>>> writers = session.ListWriters(
            cancellationToken: TestContext.Current.CancellationToken);
        ValueTask disposing = session.DisposeAsync();
        releaseAuthorization.TrySetResult();

        Assert.True((await records).Succeeded);
        Assert.True((await writers).Succeeded);
        await disposing;
        Assert.Equal(1, fixture.Authorizations);
    }

    [Fact]
    public async Task BlobReadsUseTheSpaceCredentialAndPreserveStreamingAndPagination()
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);

        AtProtoHttpResult<BlobContent> blob = await reader.GetSpaceBlob(
            space: s_space,
            repo: s_author,
            cid: s_blobCid,
            credential: credential,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(blob.Succeeded);
        await using BlobContent content = blob.Result;
        Assert.Equal(s_blobCid, content.Cid);
        Assert.Equal("image/png", content.ContentType?.MediaType);
        Assert.Equal(4, content.ContentLength);
        using MemoryStream bytes = new();
        await content.Content.CopyToAsync(bytes, TestContext.Current.CancellationToken);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], bytes.ToArray());

        AtProtoHttpResult<PagedCidCollection> listing = await reader.ListSpaceBlobs(
            space: s_space,
            repo: s_author,
            credential: credential,
            limit: 20,
            cursor: "before &/blob",
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(listing.Succeeded);
        Assert.Equal(s_cid, Assert.Single(listing.Result));
        Assert.Equal("next &/blob", listing.Result.Cursor);
        Assert.Equal("20", fixture.LastBlobLimit);
        Assert.Equal("before &/blob", fixture.LastBlobCursor);

        AtProtoHttpResult<PagedCidCollection> defaultListing = await reader.ListSpaceBlobs(
            space: s_space,
            repo: s_author,
            credential: credential,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(defaultListing.Succeeded);
        Assert.Equal(string.Empty, fixture.LastBlobLimit);
        Assert.Equal(string.Empty, fixture.LastBlobCursor);
    }

    [Theory]
    [InlineData("getBlob", "BlobNotFound")]
    [InlineData("getBlob", "SpaceNotFound")]
    [InlineData("getBlob", "RepoNotFound")]
    [InlineData("getBlob", "RepoTakendown")]
    [InlineData("getBlob", "RepoSuspended")]
    [InlineData("getBlob", "RepoDeactivated")]
    [InlineData("listBlobs", "SpaceNotFound")]
    [InlineData("listBlobs", "RepoNotFound")]
    [InlineData("listBlobs", "RepoTakendown")]
    [InlineData("listBlobs", "RepoSuspended")]
    [InlineData("listBlobs", "RepoDeactivated")]
    [InlineData("listBlobs", "InvalidCursor")]
    public async Task BlobReadErrorsAreMappedAndPreserved(string endpoint, string error)
    {
        using SpaceTestServer fixture = new() { ErrorEndpoint = endpoint, Error = error };
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);

        AtErrorDetail? detail;
        if (endpoint == "getBlob")
        {
            AtProtoHttpResult<BlobContent> response = await reader.GetSpaceBlob(
                space: s_space,
                repo: s_author,
                cid: s_blobCid,
                credential: credential,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.False(response.Succeeded);
            Assert.Null(response.Result);
            detail = response.AtErrorDetail;
        }
        else
        {
            AtProtoHttpResult<PagedCidCollection> response = await reader.ListSpaceBlobs(
                space: s_space,
                repo: s_author,
                credential: credential,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.False(response.Succeeded);
            detail = response.AtErrorDetail;
        }

        Assert.Equal(error, detail!.Error);
        Assert.NotEqual(typeof(AtErrorDetail), detail.GetType());
    }

    [Fact]
    public async Task ListSpaceBlobsRejectsNullCidCollections()
    {
        using SpaceTestServer fixture = new() { BlobListing = """{"cids":null}""" };
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);

        AtProtoHttpResult<PagedCidCollection> response = await reader.ListSpaceBlobs(
            space: s_space,
            repo: s_author,
            credential: credential,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(response.Succeeded);
        Assert.Equal("InvalidResponse", response.AtErrorDetail?.Error);
    }

    [Fact]
    public async Task BlobReadsRejectRecordUrisBeforeResolvingRepository()
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        int requests = fixture.Requests;

        await Assert.ThrowsAsync<ArgumentException>(() => reader.GetSpaceBlob(
            space: s_record,
            repo: s_author,
            cid: s_blobCid,
            credential: credential,
            cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => reader.ListSpaceBlobs(
            space: s_record,
            repo: s_author,
            credential: credential,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(requests, fixture.Requests);
    }

    [Fact]
    public async Task SpaceBlobBytesThatDoNotMatchTheRequestedCidFailVerification()
    {
        using SpaceTestServer fixture = new() { BlobBytes = [0x89, 0x50, 0x4E, 0x48] };
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);

        AtProtoHttpResult<BlobContent> blob = await reader.GetSpaceBlob(
            space: s_space,
            repo: s_author,
            cid: s_blobCid,
            credential: credential,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(blob.Succeeded);
        await using BlobContent content = blob.Result;

        SpaceRepoVerificationException exception = await Assert.ThrowsAsync<SpaceRepoVerificationException>(
            () => content.Content.CopyToAsync(Stream.Null, TestContext.Current.CancellationToken));
        Assert.Equal("InvalidSpaceRepo", exception.Code);
    }

    [Fact]
    public async Task SpaceBlobReadsRejectNonBlobCidsBeforeAnyRequest()
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        int requests = fixture.Requests;

        ArgumentException exception = await Assert.ThrowsAsync<ArgumentException>(() => reader.GetSpaceBlob(
            space: s_space,
            repo: s_author,
            cid: s_cid,
            credential: credential,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("cid", exception.ParamName);
        await Assert.ThrowsAsync<ArgumentException>(() => AtProtoServer.GetSpaceBlob(
            space: s_space,
            repo: s_author,
            cid: s_cid,
            credential: credential,
            service: TestServerBuilder.DefaultUri,
            httpClient: fixture.HttpClient,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(requests, fixture.Requests);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1001)]
    public async Task ListSpaceBlobsRejectsLimitsOutsideTheLexiconRange(int limit)
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        int requests = fixture.Requests;

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => reader.ListSpaceBlobs(
            space: s_space,
            repo: s_author,
            credential: credential,
            limit: limit,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(requests, fixture.Requests);
    }

    [Fact]
    public async Task EndingSpaceSessionWaitsForOperationsAndRejectsNewOnes()
    {
        TaskCompletionSource authorizationReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseAuthorization = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using SpaceTestServer fixture = new()
        {
            OnAuthorizationReceived = async cancellationToken =>
            {
                authorizationReceived.TrySetResult();
                await releaseAuthorization.Task.WaitAsync(cancellationToken);
            }
        };
        using AtProtoAgent agent = fixture.CreateAgent(true);
        SpaceSession session = agent.BeginSpaceSession(s_space);

        Task<AtProtoHttpResult<PagedReadOnlyCollection<AtProtoRepositoryRecord>>> records = session.ListRecords(
            repo: s_author,
            cancellationToken: TestContext.Current.CancellationToken);
        await authorizationReceived.Task.WaitAsync(TestContext.Current.CancellationToken);
        Task ending = agent.EndSpaceSession(session);

        Assert.True(session.IsDisposed);
        Assert.False(ending.IsCompleted);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.ListWriters(cancellationToken: TestContext.Current.CancellationToken));

        releaseAuthorization.TrySetResult();
        Assert.True((await records).Succeeded);
        await ending;
        Assert.True(session.IsDisposed);
    }

    [Fact]
    public async Task ReplacingAgentCredentialsAndDisposingAgentEndSpaceSessions()
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent agent = fixture.CreateAgent(true);
        SpaceSession session = agent.BeginSpaceSession(s_space);

        agent.Credentials = new AccessCredentials(
            service: TestServerBuilder.DefaultUri,
            authenticationType: AuthenticationType.UsernamePassword,
            accessToken: JwtBuilder.CreateJwt(s_user, timeProvider: fixture.Clock),
            refreshToken: "replacement-refresh",
            did: s_user);

        Assert.True(session.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => session.Space);
        await session.DisposeAsync();

        using AtProtoAgent disposedAgent = fixture.CreateAgent(true);
        SpaceSession disposedSession = disposedAgent.BeginSpaceSession(s_space);
        disposedAgent.Dispose();

        Assert.True(disposedSession.IsDisposed);
        await disposedSession.DisposeAsync();
    }

    [Fact]
    public async Task SpaceSessionPreservesAuthorizationErrorsAndRetriesOnNextCall()
    {
        using SpaceTestServer fixture = new() { ErrorEndpoint = "authorizeSpaceSync", Error = "NotAuthorized" };
        using AtProtoAgent agent = fixture.CreateAgent(true);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);

        AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>> first = await session.ListWriters(
            cancellationToken: TestContext.Current.CancellationToken);
        AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>> second = await session.ListWriters(
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(first.Succeeded);
        Assert.Equal("NotAuthorized", first.AtErrorDetail?.Error);
        Assert.False(second.Succeeded);
        Assert.Equal(2, fixture.Authorizations);
    }

    [Fact]
    public async Task ListWritersUsesAuthorityAudienceAndReturnsBothUpdateTypes()
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>((await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>> result = await reader.ListSpaceWriters(
            space: s_space,
            credential: credential,
            limit: 2,
            cursor: "before &/revision",
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("next", result.Result.Cursor);
        Assert.Equal(s_author, Assert.IsType<SpaceRepoWrite>(result.Result[0]).Repo);
        Assert.Equal(s_user, Assert.IsType<SpaceRepoRemoved>(result.Result[1]).Repo);
        Assert.Equal("before &/revision", fixture.LastCursor);
        Assert.Equal("2", fixture.LastWriterLimit);
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.ListSpaceWriters(s_space, credential, limit: 1, cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => reader.ListSpaceWriters(s_space, credential, limit: 0, cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => reader.ListSpaceWriters(s_space, credential, limit: 1001, cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => reader.ListSpaceWriters(s_record, credential, cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => reader.ListSpaceWriters(new SpaceAtUri("at:space/did:plc:owner/app.bsky.bookmark/other"), credential, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("listWritersPresent", true)]
    [InlineData("listWritersRemoved", false)]
    public async Task ListWritersReadsSanitizedAlphaResponses(string capture, bool isWrite)
    {
        // The captured write's binary data and identifying fields were replaced during sanitization.
        JsonElement body = await LoadAlphaCapture(capture);
        using SpaceTestServer fixture = new() { WriterListing = body.GetRawText() };
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>((await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>> result = await reader.ListSpaceWriters(s_space, credential, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        SpaceWriterUpdate update = Assert.Single(result.Result);
        Assert.Equal(new Did("did:plc:fixture"), update.Repo);
        Assert.Equal("fixture-cursor", result.Result.Cursor);
        if (isWrite)
        {
            SpaceRepoWrite write = Assert.IsType<SpaceRepoWrite>(update);
            Assert.Equal(new byte[] { 1, 2, 3 }, write.Data.ToBytes());
        }
        else
        {
            Assert.IsType<SpaceRepoRemoved>(update);
        }
    }

    [Fact]
    public async Task ListBlobsReadsSanitizedAlphaResponse()
    {
        JsonElement body = await LoadAlphaCapture("listBlobs");
        using SpaceTestServer fixture = new() { BlobListing = body.GetRawText() };
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        AtProtoHttpResult<PagedCidCollection> result = await reader.ListSpaceBlobs(
            space: s_space,
            repo: s_author,
            credential: credential,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(
            new Cid("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"),
            Assert.Single(result.Result));
        Assert.Equal(body.TryGetProperty("cursor", out _) ? "fixture-cursor" : null, result.Result.Cursor);
    }

    [Theory]
    [InlineData("SpaceNotFound", "SpaceNotFound")]
    [InlineData("RepoTakendown", "RepoTakenDown")]
    [InlineData("RepoDeactivated", "RepoDeactivated")]
    public async Task ListWritersReturnsTypedErrors(string error, string errorType)
    {
        using SpaceTestServer fixture = new() { ErrorEndpoint = "listWriters", Error = error };
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>((await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>> result = await reader.ListSpaceWriters(s_space, credential, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(result.Succeeded);
        Assert.Equal(errorType, result.AtErrorDetail?.GetType().Name);
    }

    [Theory]
    [InlineData("""{"repos":[null]}""", true)]
    [InlineData("""{"repos":[42]}""", false)]
    [InlineData("""{"repos":[{"repo":"did:plc:unknown"}]}""", false)]
    [InlineData("""{"repos":[{"$type":null}]}""", false)]
    [InlineData("""{"repos":[{"$type":"com.atproto.space.defs#repoRemoved","repo":null,"spaceRev":"3k4duaz5vfs2b"}]}""", false)]
    public async Task ListWritersRejectsInvalidUpdates(string body, bool throws)
    {
        using SpaceTestServer fixture = new() { WriterListing = body };
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>((await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        if (throws)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => reader.ListSpaceWriters(s_space, credential, cancellationToken: TestContext.Current.CancellationToken));
        }
        else
        {
            AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>> result = await reader.ListSpaceWriters(s_space, credential, cancellationToken: TestContext.Current.CancellationToken);
            Assert.False(result.Succeeded);
            Assert.Equal("InvalidResponse", result.AtErrorDetail?.Error);
        }
    }

    [Fact]
    public async Task ListWritersPreservesUnknownUpdateTypes()
    {
        using SpaceTestServer fixture = new()
        {
            WriterListing = """
                {"repos":[{"$type":"com.atproto.space.defs#futureUpdate","repo":"did:plc:unknown"},{"$type":"com.atproto.space.defs#repoRemoved","repo":"did:plc:writer","spaceRev":"3k4duaz5vfs2b"}],"cursor":"next"}
                """
        };
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);

        AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>> result = await reader.ListSpaceWriters(
            s_space,
            credential,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        SpaceWriterUpdate update = Assert.Single(result.Result);
        Assert.IsType<SpaceRepoRemoved>(update);
        Assert.Equal(new Did("did:plc:writer"), update.Repo);
        Assert.Equal("next", result.Result.Cursor);
        SpaceWriterPage page = Assert.IsType<SpaceWriterPage>(result.Result);
        Assert.True(page.HasUnknownUpdates);
        Assert.Equal(2, page.RawUpdates.Count);
        Assert.Equal("com.atproto.space.defs#futureUpdate", page.RawUpdates[0].GetProperty("$type").GetString());
        Assert.Equal("did:plc:unknown", page.RawUpdates[0].GetProperty("repo").GetString());
        Assert.Equal("com.atproto.space.defs#repoRemoved", page.RawUpdates[1].GetProperty("$type").GetString());
    }

    [Fact]
    public async Task SpaceSessionAllRecordsRejectsUnknownWriterUpdatesBeforeFetchingSnapshots()
    {
        using SpaceTestServer fixture = new()
        {
            WriterListing = """
                {"repos":[{"$type":"com.atproto.space.defs#repoWrite","repo":"did:plc:writer","repoRev":"3k4duaz5vfs2b","data":{"$bytes":"AQID"},"spaceRev":"3k4duaz5vfs2b"}],"cursor":"next"}
                """,
            NextWriterListing = """{"repos":[{"$type":"com.atproto.space.defs#futureUpdate"}]}"""
        };
        using AtProtoAgent agent = fixture.CreateAgent(false);
        await using SpaceSession session = agent.BeginSpaceSession(s_space);

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (AtProtoHttpResult<SpaceAllRecordsItem> _ in session.AllRecordsAsync(cancellationToken: TestContext.Current.CancellationToken))
            {
                Assert.Fail("Unknown writer updates must stop snapshot reads.");
            }
        });
        Assert.Equal(2, fixture.WriterListRequests);
        Assert.Empty(fixture.SyncKeyShares);
    }

    [Fact]
    public void WriterPageResponseRoundTripsUnknownEntriesInOrder()
    {
        const string json = """
            {"repos":[{"$type":"com.atproto.space.defs#futureUpdate","payload":{"x":1}},{"$type":"com.atproto.space.defs#repoRemoved","repo":"did:plc:writer","spaceRev":"3k4duaz5vfs2b"}],"cursor":"next"}
            """;
        ListSpaceWritersResponse response = JsonSerializer.Deserialize<ListSpaceWritersResponse>(json, AtProtoServer.AtProtoJsonSerializerOptions)!;
        using JsonDocument result = JsonDocument.Parse(JsonSerializer.Serialize(response, AtProtoServer.AtProtoJsonSerializerOptions));

        Assert.Equal(2, result.RootElement.GetProperty("repos").GetArrayLength());
        Assert.Equal(1, result.RootElement.GetProperty("repos")[0].GetProperty("payload").GetProperty("x").GetInt32());
        Assert.Equal("com.atproto.space.defs#repoRemoved", result.RootElement.GetProperty("repos")[1].GetProperty("$type").GetString());
        Assert.Equal("next", result.RootElement.GetProperty("cursor").GetString());
    }

#if NET10_0_OR_GREATER
    [Theory]
    [InlineData("""{"repos":[],"repos":[]}""")]
    [InlineData("""{"repos":[{"$type":"com.example.future","payload":{"x":1,"x":2}}]}""")]
    public void WriterPageRejectsDuplicatesWhenDisabled(string json)
    {
        JsonSerializerOptions options = new(AtProtoServer.AtProtoJsonSerializerOptions) { AllowDuplicateProperties = false };
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ListSpaceWritersResponse>(json, options));
    }
#endif

    [Fact]
    public async Task ListWritersCountsUnknownUpdatesAgainstThePageLimit()
    {
        using SpaceTestServer fixture = new()
        {
            WriterListing = """{"repos":[{"$type":"com.atproto.space.defs#futureUpdate"},{"$type":"com.atproto.space.defs#futureUpdate"}]}"""
        };
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>(
            (await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);

        await Assert.ThrowsAsync<InvalidDataException>(() => reader.ListSpaceWriters(
            s_space,
            credential,
            limit: 1,
            cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("SpaceNotFound")]
    [InlineData("SpaceDeleted")]
    [InlineData("AccountNotAuthorized")]
    [InlineData("AppNotAuthorized")]
    [InlineData("NotAuthorized")]
    [InlineData("InvalidDelegationToken")]
    [InlineData("InvalidClientAttestation")]
    [InlineData("RegistrationNotConfirmed")]
    [InlineData("RepoTakendown")]
    [InlineData("RepoDeactivated")]
    public async Task AuthorizationErrorsPreserveAtErrorAndConsumeDelegation(string error)
    {
        using SpaceTestServer fixture = new() { ErrorEndpoint = "authorizeSpaceSync", Error = error };
        using AtProtoAgent account = fixture.CreateAgent(true);
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceDelegationToken delegation = Assert.IsType<SpaceDelegationToken>((await account.GetSpaceDelegationToken(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        AtProtoHttpResult<SpaceCredential> response = await reader.AuthorizeSpaceSync(s_space, delegation, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(response.Succeeded);
        Assert.Equal(error, response.AtErrorDetail!.Error);
        Assert.IsType<AtProtoError>(response.AtErrorDetail, exactMatch: false);
        Assert.True(delegation.IsUsed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.AuthorizeSpaceSync(s_space, delegation, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(1, fixture.Authorizations);
    }

    [Fact]
    public async Task CancellationBeforeAuthorizationDoesNotConsumeDelegation()
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent account = fixture.CreateAgent(true);
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceDelegationToken delegation = Assert.IsType<SpaceDelegationToken>((await account.GetSpaceDelegationToken(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        using CancellationTokenSource canceled = new();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AtProtoServer.AuthorizeSpaceSync(
            space: s_space,
            service: TestServerBuilder.DefaultUri,
            httpClient: fixture.HttpClient,
            delegationToken: delegation,
            cancellationToken: canceled.Token));
        Assert.False(delegation.IsUsed);
        Assert.Equal(0, fixture.Authorizations);
        AtProtoHttpResult<SpaceCredential> retry = await reader.AuthorizeSpaceSync(s_space, delegation, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(retry.Succeeded);
        using SpaceCredential credential = retry.Result;
        Assert.True(delegation.IsUsed);
    }

    [Fact]
    public async Task DisposedDelegationIsRejectedWithoutSendingAuthorization()
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent account = fixture.CreateAgent(true);
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceDelegationToken delegation = Assert.IsType<SpaceDelegationToken>((await account.GetSpaceDelegationToken(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        delegation.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => reader.AuthorizeSpaceSync(s_space, delegation, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.Authorizations);
    }

    [Fact]
    public async Task DisposingDelegationDoesNotCancelAnAuthorizationAlreadyInProgress()
    {
        TaskCompletionSource received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using SpaceTestServer fixture = new()
        {
            OnAuthorizationReceived = async cancellationToken =>
            {
                received.TrySetResult();
                await release.Task.WaitAsync(cancellationToken);
            }
        };
        using AtProtoAgent account = fixture.CreateAgent(true);
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceDelegationToken delegation = Assert.IsType<SpaceDelegationToken>((await account.GetSpaceDelegationToken(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        Task<AtProtoHttpResult<SpaceCredential>> pending = reader.AuthorizeSpaceSync(s_space, delegation, cancellationToken: TestContext.Current.CancellationToken);
        try
        {
            await received.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            Assert.True(fixture.DelegationProvided);
            Assert.True(delegation.IsUsed);
            delegation.Dispose();
        }
        finally
        {
            release.TrySetResult();
        }

        AtProtoHttpResult<SpaceCredential> result = await pending;
        Assert.True(result.Succeeded);
        using SpaceCredential credential = result.Result;
        Assert.True(delegation.IsDisposed);
    }

    [Fact]
    public async Task TransportFailureConsumesDelegationBecauseTheAuthorityMightHaveObservedIt()
    {
        using SpaceTestServer fixture = new() { FailAuthorizationTransport = true };
        using AtProtoAgent account = fixture.CreateAgent(true);
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceDelegationToken delegation = Assert.IsType<SpaceDelegationToken>((await account.GetSpaceDelegationToken(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        await Assert.ThrowsAsync<HttpRequestException>(() => reader.AuthorizeSpaceSync(s_space, delegation, cancellationToken: TestContext.Current.CancellationToken));
        Assert.True(delegation.IsUsed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnusableCredentialsFailBeforeRecordHostResolution(bool expired)
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>((await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        int requests = fixture.Requests;
        if (expired)
        {
            fixture.Clock.Advance(TimeSpan.FromMinutes(10));
            await Assert.ThrowsAsync<InvalidOperationException>(() => reader.GetSpaceRecord(s_record, credential, TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ListSpaceWriters(s_space, credential, cancellationToken: TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<InvalidOperationException>(() => reader.GetSpaceBlob(
                s_space,
                s_author,
                s_blobCid,
                credential,
                TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ListSpaceBlobs(
                s_space,
                s_author,
                credential,
                cancellationToken: TestContext.Current.CancellationToken));
        }
        else
        {
            credential.Dispose();
            await Assert.ThrowsAsync<ObjectDisposedException>(() => reader.GetSpaceRecord(s_record, credential, TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<ObjectDisposedException>(() => reader.ListSpaceWriters(s_space, credential, cancellationToken: TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<ObjectDisposedException>(() => reader.GetSpaceBlob(
                s_space,
                s_author,
                s_blobCid,
                credential,
                TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<ObjectDisposedException>(() => reader.ListSpaceBlobs(
                s_space,
                s_author,
                credential,
                cancellationToken: TestContext.Current.CancellationToken));
        }

        Assert.Equal(requests, fixture.Requests);
    }

    [Theory]
    [InlineData("issuer", "BadJwtIss")]
    [InlineData("subject", "BadJwtSub")]
    [InlineData("audience", "BadJwtAudience")]
    [InlineData("binding", "BadJwtCnf")]
    [InlineData("type", "BadJwtType")]
    [InlineData("type-and-missing-algorithm", "BadJwtType")]
    [InlineData("algorithm", "BadJwtSignature")]
    [InlineData("kid", "BadJwt")]
    [InlineData("expired", "JwtExpired")]
    [InlineData("long-lived", "BadJwt")]
    [InlineData("future", "BadJwt")]
    [InlineData("not-before", "BadJwt")]
    [InlineData("missing-id", "BadJwt")]
    [InlineData("duplicate", "BadJwt")]
    [InlineData("signature", "BadJwtSignature")]
    public async Task AuthorizationRejectsUntrustedCredentialClaimsAndSignatures(string mutation, string code)
    {
        using SpaceTestServer fixture = new() { TokenMutation = mutation };
        using AtProtoAgent reader = fixture.CreateAgent(false);
        SpaceTokenException exception = await Assert.ThrowsAsync<SpaceTokenException>(
            () => reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(code, exception.Code);
        if (mutation == "signature")
        {
            Assert.IsType<InvalidDataException>(exception.InnerException);
        }
    }

    [Fact]
    public async Task TokenLifetimeIsRecheckedAfterIssuerResolution()
    {
        using SpaceTestServer fixture = new() { ExpireDuringResolution = true };
        using AtProtoAgent reader = fixture.CreateAgent(false);
        SpaceTokenException exception = await Assert.ThrowsAsync<SpaceTokenException>(
            () => reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("JwtExpired", exception.Code);
    }

    [Theory]
    [InlineData("delegation-audience", "BadJwtAudience")]
    [InlineData("delegation-binding", "BadJwtCnf")]
    public async Task DelegationRejectsInvalidAudienceOrConfirmation(string mutation, string code)
    {
        using SpaceTestServer fixture = new() { TokenMutation = mutation };
        using AtProtoAgent account = fixture.CreateAgent(true);

        SpaceTokenException exception = await Assert.ThrowsAsync<SpaceTokenException>(
            () => account.GetSpaceDelegationToken(s_space, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(code, exception.Code);
    }

    [Theory]
    [InlineData("getRecord", "InvalidSpaceMac")]
    [InlineData("getRecord", "RecordNotFound")]
    [InlineData("getRecord", "SpaceNotFound")]
    [InlineData("getRecord", "RepoNotFound")]
    [InlineData("getRecord", "RepoTakendown")]
    [InlineData("getRecord", "RepoSuspended")]
    [InlineData("getRecord", "RepoDeactivated")]
    [InlineData("listRecords", "SpaceNotFound")]
    [InlineData("listRecords", "RepoNotFound")]
    [InlineData("listRecords", "RepoTakendown")]
    [InlineData("listRecords", "RepoSuspended")]
    [InlineData("listRecords", "RepoDeactivated")]
    [InlineData("listRecords", "InvalidCursor")]
    public async Task ReadErrorsDoNotRequireMacAndPreserveAtError(string endpoint, string error)
    {
        using SpaceTestServer fixture = new() { ErrorEndpoint = endpoint, Error = error };
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>((await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        AtErrorDetail? detail;
        if (endpoint == "getRecord")
        {
            AtProtoHttpResult<AtProtoRepositoryRecord> response = await reader.GetSpaceRecord(s_record, credential, TestContext.Current.CancellationToken);
            Assert.False(response.Succeeded);
            detail = response.AtErrorDetail;
        }
        else
        {
            AtProtoHttpResult<PagedReadOnlyCollection<AtProtoRepositoryRecord>> response = await reader.ListSpaceRecords(
                space: s_space,
                repo: s_author,
                credential: credential,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.False(response.Succeeded);
            detail = response.AtErrorDetail;
        }

        Assert.Equal(error, detail!.Error);
        Assert.NotEqual(typeof(AtErrorDetail), detail.GetType());
    }

    [Theory]
    [InlineData("body", false)]
    [InlineData("uri", false)]
    [InlineData("cid", true)]
    [InlineData("null-cid", false)]
    [InlineData("invalid-json", false)]
    [InlineData("mac", true)]
    [InlineData("missing-mac", true)]
    public async Task RecordReadRejectsTamperingWithoutReturningUnverifiedData(string mutation, bool macFailure)
    {
        using SpaceTestServer fixture = new() { RecordMutation = mutation };
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>((await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        Task read() => reader.GetSpaceRecord(s_record, credential, TestContext.Current.CancellationToken);
        SpaceException exception = macFailure
            ? await Assert.ThrowsAsync<SpaceMacException>(read)
            : await Assert.ThrowsAsync<SpaceRepoVerificationException>(read);
        Assert.Equal(macFailure ? "InvalidSpaceMac" : "InvalidSpaceRepo", exception.Code);
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("wrong-cid")]
    [InlineData("missing-value")]
    [InlineData("wrong-collection")]
    [InlineData("too-many")]
    public async Task ListingsRejectInconsistentRecordData(string mutation)
    {
        using SpaceTestServer fixture = new() { ListingMutation = mutation };
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>((await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        SpaceRepoVerificationException exception = await Assert.ThrowsAsync<SpaceRepoVerificationException>(() => reader.ListSpaceRecords(
            space: s_space,
            repo: s_author,
            credential: credential,
            collection: new Nsid("app.bsky.bookmark"),
            limit: 1,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("InvalidSpaceRepo", exception.Code);
    }

    [Fact]
    public async Task ListingCanExcludeValuesWithoutPretendingToVerifyAResponseMac()
    {
        using SpaceTestServer fixture = new();
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>((await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        AtProtoHttpResult<PagedReadOnlyCollection<AtProtoRepositoryRecord>> response = await reader.ListSpaceRecords(
            space: s_space,
            repo: s_author,
            credential: credential,
            excludeValues: true,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(response.Succeeded);
        Assert.Null(Assert.Single(response.Result).Value);
        Assert.False(response.HttpResponseHeaders!.Contains("Signature"));
    }

    [Theory]
    [InlineData("listRecords", false, 1, "fixture-cursor")]
    [InlineData("listRecordsExcluded", true, 1, null)]
    [InlineData("listRecordsNext", false, 0, null)]
    public async Task ListingsReplaySanitizedAlphaResponses(string capture, bool excludeValues, int count, string? cursor)
    {
        using SpaceTestServer fixture = new() { ListingCapture = await LoadAlphaCapture(capture) };
        using AtProtoAgent reader = fixture.CreateAgent(false);
        using SpaceCredential credential = Assert.IsType<SpaceCredential>((await reader.AuthorizeSpaceSync(s_space, cancellationToken: TestContext.Current.CancellationToken)).Result);
        AtProtoHttpResult<PagedReadOnlyCollection<AtProtoRepositoryRecord>> result = await reader.ListSpaceRecords(
            space: s_space,
            repo: s_author,
            credential: credential,
            collection: new Nsid("org.example.space.plan"),
            limit: 1,
            excludeValues: excludeValues,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Succeeded);
        Assert.Equal(count, result.Result.Count);
        Assert.Equal(cursor, result.Result.Cursor);
        if (count == 1)
        {
            Assert.Equal(new Cid("bafyreicyj7vwd46tjxojgmo3x6hy6witjvohdthvddogfnwgttawpnxk6a"), result.Result[0].Cid);
            Assert.Equal(excludeValues, result.Result[0].Value is null);
        }
    }

    [Fact]
    public async Task OriginalAlphaRecordValueMatchesThePdsCanonicalCid()
    {
        JsonElement capture = await LoadAlphaCapture("getRecord");
        SpaceRecordResponse? record = capture.Deserialize(SpaceSourceGenerationContext.Default.SpaceRecordResponse);
        Assert.NotNull(record);
        Assert.True(record.Uri.IsRecord);
        Assert.Equal(new Nsid("org.example.space.plan"), record.Uri.Collection);
        Assert.Equal("space credential live check", record.Value.GetProperty("text").GetString());
        Assert.Equal(record.Cid, Cid.FromDagCbor(DagCbor.FromJsonElement(record.Value)));
    }

    [Fact]
    public async Task RedactedAlphaCredentialResponsesUseRegisteredSourceGeneratedMetadata()
    {
        JsonElement delegation = await LoadAlphaCapture("getDelegationToken");
        JsonElement authorization = await LoadAlphaCapture("authorizeSpaceSync");
        SpaceDelegationResponse? token = delegation.Deserialize(SpaceSourceGenerationContext.Default.SpaceDelegationResponse);
        AuthorizeSpaceSyncResponse? credential = authorization.Deserialize(SpaceSourceGenerationContext.Default.AuthorizeSpaceSyncResponse);
        Assert.NotNull(token);
        Assert.NotNull(credential);
        Assert.Equal("<redacted>", token.Token);
        Assert.Equal("<redacted>", credential.Credential);
        Assert.Equal(new TimestampIdentifier("3n3cwms7dcm2j"), credential.SpaceRev);
    }

    [Fact]
    public async Task RedactedAlphaSyncResponsesUseRegisteredSourceGeneratedMetadata()
    {
        JsonElement latestJson = await LoadAlphaCapture("getLatestCommit");
        JsonElement operationsJson = await LoadAlphaCapture("listRepoOps");
        SpaceLatestCommitResponse? latest = latestJson.Deserialize(SpaceSourceGenerationContext.Default.SpaceLatestCommitResponse);
        SpaceRepoOpsPage? operations = operationsJson.Deserialize(SpaceSourceGenerationContext.Default.SpaceRepoOpsPage);

        Assert.NotNull(latest);
        Assert.NotNull(operations);
        Assert.Equal("did:plc:fixture", latest.Commit.Repo.Value);
        Assert.Equal(32, latest.Commit.Data.ToBytes().Length);
        Assert.Equal(3, operations.Ops.Count);
        Assert.Null(operations.Ops[0].Prev);
        Assert.NotNull(operations.Ops[1].Prev);
        Assert.All(operations.Ops, operation => Assert.NotNull(operation.Cid));
    }

    /// <summary>Loads only sanitized response bodies; captured JWTs and MAC secrets are deliberately not retained.</summary>
    private static async Task<JsonElement> LoadAlphaCapture(string name)
    {
        await using Stream stream = typeof(SpaceCredentialTests).Assembly.GetManifestResourceStream(
            "idunno.AtProto.Integration.Test.TestData.SpaceAlphaResponses.json") ??
            throw new InvalidOperationException("The Spaces alpha response fixture is missing.");
        using JsonDocument document = await JsonDocument.ParseAsync(stream, cancellationToken: TestContext.Current.CancellationToken);
        return document.RootElement.GetProperty(name).GetProperty("body").Clone();
    }

    /// <summary>Provides independently signed JWTs, proof verification and recipient-side HPKE for the test transport.</summary>
    private sealed class SpaceTestServer : IDisposable
    {
        private readonly ECDsa _issuer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly ECDiffieHellman _recipient = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        private readonly Dictionary<string, Did> _credentials = new(StringComparer.Ordinal);
        private readonly TestServer _server;
        private int _spaceCredentialRequestCount;
        private int _spaceCredentialRejectionCount;

        /// <summary>Creates a fixed-clock authority, user PDS and record-author PDS on one test transport.</summary>
        internal SpaceTestServer()
        {
            _server = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, Handle);
            HttpClient = _server.CreateClient();
        }

        internal FakeTimeProvider Clock { get; } = new(new DateTimeOffset(
            year: 2026,
            month: 11,
            day: 27,
            hour: 12,
            minute: 0,
            second: 0,
            offset: TimeSpan.Zero));
        internal HttpClient HttpClient { get; }
        internal string? ErrorEndpoint { get; init; }
        internal string? Error { get; init; }
        internal string? TokenMutation { get; init; }
        internal string? RecordMutation { get; init; }
        internal string? ListingMutation { get; init; }
        internal JsonElement? ListingCapture { get; init; }
        internal string? WriterListing { get; init; }
        internal string? NextWriterListing { get; init; }
        internal string? BlobListing { get; init; }
        internal byte[]? BlobBytes { get; init; }
        internal string? SyncMutation { get; init; }
        internal bool InvalidKemKey { get; init; }
        internal bool ExpireDuringResolution { get; init; }
        internal bool FailAuthorizationTransport { get; init; }
        internal bool UseDefaultDirectory { get; init; }
        internal bool OwnAccountAuth { get; init; }
        internal int CredentialLifetimeSeconds { get; init; } = 600;
        internal int? OperationCount { get; init; }
        internal int RejectSpaceCredentialRequests { get; init; }
        internal Func<CancellationToken, Task>? OnAuthorizationReceived { get; init; }
        internal bool DelegationProvided { get; private set; }
        internal string? LastClientAttestation { get; private set; }
        internal int Authorizations { get; private set; }
        internal int WriterListRequests { get; private set; }
        internal int RejectedSpaceCredentialRequests => Volatile.Read(ref _spaceCredentialRejectionCount);
        internal int Requests { get; private set; }
        internal List<Did> KeyShares { get; } = [];
        internal string? LastCursor { get; private set; }
        internal string? LastWriterLimit { get; private set; }
        internal string? LastBlobCursor { get; private set; }
        internal string? LastBlobLimit { get; private set; }
        internal string? LastSyncCursor { get; private set; }
        internal string? LastSyncSince { get; private set; }
        internal string? LastSyncLimit { get; private set; }
        internal List<Did> SyncKeyShares { get; } = [];

        /// <summary>Creates an agent with optional account credentials but one fixed clock for the complete flow.</summary>
        internal AtProtoAgent CreateAgent(bool authenticated)
        {
            AtProtoAgent agent = new(
                service: TestServerBuilder.DefaultUri,
                httpClientFactory: new TestHttpClientFactory(_server),
                options: new AtProtoAgentOptions
                {
                    TimeProvider = Clock,
                    EnableBackgroundTokenRefresh = false,
                    PlcDirectoryServer = UseDefaultDirectory ? new Uri("https://plc.directory") : TestServerBuilder.DefaultUri
                });
            if (authenticated)
            {
                agent.Credentials = new AccessCredentials(
                    service: TestServerBuilder.DefaultUri,
                    authenticationType: AuthenticationType.UsernamePassword,
                    accessToken: JwtBuilder.CreateJwt(OwnAccountAuth ? s_author : s_user, timeProvider: Clock),
                    refreshToken: "refresh",
                    did: OwnAccountAuth ? s_author : s_user);
            }

            return agent;
        }

        /// <summary>Releases the HTTP transport and both owned private test keys.</summary>
        public void Dispose()
        {
            HttpClient.Dispose();
            _server.Dispose();
            _issuer.Dispose();
            _recipient.Dispose();
        }

        /// <summary>Dispatches protocol requests and validates authentication at each endpoint.</summary>
        private async Task Handle(HttpContext context)
        {
            Requests++;
            context.Response.ContentType = "application/json";
            string path = context.Request.Path.Value!;
            if (path.StartsWith("/did:plc:", StringComparison.Ordinal))
            {
                Assert.Equal(UseDefaultDirectory ? "plc.directory" : TestServerBuilder.DefaultUri.Host, context.Request.Host.Host);
                Assert.False(context.Request.Headers.ContainsKey("Authorization"));
                Did did = new(path[1..]);
                ECParameters parameters = did == s_author ? _recipient.ExportParameters(false) : _issuer.ExportParameters(false);
                string fragment = did == s_author ? "atproto_kem" : "atproto";
                string multikey = did == s_author && InvalidKemKey
                    ? "zInvalid"
                    : SpaceCrypto.ToDidKey(parameters).Value["did:key:".Length..];
                await context.Response.WriteAsync($$"""
                    {"id":"{{did}}","verificationMethod":[{"id":"{{did}}#{{fragment}}","type":"Multikey","controller":"{{did}}","publicKeyMultibase":"{{multikey}}"}],"service":[{"id":"#atproto_pds","type":"AtprotoPersonalDataServer","serviceEndpoint":"{{TestServerBuilder.DefaultUri}}"}]}
                    """);
                if (ExpireDuringResolution && Authorizations > 0)
                {
                    Clock.Advance(TimeSpan.FromMinutes(10));
                }

                return;
            }

            string endpoint = path["/xrpc/com.atproto.space.".Length..];
            if (endpoint == "authorizeSpaceSync")
            {
                Authorizations++;
                if (FailAuthorizationTransport)
                {
                    throw new HttpRequestException("The authority observed the request but the transport failed.");
                }

                Assert.Equal("POST", context.Request.Method);
                Assert.False(context.Request.Headers.ContainsKey("Authorization"));
                using JsonDocument request = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
                Assert.Equal(s_space.ToString(), request.RootElement.GetProperty("space").GetString());
                DelegationProvided = request.RootElement.TryGetProperty("delegationToken", out JsonElement delegation) &&
                    delegation.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrEmpty(delegation.GetString());
                LastClientAttestation = request.RootElement.TryGetProperty("clientAttestation", out JsonElement attestation)
                    ? attestation.GetString()
                    : null;
                Did key = new(request.RootElement.GetProperty("credentialKey").GetString()!);
                using ECDiffieHellman parsed = SpaceCrypto.ParseDidKey(key);
                if (request.RootElement.TryGetProperty("notify", out JsonElement notify))
                {
                    Assert.Equal("https://app.example/notify", notify.GetProperty("endpoint").GetString());
                    Assert.Equal("notification-secret", notify.GetProperty("token").GetString());
                    Assert.True(request.RootElement.TryGetProperty("clientAttestation", out _));
                }

                if (OnAuthorizationReceived is not null)
                {
                    await OnAuthorizationReceived(context.RequestAborted);
                }

                if (ErrorEndpoint == endpoint)
                {
                    await WriteError(context);
                    return;
                }

                string credential = SignToken(key);
                _credentials.Add(credential, key);
                await context.Response.WriteAsync(JsonSerializer.Serialize(new { credential }));
                return;
            }

            Assert.Equal("GET", context.Request.Method);
            Assert.Equal(s_space.ToString(), context.Request.Query["space"].ToString());
            if (endpoint == "getDelegationToken")
            {
                Assert.StartsWith("Bearer ", context.Request.Headers.Authorization.ToString());
                await context.Response.WriteAsync(JsonSerializer.Serialize(new { token = SignToken(null) }));
                return;
            }

            Did audience = endpoint == "listWriters" ? s_space.SpaceDid : s_author;
            if (endpoint != "listWriters")
            {
                Assert.Equal(s_author.Value, context.Request.Query["repo"].ToString());
            }

            if (OwnAccountAuth && endpoint != "listWriters")
            {
                Assert.StartsWith("Bearer ", context.Request.Headers.Authorization.ToString());
                Assert.False(context.Request.Headers.ContainsKey("Atproto-Space-Audience"));
                Assert.False(context.Request.Headers.ContainsKey("Signature"));
            }
            else
            {
                VerifyProof(context, audience);
            }
            int requestNumber = Interlocked.Increment(ref _spaceCredentialRequestCount);
            if (requestNumber <= RejectSpaceCredentialRequests)
            {
                Interlocked.Increment(ref _spaceCredentialRejectionCount);
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsync(
                    JsonSerializer.Serialize(new { error = "AuthenticationRequired", message = "credential rejected" }));
                return;
            }

            if (ErrorEndpoint == endpoint)
            {
                await WriteError(context);
                return;
            }

            if (endpoint == "listWriters")
            {
                Assert.False(context.Request.Query.ContainsKey("repo"));
                LastCursor = context.Request.Query["cursor"].ToString();
                LastWriterLimit = context.Request.Query["limit"].ToString();
                WriterListRequests++;
                await context.Response.WriteAsync((WriterListRequests > 1 ? NextWriterListing : null) ?? WriterListing ?? """
                    {"repos":[{"$type":"com.atproto.space.defs#repoWrite","repo":"did:plc:writer","repoRev":"3k4duaz5vfs2b","data":{"$bytes":"AQID"},"spaceRev":"3k4duaz5vfs2b"},{"$type":"com.atproto.space.defs#repoRemoved","repo":"did:plc:user","spaceRev":"3k4duaz5vfs2c"}],"cursor":"next"}
                    """);
                return;
            }

            if (endpoint == "getBlob")
            {
                Assert.Equal(s_blobCid.Value, context.Request.Query["cid"].ToString());
                byte[] blob = BlobBytes ?? s_blobBytes;
                context.Response.ContentType = "image/png";
                context.Response.ContentLength = blob.Length;
                await context.Response.Body.WriteAsync(blob, context.RequestAborted);
                return;
            }

            if (endpoint == "listBlobs")
            {
                LastBlobCursor = context.Request.Query["cursor"].ToString();
                LastBlobLimit = context.Request.Query["limit"].ToString();
                await context.Response.WriteAsync(
                    BlobListing ?? JsonSerializer.Serialize(new { cids = new[] { s_cid.Value }, cursor = "next &/blob" }));
                return;
            }

            if (endpoint is "getLatestCommit" or "getRepo" or "listRepoOps")
            {
                if (endpoint == "listRepoOps")
                {
                    LastSyncCursor = context.Request.Query["cursor"].ToString();
                    LastSyncSince = context.Request.Query["since"].ToString();
                    LastSyncLimit = context.Request.Query["limit"].ToString();
                }

                SetCommitMac(context);
                if (endpoint == "getLatestCommit")
                {
                    await context.Response.WriteAsync(new JsonObject
                    {
                        ["commit"] = CreateCommitJson(hasRecord: SyncMutation == "sync-record")
                    }.ToJsonString());
                    return;
                }

                if (endpoint == "getRepo")
                {
                    context.Response.ContentType = "application/vnd.dasl.star";
                    await context.Response.Body.WriteAsync(CreateEmptyStarArchive(SyncMutation), context.RequestAborted);
                    return;
                }

                JsonObject op = new()
                {
                    ["rev"] = SyncMutation == "operation-null-rev" ? null : "3k4duaz5vfs2b",
                    ["collection"] = SyncMutation == "operation-null-collection" ? null : s_record.Collection!.ToString(),
                    ["rkey"] = SyncMutation == "operation-null-rkey" ? null : s_record.RecordKey!.Value,
                    ["cid"] = SyncMutation == "operation-cid" ? Cid.FromDagCbor([0xa0]).Value : s_cid.Value,
                    ["prev"] = null
                };
                if (SyncMutation is not ("sync-record" or "sync-record-double"))
                {
                    op["value"] = new JsonObject { ["text"] = "plan" };
                }

                JsonArray operations = [op];
                for (int i = 1; i < OperationCount; i++)
                {
                    operations.Add(op.DeepClone());
                }

                if (SyncMutation == "sync-record-double")
                {
                    operations.Add(new JsonObject
                    {
                        ["rev"] = "3k4duaz5vfs2b",
                        ["collection"] = s_record.Collection!.ToString(),
                        ["rkey"] = s_record.RecordKey!.Value,
                        ["cid"] = s_cid.Value,
                        ["prev"] = s_cid.Value,
                        ["value"] = new JsonObject { ["text"] = "plan" }
                    });
                }

                await context.Response.WriteAsync(new JsonObject
                {
                    ["ops"] = operations,
                    ["commit"] = CreateCommitJson(hasRecord: SyncMutation is "sync-record" or "sync-record-double"),
                    ["cursor"] = SyncMutation is "sync-record" or "sync-record-double" ? null : "next"
                }.ToJsonString());
                return;
            }

            if (endpoint == "getRecord")
            {
                Assert.Equal(s_record.Collection!.ToString(), context.Request.Query["collection"].ToString());
                Assert.Equal(s_record.RecordKey!.Value, context.Request.Query["rkey"].ToString());
                JsonObject recordValue = new() { ["text"] = RecordMutation == "body" ? "altered" : "plan" };
                if (RecordMutation == "typed")
                {
                    recordValue["$type"] = s_record.Collection!.ToString();
                }

                Cid recordCid = RecordMutation == "typed"
                    ? Cid.FromDagCbor(DagCbor.FromJsonElement(JsonSerializer.SerializeToElement(recordValue)))
                    : s_cid;
                if (!OwnAccountAuth)
                {
                const string prefix = "mac=(\"atproto-space-record\";sf);keyid=\"";
                string accept = context.Request.Headers["Accept-Signature"].ToString();
                Assert.StartsWith(prefix, accept);
                Did share = new(accept[prefix.Length..accept.IndexOf("\";tag=", StringComparison.Ordinal)]);
                Assert.EndsWith("\";tag=\"atproto-space-record\"", accept);
                KeyShares.Add(share);
                using ECDiffieHellman sender = SpaceCrypto.ParseDidKey(share);
                byte[] secret = RecipientExport(sender);
                try
                {
                    string metadata = $"uri=\"{s_record}\", cid=\"{recordCid}\"";
                    string parameters = $"(\"atproto-space-record\";sf);keyid=\"{share}\";tag=\"atproto-space-record\";extra=42";
                    byte[] mac = HMACSHA256.HashData(secret, Encoding.ASCII.GetBytes($"\"atproto-space-record\";sf: {metadata}\n\"@signature-params\": {parameters}"));
                    if (RecordMutation == "mac")
                    {
                        mac[0] ^= 1;
                    }

                    if (RecordMutation != "missing-mac")
                    {
                        context.Response.Headers["Atproto-Space-Record"] = $"uri=\"{s_record}\",  cid=\"{recordCid}\"";
                        context.Response.Headers["Signature-Input"] = "relabel=" + parameters.Replace(";extra=42", ";extra=00042", StringComparison.Ordinal);
                        context.Response.Headers["Signature"] = "relabel=:" + Convert.ToBase64String(mac) + ":";
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(secret);
                }
                }
                else
                {
                    Assert.False(context.Request.Headers.ContainsKey("Accept-Signature"));
                }

                if (RecordMutation == "invalid-json")
                {
                    await context.Response.WriteAsync("{");
                    return;
                }

                await context.Response.WriteAsync(JsonSerializer.Serialize(new
                {
                    uri = RecordMutation == "uri" ? s_space.ToString() : s_record.ToString(),
                    cid = RecordMutation switch
                    {
                        "null-cid" => null,
                        "cid" => Cid.FromDagCbor([0xa0]).Value,
                        _ => recordCid.Value
                    },
                    value = recordValue
                }));
                return;
            }

            Assert.Equal("listRecords", endpoint);
            Assert.False(context.Request.Headers.ContainsKey("Accept-Signature"));
            if (ListingCapture is JsonElement capture)
            {
                await context.Response.WriteAsync(capture.GetRawText());
                return;
            }

            LastCursor = context.Request.Query["cursor"].ToString();
            bool excludeValues = context.Request.Query["excludeValues"] == "true";
            JsonObject entry = new()
            {
                ["collection"] = ListingMutation == "wrong-collection" ? "app.bsky.other" : s_record.Collection!.ToString(),
                ["rkey"] = s_record.RecordKey!.Value,
                ["cid"] = ListingMutation == "wrong-cid" ? Cid.FromDagCbor([0xa0]).Value : s_cid.Value
            };
            if (!excludeValues && ListingMutation != "missing-value")
            {
                entry["value"] = new JsonObject { ["text"] = "plan" };
            }

            JsonArray records = new(entry);
            if (ListingMutation is "duplicate" or "too-many")
            {
                JsonNode another = entry.DeepClone();
                if (ListingMutation == "too-many")
                {
                    another["rkey"] = "another";
                }

                records.Add(another);
            }

            await context.Response.WriteAsync(new JsonObject { ["records"] = records, ["cursor"] = "next &/record" }.ToJsonString());
        }

        /// <summary>Builds a signed STAR archive, optionally including malformed framing or records.</summary>
        private static byte[] CreateEmptyStarArchive(string? mutation)
        {
            if (mutation == "star-truncated")
            {
                return [0x2a, 0x6c, 0x01, 0x00];
            }

            JsonObject metadata = CreateCommitJson(
                invalidDigest: mutation == "star-digest",
                hasRecord: mutation == "star-valid-record");
            if (mutation != "star-missing-type")
            {
                metadata["$type"] = mutation == "star-profile" ? "another-profile" : "atproto-space-repo";
            }
            using JsonDocument document = JsonDocument.Parse(metadata.ToJsonString());
            byte[] metadataBytes = mutation == "star-metadata" ? [0xff] : DagCbor.FromJsonElement(document.RootElement);
            using MemoryStream archive = new();
            byte[] magic = mutation == "star-magic" ? [0x2b, 0x6c, 0x01, 0x00] : [0x2a, 0x6c, 0x01, 0x00];
            archive.Write(magic);
            WriteVarint(archive, metadataBytes.Length);
            archive.Write(metadataBytes);
            if (mutation == "star-control")
            {
                archive.WriteByte(2);
            }
            else if (mutation is "star-bad-collection" or "star-bad-rkey" or "star-bad-utf8" or
                "star-bad-value" or "star-not-map" or "star-duplicate" or "star-valid-record")
            {
                byte[] path = mutation switch
                {
                    "star-bad-collection" => Encoding.UTF8.GetBytes("invalid/record"),
                    "star-bad-rkey" => Encoding.UTF8.GetBytes("app.bsky.bookmark/.."),
                    "star-bad-utf8" => [0xff],
                    _ => Encoding.UTF8.GetBytes("app.bsky.bookmark/record")
                };
                byte[] value = mutation switch
                {
                    "star-bad-value" => [0xff],
                    "star-not-map" => [0x00],
                    "star-valid-record" => Convert.FromHexString("A1647465787464706C616E"),
                    _ => [0xa0]
                };
                int count = mutation == "star-duplicate" ? 2 : 1;
                for (int i = 0; i < count; i++)
                {
                    archive.WriteByte(1);
                    WriteVarint(archive, path.Length);
                    archive.Write(path);
                    WriteVarint(archive, value.Length);
                    archive.Write(value);
                }

                archive.WriteByte(0);
            }
            else
            {
                archive.WriteByte(0);
                if (mutation == "star-trailing")
                {
                    archive.WriteByte(1);
                }
            }

            return archive.ToArray();
        }

        /// <summary>Creates commit JSON whose data matches the LtHash of an empty record set.</summary>
        private static JsonObject CreateCommitJson(bool invalidDigest = false, bool hasRecord = false) =>
            new()
            {
                ["ver"] = 1,
                ["repo"] = s_author.Value,
                ["space"] = s_space.ToString(),
                ["rev"] = "3k4duaz5vfs2b",
                ["data"] = new JsonObject
                {
                    ["$bytes"] = Convert.ToBase64String(
                        invalidDigest
                            ? new byte[32]
                            : hasRecord
                                ? new SpaceLtHash().Add($"{s_record.Collection}/{s_record.RecordKey}/{s_cid}").GetDigest()
                                : SHA256.HashData(new byte[2048]))
                }
            };

        /// <summary>Verifies the requested MAC profile and independently signs its authenticated commit.</summary>
        private void SetCommitMac(HttpContext context)
        {
            const string prefix = "mac=(\"atproto-space-commit\";sf);keyid=\"";
            string accept = context.Request.Headers["Accept-Signature"].ToString();
            Assert.StartsWith(prefix, accept);
            int keyEnd = accept.IndexOf("\";tag=", prefix.Length, StringComparison.Ordinal);
            Did share = new(accept[prefix.Length..keyEnd]);
            Assert.Equal($"mac=(\"atproto-space-commit\";sf);keyid=\"{share}\";tag=\"atproto-space-commit\"", accept);
            SyncKeyShares.Add(share);

            if (SyncMutation == "missing-mac")
            {
                return;
            }

            JsonObject commit = CreateCommitJson(
                invalidDigest: SyncMutation == "star-digest",
                hasRecord: SyncMutation is "star-valid-record" or "sync-record" or "sync-record-double");
            byte[] data = Convert.FromBase64String(commit["data"]!["$bytes"]!.GetValue<string>());
            string metadata = $"ver=1, repo=\"{s_author}\", space=\"{s_space}\", rev=\"3k4duaz5vfs2b\", data=:{Convert.ToBase64String(data)}:";
            string parameters = $"(\"atproto-space-commit\";sf);keyid=\"{share}\";tag=\"atproto-space-commit\";alg=\"hmac-sha256\"";
            using ECDiffieHellman sender = SpaceCrypto.ParseDidKey(share);
            byte[] secret = RecipientExport(sender);
            try
            {
                byte[] signature = HMACSHA256.HashData(
                    secret,
                    Encoding.ASCII.GetBytes($"\"atproto-space-commit\";sf: {metadata}\n\"@signature-params\": {parameters}"));
                if (SyncMutation == "mac")
                {
                    signature[0] ^= 1;
                }

                context.Response.Headers["Atproto-Space-Commit"] = metadata;
                context.Response.Headers["Signature-Input"] = "sig1=" + parameters;
                context.Response.Headers["Signature"] = "sig1=:" + Convert.ToBase64String(signature) + ":";
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secret);
            }

        }

        /// <summary>Writes an unsigned LEB128 length for a STAR archive frame.</summary>
        private static void WriteVarint(Stream stream, int value)
        {
            uint remaining = (uint)value;
            while (remaining >= 0x80)
            {
                stream.WriteByte((byte)(remaining | 0x80));
                remaining >>= 7;
            }

            stream.WriteByte((byte)remaining);
        }

        /// <summary>Verifies the request using an independently constructed RFC 9421 signature base.</summary>
        private void VerifyProof(HttpContext context, Did audience)
        {
            string authorization = context.Request.Headers.Authorization.ToString();
            const string scheme = "Atproto-Space-Credential ";
            Assert.StartsWith(scheme, authorization);
            Did key = _credentials[authorization[scheme.Length..]];
            Assert.Equal(audience.Value, context.Request.Headers["Atproto-Space-Audience"].ToString());
            const string parameters = "(\"authorization\" \"atproto-space-audience\");tag=\"atproto-space-credential\"";
            Assert.Equal("sig=" + parameters, context.Request.Headers["Signature-Input"].ToString());
            string signature = context.Request.Headers["Signature"].ToString();
            using ECDiffieHellman publicKey = SpaceCrypto.ParseDidKey(key);
            using ECDsa verifier = ECDsa.Create(publicKey.ExportParameters(false));
            Assert.True(verifier.VerifyData(
                data: Encoding.ASCII.GetBytes($"\"authorization\": {authorization}\n\"atproto-space-audience\": {audience}\n\"@signature-params\": {parameters}"),
                signature: Convert.FromBase64String(signature[5..^1]),
                hashAlgorithm: HashAlgorithmName.SHA256,
                signatureFormat: DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        }

        /// <summary>Signs the test token, optionally mutating one untrusted claim or header.</summary>
        internal string SignToken(Did? key)
        {
            bool credential = key is not null;
            JsonObject header = new()
            {
                ["alg"] = "ES256",
                ["kid"] = "#atproto",
                ["typ"] = credential ? "atproto-space-credential+jwt" : "atproto-space-delegation+jwt"
            };
            JsonObject payload = new()
            {
                ["iss"] = credential ? s_space.SpaceDid.Value : s_user.Value,
                ["sub"] = s_space.ToString(),
                ["iat"] = Clock.GetUtcNow().ToUnixTimeSeconds(),
                ["exp"] = Clock.GetUtcNow().AddSeconds(credential ? CredentialLifetimeSeconds : 60).ToUnixTimeSeconds(),
                ["jti"] = Guid.NewGuid().ToString()
            };
            if (credential)
            {
                payload["cnf"] = new JsonObject { ["kid"] = key!.Value };
            }
            else
            {
                payload["aud"] = $"{s_space.SpaceDid}#atproto_pds";
                if (TokenMutation == "delegation-audience")
                {
                    payload["aud"] = "unexpected";
                }
                else if (TokenMutation == "delegation-binding")
                {
                    payload["cnf"] = new JsonObject { ["kid"] = "did:key:unexpected" };
                }
            }

            if (credential)
            {
                switch (TokenMutation)
                {
                    case "issuer": payload["iss"] = s_user.Value; break;
                    case "subject": payload["sub"] = s_record.ToString(); break;
                    case "audience": payload["aud"] = "unexpected"; break;
                    case "binding": payload["cnf"]!["kid"] = "did:key:wrong"; break;
                    case "type": header["typ"] = "atproto-space-delegation+jwt"; break;
                    case "type-and-missing-algorithm": header["typ"] = "atproto-space-delegation+jwt"; header.Remove("alg"); break;
                    case "algorithm": header["alg"] = "ES256K"; break;
                    case "kid": header["kid"] = "#wrong"; break;
                    case "expired": payload["exp"] = Clock.GetUtcNow().ToUnixTimeSeconds(); break;
                    case "long-lived": payload["exp"] = Clock.GetUtcNow().AddMinutes(61).ToUnixTimeSeconds(); break;
                    case "future": payload["iat"] = Clock.GetUtcNow().AddSeconds(6).ToUnixTimeSeconds(); break;
                    case "not-before": payload["nbf"] = Clock.GetUtcNow().AddSeconds(6).ToUnixTimeSeconds(); break;
                    case "missing-id": payload.Remove("jti"); break;
                }
            }

            string claims = payload.ToJsonString();
            if (credential && TokenMutation == "duplicate")
            {
                claims = claims[..^1] + $",\"iss\":\"{s_space.SpaceDid}\"}}";
            }

            string unsigned = Encode(Encoding.UTF8.GetBytes(header.ToJsonString())) + "." + Encode(Encoding.UTF8.GetBytes(claims));
            byte[] signature = _issuer.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            if (credential && TokenMutation == "signature")
            {
                signature[0] ^= 1;
            }

            return unsigned + "." + Encode(signature);
        }

        /// <summary>Derives the recipient's export-only HPKE secret independently from the sender implementation.</summary>
        private byte[] RecipientExport(ECDiffieHellman sender)
        {
            byte[] kemId = [.. Encoding.ASCII.GetBytes("KEM"), .. new byte[] { 0, 16 }];
            byte[] suiteId = [.. Encoding.ASCII.GetBytes("HPKE"), .. new byte[] { 0, 16, 0, 1, 255, 255 }];
            byte[] Extract(byte[] id, byte[] salt, string label, byte[] input) =>
                HKDF.Extract(HashAlgorithmName.SHA256, [.. Encoding.ASCII.GetBytes("HPKE-v1"), .. id, .. Encoding.ASCII.GetBytes(label), .. input], salt);
            byte[] Expand(byte[] id, byte[] prk, string label, byte[] info) =>
                HKDF.Expand(
                    hashAlgorithmName: HashAlgorithmName.SHA256,
                    prk: prk,
                    outputLength: 32,
                    info: [0, 32, .. Encoding.ASCII.GetBytes("HPKE-v1"), .. id, .. Encoding.ASCII.GetBytes(label), .. info]);
            byte[] Point(ECParameters point) => [4, .. point.Q.X!, .. point.Q.Y!];
            using ECDiffieHellmanPublicKey publicKey = sender.PublicKey;
            byte[] dh = _recipient.DeriveRawSecretAgreement(publicKey);
            byte[] eae = Extract(id: kemId, salt: [], label: "eae_prk", input: dh);
            byte[] shared = Expand(
                id: kemId,
                prk: eae,
                label: "shared_secret",
                info: [.. Point(sender.ExportParameters(false)), .. Point(_recipient.ExportParameters(false))]);
            byte[] secret = Extract(id: suiteId, salt: shared, label: "secret", input: []);
            byte[] context = [
                0,
                .. Extract(id: suiteId, salt: [], label: "psk_id_hash", input: []),
                .. Extract(id: suiteId, salt: [], label: "info_hash", input: "atproto-mac"u8.ToArray())];
            byte[] exporter = Expand(id: suiteId, prk: secret, label: "exp", info: context);
            try
            {
                return Expand(id: suiteId, prk: exporter, label: "sec", info: []);
            }
            finally
            {
                foreach (byte[] material in new[] { dh, eae, shared, secret, exporter })
                {
                    CryptographicOperations.ZeroMemory(material);
                }
            }
        }

        /// <summary>Produces canonical JWT base64url segments without padding.</summary>
        private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        /// <summary>Returns a lexicon error without any success-response authentication fields.</summary>
        private async Task WriteError(HttpContext context)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync(JsonSerializer.Serialize(new { error = Error, message = "test endpoint error" }));
        }
    }
}
