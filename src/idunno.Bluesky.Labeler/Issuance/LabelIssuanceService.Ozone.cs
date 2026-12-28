// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto;
using idunno.Bluesky.Labeler.Administration;
using idunno.Bluesky.Labeler.Moderation;
using idunno.Bluesky.Labeler.Storage;

namespace idunno.Bluesky.Labeler.Issuance;

public sealed partial class LabelIssuanceService
{
    /// <summary>
    /// Prepares an entire Ozone label batch without committing individual labels or resolving reports implicitly.
    /// A policy-unavailable failure, such as a revision change from a concurrent verification between preparation and
    /// commit, is retried once against the current policy; nothing is committed on failure, so the retry is safe.
    /// </summary>
    internal async Task<LabelServiceResult<LabelOzoneEvent>> ExecuteOzoneEventAsync(
        LabelAdministrationCaller caller,
        LabelOzoneEventRequest request,
        CancellationToken token)
    {
        using LabelAuditInvocation.Scope invocation = LabelAuditInvocation.Begin();
        LabelServiceResult<LabelOzoneEvent> result = await ExecuteOzoneEventOnceAsync(caller, request, token).ConfigureAwait(false);
        if (!result.Succeeded && result.Error.Code == LabelServiceErrorCode.PolicyUnavailable)
        {
            result = await ExecuteOzoneEventOnceAsync(caller, request, token).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>Prepares and commits an Ozone label batch against a single observed policy revision.</summary>
    private async Task<LabelServiceResult<LabelOzoneEvent>> ExecuteOzoneEventOnceAsync(
        LabelAdministrationCaller caller,
        LabelOzoneEventRequest request,
        CancellationToken token)
    {
        if (_store is not ILabelOzoneStore events || _store is not ILabelPolicyStore policies ||
            _store is not ILabelAdministrationStore administration)
        {
            return Failure<LabelOzoneEvent>(LabelServiceErrorCode.PolicyUnavailable, "Shared Ozone moderation storage is required.");
        }

        LabelServiceResult<LabelAuthorizationGrant> authority = await administration.AuthorizeAsync(
            caller: caller,
            permission: LabelAdministrationPermission.Moderate,
            reason: request.Reason,
            cancellationToken: token).ConfigureAwait(false);
        if (!authority.Succeeded)
        {
            return LabelServiceResult<LabelOzoneEvent>.Failure(authority.Error);
        }

        LabelServiceResult<IReadOnlyList<LabelOzoneEvent>> existing = await events.ReadOzoneOperationAsync(
            caller,
            request.OperationId,
            token).ConfigureAwait(false);
        if (!existing.Succeeded)
        {
            return LabelServiceResult<LabelOzoneEvent>.Failure(existing.Error);
        }
        if (existing.Result.Count != 0)
        {
            return Failure<LabelOzoneEvent>(LabelServiceErrorCode.IdempotencyConflict, "This Ozone operation has already committed.");
        }

        if (request.Actions.Any(action => action.Kind == LabelOperationKind.Issue))
        {
            LabelServiceResult<LabelIssuancePolicy> verified = await _policyProvider.GetPolicyAsync(token).ConfigureAwait(false);
            if (!verified.Succeeded)
            {
                return LabelServiceResult<LabelOzoneEvent>.Failure(verified.Error);
            }
        }

        LabelServiceResult<LabelPolicyState> policy = await policies.GetPolicyStateAsync(caller, token).ConfigureAwait(false);
        if (!policy.Succeeded)
        {
            return LabelServiceResult<LabelOzoneEvent>.Failure(policy.Error);
        }
        LabelTarget target = request.Subject.RecordUri is { } uri
            ? LabelTarget.Record(uri, request.Subject.Cid)
            : LabelTarget.Account(request.Subject.Repository);
        LabelTargetLabelsSnapshot? versionLabels = null;
        if (request.Subject.Cid is null &&
            request.Subject.RecordUri is { } recordUri &&
            request.Actions.Any(action => action.Kind == LabelOperationKind.Negate))
        {
            if (_store is not ILabelTableStore tableStore)
            {
                return Failure<LabelOzoneEvent>(
                    LabelServiceErrorCode.StorageUnavailable,
                    "Version-aware Ozone withdrawals require shared label-table storage.");
            }

            LabelServiceResult<LabelTargetLabelsSnapshot> snapshot = await tableStore.ReadTargetLabelsSnapshotAsync(
                caller: caller,
                target: LabelTarget.Record(recordUri),
                cancellationToken: token).ConfigureAwait(false);
            if (!snapshot.Succeeded)
            {
                return LabelServiceResult<LabelOzoneEvent>.Failure(snapshot.Error);
            }

            versionLabels = snapshot.Result;
        }

        List<LabelDecisionCommit> preparations = [];
        for (int index = 0; index < request.Actions.Length; index++)
        {
            LabelCaseLabelAction action = request.Actions[index];
            string operationId = request.OperationId + ":" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            List<(LabelTarget Target, long? ExpectedSequence, string OperationId)> targets = [];
            if (action.Kind == LabelOperationKind.Negate &&
                request.Subject.RecordUri is { } record &&
                versionLabels is not null)
            {
                StoredLabel[] activeLabels = [.. versionLabels.Labels
                    .Where(label => string.Equals(label.SignedLabel.Label.Value, action.Value, StringComparison.Ordinal))
                    .OrderBy(label => label.SignedLabel.Label.Cid?.ToString(), StringComparer.Ordinal)
                    .ThenBy(label => label.Sequence)];
                foreach (StoredLabel activeLabel in activeLabels)
                {
                    Cid? cid = activeLabel.SignedLabel.Label.Cid;
                    targets.Add((
                        LabelTarget.Record(record, cid),
                        activeLabel.Sequence,
                        LabelDecisionOperationIds.ForVersion(operationId, cid, activeLabel.Sequence)));
                }

                if (activeLabels.Length == 0)
                {
                    targets.Add((target, null, operationId));
                }
            }
            else
            {
                targets.Add((target, null, operationId));
            }

            foreach ((LabelTarget actionTarget, long? expectedSequence, string actionOperationId) in targets)
            {
                LabelOperationContext context = new(caller.Actor, request.Reason);
                LabelServiceResult<LabelAuthorizationGrant> admission = await AuthorizeAsync(
                    action: action.Kind == LabelOperationKind.Issue ? LabelAuthorizationAction.Issue : LabelAuthorizationAction.Negate,
                    context: context,
                    operationId: actionOperationId,
                    requested: actionTarget,
                    resolved: null,
                    value: action.Value,
                    admission: true,
                    token: token).ConfigureAwait(false);
                if (!admission.Succeeded)
                {
                    return LabelServiceResult<LabelOzoneEvent>.Failure(admission.Error);
                }

                LabelOperationRequest label = action.Kind == LabelOperationKind.Issue
                    ? LabelOperationRequest.Issue(
                        operationId: actionOperationId,
                        target: actionTarget,
                        value: action.Value,
                        context: context,
                        expiresAt: action.ExpiresAt)
                    : LabelOperationRequest.Negate(
                        operationId: actionOperationId,
                        target: actionTarget,
                        value: action.Value,
                        context: context);
                LabelServiceResult<LabelDecisionCommit> prepared = await PrepareDecisionAsync(label, token, expectedSequence).ConfigureAwait(false);
                if (!prepared.Succeeded)
                {
                    return LabelServiceResult<LabelOzoneEvent>.Failure(prepared.Error);
                }
                if (versionLabels is not null && prepared.Result.ExpectedRevision != versionLabels.Revision)
                {
                    return Failure<LabelOzoneEvent>(
                        LabelServiceErrorCode.PolicyUnavailable,
                        "The active labels changed during Ozone event preparation.");
                }

                preparations.Add(prepared.Result);
            }
        }

        return await events.CommitOzoneEventAsync(
            caller: caller,
            request: request,
            policyRevision: policy.Result.Revision,
            labels: preparations,
            cancellationToken: token).ConfigureAwait(false);
    }
}
