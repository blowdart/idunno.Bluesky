// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto;
using idunno.AtProto.Labels;
using idunno.Bluesky.Labeler.Administration;
using idunno.Bluesky.Labeler.Issuance;
using idunno.Bluesky.Labeler.Moderation;
using idunno.Bluesky.Labeler.Storage;

using Microsoft.Data.Sqlite;

namespace idunno.Bluesky.Labeler.Test;

/// <summary>
/// Shared helpers for the <see cref="LabelAppealStore"/> test classes.
/// </summary>
public abstract class LabelAppealStoreTestBase
{
    private protected static readonly Did s_owner = new(TargetResolutionHandler.SubjectDid);

    private protected static readonly LabelReportSubject s_account = LabelReportSubject.Account(s_owner);

    private protected const string AppealReason = "com.atproto.moderation.defs#reasonAppeal";

    private protected const string LegacyAppealReason = "tools.ozone.report.defs#reasonAppeal";


    /// <summary>Initializes the real provider's shared administration and independently verified policy gate.</summary>
    private protected static async Task<(LabelAdministrationCaller Caller, LabelPolicyState Policy)> ActivateAsync(StoreFixture fixture)
    {
        LabelAdministrationCaller caller = await LabelPolicyStoreTests.BootstrapAsync(fixture);
        LabelPolicyState policy = await LabelPolicyStoreTests.ActivateAsync(
            (ILabelPolicyStore)fixture.Store, caller, TestContext.Current.CancellationToken);
        return (caller, policy);
    }


    /// <summary>Creates independent owner authentication for each distinct standard report submission.</summary>
    private protected static async Task<LabelModerationReport> SubmitAsync(
        ILabelStore store,
        LabelPolicyState policy,
        string tokenId,
        LabelReportSubject subject,
        string reason = AppealReason)
    {
        ModerationReportAuthenticationResult authentication = await ReportTestAuthentication.CreateAsync(s_owner, policy.DatabaseTime, tokenId);
        return Success(await ((ILabelReportStore)store).SubmitReportAsync(
            authentication, new(subject, reason), policy.Revision, TestContext.Current.CancellationToken));
    }


    /// <summary>Creates production shared issuance with a fixed clock and provider-backed moderator authority.</summary>
    private protected static LabelIssuanceService Service(
        StoreFixture fixture,
        LabelAdministrationCaller caller,
        LabelPolicyState policy,
        LabelSigningKey key,
        HttpClient http) => new(
            issuer: StoreFixture.s_issuer,
            signingKey: key,
            store: fixture.Store,
            authorizer: new LabelTeamAuthorizer((ILabelAdministrationStore)fixture.Store, caller),
            policyProvider: new TestLabelIssuancePolicyProvider(policy.Policy!.Issuance),
            httpClient: http,
            timeProvider: fixture.DatabaseClock!);

    /// <summary>Specifies appeal resolution independently of the current provider observations.</summary>
    private protected static LabelCaseDecision Decision(
        LabelModerationCase moderationCase,
        IReadOnlyCollection<LabelCaseLabelAction> actions,
        string operation,
        IReadOnlyCollection<long>? appeals,
        LabelAppealStatus? outcome) => new(
            operationId: operation,
            caseId: moderationCase.Id,
            expectedRevision: moderationCase.Revision,
            policyVersion: "v1",
            reason: "Explicit moderator review.",
            actions: actions,
            appealIds: appeals,
            appealOutcome: outcome,
            handleOtherReports: true);

    /// <summary>Preserves classified provider diagnostics when an expected operation fails.</summary>
    private protected static T Success<T>(LabelServiceResult<T> result) where T : class
    {
        Assert.True(result.Succeeded, result.Error?.Message);
        return result.Result;
    }
}

/// <summary>
/// Engine-parameterised tests; one derived class per engine lets xUnit run the engines in parallel.
/// </summary>
public abstract class LabelAppealStoreTests : LabelAppealStoreTestBase
{
    /// <summary>
    /// Gets the storage engine exercised by the inherited tests.
    /// </summary>
    protected abstract string Engine { get; }


    [Fact]
    public async Task CaptureUsesCurrentSignedTimeAndRetainsSeparateReportsAcrossRestart()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateModerationAsync(engine);
        CancellationToken token = TestContext.Current.CancellationToken;
        (LabelAdministrationCaller caller, LabelPolicyState policy) = await ActivateAsync(fixture);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        DateTimeOffset time = policy.DatabaseTime.AddHours(-4);
        SignedLabelSnapshot original = new(key.CreateLabel(
            source: StoreFixture.s_issuer, uri: s_account.Subject, value: "spam", creationTimestamp: time));
        await fixture.Store.AppendAsync(
            operationId: "manual-history",
            labels:
            [
                original,
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: s_account.Subject, value: "scam", creationTimestamp: time)),
                new(key.CreateNegation(source: StoreFixture.s_issuer, uri: s_account.Subject, value: "scam", creationTimestamp: time.AddHours(1))),
                new(key.CreateLabel(
                    source: StoreFixture.s_issuer, uri: s_account.Subject, value: "expired",
                    creationTimestamp: time, expiresAt: time.AddHours(1))),
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: s_account.Subject, value: "spam", creationTimestamp: time.AddHours(-1))),
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: "did:plc:other", value: "spam", creationTimestamp: time))
            ],
            cancellationToken: token);
        LabelModerationReport first = await SubmitAsync(fixture.Store, policy, "first", s_account);
        LabelModerationReport second = await SubmitAsync(fixture.Store, policy, "second", s_account, LegacyAppealReason);
        ILabelAppealStore restarted = (ILabelAppealStore)fixture.NewStore();
        LabelAppeal appeal = Assert.Single(Success(await restarted.GetAppealsAsync(caller, cancellationToken: token)));
        StoredLabel challenge = Assert.Single(appeal.Challenges);
        Assert.Equal(1, challenge.Sequence);
        Assert.Equal(original.GetJsonBytes(), challenge.SignedLabel.GetJsonBytes());
        Assert.Equal(LabelAppealStatus.Pending, appeal.Status);
        Assert.Equal(first.CaseId, appeal.CaseId);
        Assert.Equal(second.CaseId, appeal.CaseId);
        Assert.Equal<long>([first.Id, second.Id],
            Success(await restarted.GetAppealReportsAsync(caller, appeal.Id, cancellationToken: token)));
        Assert.Single(Success(await restarted.GetAppealReportsAsync(
            caller: caller, appealId: appeal.Id, afterReportId: first.Id, limit: 1, cancellationToken: token)));
        Assert.Equal(6, (await fixture.Store.GetStateAsync(token)).IssuedThrough);
    }


    [Fact]
    public async Task RecordAppealsCaptureOnlyTheExactCidAndAccountRemainsSeparate()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateModerationAsync(engine);
        CancellationToken token = TestContext.Current.CancellationToken;
        (LabelAdministrationCaller caller, LabelPolicyState policy) = await ActivateAsync(fixture);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        AtUri uri = new($"at://{s_owner}/app.bsky.actor.profile/self");
        Cid oldCid = new(TargetResolutionHandler.RecordCid);
        Cid newCid = new("bafyreif2pall7yry6b3sh5rttgeczzmhnnemy6rtbwwsvxeceebzxtpfwu");
        DateTimeOffset created = policy.DatabaseTime.AddHours(-1);
        await fixture.Store.AppendAsync(
            operationId: "manual-history",
            labels:
            [
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: uri.ToString(), value: "spam", creationTimestamp: created, cid: oldCid)),
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: uri.ToString(), value: "spam", creationTimestamp: created.AddMinutes(1), cid: newCid)),
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: s_account.Subject, value: "spam", creationTimestamp: created))
            ],
            cancellationToken: token);
        await SubmitAsync(fixture.Store, policy, "old", LabelReportSubject.Record(uri, oldCid));
        await SubmitAsync(fixture.Store, policy, "new", LabelReportSubject.Record(uri, newCid));
        await SubmitAsync(fixture.Store, policy, "account", s_account);
        IReadOnlyList<LabelAppeal> appeals = Success(await ((ILabelAppealStore)fixture.Store).GetAppealsAsync(caller, cancellationToken: token));
        Assert.Equal(3, appeals.Count);
        StoredLabel oldChallenge = Assert.Single(appeals[0].Challenges);
        Assert.Equal(1, oldChallenge.Sequence);
        Assert.Equal<Cid?>(oldCid, oldChallenge.SignedLabel.Label.Cid);
        StoredLabel newChallenge = Assert.Single(appeals[1].Challenges);
        Assert.Equal(2, newChallenge.Sequence);
        Assert.Equal<Cid?>(newCid, newChallenge.SignedLabel.Label.Cid);
        StoredLabel accountChallenge = Assert.Single(appeals[2].Challenges);
        Assert.Equal(3, accountChallenge.Sequence);
        Assert.Null(accountChallenge.SignedLabel.Label.Cid);
        Assert.Equal(3, appeals.Select(appeal => appeal.CaseId).Distinct().Count());
    }


    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task PinnedAppealsCaptureAndWithdrawUriWideLabelsWithoutIncludingOtherCids(int intake)
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateModerationAsync(engine);
        CancellationToken token = TestContext.Current.CancellationToken;
        (LabelAdministrationCaller caller, LabelPolicyState policy) = await ActivateAsync(fixture);
        Success(await ((ILabelAdministrationStore)fixture.Store).ChangeTeamAsync(
            caller: caller,
            change: new(
                operationId: "appeal-second-moderator",
                action: LabelTeamAction.Enroll,
                target: new("did:plc:appeal-second-moderator"),
                reason: "Keep appeal cases unassigned before review.",
                role: LabelTeamRole.Moderator),
            cancellationToken: token));
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient http = new(new TargetResolutionHandler());
        LabelIssuanceService service = Service(fixture, caller, policy, key, http);
        AtUri uri = new($"at://{s_owner}/app.bsky.feed.post/example");
        LabelReportSubject subject = LabelReportSubject.Record(uri, new(TargetResolutionHandler.RecordCid));
        DateTimeOffset created = policy.DatabaseTime.AddHours(-1);
        await fixture.Store.AppendAsync(
            operationId: "mixed-cid-history",
            labels:
            [
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: uri.ToString(), value: "spam", creationTimestamp: created)),
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: uri.ToString(), value: "scam", creationTimestamp: created,
                    cid: new("bafyreif2pall7yry6b3sh5rttgeczzmhnnemy6rtbwwsvxeceebzxtpfwu")))
            ],
            cancellationToken: token);
        ILabelModerationStore cases = (ILabelModerationStore)fixture.Store;
        long caseId;
        if (intake == 2)
        {
            LabelCaseReceipt opened = Success(await cases.ChangeCaseAsync(
                caller,
                new(operationId: "internal-pinned-review", subject: subject, action: LabelCaseAction.OpenAppeal, reason: "Review URI-wide labels."),
                token));
            caseId = opened.Case.Id;
        }
        else
        {
            ModerationReportAuthenticationResult authentication = await ReportTestAuthentication.CreateAsync(s_owner, policy.DatabaseTime, "pinned-report");
            LabelModerationReport report = Success(await ((ILabelReportStore)fixture.Store).SubmitReportAsync(
                authentication,
                new(subject: subject, reasonType: AppealReason, appealLabelValue: intake == 1 ? "spam" : null),
                policy.Revision,
                token));
            caseId = report.CaseId;
        }
        ILabelAppealStore appeals = (ILabelAppealStore)fixture.Store;
        LabelAppeal appeal = Assert.Single(Success(await appeals.GetAppealsAsync(caller, cancellationToken: token)));
        StoredLabel captured = Assert.Single(appeal.Challenges);
        Assert.Equal("spam", captured.SignedLabel.Label.Value);
        Assert.Null(captured.SignedLabel.Label.Cid);
        LabelModerationCase current = Success(await cases.GetCaseAsync(caller, caseId, token));
        Assert.Null(current.Assignee);
        LabelCaseDecision decision = Decision(
            moderationCase: current,
            actions: [new(LabelOperationKind.Negate, "spam", expectedLabelSequence: captured.Sequence)],
            operation: "withdraw-uri-wide-from-pinned-review",
            appeals: [appeal.Id],
            outcome: LabelAppealStatus.Withdrawn);
        LabelCaseDecisionReceipt receipt = Success(await service.ExecuteCaseDecisionAsync(caller, decision, token));
        Assert.Equal(caller.Actor, receipt.CaseEvent.Case.Assignee);
        Assert.Equal(caller.Actor, Success(await ((ILabelModerationStore)fixture.NewStore()).GetCaseAsync(caller, caseId, token)).Assignee);
        StoredLabel negated = Assert.Single(receipt.Labels).Label!;
        Assert.True(negated.SignedLabel.Label.IsNegationLabel);
        Assert.Null(negated.SignedLabel.Label.Cid);
        Assert.Equal(LabelAppealStatus.Withdrawn, Success(await ((ILabelAppealStore)fixture.NewStore()).GetAppealAsync(caller, appeal.Id, token)).Status);
    }


    [Theory]
    [InlineData(LabelAppealStatus.Upheld)]
    [InlineData(LabelAppealStatus.Withdrawn)]
    [InlineData(LabelAppealStatus.Replaced)]
    public async Task ExplicitOutcomesUseSharedAtomicIssuanceAndRecoverOriginalProvenance(LabelAppealStatus outcome)
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateModerationAsync(engine);
        CancellationToken token = TestContext.Current.CancellationToken;
        (LabelAdministrationCaller caller, LabelPolicyState policy) = await ActivateAsync(fixture);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient http = new(new TargetResolutionHandler());
        LabelIssuanceService service = Service(fixture, caller, policy, key, http);
        LabelOperationReceipt manual = Success(await service.ExecuteAsync(LabelOperationRequest.Issue(
            operationId: "manual", target: LabelTarget.Account(s_owner), value: "spam",
            context: new(caller.Actor, "Case-independent labeling.")), token));
        StoredLabel manualLabel = Assert.IsType<StoredLabel>(manual.Label);
        LabelModerationReport report = await SubmitAsync(fixture.Store, policy, "appeal", s_account);
        ILabelAppealStore appeals = (ILabelAppealStore)fixture.Store;
        ILabelModerationStore cases = (ILabelModerationStore)fixture.Store;
        LabelAppeal appeal = Assert.Single(Success(await appeals.GetAppealsAsync(caller, cancellationToken: token)));
        LabelModerationCase moderationCase = Success(await cases.GetCaseAsync(caller, report.CaseId, token));
        Assert.Equal(LabelServiceErrorCode.CaseConflict, (await cases.ChangeCaseAsync(
            caller,
            new(
                operationId: "close-without-review", subject: s_account, action: LabelCaseAction.Resolve,
                reason: "Cannot skip appeal review.", caseId: moderationCase.Id, expectedRevision: moderationCase.Revision),
            token)).Error!.Code);
        LabelCaseDecision implicitClosure = Decision(moderationCase, [], "implicit", null, null);
        LabelCaseDecisionReceipt acknowledgment = Success(await service.ExecuteCaseDecisionAsync(caller, implicitClosure, token));
        Assert.Equal(LabelCaseStatus.InReview, acknowledgment.CaseEvent.Case.Status);
        Assert.Equal(LabelAppealStatus.Pending, Success(await appeals.GetAppealAsync(caller, appeal.Id, token)).Status);
        Assert.Empty(acknowledgment.Labels);
        moderationCase = acknowledgment.CaseEvent.Case;
        LabelCaseLabelAction[] actions = outcome switch
        {
            LabelAppealStatus.Withdrawn => [new(LabelOperationKind.Negate, "spam", expectedLabelSequence: manualLabel.Sequence)],
            LabelAppealStatus.Replaced =>
            [
                new(LabelOperationKind.Negate, "spam", expectedLabelSequence: manualLabel.Sequence),
                new(LabelOperationKind.Issue, "scam")
            ],
            _ => []
        };
        LabelCaseDecision decision = Decision(moderationCase, actions, "review", [appeal.Id], outcome);
        LabelCaseDecisionReceipt receipt = Success(await service.ExecuteCaseDecisionAsync(caller, decision, token));
        LabelAppeal resolved = Success(await ((ILabelAppealStore)fixture.NewStore()).GetAppealAsync(caller, appeal.Id, token));
        Assert.Equal(outcome, resolved.Status);
        Assert.Equal("review", resolved.DecisionOperationId);
        Assert.Equal(manualLabel.SignedLabel.GetJsonBytes(), Assert.Single(resolved.Challenges).SignedLabel.GetJsonBytes());
        Assert.Equal(LabelCaseStatus.Resolved, receipt.CaseEvent.Case.Status);
        Assert.Equal(actions.Length, receipt.Labels.Count);
        LabelCaseDecisionReceipt replay = Success(await service.ExecuteCaseDecisionAsync(caller, decision, token));
        Assert.Equal(receipt.CaseEvent.Sequence, replay.CaseEvent.Sequence);
        Assert.Equal(outcome, replay.Request.AppealOutcome);
        Assert.Equal<long>([appeal.Id], replay.Request.AppealIds);
        Assert.Equal(receipt.Labels.Select(label => label.Label!.SignedLabel.GetJsonBytes()),
            replay.Labels.Select(label => label.Label!.SignedLabel.GetJsonBytes()));
    }


    [Theory]
    [InlineData(LabelAppealStatus.Upheld, false)]
    [InlineData(LabelAppealStatus.Withdrawn, false)]
    [InlineData(LabelAppealStatus.Upheld, true)]
    [InlineData(LabelAppealStatus.Withdrawn, true)]
    public async Task UriOnlyAppealReviewPreservesSignedScopeAndOtherCurrentChallenges(
        LabelAppealStatus outcome,
        bool otherVersionActive)
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateModerationAsync(engine);
        CancellationToken token = TestContext.Current.CancellationToken;
        (LabelAdministrationCaller caller, LabelPolicyState policy) = await ActivateAsync(fixture);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient http = new(new TargetResolutionHandler());
        LabelIssuanceService service = Service(fixture, caller, policy, key, http);
        AtUri uri = new($"at://{s_owner}/app.bsky.feed.post/example");
        LabelReportSubject subject = LabelReportSubject.Record(uri);
        DateTimeOffset created = policy.DatabaseTime.AddHours(-1);
        await fixture.Store.AppendAsync(
            operationId: "uri-wide-history",
            labels:
            [
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: uri.ToString(), value: "spam", creationTimestamp: created)),
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: uri.ToString(), value: "scam", creationTimestamp: created))
            ],
            cancellationToken: token);
        LabelModerationReport first = await SubmitSelectedAsync("first", "spam");
        LabelModerationReport second = await SubmitSelectedAsync("second", "scam");
        Assert.Equal("spam", first.Submission.AppealLabelValue);
        Assert.Equal("scam", second.Submission.AppealLabelValue);
        ILabelAppealStore appeals = (ILabelAppealStore)fixture.Store;
        ILabelModerationStore cases = (ILabelModerationStore)fixture.Store;
        IReadOnlyList<LabelAppeal> pending = Success(await appeals.GetAppealsAsync(caller, cancellationToken: token));
        LabelAppeal selected = Assert.Single(pending, appeal => Assert.Single(appeal.Challenges).SignedLabel.Label.Value == "spam");
        LabelAppeal other = Assert.Single(pending, appeal => appeal.Id != selected.Id);
        StoredLabel captured = Assert.Single(selected.Challenges);
        Assert.Null(captured.SignedLabel.Label.Cid);
        if (otherVersionActive)
        {
            await fixture.Store.AppendAsync(
                operationId: "newer-pinned-history",
                labels: [new(key.CreateLabel(
                    source: StoreFixture.s_issuer,
                    uri: uri.ToString(),
                    value: "spam",
                    creationTimestamp: created.AddMinutes(1),
                    cid: new(TargetResolutionHandler.RecordCid)))],
                cancellationToken: token);
        }
        LabelServiceResult<LabelDecisionSnapshot> currentUriLabel = await fixture.Store.ReadDecisionAsync(
            LabelTarget.Record(uri, cid: null),
            "spam",
            token);
        Assert.True(currentUriLabel.Succeeded, currentUriLabel.Error?.Message);
        Assert.Equal(captured.Sequence, currentUriLabel.Result.CurrentLabel?.Sequence);

        LabelModerationCase current = Success(await cases.GetCaseAsync(caller, first.CaseId, token));
        Assert.Null(current.Subject.Cid);
        Assert.Equal(uri, current.Subject.RecordUri);
        LabelCaseDecision decision = new(
            operationId: "review-uri-wide",
            caseId: current.Id,
            expectedRevision: current.Revision,
            policyVersion: "v1",
            reason: "Review the original URI-wide label, not a fabricated pinned label.",
            actions: outcome == LabelAppealStatus.Withdrawn ? [new(LabelOperationKind.Negate, "spam", expectedLabelSequence: captured.Sequence)] : [],
            appealIds: [selected.Id],
            appealOutcome: outcome,
            reportId: first.Id);
        if (!otherVersionActive && outcome == LabelAppealStatus.Withdrawn)
        {
            LabelCaseDecision unfenced = new(
                operationId: "unfenced-uri-wide-withdrawal",
                caseId: current.Id,
                expectedRevision: current.Revision,
                policyVersion: "v1",
                reason: decision.Reason,
                actions: [new(LabelOperationKind.Negate, "spam")],
                appealIds: [selected.Id],
                appealOutcome: outcome,
                reportId: first.Id);
            Assert.Equal(LabelServiceErrorCode.StaleDecision, (await service.ExecuteCaseDecisionAsync(caller, unfenced, token)).Error!.Code);
        }

        LabelServiceResult<LabelCaseDecisionReceipt> result = await service.ExecuteCaseDecisionAsync(caller, decision, token);
        LabelCaseDecisionReceipt receipt = Success(result);
        Assert.Equal(outcome, Success(await appeals.GetAppealAsync(caller, selected.Id, token)).Status);
        Assert.Equal(LabelAppealStatus.Pending, Success(await appeals.GetAppealAsync(caller, other.Id, token)).Status);
        Assert.Equal(LabelCaseStatus.InReview, receipt.CaseEvent.Case.Status);
        if (outcome == LabelAppealStatus.Withdrawn)
        {
            LabelOperationReceipt negation = Assert.Single(receipt.Labels);
            Assert.Null(negation.Request.Target.Cid);
            Assert.Null(negation.Label!.SignedLabel.Label.Cid);
            Assert.True(negation.Label.SignedLabel.Label.IsNegationLabel);
        }

        LabelCaseDecisionReceipt recovered = Success(await service.ExecuteCaseDecisionAsync(caller, decision, token));
        Assert.Equal(receipt.CaseEvent.Sequence, recovered.CaseEvent.Sequence);
        LabelCaseDecisionReceipt restarted = Success(await ((ILabelModerationStore)fixture.NewStore()).GetCaseDecisionAsync(caller, decision.OperationId, token));
        Assert.Equal(receipt.Labels.Select(label => label.Label!.SignedLabel.GetJsonBytes()),
            restarted.Labels.Select(label => label.Label!.SignedLabel.GetJsonBytes()));

        Assert.Equal(LabelAppealStatus.Pending, Success(await appeals.GetAppealAsync(caller, other.Id, token)).Status);
        Assert.Null(Success(await ((ILabelReportStore)fixture.Store).GetReportAsync(caller, second.Id, token)).DecisionOperationId);

        async Task<LabelModerationReport> SubmitSelectedAsync(string identity, string value)
        {
            ModerationReportAuthenticationResult authentication = await ReportTestAuthentication.CreateAsync(s_owner, policy.DatabaseTime, identity);
            return Success(await ((ILabelReportStore)fixture.Store).SubmitReportAsync(
                authentication: authentication,
                submission: new(subject: subject, reasonType: AppealReason, appealLabelValue: value),
                expectedPolicyRevision: policy.Revision,
                cancellationToken: token));
        }
    }


    [Fact]
    public async Task UriOnlyAppealsWithdrawPinnedLabelsWithoutChangingReportIdentity()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateModerationAsync(engine);
        CancellationToken token = TestContext.Current.CancellationToken;
        (LabelAdministrationCaller caller, LabelPolicyState policy) = await ActivateAsync(fixture);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient http = new(new TargetResolutionHandler());
        LabelIssuanceService service = Service(fixture, caller, policy, key, http);
        AtUri uri = new($"at://{s_owner}/app.bsky.feed.post/example");
        Cid cid = new(TargetResolutionHandler.RecordCid);
        await fixture.Store.AppendAsync(
            operationId: "pinned-history",
            labels: [new(key.CreateLabel(
                source: StoreFixture.s_issuer,
                uri: uri.ToString(),
                value: "spam",
                creationTimestamp: policy.DatabaseTime.AddHours(-1),
                cid: cid))],
            cancellationToken: token);
        LabelModerationReport report = await SubmitAsync(fixture.Store, policy, "uri-only", LabelReportSubject.Record(uri));
        ILabelAppealStore appeals = (ILabelAppealStore)fixture.Store;
        LabelAppeal appeal = Assert.Single(Success(await appeals.GetAppealsAsync(caller, cancellationToken: token)));
        StoredLabel challenge = Assert.Single(appeal.Challenges);
        Assert.Null(appeal.Subject.Cid);
        Assert.Equal(cid, challenge.SignedLabel.Label.Cid);
        ILabelModerationStore cases = (ILabelModerationStore)fixture.Store;
        LabelModerationCase current = Success(await cases.GetCaseAsync(caller, report.CaseId, token));
        LabelCaseDecision decision = new(
            operationId: "withdraw-pinned",
            caseId: current.Id,
            expectedRevision: current.Revision,
            policyVersion: "v1",
            reason: "Withdraw the original pinned label without adding its CID to the report.",
            actions: [new(LabelOperationKind.Negate, "spam", expectedLabelSequence: challenge.Sequence)],
            appealIds: [appeal.Id],
            appealOutcome: LabelAppealStatus.Withdrawn,
            handleOtherReports: true);
        LabelCaseDecisionReceipt result = Success(await service.ExecuteCaseDecisionAsync(caller, decision, token));
        Assert.Equal(cid, Assert.Single(result.Labels).Label!.SignedLabel.Label.Cid);
        Assert.True(Assert.Single(result.Labels).Label!.SignedLabel.Label.IsNegationLabel);
        Assert.Null(Success(await ((ILabelReportStore)fixture.NewStore()).GetReportAsync(caller, report.Id, token)).Submission.Subject.Cid);
        Assert.Null(Success(await ((ILabelAppealStore)fixture.NewStore()).GetAppealAsync(caller, appeal.Id, token)).Subject.Cid);
    }


    [Fact]
    public async Task ChangedOutcomesRequireSupersededReviewAndOtherPendingAppealsKeepCaseOpen()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateModerationAsync(engine);
        CancellationToken token = TestContext.Current.CancellationToken;
        (LabelAdministrationCaller caller, LabelPolicyState policy) = await ActivateAsync(fixture);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient http = new(new TargetResolutionHandler());
        LabelIssuanceService service = Service(fixture, caller, policy, key, http);
        LabelOperationContext context = new(caller.Actor, "Independent manual correction.");
        Success(await service.ExecuteAsync(LabelOperationRequest.Issue(
            operationId: "manual", target: LabelTarget.Account(s_owner), value: "spam", context: context), token));
        LabelModerationReport first = await SubmitAsync(fixture.Store, policy, "first", s_account);
        Success(await service.ExecuteAsync(LabelOperationRequest.Issue(
            operationId: "replacement", target: LabelTarget.Account(s_owner), value: "spam", context: context,
            expiresAt: policy.DatabaseTime.AddDays(1)), token));
        await SubmitAsync(fixture.Store, policy, "second", s_account);
        ILabelAppealStore appeals = (ILabelAppealStore)fixture.Store;
        ILabelModerationStore cases = (ILabelModerationStore)fixture.Store;
        IReadOnlyList<LabelAppeal> pending = Success(await appeals.GetAppealsAsync(caller, cancellationToken: token));
        Assert.Equal(2, pending.Count);
        LabelModerationCase moderationCase = Success(await cases.GetCaseAsync(caller, first.CaseId, token));
        Assert.Equal(LabelServiceErrorCode.StaleDecision, (await service.ExecuteCaseDecisionAsync(
            caller, Decision(moderationCase, [], "stale", [pending[0].Id], LabelAppealStatus.Upheld), token)).Error!.Code);
        LabelCaseDecisionReceipt superseded = Success(await service.ExecuteCaseDecisionAsync(
            caller, Decision(moderationCase, [], "superseded", [pending[0].Id], LabelAppealStatus.Superseded), token));
        Assert.Equal(LabelCaseStatus.InReview, superseded.CaseEvent.Case.Status);
        Assert.Equal(LabelAppealStatus.Pending, Success(await appeals.GetAppealAsync(caller, pending[1].Id, token)).Status);
        LabelCaseDecisionReceipt upheld = Success(await service.ExecuteCaseDecisionAsync(
            caller, Decision(superseded.CaseEvent.Case, [], "upheld", [pending[1].Id], LabelAppealStatus.Upheld), token));
        Assert.Equal(LabelCaseStatus.Resolved, upheld.CaseEvent.Case.Status);
        Assert.Equal(2, (await fixture.Store.GetStateAsync(token)).IssuedThrough);
    }


    [Fact]
    public async Task DuplicateCapturedValuesAcrossAppealPagesRetainOnlyCurrentOutcomes()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateModerationAsync(engine);
        CancellationToken token = TestContext.Current.CancellationToken;
        (LabelAdministrationCaller caller, LabelPolicyState policy) = await ActivateAsync(fixture);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient http = new(new TargetResolutionHandler());
        LabelIssuanceService service = Service(fixture, caller, policy, key, http);
        LabelModerationReport? report = null;
        const int appealCount = 6;
        fixture.UsePageSizes(scan: 4);
        for (int index = 0; index < appealCount; index++)
        {
            await fixture.Store.AppendAsync(
                operationId: $"duplicate-value-{index}",
                labels: [new(key.CreateLabel(
                    source: StoreFixture.s_issuer,
                    uri: s_account.Subject,
                    value: "spam",
                    creationTimestamp: policy.DatabaseTime.AddHours(-1).AddSeconds(index)))],
                cancellationToken: token);
            report = await SubmitAsync(fixture.Store, policy, $"duplicate-capture-{index}", s_account);
        }
        ILabelAppealStore appeals = (ILabelAppealStore)fixture.Store;
        List<LabelAppeal> pending = [.. Success(await appeals.GetAppealsAsync(caller, cancellationToken: token))];
        pending.AddRange(Success(await appeals.GetAppealsAsync(caller: caller, afterId: pending[^1].Id, cancellationToken: token)));
        Assert.Equal(appealCount, pending.Count);
        LabelModerationCase current = Success(await ((ILabelModerationStore)fixture.Store).GetCaseAsync(caller, report!.CaseId, token));
        Success(await service.ExecuteCaseDecisionAsync(
            caller,
            Decision(current, [], "uphold-current-duplicate", [pending[^1].Id], LabelAppealStatus.Upheld),
            token));
        ILabelAppealStore restarted = (ILabelAppealStore)fixture.NewStore();
        List<LabelAppeal> retained = [.. Success(await restarted.GetAppealsAsync(caller, cancellationToken: token))];
        retained.AddRange(Success(await restarted.GetAppealsAsync(caller: caller, afterId: retained[^1].Id, cancellationToken: token)));
        Assert.Equal(appealCount - 1, retained.Count(appeal => appeal.Status == LabelAppealStatus.Superseded));
        Assert.Equal(LabelAppealStatus.Upheld, retained[^1].Status);
        Assert.Equal(pending.Select(appeal => Assert.Single(appeal.Challenges).Sequence),
            retained.Select(appeal => Assert.Single(appeal.Challenges).Sequence));
    }


    [Fact]
    public async Task IntakeFaultsRollbackReportAppealAndReplayTogetherAndRecoverLostAcknowledgement()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateModerationAsync(engine);
        CancellationToken token = TestContext.Current.CancellationToken;
        (LabelAdministrationCaller caller, LabelPolicyState policy) = await ActivateAsync(fixture);
        ModerationReportAuthenticationResult authentication = await ReportTestAuthentication.CreateAsync(s_owner, policy.DatabaseTime, "appeal");
        ILabelReportStore reports = (ILabelReportStore)fixture.Store;
        ILabelAppealStore appeals = (ILabelAppealStore)fixture.Store;
        ILabelAdministrationStore team = (ILabelAdministrationStore)fixture.Store;
        int auditCount = Success(await team.GetAdministrationAuditAsync(caller, cancellationToken: token)).Count;
        fixture.SetCommitHooks(beforeCommit: (_, _, _) => throw new SqliteException("Before commit.", 10));
        Assert.Equal(LabelServiceErrorCode.StorageUnavailable,
            (await reports.SubmitReportAsync(authentication, new(s_account, AppealReason), policy.Revision, token)).Error!.Code);
        fixture.SetCommitHooks();
        Assert.Empty(Success(await reports.GetReportsAsync(caller, cancellationToken: token)));
        Assert.Empty(Success(await appeals.GetAppealsAsync(caller, cancellationToken: token)));
        Assert.Equal(auditCount, Success(await team.GetAdministrationAuditAsync(caller, cancellationToken: token)).Count);
        fixture.SetCommitHooks(afterCommit: (_, _) => throw new SqliteException("Lost acknowledgement.", 10));
        Assert.Equal(LabelServiceErrorCode.OutcomeUnknown,
            (await reports.SubmitReportAsync(authentication, new(s_account, AppealReason), policy.Revision, token)).Error!.Code);
        fixture.SetCommitHooks();
        LabelAppeal appeal = Assert.Single(Success(await ((ILabelAppealStore)fixture.NewStore()).GetAppealsAsync(caller, cancellationToken: token)));
        Assert.Empty(appeal.Challenges);
        Assert.Single(Success(await appeals.GetAppealReportsAsync(caller, appeal.Id, cancellationToken: token)));
        Assert.Equal(LabelServiceErrorCode.Unauthorized,
            (await reports.SubmitReportAsync(authentication, new(s_account, AppealReason), policy.Revision, token)).Error!.Code);
    }


    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AppealDecisionsSupersedeOnlyFullyObsoleteCapturesAndRetainEvidence(int removals)
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateModerationAsync(engine);
        CancellationToken token = TestContext.Current.CancellationToken;
        (LabelAdministrationCaller caller, LabelPolicyState policy) = await ActivateAsync(fixture);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient http = new(new TargetResolutionHandler());
        LabelIssuanceService service = Service(fixture, caller, policy, key, http);
        LabelOperationContext context = new(caller.Actor, "Independent label correction.");
        await SubmitAsync(fixture.Store, policy, "empty-capture", s_account);
        Success(await service.ExecuteAsync(LabelOperationRequest.Issue(
            operationId: "spam", target: LabelTarget.Account(s_owner), value: "spam", context: context), token));
        await SubmitAsync(fixture.Store, policy, "spam-capture", s_account);
        Success(await service.ExecuteAsync(LabelOperationRequest.Issue(
            operationId: "scam", target: LabelTarget.Account(s_owner), value: "scam", context: context), token));
        await SubmitAsync(fixture.Store, policy, "mixed-capture", s_account);
        Success(await service.ExecuteAsync(LabelOperationRequest.Issue(
            operationId: "new-spam", target: LabelTarget.Account(s_owner), value: "spam", context: context,
            expiresAt: policy.DatabaseTime.AddDays(1)), token));
        LabelModerationReport report = await SubmitAsync(fixture.Store, policy, "current-capture", s_account);
        ILabelAppealStore appeals = (ILabelAppealStore)fixture.Store;
        ILabelModerationStore cases = (ILabelModerationStore)fixture.Store;
        IReadOnlyList<LabelAppeal> original = Success(await appeals.GetAppealsAsync(caller, cancellationToken: token));
        Assert.Equal(4, original.Count);
        long spamSequence = Assert.Single(original[3].Challenges, challenge =>
            challenge.SignedLabel.Label.Value == "spam").Sequence;
        long scamSequence = Assert.Single(original[3].Challenges, challenge =>
            challenge.SignedLabel.Label.Value == "scam").Sequence;
        LabelModerationCase moderationCase = Success(await cases.GetCaseAsync(caller, report.CaseId, token));
        LabelCaseLabelAction[] actions = removals switch
        {
            1 => [new(LabelOperationKind.Negate, "spam", expectedLabelSequence: spamSequence)],
            2 =>
            [
                new(LabelOperationKind.Negate, "spam", expectedLabelSequence: spamSequence),
                new(LabelOperationKind.Negate, "scam", expectedLabelSequence: scamSequence)
            ],
            _ => []
        };
        LabelAppealStatus outcome = removals switch
        {
            1 => LabelAppealStatus.Replaced,
            2 => LabelAppealStatus.Withdrawn,
            _ => LabelAppealStatus.Upheld
        };
        LabelCaseDecision request = Decision(moderationCase, actions, "review-current", [original[3].Id], outcome);
        LabelCaseDecisionReceipt receipt = Success(await service.ExecuteCaseDecisionAsync(caller, request, token));
        ILabelAppealStore restarted = (ILabelAppealStore)fixture.NewStore();
        IReadOnlyList<LabelAppeal> retained = Success(await restarted.GetAppealsAsync(caller, cancellationToken: token));
        Assert.Equal(LabelAppealStatus.Pending, retained[0].Status);
        Assert.Equal(LabelAppealStatus.Superseded, retained[1].Status);
        Assert.Equal(removals == 2 ? LabelAppealStatus.Superseded : LabelAppealStatus.Pending, retained[2].Status);
        Assert.Equal(outcome, retained[3].Status);
        Assert.Equal("review-current", retained[1].DecisionOperationId);
        Assert.Contains("Automatically superseded", retained[1].ResolutionReason, StringComparison.Ordinal);
        Assert.Equal(original[1].Challenges.Select(label => label.SignedLabel.GetJsonBytes()),
            retained[1].Challenges.Select(label => label.SignedLabel.GetJsonBytes()));
        Assert.Equal(original[1].CreatedAt, retained[1].CreatedAt);
        Assert.Equal(original[1].Initiator, retained[1].Initiator);
        Assert.Single(Success(await restarted.GetAppealReportsAsync(caller, retained[1].Id, cancellationToken: token)));
        Assert.Equal(LabelCaseStatus.InReview, receipt.CaseEvent.Case.Status);
        IReadOnlyList<LabelCaseReceipt> history = Success(await cases.GetCaseHistoryAsync(caller, moderationCase.Id, cancellationToken: token));
        Assert.Equal(removals == 2 ? 2 : 1,
            history.Count(entry => entry.Reason.Contains("automatically superseded", StringComparison.Ordinal)));
        LabelCaseDecisionReceipt replay = Success(await service.ExecuteCaseDecisionAsync(caller, request, token));
        Assert.Equal(receipt.CaseEvent.Sequence, replay.CaseEvent.Sequence);
        Assert.Equal(history.Count, Success(await cases.GetCaseHistoryAsync(caller, moderationCase.Id, cancellationToken: token)).Count);
        Assert.Equal(3 + removals, (await fixture.Store.GetStateAsync(token)).IssuedThrough);
    }


    [Fact]
    public async Task ViewerReadsAreLiveAuthorizedAndSuccessfulInspectionDoesNotAppendAudit()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateModerationAsync(engine);
        CancellationToken token = TestContext.Current.CancellationToken;
        (LabelAdministrationCaller caller, LabelPolicyState policy) = await ActivateAsync(fixture);
        await SubmitAsync(fixture.Store, policy, "appeal", s_account);
        ILabelAdministrationStore team = (ILabelAdministrationStore)fixture.Store;
        Did viewerDid = new("did:plc:viewer");
        Success(await team.ChangeTeamAsync(
            caller,
            new(operationId: "enroll", action: LabelTeamAction.Enroll, target: viewerDid, reason: "Enroll viewer.", role: LabelTeamRole.Viewer),
            token));
        Success(await team.ChangeTeamAsync(
            caller,
            new(operationId: "bind", action: LabelTeamAction.BindLocal, target: viewerDid, reason: "Bind viewer.", credential: "uid:1"),
            token));
        LabelAdministrationCaller viewer = Success(await team.AuthenticateLocalAsync("uid:1", token));
        Assert.Equal(LabelServiceErrorCode.Unauthorized, (await ((ILabelModerationStore)fixture.Store).ChangeCaseAsync(
            viewer,
            new(operationId: "viewer-review", subject: s_account, action: LabelCaseAction.OpenAppeal, reason: "Viewer cannot open reviews."),
            token)).Error!.Code);
        int auditCount = Success(await team.GetAdministrationAuditAsync(caller, cancellationToken: token)).Count;
        ILabelAppealStore appeals = (ILabelAppealStore)fixture.Store;
        LabelAppeal appeal = Assert.Single(Success(await appeals.GetAppealsAsync(viewer, cancellationToken: token)));
        Success(await appeals.GetAppealAsync(viewer, appeal.Id, token));
        Assert.Single(Success(await appeals.GetAppealReportsAsync(viewer, appeal.Id, cancellationToken: token)));
        Assert.Empty(Success(await appeals.GetAppealsAsync(
            caller: viewer, caseId: appeal.CaseId, status: LabelAppealStatus.Upheld, cancellationToken: token)));
        ILabelPolicyStore policies = (ILabelPolicyStore)fixture.Store;
        Success(await policies.GetPolicyVersionAsync(viewer, "v1", token));
        Assert.Single(Success(await policies.GetPolicyVersionsAsync(viewer, cancellationToken: token)));
        Assert.Equal(3, Success(await policies.GetPolicyHistoryAsync(viewer, cancellationToken: token)).Count);
        Success(await policies.GetPolicyOperationAsync(viewer, "publish", token));
        Assert.Equal(auditCount, Success(await team.GetAdministrationAuditAsync(caller, cancellationToken: token)).Count);
        Success(await team.ChangeTeamAsync(
            caller,
            new(operationId: "suspend", action: LabelTeamAction.Suspend, target: viewerDid, reason: "Revoke inspection."),
            token));
        Assert.Equal(LabelServiceErrorCode.Unauthorized, (await appeals.GetAppealAsync(viewer, appeal.Id, token)).Error!.Code);
        Assert.Equal(LabelServiceErrorCode.Unauthorized, (await appeals.GetAppealsAsync(viewer, cancellationToken: token)).Error!.Code);
        Assert.Equal(LabelServiceErrorCode.Unauthorized, (await appeals.GetAppealReportsAsync(viewer, appeal.Id, cancellationToken: token)).Error!.Code);
        Assert.Equal(LabelServiceErrorCode.Unauthorized, (await policies.GetPolicyVersionAsync(viewer, "v1", token)).Error!.Code);
        Assert.Equal(LabelServiceErrorCode.Unauthorized, (await policies.GetPolicyVersionsAsync(viewer, cancellationToken: token)).Error!.Code);
        Assert.Equal(LabelServiceErrorCode.Unauthorized, (await policies.GetPolicyHistoryAsync(viewer, cancellationToken: token)).Error!.Code);
        Assert.Equal(LabelServiceErrorCode.Unauthorized, (await policies.GetPolicyOperationAsync(viewer, "publish", token)).Error!.Code);
        Assert.Equal(LabelServiceErrorCode.Unauthorized, (await policies.GetPolicyStateAsync(viewer, token)).Error!.Code);
        Assert.Equal(LabelServiceErrorCode.Unauthorized, (await policies.GetPolicyVersionAsync(viewer, "unknown", token)).Error!.Code);
        Assert.Equal(LabelServiceErrorCode.Unauthorized, (await policies.AbandonPolicyPublicationAsync(
            caller: viewer, operationId: "viewer-abandon", expectedRevision: 1, reason: "Viewer cannot abandon.", cancellationToken: token)).Error!.Code);
        Assert.Equal(LabelServiceErrorCode.Unauthorized, (await ((ILabelPolicyWithdrawalStore)fixture.Store).ResumePolicyWithdrawalAsync(
            viewer, "publish", "Viewer cannot resume.", token)).Error!.Code);
        Assert.Equal(LabelServiceErrorCode.Unauthorized, (await ((ILabelTableStore)fixture.Store).DeletePolicyDraftAsync(
            viewer, "viewer-delete", "v1", "Viewer cannot delete drafts.", token)).Error!.Code);
        string declaration = $"at://{StoreFixture.s_issuer}/app.bsky.labeler.service/self";
        Assert.Equal(
            [
                ("Inspect a retained policy version.", declaration, (string?)"v1"),
                ("Inspect retained policy versions.", declaration, "v1"),
                ("Inspect retained policy history.", declaration, "v1"),
                ("Recover a retained policy operation.", declaration, "v1"),
                ("Inspect the policy gate.", declaration, "v1"),
                ("Inspect a retained policy version.", declaration, "unknown")
            ],
            Success(await team.GetAdministrationAuditAsync(caller, cancellationToken: token))
                .Where(entry => entry.Action == "policy-inspection" && !entry.Succeeded)
                .Select(entry => (entry.Reason, entry.Target, entry.PolicyVersion)));
        Assert.Equal(
            [("policy-abandon", declaration, (string?)"v1"), ("policy-withdrawal-resume", declaration, "v1"), ("policy-draft-delete", declaration, "v1")],
            Success(await team.GetAdministrationAuditAsync(caller, cancellationToken: token))
                .Where(entry => entry.Action is "policy-abandon" or "policy-withdrawal-resume" or "policy-draft-delete" && !entry.Succeeded)
                .Select(entry => (entry.Action, entry.Target, entry.PolicyVersion)));
        IReadOnlyList<LabelAdministrationReceipt> drafts = [.. Success(await team.GetAdministrationAuditAsync(caller, cancellationToken: token))
            .Where(entry => entry.Action == "policy-draft" && entry.Succeeded)];
        Assert.NotEmpty(drafts);
        Assert.All(drafts, entry => Assert.Equal(declaration, entry.Target));
    }


    [Fact]
    public async Task InternalReviewsNeedNoExternalReportAndStableRetryCannotRecaptureNewerLabels()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateModerationAsync(engine);
        CancellationToken token = TestContext.Current.CancellationToken;
        (LabelAdministrationCaller caller, LabelPolicyState policy) = await ActivateAsync(fixture);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient http = new(new TargetResolutionHandler());
        LabelIssuanceService service = Service(fixture, caller, policy, key, http);
        LabelOperationContext context = new(caller.Actor, "Manual labeling.");
        LabelOperationReceipt original = Success(await service.ExecuteAsync(LabelOperationRequest.Issue(
            operationId: "manual", target: LabelTarget.Account(s_owner), value: "spam", context: context), token));
        ILabelModerationStore cases = (ILabelModerationStore)fixture.Store;
        LabelCaseChange request = new(
            operationId: "internal", subject: s_account, action: LabelCaseAction.OpenAppeal, reason: "Internal quality review.");
        LabelCaseReceipt opened = Success(await cases.ChangeCaseAsync(caller, request, token));
        await SubmitAsync(fixture.Store, policy, "external", s_account);
        ILabelAppealStore appeals = (ILabelAppealStore)fixture.Store;
        LabelAppeal appeal = Assert.Single(Success(await appeals.GetAppealsAsync(caller, cancellationToken: token)));
        Assert.Equal(caller.Actor, appeal.Initiator);
        Assert.Single(Success(await appeals.GetAppealReportsAsync(caller, appeal.Id, cancellationToken: token)));
        Success(await service.ExecuteAsync(LabelOperationRequest.Issue(
            operationId: "later", target: LabelTarget.Account(s_owner), value: "spam", context: context,
            expiresAt: policy.DatabaseTime.AddDays(1)), token));
        Assert.Equal(opened.Sequence, Success(await cases.ChangeCaseAsync(caller, request, token)).Sequence);
        LabelAppeal retained = Assert.Single(Success(await appeals.GetAppealsAsync(caller, cancellationToken: token)));
        Assert.Equal(original.Label!.Sequence, Assert.Single(retained.Challenges).Sequence);
        LabelCaseReceipt another = Success(await cases.ChangeCaseAsync(
            caller,
            new(operationId: "another-review", subject: s_account, action: LabelCaseAction.OpenAppeal, reason: "Review the newer outcome."),
            token));
        Assert.Equal(opened.Case.Id, another.Case.Id);
        Assert.Equal(2, Success(await appeals.GetAppealsAsync(caller, cancellationToken: token)).Count);
        Assert.Single(Success(await ((ILabelReportStore)fixture.Store).GetReportsAsync(caller, cancellationToken: token)));
    }


    [Fact]
    public async Task DifferentRecordCidDoesNotInvalidateAnOlderCapturedAppeal()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateModerationAsync(engine);
        CancellationToken token = TestContext.Current.CancellationToken;
        (LabelAdministrationCaller caller, LabelPolicyState policy) = await ActivateAsync(fixture);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        AtUri uri = new($"at://{s_owner}/app.bsky.actor.profile/self");
        Cid originalCid = new(TargetResolutionHandler.RecordCid);
        LabelReportSubject subject = LabelReportSubject.Record(uri, originalCid);
        DateTimeOffset created = policy.DatabaseTime.AddHours(-1);
        await fixture.Store.AppendAsync(
            "original",
            [new(key.CreateLabel(source: StoreFixture.s_issuer, uri: uri.ToString(), value: "spam", creationTimestamp: created, cid: originalCid))],
            cancellationToken: token);
        LabelModerationReport report = await SubmitAsync(fixture.Store, policy, "appeal", subject);
        LabelAppeal appeal = Assert.Single(Success(await ((ILabelAppealStore)fixture.Store).GetAppealsAsync(caller, cancellationToken: token)));
        await fixture.Store.AppendAsync(
            "later-version",
            [new(key.CreateLabel(
                source: StoreFixture.s_issuer, uri: uri.ToString(), value: "spam", creationTimestamp: created.AddMinutes(1),
                cid: new("bafyreif2pall7yry6b3sh5rttgeczzmhnnemy6rtbwwsvxeceebzxtpfwu")))],
            cancellationToken: token);
        ILabelModerationStore cases = (ILabelModerationStore)fixture.Store;
        LabelModerationCase moderationCase = Success(await cases.GetCaseAsync(caller, report.CaseId, token));
        LabelCaseDecision uphold = Decision(moderationCase, [], "uphold", [appeal.Id], LabelAppealStatus.Upheld);
        Success(await cases.CommitCaseDecisionAsync(new(caller, uphold, policy.Revision, []), token));
        Assert.Equal(LabelAppealStatus.Upheld,
            Success(await ((ILabelAppealStore)fixture.Store).GetAppealAsync(caller, appeal.Id, token)).Status);
        Assert.Equal(2, (await fixture.Store.GetStateAsync(token)).IssuedThrough);
    }

    [Fact]
    public async Task CidlessAppealsRetainEveryCapturedVersionAndDoNotSupersedeUnchangedAppeals()
    {
        await using StoreFixture fixture = await StoreFixture.CreateModerationAsync(Engine);
        CancellationToken token = TestContext.Current.CancellationToken;
        (LabelAdministrationCaller caller, LabelPolicyState policy) = await ActivateAsync(fixture);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        AtUri uri = new($"at://{s_owner}/app.bsky.feed.post/example");
        Cid cidA = new(TargetResolutionHandler.RecordCid);
        Cid cidB = new("bafyreif2pall7yry6b3sh5rttgeczzmhnnemy6rtbwwsvxeceebzxtpfwu");
        Cid cidC = new("bafyreif2pall7dybz7vecqka3zo24irdwabwdi4wc5l5cbqwp2eeg33uu4");
        DateTimeOffset created = policy.DatabaseTime.AddHours(-1);
        await fixture.Store.AppendAsync(
            operationId: "versioned-labels",
            labels:
            [
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: uri.ToString(), value: "spam", creationTimestamp: created, cid: cidA)),
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: uri.ToString(), value: "spam", creationTimestamp: created.AddMinutes(1), cid: cidB)),
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: uri.ToString(), value: "scam", creationTimestamp: created, cid: cidA)),
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: uri.ToString(), value: "scam", creationTimestamp: created.AddMinutes(1), cid: cidB))
            ],
            cancellationToken: token);

        LabelReportSubject subject = LabelReportSubject.Record(uri, cid: null);
        LabelModerationReport report = await SubmitAsync(fixture.Store, policy, "cidless-first", subject);
        ILabelModerationStore cases = (ILabelModerationStore)fixture.Store;
        await fixture.Store.AppendAsync(
            operationId: "cidless-third-version",
            labels:
            [
                new(key.CreateLabel(
                    source: StoreFixture.s_issuer,
                    uri: uri.ToString(),
                    value: "spam",
                    creationTimestamp: created.AddMinutes(2),
                    cid: cidC))
            ],
            cancellationToken: token);
        LabelCaseChange expandedReview = new(
            operationId: "cidless-second-review",
            subject: subject,
            action: LabelCaseAction.OpenAppeal,
            reason: "Review the same active version labels.");
        fixture.UsePageSizes(capture: 4);
        LabelServiceResult<LabelCaseReceipt> overLimit = await cases.ChangeCaseAsync(caller, expandedReview, token);
        Assert.False(overLimit.Succeeded);
        Assert.Equal(LabelServiceErrorCode.PolicyUnavailable, overLimit.Error!.Code);

        fixture.UsePageSizes(capture: 5);
        LabelCaseReceipt secondReview = Success(await cases.ChangeCaseAsync(caller, expandedReview, token));
        ILabelAppealStore appeals = (ILabelAppealStore)fixture.Store;
        LabelAppeal[] pending = [.. Success(await appeals.GetAppealsAsync(caller, cancellationToken: token))];
        Assert.Equal(2, pending.Length);
        LabelAppeal firstAppeal = Assert.Single(pending, appeal => appeal.Challenges.Count == 4);
        Assert.Equal(
            [("spam", cidA), ("spam", cidB), ("scam", cidA), ("scam", cidB)],
            firstAppeal.Challenges.Select(challenge => (challenge.SignedLabel.Label.Value, challenge.SignedLabel.Label.Cid)));
        LabelAppeal expandedAppeal = Assert.Single(pending, appeal => appeal.Challenges.Count == 5);

        LabelModerationCase moderationCase = Success(await cases.GetCaseAsync(caller, report.CaseId, token));
        LabelCaseDecision decision = Decision(
            moderationCase,
            [],
            "uphold-cidless-appeal",
            [firstAppeal.Id],
            LabelAppealStatus.Upheld);
        Success(await cases.CommitCaseDecisionAsync(new(caller, decision, policy.Revision, []), token));

        Assert.Equal(LabelAppealStatus.Upheld, Success(await appeals.GetAppealAsync(caller, firstAppeal.Id, token)).Status);
        Assert.Equal(LabelAppealStatus.Pending, Success(await appeals.GetAppealAsync(caller, expandedAppeal.Id, token)).Status);
        Assert.Equal(report.CaseId, secondReview.Case.Id);
    }

    [Fact]
    public async Task ExplicitCidAppealIgnoresAnUnchallengedLabelOnAnotherVersion()
    {
        await using StoreFixture fixture = await StoreFixture.CreateModerationAsync(Engine);
        CancellationToken token = TestContext.Current.CancellationToken;
        (LabelAdministrationCaller caller, LabelPolicyState policy) = await ActivateAsync(fixture);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        AtUri uri = new($"at://{s_owner}/app.bsky.feed.post/example");
        Cid cidA = new(TargetResolutionHandler.RecordCid);
        Cid cidB = new("bafyreif2pall7yry6b3sh5rttgeczzmhnnemy6rtbwwsvxeceebzxtpfwu");
        DateTimeOffset created = policy.DatabaseTime.AddHours(-1);
        await fixture.Store.AppendAsync(
            operationId: "versioned-labels",
            labels:
            [
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: uri.ToString(), value: "spam", creationTimestamp: created, cid: cidA)),
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: uri.ToString(), value: "spam", creationTimestamp: created.AddMinutes(1), cid: cidB))
            ],
            cancellationToken: token);

        LabelModerationReport report = await SubmitAsync(
            fixture.Store,
            policy,
            "explicit-cid",
            LabelReportSubject.Record(uri, cidA));
        LabelAppeal appeal = Assert.Single(Success(await ((ILabelAppealStore)fixture.Store)
            .GetAppealsAsync(caller, cancellationToken: token)));
        Assert.Equal(cidA, Assert.Single(appeal.Challenges).SignedLabel.Label.Cid);

        ILabelModerationStore cases = (ILabelModerationStore)fixture.Store;
        LabelModerationCase moderationCase = Success(await cases.GetCaseAsync(caller, report.CaseId, token));
        LabelCaseDecision decision = Decision(
            moderationCase,
            [],
            "uphold-explicit-cid-appeal",
            [appeal.Id],
            LabelAppealStatus.Upheld);
        Success(await cases.CommitCaseDecisionAsync(new(caller, decision, policy.Revision, []), token));
        Assert.Equal(LabelAppealStatus.Upheld,
            Success(await ((ILabelAppealStore)fixture.Store).GetAppealAsync(caller, appeal.Id, token)).Status);
    }

    [Fact]
    public async Task WithdrawnUriAppealRemovesEveryCapturedVersionAndPreservesUnchallengedVersions()
    {
        await using StoreFixture fixture = await StoreFixture.CreateModerationAsync(Engine);
        CancellationToken token = TestContext.Current.CancellationToken;
        (LabelAdministrationCaller caller, LabelPolicyState policy) = await ActivateAsync(fixture);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient http = new(new TargetResolutionHandler());
        LabelIssuanceService service = Service(fixture, caller, policy, key, http);
        AtUri uri = new($"at://{s_owner}/app.bsky.feed.post/cidless-withdrawal");
        Cid cidA = new(TargetResolutionHandler.RecordCid);
        Cid cidB = new("bafyreif2pall7yry6b3sh5rttgeczzmhnnemy6rtbwwsvxeceebzxtpfwu");
        Cid cidC = new("bafyreif2pall7dybz7vecqka3zo24irdwabwdi4wc5l5cbqwp2eeg33uu4");
        DateTimeOffset created = policy.DatabaseTime.AddHours(-1);
        await fixture.Store.AppendAsync(
            operationId: "cidless-captured-labels",
            labels:
            [
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: uri.ToString(), value: "spam", creationTimestamp: created, cid: cidA)),
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: uri.ToString(), value: "spam", creationTimestamp: created.AddMinutes(1), cid: cidB))
            ],
            cancellationToken: token);

        LabelReportSubject subject = LabelReportSubject.Record(uri);
        LabelModerationReport report = await SubmitAsync(fixture.Store, policy, "cidless-withdrawal", subject);
        ILabelAppealStore appeals = (ILabelAppealStore)fixture.Store;
        LabelAppeal appeal = Assert.Single(Success(await appeals.GetAppealsAsync(caller, cancellationToken: token)));
        Assert.Equal(2, appeal.Challenges.Count);
        await fixture.Store.AppendAsync(
            operationId: "uncaptured-third-version",
            labels: [new(key.CreateLabel(
                source: StoreFixture.s_issuer,
                uri: uri.ToString(),
                value: "spam",
                creationTimestamp: created.AddMinutes(2),
                cid: cidC))],
            cancellationToken: token);

        LabelModerationCase moderationCase = Success(await ((ILabelModerationStore)fixture.Store)
            .GetCaseAsync(caller, report.CaseId, token));
        LabelCaseDecision decision = Decision(
            moderationCase,
            [new(LabelOperationKind.Negate, "spam", expectedLabelSequence: appeal.Challenges[0].Sequence)],
            "withdraw-captured-versions",
            [appeal.Id],
            LabelAppealStatus.Withdrawn);
        LabelCaseDecisionReceipt receipt = Success(await service.ExecuteCaseDecisionAsync(caller, decision, token));
        Assert.Equal(2, receipt.Labels.Count);
        foreach (StoredLabel challenge in appeal.Challenges)
        {
            LabelDecisionSnapshot snapshot = Success(await fixture.Store.ReadDecisionAsync(
                LabelTarget.Record(uri, challenge.SignedLabel.Label.Cid),
                "spam",
                token));
            Assert.True(snapshot.CurrentLabel!.SignedLabel.Label.IsNegationLabel);
        }

        LabelDecisionSnapshot unchallenged = Success(await fixture.Store.ReadDecisionAsync(
            LabelTarget.Record(uri, cidC),
            "spam",
            token));
        Assert.False(unchallenged.CurrentLabel!.SignedLabel.Label.IsNegationLabel);
        Assert.Equal(LabelAppealStatus.Withdrawn, Success(await appeals.GetAppealAsync(caller, appeal.Id, token)).Status);
    }

    [Fact]
    public async Task SupersessionChecksCapturedVersionsAcrossCaseCids()
    {
        await using StoreFixture fixture = await StoreFixture.CreateModerationAsync(Engine);
        CancellationToken token = TestContext.Current.CancellationToken;
        (LabelAdministrationCaller caller, LabelPolicyState policy) = await ActivateAsync(fixture);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient http = new(new TargetResolutionHandler());
        LabelIssuanceService service = Service(fixture, caller, policy, key, http);
        AtUri uri = new($"at://{s_owner}/app.bsky.feed.post/cross-cid-supersession");
        Cid cidA = new(TargetResolutionHandler.RecordCid);
        Cid cidB = new("bafyreif2pall7yry6b3sh5rttgeczzmhnnemy6rtbwwsvxeceebzxtpfwu");
        DateTimeOffset created = policy.DatabaseTime.AddHours(-1);
        await fixture.Store.AppendAsync(
            operationId: "cross-cid-captured-labels",
            labels:
            [
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: uri.ToString(), value: "spam", creationTimestamp: created, cid: cidA)),
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: uri.ToString(), value: "spam", creationTimestamp: created.AddMinutes(1), cid: cidB))
            ],
            cancellationToken: token);
        LabelModerationReport reportA = await SubmitAsync(
            fixture.Store, policy, "cross-cid-report-a", LabelReportSubject.Record(uri, cidA));
        LabelModerationReport reportB = await SubmitAsync(
            fixture.Store, policy, "cross-cid-report-b", LabelReportSubject.Record(uri, cidB));
        ILabelAppealStore appeals = (ILabelAppealStore)fixture.Store;
        IReadOnlyList<LabelAppeal> pending = Success(await appeals.GetAppealsAsync(caller, cancellationToken: token));
        LabelAppeal appealA = Assert.Single(pending, appeal => appeal.Subject.Cid == cidA);
        LabelAppeal appealB = Assert.Single(pending, appeal => appeal.Subject.Cid == cidB);
        await fixture.Store.AppendAsync(
            operationId: "replace-both-challenged-versions",
            labels:
            [
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: uri.ToString(), value: "spam", creationTimestamp: created.AddMinutes(2), cid: cidA)),
                new(key.CreateLabel(source: StoreFixture.s_issuer, uri: uri.ToString(), value: "spam", creationTimestamp: created.AddMinutes(3), cid: cidB))
            ],
            cancellationToken: token);

        LabelModerationCase caseA = Success(await ((ILabelModerationStore)fixture.Store)
            .GetCaseAsync(caller, reportA.CaseId, token));
        Success(await service.ExecuteCaseDecisionAsync(
            caller,
            Decision(caseA, [], "supersede-cross-cid-appeal", [appealA.Id], LabelAppealStatus.Superseded),
            token));
        Assert.Equal(LabelAppealStatus.Superseded, Success(await appeals.GetAppealAsync(caller, appealA.Id, token)).Status);
        Assert.Equal(LabelAppealStatus.Superseded, Success(await appeals.GetAppealAsync(caller, appealB.Id, token)).Status);
        Assert.NotEqual(reportA.CaseId, reportB.CaseId);
    }


    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResolutionFaultsKeepLabelAppealCaseReceiptAndAuditAtomic(bool afterCommit)
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateModerationAsync(engine);
        CancellationToken token = TestContext.Current.CancellationToken;
        (LabelAdministrationCaller caller, LabelPolicyState policy) = await ActivateAsync(fixture);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient http = new(new TargetResolutionHandler());
        LabelIssuanceService service = Service(fixture, caller, policy, key, http);
        Success(await service.ExecuteAsync(LabelOperationRequest.Issue(
            operationId: "manual", target: LabelTarget.Account(s_owner), value: "spam", context: new(caller.Actor, "Manual labeling.")), token));
        LabelModerationReport report = await SubmitAsync(fixture.Store, policy, "appeal", s_account);
        LabelAppeal appeal = Assert.Single(Success(await ((ILabelAppealStore)fixture.Store).GetAppealsAsync(caller, cancellationToken: token)));
        Success(await service.ExecuteAsync(LabelOperationRequest.Issue(
            operationId: "replacement",
            target: LabelTarget.Account(s_owner),
            value: "spam",
            context: new(caller.Actor, "Correct the earlier outcome."),
            expiresAt: policy.DatabaseTime.AddDays(1)), token));
        await SubmitAsync(fixture.Store, policy, "new-appeal", s_account);
        LabelAppeal obsolete = appeal;
        appeal = Success(await ((ILabelAppealStore)fixture.Store).GetAppealsAsync(caller, cancellationToken: token))[^1];
        long challengedSequence = Assert.Single(appeal.Challenges).Sequence;
        ILabelModerationStore cases = (ILabelModerationStore)fixture.Store;
        LabelModerationCase moderationCase = Success(await cases.GetCaseAsync(caller, report.CaseId, token));
        LabelCaseDecision request = Decision(
            moderationCase,
            [new(LabelOperationKind.Negate, "spam", expectedLabelSequence: challengedSequence)],
            "withdraw",
            [appeal.Id],
            LabelAppealStatus.Withdrawn);
        LabelDecisionCommit prepared = Success(await service.PrepareDecisionAsync(LabelOperationRequest.Negate(
            operationId: request.ActionOperationId(0), target: LabelTarget.Account(s_owner), value: "spam",
            context: new(caller.Actor, request.Reason)), token, expectedSequence: challengedSequence));
        ILabelAdministrationStore team = (ILabelAdministrationStore)fixture.Store;
        int auditCount = NonViewCount(await team.GetAdministrationAuditAsync(caller, cancellationToken: token));
        if (afterCommit)
        {
            fixture.SetCommitHooks(afterCommit: (_, _) => throw new SqliteException("Lost acknowledgement.", 10));
        }
        else
        {
            fixture.SetCommitHooks(beforeCommit: (_, _, _) => throw new SqliteException("Before commit.", 10));
        }

        Assert.Equal(afterCommit ? LabelServiceErrorCode.OutcomeUnknown : LabelServiceErrorCode.StorageUnavailable,
            (await cases.CommitCaseDecisionAsync(new(caller, request, policy.Revision, [prepared]), token)).Error!.Code);
        fixture.SetCommitHooks();
        ILabelStore restarted = fixture.NewStore();
        LabelAppeal retained = Success(await ((ILabelAppealStore)restarted).GetAppealAsync(caller, appeal.Id, token));
        Assert.Equal(afterCommit ? LabelAppealStatus.Withdrawn : LabelAppealStatus.Pending, retained.Status);
        Assert.Equal(afterCommit ? LabelAppealStatus.Superseded : LabelAppealStatus.Pending,
            Success(await ((ILabelAppealStore)restarted).GetAppealAsync(caller, obsolete.Id, token)).Status);
        Assert.Equal(afterCommit ? 3 : 2, (await restarted.GetStateAsync(token)).IssuedThrough);
        LabelModerationCase retainedCase = Success(await ((ILabelModerationStore)restarted).GetCaseAsync(caller, moderationCase.Id, token));
        Assert.Equal(afterCommit ? LabelCaseStatus.Resolved : LabelCaseStatus.Open, retainedCase.Status);
        if (afterCommit)
        {
            LabelCaseDecisionReceipt receipt = Success(await ((ILabelModerationStore)restarted).GetCaseDecisionAsync(caller, request.OperationId, token));
            Assert.Equal(prepared.SignedLabel!.GetJsonBytes(), Assert.Single(receipt.Labels).Label!.SignedLabel.GetJsonBytes());
            Assert.Equal(auditCount + 1, NonViewCount(await team.GetAdministrationAuditAsync(caller, cancellationToken: token)));
        }
        else
        {
            Assert.Equal(auditCount, NonViewCount(await team.GetAdministrationAuditAsync(caller, cancellationToken: token)));
            Assert.Equal(LabelServiceErrorCode.OperationNotFound,
                (await ((ILabelModerationStore)restarted).GetCaseDecisionAsync(caller, request.OperationId, token)).Error!.Code);
        }
    }

    /// <summary>Counts audit events other than successful case views, which reads in these tests add independently of the operation under test.</summary>
    private static int NonViewCount(LabelServiceResult<IReadOnlyList<LabelAdministrationReceipt>> audit) =>
        Success(audit).Count(entry => !(entry.Succeeded && entry.Action is "case-inspection" or "case-decision-inspection" or "case-activity"));


    [Fact]
    public async Task CaptureBoundRejectsTheWholeReportInsteadOfTruncatingChallenges()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateModerationAsync(engine);
        const int captureLimit = 10;
        fixture.UsePageSizes(capture: captureLimit);
        CancellationToken token = TestContext.Current.CancellationToken;
        (LabelAdministrationCaller caller, LabelPolicyState policy) = await ActivateAsync(fixture);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        SignedLabelSnapshot[] history = [.. Enumerable.Range(0, captureLimit + 1).Select(index => new SignedLabelSnapshot(
            key.CreateLabel(
                source: StoreFixture.s_issuer,
                uri: s_account.Subject,
                value: "historical-" + index,
                creationTimestamp: policy.DatabaseTime.AddHours(-1))))];
        await fixture.Store.AppendAsync(
            operationId: "history-first",
            labels: [.. history.Take(captureLimit)],
            cancellationToken: token);
        LabelModerationReport accepted = await SubmitAsync(fixture.Store, policy, "at-capture-limit", s_account);
        LabelAppeal original = Assert.Single(Success(await ((ILabelAppealStore)fixture.Store).GetAppealsAsync(caller, cancellationToken: token)));
        Assert.Equal(captureLimit, original.Challenges.Count);
        await fixture.Store.AppendAsync(
            operationId: "history-last",
            labels: [history[captureLimit]],
            cancellationToken: token);
        ModerationReportAuthenticationResult authentication = await ReportTestAuthentication.CreateAsync(s_owner, policy.DatabaseTime, "bounded-appeal");
        LabelServiceResult<LabelModerationReport> result = await ((ILabelReportStore)fixture.Store).SubmitReportAsync(
            authentication, new(s_account, AppealReason), policy.Revision, token);
        Assert.False(result.Succeeded);
        Assert.Equal(LabelServiceErrorCode.PolicyUnavailable, result.Error!.Code);
        Assert.Contains("too many labels for automatic appeal capture", result.Error.Message, StringComparison.Ordinal);
        Assert.Equal(accepted.Id, Assert.Single(Success(await ((ILabelReportStore)fixture.Store).GetReportsAsync(caller, cancellationToken: token))).Id);
        Assert.Equal(original.Id, Assert.Single(Success(await ((ILabelAppealStore)fixture.Store).GetAppealsAsync(caller, cancellationToken: token))).Id);
        Assert.Equal(accepted.CaseId, Assert.Single(Success(await ((ILabelModerationStore)fixture.Store).GetCasesAsync(caller, cancellationToken: token))).Id);
        LabelServiceResult<LabelModerationReport> retry = await ((ILabelReportStore)fixture.Store).SubmitReportAsync(
            authentication, new(s_account, AppealReason), policy.Revision, token);
        Assert.Equal(LabelServiceErrorCode.PolicyUnavailable, retry.Error!.Code);
        Assert.Contains("too many labels for automatic appeal capture", retry.Error.Message, StringComparison.Ordinal);
        Assert.Equal(captureLimit + 1, (await fixture.Store.GetStateAsync(token)).IssuedThrough);

        SignedLabelSnapshot selected = new(key.CreateLabel(
            source: StoreFixture.s_issuer,
            uri: s_account.Subject,
            value: "selected-after-capture-limit",
            creationTimestamp: policy.DatabaseTime.AddHours(-1)));
        await fixture.Store.AppendAsync(
            operationId: "selected-history-last",
            labels: [selected],
            cancellationToken: token);
        ModerationReportAuthenticationResult selectedAuthentication = await ReportTestAuthentication.CreateAsync(
            s_owner, policy.DatabaseTime, "selected-bounded-appeal");
        LabelModerationReport selectedReport = Success(await ((ILabelReportStore)fixture.Store).SubmitReportAsync(
            authentication: selectedAuthentication,
            submission: new(
                subject: s_account,
                reasonType: AppealReason,
                appealLabelValue: "selected-after-capture-limit"),
            expectedPolicyRevision: policy.Revision,
            cancellationToken: token));
        Assert.Equal("selected-after-capture-limit", selectedReport.Submission.AppealLabelValue);
        LabelAppeal selectedAppeal = Assert.Single(
            Success(await ((ILabelAppealStore)fixture.NewStore()).GetAppealsAsync(caller, cancellationToken: token)),
            appeal => appeal.Id != original.Id);
        Assert.Equal(selected.GetJsonBytes(), Assert.Single(selectedAppeal.Challenges).SignedLabel.GetJsonBytes());
        using HttpClient http = new(new TargetResolutionHandler());
        LabelIssuanceService service = Service(fixture, caller, policy, key, http);
        LabelModerationCase current = Success(await ((ILabelModerationStore)fixture.Store).GetCaseAsync(
            caller, selectedReport.CaseId, token));
        LabelCaseDecision decision = new(
            operationId: "uphold-selected-high-history",
            caseId: current.Id,
            expectedRevision: current.Revision,
            policyVersion: "v1",
            reason: "Uphold the selected challenge without scanning unrelated historical values.",
            actions: [],
            appealIds: [selectedAppeal.Id],
            appealOutcome: LabelAppealStatus.Upheld,
            reportId: selectedReport.Id);
        Success(await service.ExecuteCaseDecisionAsync(caller, decision, token));
        ILabelAppealStore restarted = (ILabelAppealStore)fixture.NewStore();
        Assert.Equal(LabelAppealStatus.Upheld, Success(await restarted.GetAppealAsync(caller, selectedAppeal.Id, token)).Status);
        Assert.Equal(LabelAppealStatus.Pending, Success(await restarted.GetAppealAsync(caller, original.Id, token)).Status);
    }
}

/// <summary>
/// Runs <see cref="LabelAppealStoreTests"/> against sqlite.
/// </summary>
public sealed class LabelAppealStoreSqliteTests : LabelAppealStoreTests
{
    /// <inheritdoc />
    protected override string Engine => "sqlite";
}

/// <summary>
/// Runs <see cref="LabelAppealStoreTests"/> against postgresql.
/// </summary>
public sealed class LabelAppealStorePostgreSqlTests : LabelAppealStoreTests
{
    /// <inheritdoc />
    protected override string Engine => "postgresql";
}

/// <summary>
/// Runs <see cref="LabelAppealStoreTests"/> against mysql.
/// </summary>
public sealed class LabelAppealStoreMySqlTests : LabelAppealStoreTests
{
    /// <inheritdoc />
    protected override string Engine => "mysql";
}

