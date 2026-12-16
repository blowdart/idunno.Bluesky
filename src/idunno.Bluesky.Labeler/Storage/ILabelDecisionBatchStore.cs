// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.Bluesky.Labeler.Administration;
using idunno.Bluesky.Labeler.Issuance;

namespace idunno.Bluesky.Labeler.Storage;

/// <summary>Commits several version-specific label decisions under one provider transaction.</summary>
internal interface ILabelDecisionBatchStore
{
    /// <summary>Reads all active record-version labels and their common store revision for an authorized issuance workflow.</summary>
    /// <param name="target">The record URI whose version scopes are inspected.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The active labels and observed revision.</returns>
    Task<LabelServiceResult<LabelTargetLabelsSnapshot>> ReadTargetLabelsSnapshotAsync(
        LabelTarget target,
        CancellationToken cancellationToken);

    /// <summary>Commits the ordered decisions and retains one idempotent receipt for the caller's original request.</summary>
    /// <param name="request">The immutable caller intent used as the durable operation identity.</param>
    /// <param name="expectedRevision">The store revision captured with the active version labels.</param>
    /// <param name="decisions">The prepared exact-version decisions, with the original operation ID on the first action.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The original or newly committed batch receipt, or a classified failure.</returns>
    Task<LabelServiceResult<LabelOperationReceipt>> CommitDecisionBatchAsync(
        LabelOperationRequest request,
        long expectedRevision,
        IReadOnlyList<LabelDecisionCommit> decisions,
        CancellationToken cancellationToken);
}
