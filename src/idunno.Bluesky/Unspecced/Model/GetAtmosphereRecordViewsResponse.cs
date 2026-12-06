// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace idunno.Bluesky.Unspecced.Model;

/// <summary>
/// The wire format of the response from <c>app.bsky.unspecced.getAtmosphereRecordViews</c>.
/// </summary>
/// <param name="Views">The record views, in request order.</param>
[SuppressMessage("Performance", "CA1812", Justification = "Used in GetAtmosphereRecordViews.")]
internal sealed record GetAtmosphereRecordViewsResponse(
    [property: JsonRequired] ICollection<AtmosphereRecordView> Views);
