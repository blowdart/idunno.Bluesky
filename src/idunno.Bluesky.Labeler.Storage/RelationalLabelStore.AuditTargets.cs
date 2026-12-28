// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;

using idunno.AtProto.Labels;
using idunno.Bluesky.Labeler.Administration;

namespace idunno.Bluesky.Labeler.Storage;

internal abstract partial class RelationalLabelStore
{
    /// <summary>Gets the largest page of audit targets one read returns, matching the largest batch a single audit event records.</summary>
    internal const int MaximumAuditTargetPageSize = 250;

    /// <summary>Hashes an exact target or repository so indexes stay bounded while comparisons still check the full value.</summary>
    private static byte[] AuditTargetHash(string value) => SHA256.HashData(s_strictUtf8.GetBytes(value));

    /// <summary>Determines whether a target filter matches every label in an account's repository rather than one exact target.</summary>
    /// <remarks><para>A record URI already identifies one record, so including records only widens account (DID or handle) filters.</para></remarks>
    private static bool AuditTargetsByRepository(LabelTableQuery query, string target) =>
        query.AuditIncludeRecords && !target.StartsWith("at://", StringComparison.Ordinal);

    /// <summary>Gets the hash bound alongside a target filter value, or <see langword="null"/> when that filter does not apply.</summary>
    private static byte[]? AuditTargetFilterHash(string? target) =>
        target is null ? null : AuditTargetHash(target);

    /// <summary>Builds the target filter, matching resolved targets and, separately, the unresolved input that denied requests recorded.</summary>
    /// <remarks><para>A denied request can record a handle that was never resolved, so filtering only by the resolved DID would hide it.</para></remarks>
    private static string AuditTargetFilter(LabelTableQuery query)
    {
        List<string> matches = [];
        if (query.AuditTarget is { } target)
        {
            matches.Add(AuditTargetsByRepository(query, target)
                ? "x.repository_hash=@auditTargetHash AND x.repository=@auditTarget"
                : "x.target_hash=@auditTargetHash AND x.target=@auditTarget");
        }

        if (query.AuditRequestedTarget is { } requested)
        {
            matches.Add(AuditTargetsByRepository(query, requested)
                ? "x.requested=1 AND x.repository_hash=@auditRequestedHash AND x.repository=@auditRequested"
                : "x.requested=1 AND x.target_hash=@auditRequestedHash AND x.target=@auditRequested");
        }

        return $"EXISTS(SELECT 1 FROM label_audit_targets x WHERE x.audit_seq=q.seq AND (({string.Join(") OR (", matches)})))";
    }

    /// <summary>Describes each negation of a signed batch, whose sequences are allocated contiguously after the current stream end.</summary>
    /// <remarks><para>Negations copy the URI, CID and value of the labels they withdraw, so the signed snapshots identify the affected targets.</para></remarks>
    private static List<LabelAuditTarget> BatchAuditTargets(LabelStoreState state, SignedLabelSnapshot[] labels) =>
    [
        .. labels.Select((signed, index) =>
        {
            Label label = signed.Label;
            string subject = label.Uri.ToString();
            return new LabelAuditTarget(
                Target: subject,
                Repository: AuditRepository(subject),
                Cid: label.Cid?.ToString(),
                Value: label.Value,
                LabelSequence: checked(state.IssuedThrough + index + 1),
                Changed: true);
        })
    ];

    /// <summary>Extracts the account that contains a label subject: a DID subject is its own repository, and an AT URI's authority is its repository.</summary>
    private static string AuditRepository(string subject)
    {
        const string scheme = "at://";
        if (!subject.StartsWith(scheme, StringComparison.Ordinal))
        {
            return subject;
        }

        int end = subject.IndexOf('/', scheme.Length);
        return end < 0 ? subject[scheme.Length..] : subject[scheme.Length..end];
    }

    /// <summary>Reads one ordinal-ordered page of an audit event's targets under live inspection authority.</summary>
    Task<LabelServiceResult<IReadOnlyList<LabelAuditTarget>>> ILabelAuditTargetStore.ReadAuditTargetsAsync(
        LabelAdministrationCaller caller,
        long auditSequence,
        int afterOrdinal,
        int limit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(auditSequence);
        ArgumentOutOfRangeException.ThrowIfNegative(afterOrdinal);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaximumAuditTargetPageSize);
        return ModerationAsync<IReadOnlyList<LabelAuditTarget>>(
            caller: caller,
            permission: LabelAdministrationPermission.Inspect,
            operationId: string.Empty,
            reason: "Inspect the labels recorded by an audit event.",
            action: async (connection, transaction, _) =>
            {
                object? payload = await ScalarAsync(
                    connection: connection,
                    transaction: transaction,
                    sql: "SELECT payload FROM label_admin_audit WHERE seq=@seq",
                    token: cancellationToken,
                    ("@seq", auditSequence)).ConfigureAwait(false);
                if (payload is null)
                {
                    return CaseFailure<IReadOnlyList<LabelAuditTarget>>(
                        LabelServiceErrorCode.OperationNotFound,
                        "No audit event has that number.");
                }

                string? eventAction = JsonSerializer.Deserialize(
                    (byte[])payload, AdministrationJsonContext.Default.AdministrationAudit)?.Action;

                DbCommand command = Command(
                    connection: connection,
                    transaction: transaction,
                    sql: "SELECT x.ordinal,x.target,x.repository,x.cid,x.label_value,x.label_seq,x.changed,x.requested,COALESCE(q.succeeded,0) " +
                        "FROM label_audit_targets x LEFT JOIN label_audit_queries q ON q.seq=x.audit_seq " +
                        "WHERE x.audit_seq=@seq AND x.ordinal>@after ORDER BY x.ordinal LIMIT @limit",
                    ("@seq", auditSequence),
                    ("@after", afterOrdinal),
                    ("@limit", limit));
                await using ConfiguredAsyncDisposable commandDisposal = command.ConfigureAwait(false);
                DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using ConfiguredAsyncDisposable readerDisposal = reader.ConfigureAwait(false);
                List<LabelAuditTarget> targets = [];
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    targets.Add(new LabelAuditTarget(
                        Target: reader.GetString(1),
                        Repository: reader.GetString(2),
                        Cid: await reader.IsDBNullAsync(3, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(3),
                        Value: await reader.IsDBNullAsync(4, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(4),
                        LabelSequence: await reader.IsDBNullAsync(5, cancellationToken).ConfigureAwait(false) ? null : Integer(reader.GetValue(5)),
                        Changed: Integer(reader.GetValue(6)) == 1,
                        Requested: Integer(reader.GetValue(7)) == 1)
                    {
                        Ordinal = checked((int)Integer(reader.GetValue(0))),
                        EventSucceeded = Integer(reader.GetValue(8)) == 1,
                        EventAction = eventAction
                    });
                }

                return LabelServiceResult<IReadOnlyList<LabelAuditTarget>>.Success(targets);
            },
            token: cancellationToken,
            auditAction: "audit-targets-read");
    }
}
