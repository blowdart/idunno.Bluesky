// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.Bluesky.Labeler.Administration;
using idunno.Bluesky.Labeler.Issuance;

namespace idunno.Bluesky.Labeler.Storage;

/// <summary>Provides atomic, revision-fenced storage for URI-wide record withdrawals across versions.</summary>
/// <remarks>
/// <para>Providers implement this capability alongside <see cref="ILabelStore"/> to support withdrawals that
/// span multiple active CIDs. Snapshot reads and the ordered decision batch must share a provider revision;
/// the commit must persist all decisions and the original operation receipt atomically.</para>
/// </remarks>
public interface ILabelDecisionBatchStore
{
    /// <summary>Reads a record's active version labels and their common store revision.</summary>
    /// <param name="target">The record URI whose version scopes are inspected.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The active labels, latest labels and observed revision.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="target"/> is not a record identified by a DID.</exception>
    Task<LabelServiceResult<LabelTargetLabelsSnapshot>> ReadTargetLabelsSnapshotAsync(
        LabelTarget target,
        CancellationToken cancellationToken);

    /// <summary>Commits the ordered version-specific decisions and retains an idempotent receipt for the original request.</summary>
    /// <param name="request">The unpinned, URI-wide record withdrawal intent used as the durable operation identity.</param>
    /// <param name="expectedRevision">The store revision captured with the active version labels.</param>
    /// <param name="decisions">The prepared exact-version decisions, with the original operation ID on the first action.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The original or newly committed batch receipt, or a classified failure.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> or <paramref name="decisions"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="expectedRevision"/> is negative.</exception>
    /// <exception cref="ArgumentException">The request is not an unpinned URI-wide record withdrawal, or the prepared decisions do not form a supported version-specific withdrawal batch.</exception>
    Task<LabelServiceResult<LabelOperationReceipt>> CommitDecisionBatchAsync(
        LabelOperationRequest request,
        long expectedRevision,
        IReadOnlyList<LabelDecisionCommit> decisions,
        CancellationToken cancellationToken);
}
