// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto;

namespace idunno.Bluesky.Labeler.Administration;

/// <summary>Describes a durable administration receipt or audit event.</summary>
/// <param name="Sequence">The issuer-local audit sequence.</param>
/// <param name="OperationId">The operation identity, or an empty value for an authorization event.</param>
/// <param name="Actor">The authenticated or delegated actor DID, or <see langword="null"/> for an unbound OS identity.</param>
/// <param name="LocalIdentity">The authenticated OS identity, when applicable.</param>
/// <param name="Action">The operation or permission.</param>
/// <param name="Reason">The supplied reason.</param>
/// <param name="Succeeded">Whether the operation was authorized and committed.</param>
public sealed record LabelAdministrationReceipt(
    long Sequence,
    string OperationId,
    Did? Actor,
    string? LocalIdentity,
    string Action,
    string Reason,
    bool Succeeded)
{
    /// <summary>Gets the database UTC time of the original event, or <see langword="null"/> for legacy events without a recorded time.</summary>
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>Gets the account DID or record AT URI that a single-target event concerned.</summary>
    /// <value>The recorded target, or <see langword="null"/> for events without a single target and for events recorded before targets were retained.</value>
    /// <remarks>
    /// <para>When <see cref="TargetRequested"/> is <see langword="true"/> the value is the unverified target the caller supplied, which can be a handle or a handle-based AT URI.</para>
    /// </remarks>
    public string? Target { get; init; }

    /// <summary>Gets the record version that a single-target label event applied to.</summary>
    /// <value>The record CID, or <see langword="null"/> when the event was not pinned to a record version.</value>
    public string? TargetCid { get; init; }

    /// <summary>Gets a value that indicates whether <see cref="Target"/> is the caller's unresolved request rather than a resolved target.</summary>
    /// <value><see langword="true"/> if the target was recorded as supplied by the caller before resolution; otherwise, <see langword="false"/>. The default is <see langword="false"/>.</value>
    public bool TargetRequested { get; init; }

    /// <summary>Gets the label value of a single-target label event.</summary>
    /// <value>The label value, or <see langword="null"/> when none was recorded.</value>
    public string? LabelValue { get; init; }

    /// <summary>Gets a value that indicates whether a single-target label event appended a new label.</summary>
    /// <value><see langword="true"/> if a new label was appended; <see langword="false"/> if the event changed no labels; or <see langword="null"/> when the outcome was not recorded.</value>
    public bool? Changed { get; init; }

    /// <summary>Gets the label stream sequence a single-target label event created or matched.</summary>
    /// <value>The new label's sequence when <see cref="Changed"/> is <see langword="true"/>, the existing matching label's sequence for a no-op, or <see langword="null"/> when no label applies.</value>
    public long? LabelSequence { get; init; }

    /// <summary>Gets the number of labels a batch event affected.</summary>
    /// <value>The number of affected labels, or <see langword="null"/> for events that are not label batches.</value>
    public int? TargetCount { get; init; }

    /// <summary>Gets the first label stream sequence appended by a batch event.</summary>
    /// <value>The first appended sequence, or <see langword="null"/> when the event appended no batch labels.</value>
    public long? FirstLabelSequence { get; init; }

    /// <summary>Gets the last label stream sequence appended by a batch event.</summary>
    /// <value>The last appended sequence, or <see langword="null"/> when the event appended no batch labels.</value>
    public long? LastLabelSequence { get; init; }

    /// <summary>Gets the labeler policy version a policy event concerned.</summary>
    /// <value>The policy version, or <see langword="null"/> when the event does not concern a specific policy version.</value>
    public string? PolicyVersion { get; init; }

    /// <summary>Gets the identifier of the label operation that recorded the event.</summary>
    /// <value>The invocation identifier, or <see langword="null"/> for events recorded outside a label operation.</value>
    /// <remarks><para>Permission checks and label decisions recorded by the same label operation share this value, which
    /// identifies one request even when several requests reuse a tracking ID or an authenticated caller.</para></remarks>
    internal string? Invocation { get; init; }
}
