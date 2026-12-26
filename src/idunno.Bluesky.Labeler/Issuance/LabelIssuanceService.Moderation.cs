// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.Bluesky.Labeler.Administration;
using idunno.Bluesky.Labeler.Moderation;
using idunno.Bluesky.Labeler.Storage;

namespace idunno.Bluesky.Labeler.Issuance;

public sealed partial class LabelIssuanceService
{
    /// <summary>Prepares and atomically commits a reasoned case decision through the shared issuance rules.</summary>
    /// <param name="caller">The provider-issued moderator.</param>
    /// <param name="request">The complete immutable case decision.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The original or newly committed atomic receipt, or a classified failure.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The configured service issuer differs from the bound store.</exception>
    /// <remarks><para>Same-intent recovery precedes resolution, policy lookup and signing. No individual
    /// action is committed during preparation. Hosts must include label-bearing calls in their existing
    /// coordinated maintenance admission and drain accounting.</para></remarks>
    public async Task<LabelServiceResult<LabelCaseDecisionReceipt>> ExecuteCaseDecisionAsync(
        LabelAdministrationCaller caller,
        LabelCaseDecision request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        using LabelAuditInvocation.Scope invocation = LabelAuditInvocation.Begin();
        LabelServiceResult<LabelCaseDecisionReceipt> result = await ExecuteCaseDecisionCoreAsync(
            caller, request, expectedLabelSequences: null, cancellationToken).ConfigureAwait(false);
        return Report(result, "case-decision");
    }

    /// <summary>Executes a protected UI decision fenced by each exact observed active-version set.</summary>
    /// <param name="caller">The provider-issued moderator.</param>
    /// <param name="request">The complete immutable case decision.</param>
    /// <param name="expectedLabelSequences">The active version sequences observed for each ordered action.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The original or newly committed atomic receipt, or a stale-decision failure.</returns>
    /// <remarks><para>Appeal withdrawals use immutable captured challenge versions instead of the current form baseline.</para></remarks>
    internal async Task<LabelServiceResult<LabelCaseDecisionReceipt>> ExecuteObservedCaseDecisionAsync(
        LabelAdministrationCaller caller,
        LabelCaseDecision request,
        IReadOnlyList<long[]?> expectedLabelSequences,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(expectedLabelSequences);
        if (expectedLabelSequences.Count != request.Actions.Count)
        {
            throw new ArgumentException("Expected version baselines must match the requested actions.", nameof(expectedLabelSequences));
        }

        cancellationToken.ThrowIfCancellationRequested();
        using LabelAuditInvocation.Scope invocation = LabelAuditInvocation.Begin();
        LabelServiceResult<LabelCaseDecisionReceipt> result = await ExecuteCaseDecisionCoreAsync(
            caller,
            request,
            expectedLabelSequences,
            cancellationToken).ConfigureAwait(false);
        return Report(result, "case-decision");
    }

    /// <summary>Recovers original intent or prepares every action before submitting one provider transaction.</summary>
    private async Task<LabelServiceResult<LabelCaseDecisionReceipt>> ExecuteCaseDecisionCoreAsync(
        LabelAdministrationCaller caller,
        LabelCaseDecision request,
        IReadOnlyList<long[]?>? expectedLabelSequences,
        CancellationToken token)
    {
        if (_store is not ILabelModerationStore cases || _store is not ILabelPolicyStore policies ||
            _store is not ILabelAdministrationStore administration)
        {
            return Failure<LabelCaseDecisionReceipt>(LabelServiceErrorCode.PolicyUnavailable, "Shared moderation storage is required.");
        }

        LabelServiceResult<LabelAuthorizationGrant> authority = await administration.AuthorizeAsync(
            caller: caller,
            permission: LabelAdministrationPermission.Moderate,
            reason: request.Reason,
            cancellationToken: token).ConfigureAwait(false);
        if (!authority.Succeeded)
        {
            return LabelServiceResult<LabelCaseDecisionReceipt>.Failure(authority.Error);
        }

        LabelServiceResult<LabelCaseDecisionReceipt> recovered = await cases.GetCaseDecisionAsync(
            caller, request.OperationId, token).ConfigureAwait(false);
        if (recovered.Succeeded)
        {
            CheckIssuer(recovered.Result.StateAtCommit);
            return SameCaseIntent(caller, request, recovered);
        }

        if (recovered.Error.Code != LabelServiceErrorCode.OperationNotFound)
        {
            return recovered;
        }

        LabelServiceResult<LabelModerationCase> current = await cases.GetCaseAsync(caller, request.CaseId, token).ConfigureAwait(false);
        if (!current.Succeeded)
        {
            return LabelServiceResult<LabelCaseDecisionReceipt>.Failure(current.Error);
        }

        if (current.Result.Revision != request.ExpectedRevision || current.Result.Status == LabelCaseStatus.Resolved)
        {
            return Failure<LabelCaseDecisionReceipt>(LabelServiceErrorCode.CaseConflict, "The case changed or is already resolved. Reload it before submitting a decision.");
        }

        if (request.Actions.Any(action => action.Kind == LabelOperationKind.Issue))
        {
            LabelServiceResult<LabelIssuancePolicy> verified = await _policyProvider.GetPolicyAsync(token).ConfigureAwait(false);
            if (!verified.Succeeded)
            {
                return LabelServiceResult<LabelCaseDecisionReceipt>.Failure(verified.Error);
            }
        }

        LabelServiceResult<LabelPolicyState> policy = await policies.GetPolicyStateAsync(caller, token).ConfigureAwait(false);
        if (!policy.Succeeded)
        {
            return LabelServiceResult<LabelCaseDecisionReceipt>.Failure(policy.Error);
        }

        if (policy.Result.Issuer != _issuer)
        {
            throw new InvalidOperationException("The configured service issuer differs from the bound policy store.");
        }

        if (policy.Result.Policy?.Issuance.Version != request.PolicyVersion)
        {
            return Failure<LabelCaseDecisionReceipt>(LabelServiceErrorCode.PolicyUnavailable, "The selected policy version differs from the requested decision.");
        }

        LabelReportSubject subject = current.Result.Subject;
        if (request.HandleReportsAcrossRecordVersions && subject.RecordUri is null)
        {
            return Failure<LabelCaseDecisionReceipt>(
                LabelServiceErrorCode.InvalidTarget, "You can review reports across all versions only for a content case, not an account case.");
        }

        LabelTarget target = subject.RecordUri is { } record
            ? LabelTarget.Record(record, subject.Cid)
            : LabelTarget.Account(subject.Repository);
        LabelOperationContext context = new(caller.Actor, request.Reason);
        List<LabelDecisionCommit> preparations = [];
        List<int> preparedActionSourceIndices = [];
        int[] expectedSequencePreparedActionIndices = [.. Enumerable.Repeat(-1, request.Actions.Count)];
        LabelTargetLabelsSnapshot? versionLabels = null;
        if (subject.RecordUri is { } contentUri && request.Actions.Any(action => action.Kind == LabelOperationKind.Negate))
        {
            if (_store is not ILabelTableStore labels)
            {
                return Failure<LabelCaseDecisionReceipt>(LabelServiceErrorCode.PolicyUnavailable, "Shared version-label storage is required.");
            }

            LabelServiceResult<LabelTargetLabelsSnapshot> allVersions = await labels.ReadTargetLabelsSnapshotAsync(
                caller,
                LabelTarget.Record(contentUri, cid: null),
                token).ConfigureAwait(false);
            if (!allVersions.Succeeded)
            {
                return LabelServiceResult<LabelCaseDecisionReceipt>.Failure(allVersions.Error);
            }

            versionLabels = allVersions.Result;
        }

        Dictionary<string, StoredLabel[]> capturedAppealVersions = [];
        if (request.AppealIds.Count > 0 && request.Actions.Any(action => action.Kind == LabelOperationKind.Negate))
        {
            if (_store is not ILabelAppealStore appealStore)
            {
                return Failure<LabelCaseDecisionReceipt>(
                    LabelServiceErrorCode.PolicyUnavailable,
                    "Shared appeal storage is required to resolve captured label versions.");
            }

            Dictionary<string, List<StoredLabel>> captured = [];
            foreach (long appealId in request.AppealIds)
            {
                LabelServiceResult<LabelAppeal> appealResult = await appealStore.GetAppealAsync(
                    caller,
                    appealId,
                    token).ConfigureAwait(false);
                if (!appealResult.Succeeded)
                {
                    return LabelServiceResult<LabelCaseDecisionReceipt>.Failure(appealResult.Error);
                }

                LabelAppeal appeal = appealResult.Result;
                if (appeal.CaseId != request.CaseId ||
                    appeal.Status != LabelAppealStatus.Pending ||
                    appeal.Subject.Subject != subject.Subject ||
                    appeal.Subject.Cid != subject.Cid)
                {
                    return Failure<LabelCaseDecisionReceipt>(
                        LabelServiceErrorCode.CaseConflict,
                        "A selected appeal changed or no longer belongs to this exact case.");
                }

                foreach (StoredLabel challenge in appeal.Challenges)
                {
                    string value = challenge.SignedLabel.Label.Value;
                    if (!captured.TryGetValue(value, out List<StoredLabel>? versions))
                    {
                        versions = [];
                        captured.Add(value, versions);
                    }

                    if (!versions.Any(version =>
                        version.Sequence == challenge.Sequence &&
                        version.SignedLabel.Label.Cid == challenge.SignedLabel.Label.Cid))
                    {
                        versions.Add(challenge);
                    }
                }
            }

            capturedAppealVersions = captured.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.ToArray(),
                StringComparer.Ordinal);
        }

        for (int index = 0; index < request.Actions.Count; index++)
        {
            LabelCaseLabelAction action = request.Actions[index];
            LabelTarget actionTarget = target;
            if (action.Kind == LabelOperationKind.Negate && subject.RecordUri is { } recordUri && versionLabels is not null)
            {
                StoredLabel[] activeVersions = [.. versionLabels.Labels
                    .Where(label => label.SignedLabel.Label.Value == action.Value)
                    .OrderBy(label => label.SignedLabel.Label.Cid?.ToString() ?? string.Empty, StringComparer.Ordinal)
                    .ThenBy(label => label.Sequence)];
                if (request.AppealIds.Count == 0 &&
                    action.ExpectedLabelSequence is { } expectedSequence &&
                    activeVersions.Length > 0 &&
                    !activeVersions.Any(version => version.Sequence == expectedSequence))
                {
                    return Failure<LabelCaseDecisionReceipt>(
                        LabelServiceErrorCode.StaleDecision,
                        "The label changed since it was loaded. Reload the case before submitting the decision.");
                }

                long[]? expectedSequences = expectedLabelSequences?[index];
                if (request.AppealIds.Count == 0 &&
                    expectedSequences is not null &&
                    !activeVersions.Select(label => label.Sequence).Order().SequenceEqual(expectedSequences.Order()))
                {
                    return Failure<LabelCaseDecisionReceipt>(
                        LabelServiceErrorCode.StaleDecision,
                        "The active version labels changed. Reload the case before submitting the decision.");
                }

                StoredLabel[] selectedVersions = activeVersions;
                if (request.AppealIds.Count > 0)
                {
                    if (!capturedAppealVersions.TryGetValue(action.Value, out StoredLabel[]? challenges) ||
                        challenges.Length == 0)
                    {
                        return Failure<LabelCaseDecisionReceipt>(
                            LabelServiceErrorCode.TargetNotAllowed,
                            "Withdraw only label versions captured by the selected appeals.");
                    }

                    selectedVersions = [.. activeVersions.Where(active =>
                        challenges.Any(challenge =>
                            challenge.Sequence == active.Sequence &&
                            challenge.SignedLabel.Label.Cid == active.SignedLabel.Label.Cid))];
                    if (selectedVersions.Length != challenges.Length ||
                        action.ExpectedLabelSequence is not { } expected ||
                        !selectedVersions.Any(version => version.Sequence == expected))
                    {
                        return Failure<LabelCaseDecisionReceipt>(
                            LabelServiceErrorCode.StaleDecision,
                            "The challenged label versions changed. Reload the case before resolving the appeal.");
                    }
                }

                if (selectedVersions.Length > 0)
                {
                    for (int versionIndex = 0; versionIndex < selectedVersions.Length; versionIndex++)
                    {
                        StoredLabel version = selectedVersions[versionIndex];
                        string versionOperationId = versionIndex == 0
                            ? request.ActionOperationId(index)
                            : LabelDecisionOperationIds.ForVersion(request.ActionOperationId(index), version.SignedLabel.Label.Cid, version.Sequence);
                        LabelTarget versionTarget = LabelTarget.Record(recordUri, version.SignedLabel.Label.Cid);
                        LabelServiceResult<LabelAuthorizationGrant> versionAdmission = await AuthorizeAsync(
                            action: LabelAuthorizationAction.Negate,
                            context: context,
                            operationId: versionOperationId,
                            requested: versionTarget,
                            resolved: null,
                            value: action.Value,
                            admission: true,
                            token: token).ConfigureAwait(false);
                        if (!versionAdmission.Succeeded)
                        {
                            return LabelServiceResult<LabelCaseDecisionReceipt>.Failure(versionAdmission.Error);
                        }

                        LabelOperationRequest versionRequest = LabelOperationRequest.Negate(
                            operationId: versionOperationId,
                            target: versionTarget,
                            value: action.Value,
                            context: context);
                        LabelServiceResult<LabelDecisionCommit> versionPrepared = await PrepareDecisionAsync(
                            versionRequest,
                            token,
                            expectedSequence: version.Sequence == action.ExpectedLabelSequence ? action.ExpectedLabelSequence : null).ConfigureAwait(false);
                        if (!versionPrepared.Succeeded)
                        {
                            return LabelServiceResult<LabelCaseDecisionReceipt>.Failure(versionPrepared.Error);
                        }

                        if (versionPrepared.Result.ExpectedRevision != versionLabels.Revision)
                        {
                            return Failure<LabelCaseDecisionReceipt>(
                                LabelServiceErrorCode.StaleDecision,
                                "The active version labels changed. Reload the case before submitting the decision.");
                        }

                        if (action.ExpectedLabelSequence == version.Sequence)
                        {
                            expectedSequencePreparedActionIndices[index] = preparations.Count;
                        }

                        preparations.Add(versionPrepared.Result);
                        preparedActionSourceIndices.Add(index);
                    }

                    continue;
                }
            }

            string operationId = request.ActionOperationId(index);
            LabelServiceResult<LabelAuthorizationGrant> admission = await AuthorizeAsync(
                action: action.Kind == LabelOperationKind.Issue ? LabelAuthorizationAction.Issue : LabelAuthorizationAction.Negate,
                context: context,
                operationId: operationId,
                requested: actionTarget,
                resolved: null,
                value: action.Value,
                admission: true,
                token: token).ConfigureAwait(false);
            if (!admission.Succeeded)
            {
                return LabelServiceResult<LabelCaseDecisionReceipt>.Failure(admission.Error);
            }

            LabelOperationRequest label = action.Kind == LabelOperationKind.Issue
                ? LabelOperationRequest.Issue(
                    operationId: operationId, target: actionTarget, value: action.Value, context: context, expiresAt: action.ExpiresAt)
                : LabelOperationRequest.Negate(operationId: operationId, target: actionTarget, value: action.Value, context: context);
            LabelServiceResult<LabelDecisionCommit> prepared = await PrepareDecisionAsync(label, token, action.ExpectedLabelSequence).ConfigureAwait(false);
            if (!prepared.Succeeded)
            {
                return LabelServiceResult<LabelCaseDecisionReceipt>.Failure(prepared.Error);
            }

            if (versionLabels is not null && prepared.Result.ExpectedRevision != versionLabels.Revision)
            {
                return Failure<LabelCaseDecisionReceipt>(
                    LabelServiceErrorCode.StaleDecision,
                    "The active version labels changed. Reload the case before submitting the decision.");
            }

            if (action.ExpectedLabelSequence is not null)
            {
                expectedSequencePreparedActionIndices[index] = preparations.Count;
            }

            preparations.Add(prepared.Result);
            preparedActionSourceIndices.Add(index);
        }

        LabelServiceResult<LabelCaseDecisionReceipt> committed = await cases.CommitCaseDecisionAsync(
            new(
                caller: caller,
                request: request,
                expectedPolicyRevision: policy.Result.Revision,
                preparedActions: preparations,
                preparedActionSourceIndices: preparedActionSourceIndices,
                expectedSequencePreparedActionIndices: expectedSequencePreparedActionIndices),
            token).ConfigureAwait(false);
        if (committed.Succeeded)
        {
            CheckIssuer(committed.Result.StateAtCommit);
            return SameCaseIntent(caller, request, committed);
        }

        if (committed.Error.Code is LabelServiceErrorCode.OutcomeUnknown or LabelServiceErrorCode.StaleDecision &&
            !token.IsCancellationRequested)
        {
            try
            {
                recovered = await cases.GetCaseDecisionAsync(caller, request.OperationId, token).ConfigureAwait(false);
                if (recovered.Succeeded)
                {
                    CheckIssuer(recovered.Result.StateAtCommit);
                    return SameCaseIntent(caller, request, recovered);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return committed;
            }
        }

        return committed;
    }

    /// <summary>Rejects changed decision intent without regenerating any historical signature or target.</summary>
    private static LabelServiceResult<LabelCaseDecisionReceipt> SameCaseIntent(
        LabelAdministrationCaller caller,
        LabelCaseDecision request,
        LabelServiceResult<LabelCaseDecisionReceipt> receipt) =>
        caller.Actor == receipt.Result!.Actor && request.SemanticallyEquals(receipt.Result.Request)
            ? receipt
            : Failure<LabelCaseDecisionReceipt>(LabelServiceErrorCode.IdempotencyConflict, "This decision tracking ID was already used for different choices.");
}
