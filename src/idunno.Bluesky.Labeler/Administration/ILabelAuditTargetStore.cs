// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto;
using idunno.Bluesky.Labeler.Issuance;
using idunno.Bluesky.Labeler.Moderation;

namespace idunno.Bluesky.Labeler.Administration;

/// <summary>Records and reads the targets of administrative audit events.</summary>
/// <remarks>
/// <para>This contract is internal so that the shipped <see cref="ILabelAdministrationStore"/> remains unchanged. Callers fall back to the
/// public contract when a store does not implement it, in which case denied authorization checks are audited without a target.</para>
/// </remarks>
internal interface ILabelAuditTargetStore
{
    /// <summary>Checks a live permission, recording the label target and tracking ID on the audit event.</summary>
    /// <param name="caller">The authenticated invocation evidence.</param>
    /// <param name="permission">One of the enumeration values that specifies the required permission.</param>
    /// <param name="reason">The caller's audit reason.</param>
    /// <param name="target">The label target the check concerns, or <see langword="null"/> when the check has no target.</param>
    /// <param name="operationId">The tracking ID of the action the check guards, or <see langword="null"/> when none is known.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A grant when the caller currently holds the permission; otherwise, an authorization failure.</returns>
    /// <remarks><para>The tracking ID links the check to the decision it guards, so audit views can group them.</para></remarks>
    Task<LabelServiceResult<LabelAuthorizationGrant>> AuthorizeAsync(
        LabelAdministrationCaller caller,
        LabelAdministrationPermission permission,
        string reason,
        LabelAuditTarget? target,
        string? operationId,
        CancellationToken cancellationToken);

    /// <summary>Reads one ordered page of the targets an audit event recorded, under live inspection authority.</summary>
    /// <param name="caller">The authenticated invocation evidence.</param>
    /// <param name="auditSequence">The audit event sequence.</param>
    /// <param name="afterOrdinal">The exclusive ordinal cursor; zero reads from the first target.</param>
    /// <param name="limit">The maximum number of targets to return.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The targets in ordinal order, or an authorization or not-found failure.</returns>
    Task<LabelServiceResult<IReadOnlyList<LabelAuditTarget>>> ReadAuditTargetsAsync(
        LabelAdministrationCaller caller,
        long auditSequence,
        int afterOrdinal,
        int limit,
        CancellationToken cancellationToken);
}

/// <summary>Describes an account or record an audit event concerned, with optional label details.</summary>
/// <param name="Target">The account DID or record AT URI, or the caller's unresolved input when <paramref name="Requested"/> is <see langword="true"/>.</param>
/// <param name="Repository">The DID or handle of the account that contains <paramref name="Target"/>.</param>
/// <param name="Cid">The record version, or <see langword="null"/> when the label is not version-pinned.</param>
/// <param name="Value">The label value, or <see langword="null"/> when none applies.</param>
/// <param name="LabelSequence">The label stream sequence created or matched, or <see langword="null"/> when none applies.</param>
/// <param name="Changed"><see langword="true"/> if a label was appended for this target; otherwise, <see langword="false"/>.</param>
/// <param name="Requested"><see langword="true"/> if the target is the caller's unresolved request; otherwise, <see langword="false"/>.</param>
internal sealed record LabelAuditTarget(
    string Target,
    string Repository,
    string? Cid,
    string? Value,
    long? LabelSequence,
    bool Changed,
    bool Requested = false)
{
    /// <summary>Gets the one-based position of this target within its audit event.</summary>
    /// <value>The ordinal, or zero before the target has been recorded.</value>
    public int Ordinal { get; init; }

    /// <summary>Gets whether the audit event that recorded this target succeeded.</summary>
    /// <value><see langword="true"/> when the event succeeded, including before it has been recorded; otherwise, <see langword="false"/>.</value>
    /// <remarks><para>A request denied after its target was resolved records <see cref="Requested"/> as <see langword="false"/>, so only the event outcome identifies the denial.</para></remarks>
    public bool EventSucceeded { get; init; } = true;

    /// <summary>Gets the action of the audit event that recorded this target.</summary>
    /// <value>The event's action, or <see langword="null"/> before the target has been recorded.</value>
    /// <remarks><para>A permission check records the target it guarded without a label outcome, so its targets are described
    /// by the check's result rather than as unchanged labels.</para></remarks>
    public string? EventAction { get; init; }

    /// <summary>Creates an account target without label details, such as the member a team action concerns.</summary>
    /// <param name="account">The account DID the action concerns.</param>
    /// <returns>The audit target.</returns>
    internal static LabelAuditTarget Account(Did account) => Account(account.Value);

    /// <summary>Creates an account target without label details from a DID string.</summary>
    /// <param name="account">The account DID the action concerns.</param>
    /// <returns>The audit target.</returns>
    internal static LabelAuditTarget Account(string account) =>
        new(Target: account, Repository: account, Cid: null, Value: null, LabelSequence: null, Changed: false);

    /// <summary>Creates a target for the account, record or record version a report, case or Ozone event concerns.</summary>
    /// <param name="subject">The moderation subject.</param>
    /// <returns>The audit target, without label details.</returns>
    internal static LabelAuditTarget Subject(LabelReportSubject subject) =>
        new(
            Target: subject.Subject,
            Repository: subject.Repository.Value,
            Cid: subject.Cid?.ToString(),
            Value: null,
            LabelSequence: null,
            Changed: false);

    /// <summary>Creates a target for the labeler's public policy declaration record.</summary>
    /// <param name="issuer">The labeler DID.</param>
    /// <returns>The <c>app.bsky.labeler.service/self</c> record target, without label details.</returns>
    internal static LabelAuditTarget LabelerDeclaration(string issuer) =>
        new(
            Target: $"at://{issuer}/app.bsky.labeler.service/self",
            Repository: issuer,
            Cid: null,
            Value: null,
            LabelSequence: null,
            Changed: false);

    /// <summary>Creates an audit target from a label target.</summary>
    /// <param name="target">The resolved or requested label target.</param>
    /// <param name="value">The label value, or <see langword="null"/> when none applies.</param>
    /// <param name="labelSequence">The label stream sequence created or matched, or <see langword="null"/> when none applies.</param>
    /// <param name="changed"><see langword="true"/> if a label was appended; otherwise, <see langword="false"/>.</param>
    /// <param name="requested"><see langword="true"/> if <paramref name="target"/> has not been resolved; otherwise, <see langword="false"/>.</param>
    /// <returns>The audit target.</returns>
    internal static LabelAuditTarget From(
        LabelTarget target,
        string? value,
        long? labelSequence,
        bool changed,
        bool requested = false) =>
        new(
            Target: target.Subject,
            Repository: target.Repository.Value,
            Cid: target.Cid?.ToString(),
            Value: value,
            LabelSequence: labelSequence,
            Changed: changed,
            Requested: requested);
}
