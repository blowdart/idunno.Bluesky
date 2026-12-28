// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.Bluesky.Labeler;

/// <summary>Identifies a classified failure returned by the label issuance service.</summary>
/// <remarks>
/// <para>Callers should branch on these values rather than parsing message text or retained exception details.</para>
/// </remarks>
public enum LabelServiceErrorCode
{
    /// <summary>The operation target does not have a usable account or complete record identity.</summary>
    InvalidTarget,

    /// <summary>Issuance could not establish a verified identity or trustworthy target response.</summary>
    TargetResolutionFailed,

    /// <summary>An authoritative lookup explicitly established that the requested target does not exist.</summary>
    TargetNotFound,

    /// <summary>The requested record CID differs from the authoritative target version.</summary>
    CidMismatch,

    /// <summary>The current caller is not authorized to perform or inspect the requested operation.</summary>
    Unauthorized,

    /// <summary>A usable current issuance-policy snapshot is unavailable or invalid.</summary>
    PolicyUnavailable,

    /// <summary>A new issuance requests a label value absent from the active policy.</summary>
    ValueNotDeclared,

    /// <summary>The active policy does not permit issuance for the target kind or record collection.</summary>
    TargetNotAllowed,

    /// <summary>The requested expiry is not later than the final service-assigned creation timestamp.</summary>
    InvalidExpiry,

    /// <summary>No representable creation timestamp can be chosen strictly after the predecessor decision.</summary>
    TimestampExhausted,

    /// <summary>The optimistic store revision changed or an explicit withdrawal CID no longer matches current state.</summary>
    StaleDecision,

    /// <summary>The operation identifier is already committed with different semantic input.</summary>
    IdempotencyConflict,

    /// <summary>An authorized service-operation lookup found no retained receipt.</summary>
    OperationNotFound,

    /// <summary>Existing signed history has incompatible labels tied at the latest creation instant.</summary>
    AmbiguousHistory,

    /// <summary>The store lifecycle does not permit a new ordinary issue or negate decision.</summary>
    IssuanceClosed,

    /// <summary>The configured signing key could not produce the required signature.</summary>
    SigningFailed,

    /// <summary>A classified storage failure prevented a read or a mutation known not to have committed.</summary>
    StorageUnavailable,

    /// <summary>A commit was submitted but its durable outcome could not be established.</summary>
    OutcomeUnknown,

    /// <summary>The requested moderation case or exact subject was not found.</summary>
    CaseNotFound,

    /// <summary>The case revision, status or unresolved-subject constraint conflicts with the requested change.</summary>
    CaseConflict,

    /// <summary>A moderation continuation is malformed or belongs to different filters, caller or issuer.</summary>
    InvalidCursor,

    /// <summary>The durable pending report queue has reached its configured capacity.</summary>
    PendingReportQueueFull,

    /// <summary>The target's account was deleted: its <c>did:plc</c> is unregistered or tombstoned in the PLC directory, or its
    /// account server reports the repository as not found or deleted.</summary>
    /// <remarks><para>This is permanent; retrying the same request will not succeed. A record target's PDS is asked for the
    /// account's repository status only after its record lookup fails with a client error other than a record-not-found
    /// response.</para></remarks>
    TargetAccountDeleted,

    /// <summary>The target account's server reports its repository as deactivated, suspended or taken down.</summary>
    /// <remarks><para>The account or its host may reverse this, so retrying won't succeed until the account is restored.
    /// Account targets don't check repository status, so this is reported only for record targets.</para></remarks>
    TargetAccountUnavailable,

    /// <summary>
    /// An issuer-role caller attempted to change a label whose current decision was made by a moderator, an
    /// administrator, a case decision or maintenance, rather than by an issuer.
    /// </summary>
    ModeratorDecision,

    /// <summary>
    /// The label stream's starting sequence cannot be changed: the stream has already issued a label, the labeler
    /// isn't active, or the requested start isn't later than the stream's next sequence.
    /// </summary>
    InvalidStreamStart
}
