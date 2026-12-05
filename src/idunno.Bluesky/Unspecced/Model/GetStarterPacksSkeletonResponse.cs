// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

using idunno.AtProto;

namespace idunno.Bluesky.Unspecced.Model;

[SuppressMessage("Performance", "CA1812", Justification = "Used in starter pack skeleton endpoints")]
internal sealed record GetStarterPacksSkeletonResponse(
    [property: JsonRequired] ICollection<AtUri> StarterPacks,
    string? RecIdStr = null);
