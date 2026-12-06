// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace idunno.Bluesky.Unspecced.Model;

/// <summary>
/// The wire format of the response from <c>app.bsky.unspecced.getAtmosphereApps</c>.
/// </summary>
/// <param name="Apps">The curated applications.</param>
[SuppressMessage("Performance", "CA1812", Justification = "Used in GetAtmosphereApps.")]
internal sealed record GetAtmosphereAppsResponse(
    [property: JsonRequired] ICollection<AtmosphereApp> Apps);
