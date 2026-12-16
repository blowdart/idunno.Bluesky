// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.Bluesky.Labeler.Storage;

namespace idunno.Bluesky.Labeler.Administration;

/// <summary>Captures active and latest labels with their common store revision from one authorized read.</summary>
internal sealed record LabelTargetLabelsSnapshot(long Revision, StoredLabel[] Labels, StoredLabel[] LatestLabels);
