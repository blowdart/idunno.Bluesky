// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace idunno.Bluesky.Unspecced.Model;

/// <summary>
/// The wire format of the request body for <c>app.bsky.unspecced.getAtmosphereRecordViews</c>.
/// </summary>
/// <param name="Records">The records to retrieve views for.</param>
[SuppressMessage("Performance", "CA1812", Justification = "Used in GetAtmosphereRecordViews.")]
internal sealed record GetAtmosphereRecordViewsRequest(
    [property: JsonRequired] ICollection<AtmosphereRecordReference> Records);
