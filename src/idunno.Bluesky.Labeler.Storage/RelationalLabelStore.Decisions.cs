// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Data.Common;

using idunno.AtProto;
using idunno.AtProto.Labels;
using idunno.Bluesky.Labeler.Administration;
using idunno.Bluesky.Labeler.Issuance;
using idunno.Bluesky.Labeler.Maintenance;

namespace idunno.Bluesky.Labeler.Storage;

internal abstract partial class RelationalLabelStore
{
    /// <summary>Validates a prepared action without changing labels, receipts or stream state.</summary>
    /// <remarks><para>Callers must establish live administrative authority and recover same-intent
    /// operations first. Compound decisions validate every distinct label slot against the same initial
    /// state before applying any action under the existing issuer transaction.</para></remarks>
    private async Task<LabelServiceResult<LabelDecisionSnapshot>> ValidatePreparedDecisionAsync(
        DbConnection connection,
        DbTransaction transaction,
        LabelStoreState state,
        LabelDecisionCommit decision,
        CancellationToken token)
    {
        LabelOperationRequest request = decision.Request;
        if (state.Revision != decision.ExpectedRevision)
        {
            return CaseFailure<LabelDecisionSnapshot>(
                LabelServiceErrorCode.StaleDecision,
                "The stored information changed. Reload and review the original decision before trying again.");
        }

        if (request.Kind == LabelOperationKind.Issue &&
            !await PolicyAllowsIssuanceAsync(connection, transaction, decision, token).ConfigureAwait(false))
        {
            return CaseFailure<LabelDecisionSnapshot>(
                LabelServiceErrorCode.PolicyUnavailable,
                "The checked public policy no longer allows this label change.");
        }

        if (state.Phase != LabelerLifecyclePhase.Active)
        {
            return CaseFailure<LabelDecisionSnapshot>(
                LabelServiceErrorCode.IssuanceClosed,
                "The labeler's retirement status prevents ordinary label additions and withdrawals.");
        }

        LabelMaintenanceState maintenance = await ReadMaintenanceAsync(connection, transaction, token).ConfigureAwait(false);
        if (maintenance.IsActive)
        {
            return CaseFailure<LabelDecisionSnapshot>(
                LabelServiceErrorCode.IssuanceClosed,
                "Ordinary label additions and withdrawals are paused during signing-key maintenance.");
        }

        if (decision.SignedLabel is not null &&
            maintenance.Phase == LabelMaintenancePhase.Completed &&
            !string.Equals(decision.Audit.SigningKeyMultibase, maintenance.ReplacementPublicKey, StringComparison.Ordinal))
        {
            return CaseFailure<LabelDecisionSnapshot>(
                LabelServiceErrorCode.StaleDecision,
                "The signing key changed. The server administrator must reload the label service with the active key.");
        }

        IReadOnlyList<LabelServiceResult<LabelDecisionSnapshot>> snapshots = await DecisionSnapshotsAsync(
            connection: connection,
            transaction: transaction,
            state: state,
            queries: [(decision.ResolvedTarget, request.Value)],
            token: token).ConfigureAwait(false);
        LabelServiceResult<LabelDecisionSnapshot> snapshot = snapshots[0];
        if (!snapshot.Succeeded)
        {
            return snapshot;
        }

        StoredLabel? current = snapshot.Result.CurrentLabel;
        if (request.Kind == LabelOperationKind.Negate &&
            request.Target.Cid is not null &&
            current is null &&
            request.Target.RecordUri is { } recordUri)
        {
            long now = await DatabaseTimeAsync(connection, transaction, token).ConfigureAwait(false);
            LabelServiceResult<StoredLabel[]> history = await ReadTargetLabelsAsync(
                connection: connection,
                transaction: transaction,
                state: state,
                target: LabelTarget.Record(recordUri, cid: null),
                exactVersion: false,
                now: now,
                token: token,
                appealLabelValue: request.Value,
                includeInactive: true).ConfigureAwait(false);
            if (!history.Succeeded)
            {
                return LabelServiceResult<LabelDecisionSnapshot>.Failure(history.Error);
            }

            if (history.Result.Length > 0)
            {
                return CaseFailure<LabelDecisionSnapshot>(
                    LabelServiceErrorCode.StaleDecision,
                    "The content version selected for withdrawal does not match the current label. Load the labels again and review your selection.");
            }
        }

        if (request.Kind == LabelOperationKind.Negate &&
            request.Target.Cid is not null &&
            current is not null &&
            current.SignedLabel.Label.Cid != request.Target.Cid)
        {
            return CaseFailure<LabelDecisionSnapshot>(
                LabelServiceErrorCode.StaleDecision,
                "The content version selected for withdrawal does not match the current label. Load the labels again and review your selection.");
        }

        Cid? resolvedTargetCid = current?.SignedLabel.Label.Cid ?? request.Target.Cid;
        if (request.Kind == LabelOperationKind.Negate && decision.ResolvedTarget.Cid != resolvedTargetCid)
        {
            throw new ArgumentException("The resolved withdrawal scope must copy the current decision CID.");
        }

        if ((decision.SignedLabel is not null) != LabelDecisionRules.NeedsLabel(request, current, decision.Audit.EvaluatedAt))
        {
            throw new ArgumentException("The signed decision does not match the current state or no-op intent.");
        }

        if (decision.SignedLabel is { } signed)
        {
            Label label = signed.Label;
            Cid? expectedCid = request.Kind == LabelOperationKind.Issue
                ? request.Target.Cid
                : current?.SignedLabel.Label.Cid ?? request.Target.Cid;
            if (label.Source.Value != state.Issuer || label.Uri != decision.ResolvedTarget.Subject ||
                label.Value != request.Value || label.Cid != expectedCid ||
                label.IsNegationLabel != (request.Kind == LabelOperationKind.Negate) ||
                !LabelDecisionRules.HasExpiry(signed, request.ExpiresAt) ||
                label.CreationTimestamp < decision.Audit.EvaluatedAt ||
                (label.ExpiresAt is { } expiry && expiry <= label.CreationTimestamp) ||
                (current is not null && !LabelDecisionRules.IsLater(signed, current.SignedLabel)))
            {
                throw new ArgumentException("The signed label does not represent the authorized decision.");
            }
        }

        return snapshot;
    }

    /// <summary>Appends one previously validated action and its immutable receipt inside the caller's transaction.</summary>
    /// <remarks><para>All actions in a compound decision must be validated before calling this method.
    /// Any failure must roll back the owning transaction, including earlier action receipts and audit.</para></remarks>
    private async Task<LabelOperationReceipt> ApplyPreparedDecisionAsync(
        DbConnection connection,
        DbTransaction transaction,
        LabelStoreState state,
        LabelDecisionCommit decision,
        StoredLabel? current,
        AdministrationState? administration,
        CancellationToken token,
        bool persistDecisionReceipt = true)
    {
        LabelOperationRequest request = decision.Request;
        bool changed = decision.SignedLabel is not null;
        StoredLabel? outcome = current;
        if (decision.SignedLabel is { } signed)
        {
            long sequence = checked(state.IssuedThrough + 1);
            if (sequence > MaximumSequence)
            {
                throw new OverflowException("The label stream sequence space is exhausted.");
            }

            long now = await DatabaseTimeAsync(connection, transaction, token).ConfigureAwait(false);
            await ExecuteAsync(
                connection: connection,
                transaction: transaction,
                sql: "INSERT INTO label_entries(seq, signed_json, payload, format_version, queued_at) VALUES(@seq,@json,@payload,1,@now)",
                token: token,
                ("@seq", sequence),
                ("@json", signed.GetJsonBytes()),
                ("@payload", signed.GetCanonicalUnsignedBytes()),
                ("@now", now)).ConfigureAwait(false);
            await IndexDistributionAsync(
                connection: connection,
                transaction: transaction,
                sequence: sequence,
                signed: signed,
                token: token).ConfigureAwait(false);
            await IndexDecisionAsync(
                connection: connection,
                transaction: transaction,
                sequence: sequence,
                signed: signed,
                token: token).ConfigureAwait(false);
            await IndexSubjectAsync(
                connection: connection,
                transaction: transaction,
                sequence: sequence,
                signed: signed,
                token: token).ConfigureAwait(false);
            outcome = new(sequence, signed);
        }

        LabelStoreState next = state with
        {
            Revision = checked(state.Revision + 1),
            IssuedThrough = changed ? checked(state.IssuedThrough + 1) : state.IssuedThrough
        };
        LabelOperationReceipt receipt = new(
            request: request,
            resolvedTarget: decision.ResolvedTarget,
            changed: changed,
            label: outcome,
            stateAtCommit: next,
            audit: decision.Audit);
        await SaveAsync(connection: connection, transaction: transaction, state: next, token: token).ConfigureAwait(false);
        if (persistDecisionReceipt)
        {
            await ExecuteAsync(
                connection: connection,
                transaction: transaction,
                sql: "INSERT INTO label_decisions(operation_hash,operation_id,revision,receipt) VALUES(@hash,@id,@revision,@receipt)",
                token: token,
                ("@hash", OperationHash(request.OperationId)),
                ("@id", request.OperationId),
                ("@revision", next.Revision),
                ("@receipt", DecisionReceiptEncoding.Encode(receipt))).ConfigureAwait(false);
        }
        if (administration is not null && decision.AdministrationCaller is { } caller)
        {
            await AuditAdministrationAsync(
                connection: connection,
                transaction: transaction,
                administration: administration,
                actor: caller.Actor,
                localIdentity: caller.LocalIdentity,
                operationId: request.OperationId,
                action: request.Kind.ToString(),
                reason: request.Context.Reason,
                succeeded: true,
                token: token,
                targets: [LabelAuditTarget.From(
                    target: decision.ResolvedTarget,
                    value: request.Value,
                    labelSequence: outcome?.Sequence,
                    changed: changed)],
                invocation: LabelAuditInvocation.Current).ConfigureAwait(false);
        }

        return receipt;
    }

    /// <summary>Reads all active record-version labels and their common revision for an authorized issuance workflow.</summary>
    Task<LabelServiceResult<LabelTargetLabelsSnapshot>> ILabelDecisionBatchStore.ReadTargetLabelsSnapshotAsync(
        LabelTarget target,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.RecordUri is null || target.Repository is not Did)
        {
            throw new ArgumentException("Version label snapshots require a record target with a stable DID.", nameof(target));
        }

        return RunAsync(
            operation: "decision-batch-label-snapshot",
            action: async (connection, transaction, state) =>
            {
                long now = await DatabaseTimeAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
                LabelServiceResult<StoredLabel[]> labels = await ReadTargetLabelsAsync(
                    connection: connection,
                    transaction: transaction,
                    state: state,
                    target: target,
                    exactVersion: false,
                    now: now,
                    token: cancellationToken,
                    includeInactive: true).ConfigureAwait(false);
                return labels.Succeeded
                    ? LabelServiceResult<LabelTargetLabelsSnapshot>.Success(new(
                        state.Revision,
                        [.. labels.Result.Where(label => LabelDecisionRules.IsActive(
                            label.SignedLabel, DateTimeOffset.FromUnixTimeMilliseconds(now)))],
                        labels.Result))
                    : LabelServiceResult<LabelTargetLabelsSnapshot>.Failure(labels.Error);
            },
            token: cancellationToken);
    }

    /// <summary>Commits multiple version-specific negations and one parent receipt atomically.</summary>
    async Task<LabelServiceResult<LabelOperationReceipt>> ILabelDecisionBatchStore.CommitDecisionBatchAsync(
        LabelOperationRequest request,
        long expectedRevision,
        IReadOnlyList<LabelDecisionCommit> decisions,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(decisions);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedRevision);
        if (request.Kind != LabelOperationKind.Negate || request.Target.RecordUri is null ||
            request.Target.Repository is not Did || request.Target.Cid is not null)
        {
            throw new ArgumentException("A version decision batch requires an unpinned URI-wide record withdrawal.", nameof(request));
        }

        if (decisions.Count is < 1 or > 1000)
        {
            throw new ArgumentException("A version decision batch requires between one and 1,000 actions.", nameof(decisions));
        }

        HashSet<string> operationIds = [with(StringComparer.Ordinal)];
        HashSet<string> versionScopes = [with(StringComparer.Ordinal)];
        foreach (int index in Enumerable.Range(0, decisions.Count))
        {
            LabelDecisionCommit decision = decisions[index]
                ?? throw new ArgumentException("A prepared action is null.", nameof(decisions));
            LabelOperationRequest action = decision.Request;
            if (action.Kind != LabelOperationKind.Negate ||
                action.Value != request.Value ||
                action.Context.Actor != request.Context.Actor ||
                action.Context.Reason != request.Context.Reason ||
                action.Target.RecordUri?.ToString() != request.Target.RecordUri.ToString() ||
                decision.ResolvedTarget.Subject != request.Target.Subject ||
                decision.ExpectedRevision != expectedRevision ||
                (index == 0 ? action.OperationId != request.OperationId : action.OperationId == request.OperationId) ||
                !operationIds.Add(action.OperationId) ||
                !versionScopes.Add(action.Target.Cid?.ToString() ?? string.Empty))
            {
                throw new ArgumentException("The prepared actions do not match one distinct, version-specific withdrawal intent.", nameof(decisions));
            }
        }

        try
        {
            return await DecisionReadAsync(
                () => RunAsync(
                    operation: "decision-batch-commit",
                    action: async (connection, transaction, state) =>
                    {
                        LabelDecisionCommit first = decisions[0];
                        AdministrationState? administration = null;
                        bool issuerCaller = false;
                        if (first.AdministrationCaller is { } caller)
                        {
                            administration = await ReadAdministrationAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
                            if (!await HasPermissionAsync(
                                connection: connection,
                                transaction: transaction,
                                state: state,
                                administration: administration,
                                caller: caller,
                                permission: LabelAdministrationPermission.Issue,
                                token: cancellationToken).ConfigureAwait(false))
                            {
                                await AuditAdministrationAsync(
                                    connection: connection,
                                    transaction: transaction,
                                    administration: administration,
                                    actor: caller.Actor,
                                    localIdentity: caller.LocalIdentity,
                                    operationId: request.OperationId,
                                    action: "Negate",
                                    reason: request.Context.Reason,
                                    succeeded: false,
                                    token: cancellationToken,
                                    targets: [LabelAuditTarget.From(
                                        target: request.Target,
                                        value: request.Value,
                                        labelSequence: null,
                                        changed: false)],
                                    invocation: LabelAuditInvocation.Current).ConfigureAwait(false);
                                return AdminFailure<LabelOperationReceipt>("The team or credential grant is no longer valid.");
                            }

                            issuerCaller = administration.Members[caller.Actor.Value].Role == LabelTeamRole.Issuer;
                        }
                        else if ((await ReadAdministrationAsync(connection, transaction, cancellationToken).ConfigureAwait(false)).Bootstrapped)
                        {
                            return AdminFailure<LabelOperationReceipt>("Administrative stores require a transaction-valid caller.");
                        }

                        LabelOperationReceipt? existing = await DecisionReceiptAsync(
                            connection: connection,
                            transaction: transaction,
                            operationId: request.OperationId,
                            token: cancellationToken).ConfigureAwait(false);
                        if (existing is not null)
                        {
                            return existing.Request.SemanticallyEquals(request)
                                ? LabelServiceResult<LabelOperationReceipt>.Success(existing)
                                : LabelServiceResult<LabelOperationReceipt>.Failure(new(
                                    code: LabelServiceErrorCode.IdempotencyConflict,
                                    message: "This operation ID already identifies different intent; recover the original receipt."));
                        }

                        if (state.Revision != expectedRevision)
                        {
                            return CaseFailure<LabelOperationReceipt>(
                                LabelServiceErrorCode.StaleDecision,
                                "The active version labels changed. Reload them before withdrawing labels.");
                        }

                        StoredLabel?[] observations = new StoredLabel?[decisions.Count];
                        for (int index = 0; index < decisions.Count; index++)
                        {
                            LabelDecisionCommit decision = decisions[index];
                            if (index > 0 && await DecisionReceiptAsync(
                                connection: connection,
                                transaction: transaction,
                                operationId: decision.Request.OperationId,
                                token: cancellationToken).ConfigureAwait(false) is not null)
                            {
                                return CaseFailure<LabelOperationReceipt>(
                                    LabelServiceErrorCode.IdempotencyConflict,
                                    "A version action ID is already in use by another request.");
                            }

                            LabelServiceResult<LabelDecisionSnapshot> validated = await ValidatePreparedDecisionAsync(
                                connection: connection,
                                transaction: transaction,
                                state: state,
                                decision: decision,
                                token: cancellationToken).ConfigureAwait(false);
                            if (!validated.Succeeded)
                            {
                                return LabelServiceResult<LabelOperationReceipt>.Failure(validated.Error);
                            }

                            observations[index] = validated.Result.CurrentLabel;
                            if (issuerCaller && decision.SignedLabel is not null &&
                                !await IssuerMayChangeAsync(
                                    connection: connection,
                                    transaction: transaction,
                                    current: observations[index],
                                    token: cancellationToken).ConfigureAwait(false))
                            {
                                await AuditAdministrationAsync(
                                    connection: connection,
                                    transaction: transaction,
                                    administration: administration!,
                                    actor: first.AdministrationCaller!.Actor,
                                    localIdentity: first.AdministrationCaller.LocalIdentity,
                                    operationId: request.OperationId,
                                    action: "issuer-decision-denied",
                                    reason: request.Context.Reason,
                                    succeeded: false,
                                    token: cancellationToken,
                                    targets: [LabelAuditTarget.From(
                                        target: decision.ResolvedTarget,
                                        value: request.Value,
                                        labelSequence: null,
                                        changed: false)],
                                    invocation: LabelAuditInvocation.Current).ConfigureAwait(false);
                                return CaseFailure<LabelOperationReceipt>(
                                    LabelServiceErrorCode.ModeratorDecision,
                                    "A moderator or administrator made the current decision for a version of this label; an issuer account cannot change it.");
                            }
                        }

                        List<LabelOperationReceipt> outcomes = [];
                        for (int index = 0; index < decisions.Count; index++)
                        {
                            LabelOperationReceipt outcome = await ApplyPreparedDecisionAsync(
                                connection: connection,
                                transaction: transaction,
                                state: state,
                                decision: decisions[index],
                                current: observations[index],
                                administration: administration,
                                token: cancellationToken,
                                persistDecisionReceipt: false).ConfigureAwait(false);
                            if (issuerCaller && outcome.Changed && outcome.Label is { } negation)
                            {
                                await ExecuteAsync(
                                    connection: connection,
                                    transaction: transaction,
                                    sql: "INSERT INTO label_issuer_entries(seq) VALUES(@seq)",
                                    token: cancellationToken,
                                    ("@seq", negation.Sequence)).ConfigureAwait(false);
                            }

                            outcomes.Add(outcome);
                            state = outcome.StateAtCommit;
                        }

                        LabelOperationReceipt? changedOutcome = outcomes.LastOrDefault(outcome => outcome.Changed);
                        LabelOperationReceipt receiptOutcome = changedOutcome ?? outcomes[0];
                        LabelOperationReceipt receipt = new(
                            request: request,
                            resolvedTarget: receiptOutcome.ResolvedTarget,
                            changed: changedOutcome is not null,
                            label: receiptOutcome.Label,
                            stateAtCommit: state,
                            audit: receiptOutcome.Audit);
                        await ExecuteAsync(
                            connection: connection,
                            transaction: transaction,
                            sql: "INSERT INTO label_decisions(operation_hash,operation_id,revision,receipt) VALUES(@hash,@id,@revision,@receipt)",
                            token: cancellationToken,
                            ("@hash", OperationHash(request.OperationId)),
                            ("@id", request.OperationId),
                            ("@revision", state.Revision),
                            ("@receipt", DecisionReceiptEncoding.Encode(receipt))).ConfigureAwait(false);
                        return LabelServiceResult<LabelOperationReceipt>.Success(receipt);
                    },
                    token: cancellationToken,
                    decisionOperation: true)).ConfigureAwait(false);
        }
        catch (DecisionCommitUncertainException exception)
        {
            StoreLog.Failed(logger, "decision-batch-commit", Provider, "outcome-unknown");
            return LabelServiceResult<LabelOperationReceipt>.Failure(new(
                code: LabelServiceErrorCode.OutcomeUnknown,
                message: "The commit acknowledgement is uncertain; recover the original operation ID before retrying.",
                exception: exception.InnerException));
        }
    }
}
