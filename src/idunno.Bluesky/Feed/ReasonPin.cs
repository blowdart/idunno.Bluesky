// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

namespace idunno.Bluesky.Feed;

/// <summary>
/// Indicates a feed presence caused by the post being pinned.
/// </summary>
[SuppressMessage("Minor Code Smell", "S2094:Classes should not be empty", Justification = "The discriminator identifies this reason variant.")]
public record ReasonPin : ReasonBase
{
}