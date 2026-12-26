// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Data.Common;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;

using idunno.AtProto;
using idunno.Bluesky.Labeler.Administration;
using idunno.Bluesky.Labeler.Issuance;
using idunno.Bluesky.Labeler.Moderation;

namespace idunno.Bluesky.Labeler.Storage;

internal abstract partial class RelationalLabelStore
{
    public Task<LabelServiceResult<LabelCaseDecisionReceipt>> CommitCaseDecisionAsync(
        LabelCaseDecisionCommit decision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        LabelCaseDecision request = decision.Request;
        ModerationDecisionIntent intent = ModerationDecisionIntent.FromDecision(decision.Caller.Actor, request);
        byte[] intentBytes = JsonSerializer.SerializeToUtf8Bytes(intent, ModerationJsonContext.Default.ModerationDecisionIntent);
        LabelAuditTarget? auditTarget = null;
        return ModerationAsync(
            caller: decision.Caller,
            permission: LabelAdministrationPermission.Moderate,
            operationId: request.OperationId,
            reason: request.Reason,
            action: async (connection, transaction, _) =>
            {
                ModerationCaseData? current = await ReadCaseAsync(connection, transaction, request.CaseId, cancellationToken).ConfigureAwait(false);
                auditTarget = current is null ? null : LabelAuditTarget.Subject(current.ToCase().Subject);
                ModerationDecisionData? previous = await ReadCaseDecisionAsync(
                    connection, transaction, request.OperationId, cancellationToken).ConfigureAwait(false);
                if (previous is not null)
                {
                    byte[] previousIntent = JsonSerializer.SerializeToUtf8Bytes(previous.Intent, ModerationJsonContext.Default.ModerationDecisionIntent);
                    return previous.OperationId == request.OperationId && previousIntent.AsSpan().SequenceEqual(intentBytes)
                        ? LabelServiceResult<LabelCaseDecisionReceipt>.Success(previous.ToReceipt())
                        : CaseFailure<LabelCaseDecisionReceipt>(LabelServiceErrorCode.IdempotencyConflict, "This decision tracking ID was already used for different choices.");
                }

                if (current is null)
                {
                    return CaseFailure<LabelCaseDecisionReceipt>(LabelServiceErrorCode.CaseNotFound, "The case was not found.");
                }

                if (current.Revision != request.ExpectedRevision || current.Status == LabelCaseStatus.Resolved)
                {
                    return CaseFailure<LabelCaseDecisionReceipt>(LabelServiceErrorCode.CaseConflict, "The case changed or is already resolved. Reload it before submitting a decision.");
                }

                if (request.HandleReportsAcrossRecordVersions && current.ToCase().Subject.RecordUri is null)
                {
                    return CaseFailure<LabelCaseDecisionReceipt>(
                        LabelServiceErrorCode.InvalidTarget, "You can review reports across all versions only for a content case, not an account case.");
                }

                ModerationPolicyGate? gate = await ReadPolicyGateAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
                if (gate?.Policy is null || gate.Revision != decision.ExpectedPolicyRevision || gate.Policy.Version != request.PolicyVersion)
                {
                    return CaseFailure<LabelCaseDecisionReceipt>(LabelServiceErrorCode.PolicyUnavailable, "The selected policy changed during decision preparation.");
                }

                LabelStoreState state = await StateAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
                if (request.ReportId is { } reportId)
                {
                    object? payload = await ScalarAsync(
                        connection: connection,
                        transaction: transaction,
                        sql: "SELECT payload FROM label_reports WHERE report_id=@id",
                        token: cancellationToken,
                        ("@id", reportId)).ConfigureAwait(false);
                    if (payload is not byte[] bytes ||
                        DecodeReport(bytes) is not { } report ||
                        report.CaseId != current.Id || report.Subject != current.Subject || report.Cid != current.Cid ||
                        report.DecisionOperationId is not null)
                    {
                        return CaseFailure<LabelCaseDecisionReceipt>(
                            LabelServiceErrorCode.CaseConflict, "The selected report is already reviewed or belongs to a different account or content version. Reload the report.");
                    }
                }
                LabelServiceResult<IReadOnlyList<ModerationAppealData>> appeals = await ValidateAppealDecisionAsync(
                    connection: connection,
                    transaction: transaction,
                    state: state,
                    request: request,
                    token: cancellationToken).ConfigureAwait(false);
                if (!appeals.Succeeded)
                {
                    return LabelServiceResult<LabelCaseDecisionReceipt>.Failure(appeals.Error);
                }

                StoredLabel?[] observations = new StoredLabel?[decision.PreparedActions.Count];
                Dictionary<int, int> actionOrdinals = [];
                for (int index = 0; index < decision.PreparedActions.Count; index++)
                {
                    LabelDecisionCommit prepared = decision.PreparedActions[index];
                    int sourceIndex = decision.PreparedActionSourceIndices[index];
                    LabelCaseLabelAction action = request.Actions[sourceIndex];
                    int actionOrdinal = actionOrdinals.GetValueOrDefault(sourceIndex);
                    if (await DecisionReceiptAsync(
                        connection: connection,
                        transaction: transaction,
                        operationId: prepared.Request.OperationId,
                        token: cancellationToken).ConfigureAwait(false) is not null)
                    {
                        return CaseFailure<LabelCaseDecisionReceipt>(
                            LabelServiceErrorCode.IdempotencyConflict, "One of this decision's action IDs is already in use by another request. Recover the existing request before continuing.");
                    }

                    LabelServiceResult<LabelDecisionSnapshot> validated = await ValidatePreparedDecisionAsync(
                        connection: connection,
                        transaction: transaction,
                        state: state,
                        decision: prepared,
                        token: cancellationToken).ConfigureAwait(false);
                    if (!validated.Succeeded)
                    {
                        return LabelServiceResult<LabelCaseDecisionReceipt>.Failure(validated.Error);
                    }

                    observations[index] = validated.Result.CurrentLabel;
                    if (decision.ExpectedSequencePreparedActionIndices[sourceIndex] == index &&
                        action.ExpectedLabelSequence is { } sequence &&
                        (observations[index]?.Sequence ?? 0) != sequence)
                    {
                        return CaseFailure<LabelCaseDecisionReceipt>(
                            LabelServiceErrorCode.StaleDecision, "The label challenged in this appeal has changed. Reload the case and review the current label.");
                    }

                    ValidateCaseActionIntent(
                        current: current,
                        decision: decision,
                        preparedIndex: index,
                        sourceIndex: sourceIndex,
                        actionOrdinal: actionOrdinal,
                        observed: observations[index]);
                    actionOrdinals[sourceIndex] = actionOrdinal + 1;
                }

                if (request.AppealIds.Count > 0)
                {
                    for (int sourceIndex = 0; sourceIndex < request.Actions.Count; sourceIndex++)
                    {
                        LabelCaseLabelAction action = request.Actions[sourceIndex];
                        if (action.Kind != LabelOperationKind.Negate)
                        {
                            continue;
                        }

                        HashSet<(Cid? Cid, long Sequence)> capturedVersions = [.. appeals.Result
                            .SelectMany(appeal => appeal.ToAppeal().Challenges)
                            .Where(challenge => challenge.SignedLabel.Label.Value == action.Value)
                            .Select(challenge => (challenge.SignedLabel.Label.Cid, challenge.Sequence))];
                        HashSet<(Cid? Cid, long Sequence)> preparedVersions = [];
                        for (int index = 0; index < decision.PreparedActions.Count; index++)
                        {
                            if (decision.PreparedActionSourceIndices[index] == sourceIndex &&
                                observations[index] is { } observed)
                            {
                                preparedVersions.Add((
                                    decision.PreparedActions[index].Request.Target.Cid,
                                    observed.Sequence));
                            }
                        }

                        if (!capturedVersions.SetEquals(preparedVersions))
                        {
                            return CaseFailure<LabelCaseDecisionReceipt>(
                                LabelServiceErrorCode.StaleDecision,
                                "The decision must withdraw every matching version captured by the selected appeals, and no other version.");
                        }
                    }
                }

                List<byte[]> receipts = [];
                for (int index = 0; index < decision.PreparedActions.Count; index++)
                {
                    LabelOperationReceipt receipt = await ApplyPreparedDecisionAsync(
                        connection: connection,
                        transaction: transaction,
                        state: state,
                        decision: decision.PreparedActions[index],
                        current: observations[index],
                        administration: null,
                        token: cancellationToken).ConfigureAwait(false);
                    receipts.Add(DecisionReceiptEncoding.Encode(receipt));
                    state = receipt.StateAtCommit;
                }

                DateTimeOffset completedAt = DateTimeOffset.FromUnixTimeMilliseconds(
                    await DatabaseTimeAsync(connection, transaction, cancellationToken).ConfigureAwait(false));
                bool remainingReports = await HandleDecisionReportsAsync(
                    connection: connection,
                    transaction: transaction,
                    current: current,
                    request: request,
                    caller: decision.Caller,
                    intent: intentBytes,
                    completedAt: completedAt,
                    token: cancellationToken).ConfigureAwait(false);
                foreach (ModerationAppealData appeal in appeals.Result)
                {
                    await SaveAppealOutcomeAsync(
                        connection: connection,
                        transaction: transaction,
                        appeal: appeal with
                        {
                            Status = request.AppealOutcome!.Value,
                            UpdatedAt = completedAt,
                            DecisionOperationId = request.OperationId,
                            ResolutionReason = request.Reason
                        },
                        token: cancellationToken).ConfigureAwait(false);
                }

                IReadOnlyList<ModerationAppealData> superseded = request.AppealIds.Count == 0
                        ? []
                        : await SupersedeObsoleteAppealsAsync(
                            connection: connection,
                            transaction: transaction,
                            state: state,
                            subject: current.ToCase().Subject,
                            request: request,
                            completedAt: completedAt,
                            token: cancellationToken).ConfigureAwait(false);
                long pending = Integer(await ScalarAsync(
                    connection: connection,
                    transaction: transaction,
                    sql: "SELECT COUNT(*) FROM label_appeals WHERE case_id=@case AND status=@pending",
                    token: cancellationToken,
                    ("@case", request.CaseId),
                    ("@pending", (int)LabelAppealStatus.Pending)).ConfigureAwait(false));
                ModerationCaseData next = current with
                {
                    Assignee = current.Assignee ?? decision.Caller.Actor.Value,
                    Revision = checked(current.Revision + 1),
                    Status = pending == 0 && !remainingReports ? LabelCaseStatus.Resolved : LabelCaseStatus.InReview,
                    UpdatedAt = completedAt
                };
                await SaveCaseAsync(
                    connection: connection,
                    transaction: transaction,
                    next: next,
                    subject: current.ToCase().Subject,
                    insert: false,
                    token: cancellationToken).ConfigureAwait(false);
                ModerationCaseEvent caseEvent = await AppendCaseEventAsync(
                    connection: connection,
                    transaction: transaction,
                    next: next,
                    operationId: request.OperationId,
                    action: LabelCaseAction.Decide,
                    actor: decision.Caller.Actor,
                    localIdentity: decision.Caller.LocalIdentity,
                    reason: request.Reason,
                    intent: intentBytes,
                    operationNamespace: "decision",
                    token: cancellationToken).ConfigureAwait(false);
                foreach (ModerationAppealData appeal in superseded)
                {
                    ModerationCaseData affected = next;
                    if (appeal.CaseId != next.Id)
                    {
                        affected = await ReadCaseAsync(connection, transaction, appeal.CaseId, cancellationToken).ConfigureAwait(false)
                            ?? throw new InvalidDataException("A superseded appeal has no retained case.");
                        affected = affected with
                        {
                            Assignee = affected.Assignee ?? decision.Caller.Actor.Value,
                            Revision = checked(affected.Revision + 1),
                            UpdatedAt = completedAt
                        };
                        await SaveCaseAsync(
                            connection: connection,
                            transaction: transaction,
                            next: affected,
                            subject: affected.ToCase().Subject,
                            insert: false,
                            token: cancellationToken).ConfigureAwait(false);
                    }

                    await AppendCaseEventAsync(
                        connection: connection,
                        transaction: transaction,
                        next: affected,
                        operationId: request.OperationId,
                        action: LabelCaseAction.Note,
                        actor: decision.Caller.Actor,
                        localIdentity: decision.Caller.LocalIdentity,
                        reason: $"Appeal #{appeal.Id} automatically superseded: all captured label outcomes are no longer current after appeal decision {request.OperationId}.",
                        intent: intentBytes,
                        operationNamespace: $"appeal-superseded/{appeal.Id}",
                        token: cancellationToken).ConfigureAwait(false);
                }
                ModerationDecisionData result = new(request.OperationId, intent, caseEvent, [.. receipts], state);
                await ExecuteAsync(
                    connection: connection,
                    transaction: transaction,
                    sql: "INSERT INTO label_case_decisions(operation_hash,operation_id,case_id,intent,payload) VALUES(@hash,@operation,@case,@intent,@payload)",
                    token: cancellationToken,
                    ("@hash", OperationHash(request.OperationId)),
                    ("@operation", request.OperationId),
                    ("@case", request.CaseId),
                    ("@intent", intentBytes),
                    ("@payload", JsonSerializer.SerializeToUtf8Bytes(result, ModerationJsonContext.Default.ModerationDecisionData))).ConfigureAwait(false);
                return LabelServiceResult<LabelCaseDecisionReceipt>.Success(result.ToReceipt());
            },
            token: cancellationToken,
            auditAction: "case-decision",
            auditTarget: _ => auditTarget,
            auditCaseId: request.CaseId);
    }

    /// <summary>Handles explicitly selected report scope in bounded batches under the atomic decision lock, preserving original evidence.</summary>
    private async Task<bool> HandleDecisionReportsAsync(
        DbConnection connection,
        DbTransaction transaction,
        ModerationCaseData current,
        LabelCaseDecision request,
        LabelAdministrationCaller caller,
        byte[] intent,
        DateTimeOffset completedAt,
        CancellationToken token)
    {
        long after = 0;
        bool remaining = false;
        HashSet<long> affectedCases = [];
        while (true)
        {
            List<ModerationReportData> page = [];
            // Case keys are URI + newline + CID. This binary range selects only that URI,
            // without treating the URI as a prefix of another record's identity.
            string query = "SELECT r.payload FROM label_reports r JOIN label_cases c ON c.case_id=r.case_id WHERE " +
                (request.HandleReportsAcrossRecordVersions
                    ? "c.subject_key>=@subject AND c.subject_key<@end"
                    : "c.subject_hash=@subject") +
                " AND r.report_id>@after ORDER BY r.report_id LIMIT " + ScanPageSize.ToString(CultureInfo.InvariantCulture);
            DbCommand command = request.HandleReportsAcrossRecordVersions
                ? Command(
                    connection: connection,
                    transaction: transaction,
                    sql: query,
                    ("@subject", System.Text.Encoding.UTF8.GetBytes(current.Subject + "\n")),
                    ("@end", System.Text.Encoding.UTF8.GetBytes(current.Subject + "\v")),
                    ("@after", after))
                : Command(
                    connection: connection,
                    transaction: transaction,
                    sql: query,
                    ("@subject", System.Security.Cryptography.SHA256.HashData(CaseSubjectKey(current.ToCase().Subject))),
                    ("@after", after));
            await using (command.ConfigureAwait(false))
            {
                DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        page.Add(DecodeReport((byte[])reader.GetValue(0)));
                    }
                }
            }

            foreach (ModerationReportData report in page)
            {
                if (report.Subject != current.Subject ||
                    (!request.HandleReportsAcrossRecordVersions && report.Cid != current.Cid) ||
                    report.DecisionOperationId is not null)
                {
                    continue;
                }

                if (request.HandleReportsAcrossRecordVersions || request.HandleOtherReports || request.ReportId == report.Id)
                {
                    ModerationReportData handled = report with
                    {
                        DecisionOperationId = request.OperationId,
                        HandledAt = completedAt,
                        ResolutionReason = request.Reason
                    };
                    await SaveReportPayloadAsync(
                        connection: connection,
                        transaction: transaction,
                        report: handled,
                        token: token).ConfigureAwait(false);
                    await UpdateReportSearchTextAsync(connection, transaction, handled, token).ConfigureAwait(false);
                    if (report.CaseId != current.Id)
                    {
                        affectedCases.Add(report.CaseId);
                    }
                }
                else if (report.CaseId == current.Id)
                {
                    remaining = true;
                }
            }

            if (page.Count < ScanPageSize)
            {
                break;
            }

            after = page[^1].Id;
        }

        foreach (long caseId in affectedCases)
        {
            ModerationCaseData affected = await ReadCaseAsync(connection, transaction, caseId, token).ConfigureAwait(false)
                ?? throw new InvalidDataException("A handled report has no retained case.");
            long pending = Integer(await ScalarAsync(
                connection: connection,
                transaction: transaction,
                sql: "SELECT COUNT(*) FROM label_appeals WHERE case_id=@case AND status=@pending",
                token: token,
                ("@case", caseId),
                ("@pending", (int)LabelAppealStatus.Pending)).ConfigureAwait(false));
            affected = affected with
            {
                Assignee = affected.Assignee ?? caller.Actor.Value,
                Revision = checked(affected.Revision + 1),
                UpdatedAt = completedAt,
                Status = pending == 0 ? LabelCaseStatus.Resolved : LabelCaseStatus.InReview
            };
            await SaveCaseAsync(
                connection: connection,
                transaction: transaction,
                next: affected,
                subject: affected.ToCase().Subject,
                insert: false,
                token: token).ConfigureAwait(false);
            await AppendCaseEventAsync(
                connection: connection,
                transaction: transaction,
                next: affected,
                operationId: request.OperationId,
                action: LabelCaseAction.Note,
                actor: caller.Actor,
                localIdentity: caller.LocalIdentity,
                reason: $"Open reports handled by decision {request.OperationId} on case #{current.Id}. {request.Reason}",
                intent: intent,
                operationNamespace: $"reports-handled/{caseId}",
                token: token).ConfigureAwait(false);
        }

        return remaining;
    }

    public Task<LabelServiceResult<LabelCaseDecisionReceipt>> GetCaseDecisionAsync(
        LabelAdministrationCaller caller,
        string operationId,
        CancellationToken cancellationToken = default)
    {
        LabelInput.ValidateText(operationId, nameof(operationId), 256);
        return ModerationAsync(
            caller: caller,
            permission: LabelAdministrationPermission.Inspect,
            operationId: operationId,
            reason: "Inspect an atomic case decision.",
            action: async (connection, transaction, _) =>
            {
                ModerationDecisionData? result = await ReadCaseDecisionAsync(connection, transaction, operationId, cancellationToken).ConfigureAwait(false);
                return result is not null && result.OperationId == operationId
                    ? LabelServiceResult<LabelCaseDecisionReceipt>.Success(result.ToReceipt())
                    : CaseFailure<LabelCaseDecisionReceipt>(LabelServiceErrorCode.OperationNotFound, "The case decision was not found.");
            },
            token: cancellationToken,
            auditAction: "case-decision-inspection",
            auditLookup: async (connection, transaction, _) =>
            {
                ModerationDecisionData? decision = await ReadCaseDecisionAsync(connection, transaction, operationId, cancellationToken).ConfigureAwait(false);
                return new(
                    Target: decision is not null && decision.OperationId == operationId &&
                        await ReadCaseAsync(connection, transaction, decision.Intent.CaseId, cancellationToken).ConfigureAwait(false) is { } decided
                        ? LabelAuditTarget.Subject(decided.ToCase().Subject)
                        : null,
                    PolicyVersion: null);
            },
            auditViews: true);
    }

    /// <summary>Rejects any preparation that changes exact case identity, action ordering or authenticated intent.</summary>
    private static void ValidateCaseActionIntent(
        ModerationCaseData current,
        LabelCaseDecisionCommit decision,
        int preparedIndex,
        int sourceIndex,
        int actionOrdinal,
        StoredLabel? observed)
    {
        LabelCaseLabelAction action = decision.Request.Actions[sourceIndex];
        LabelDecisionCommit prepared = decision.PreparedActions[preparedIndex];
        LabelOperationRequest request = prepared.Request;
        Cid? targetCid;
        if (action.Kind == LabelOperationKind.Negate && observed is not null)
        {
            targetCid = observed.SignedLabel.Label.Cid;
        }
        else if (current.Cid is { } currentCid)
        {
            targetCid = new Cid(currentCid);
        }
        else
        {
            targetCid = null;
        }
        string expectedOperationId = actionOrdinal == 0
            ? decision.Request.ActionOperationId(sourceIndex)
            : LabelDecisionOperationIds.ForVersion(
                decision.Request.ActionOperationId(sourceIndex),
                targetCid,
                observed?.Sequence ?? 0);
        if (request.OperationId != expectedOperationId ||
            request.Kind != action.Kind || request.Value != action.Value || request.ExpiresAt != action.ExpiresAt ||
            request.Context.Actor != decision.Caller.Actor || request.Context.Reason != decision.Request.Reason ||
            request.Target.Subject != current.Subject || request.Target.Cid != targetCid ||
            prepared.ResolvedTarget.Subject != current.Subject || prepared.ResolvedTarget.Cid != targetCid ||
            (request.Kind == LabelOperationKind.Issue && prepared.Audit.PolicyVersion != decision.Request.PolicyVersion))
        {
            throw new ArgumentException("A prepared action differs from the exact case decision intent.", nameof(decision));
        }
    }

    /// <summary>Reads historical decision data under the shared issuer lock, retaining full operation identity.</summary>
    private static async Task<ModerationDecisionData?> ReadCaseDecisionAsync(
        DbConnection connection,
        DbTransaction transaction,
        string operationId,
        CancellationToken token)
    {
        DbCommand command = Command(
            connection: connection,
            transaction: transaction,
            sql: "SELECT operation_id,payload FROM label_case_decisions WHERE operation_hash=@hash",
            ("@hash", OperationHash(operationId)));
        await using ConfiguredAsyncDisposable commandDisposal = command.ConfigureAwait(false);
        DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        await using ConfiguredAsyncDisposable readerDisposal = reader.ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
        {
            return null;
        }

        ModerationDecisionData result = JsonSerializer.Deserialize(
            (byte[])reader.GetValue(1), ModerationJsonContext.Default.ModerationDecisionData)
            ?? throw new InvalidDataException("The case decision receipt is null.");
        if (result.OperationId != reader.GetString(0))
        {
            throw new InvalidDataException("The case decision index and payload disagree.");
        }

        return result;
    }
}
