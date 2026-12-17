// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.Bluesky.Labeler.Storage;

namespace idunno.Bluesky.Labeler.Administration;

/// <summary>Represents a consistent snapshot of a record's active and latest versions.</summary>
/// <param name="Revision">The store <paramref name="Revision"/> observed alongside both collections.</param>
/// <param name="Labels">The active entries across all values and version scopes.</param>
/// <param name="LatestLabels">The most recent entry for each value and version scope, including inactive entries.</param>
public sealed record LabelTargetLabelsSnapshot(
    long Revision,
    IReadOnlyList<StoredLabel> Labels,
    IReadOnlyList<StoredLabel> LatestLabels);
