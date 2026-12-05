// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace idunno.Bluesky.Unspecced.Model;

/// <summary>
/// The wire format of the response from <c>app.bsky.unspecced.getAtmosphereActivityRecommendations</c>.
/// </summary>
/// <param name="Items">The recommended records.</param>
/// <param name="RecIdStr">The snowflake identifier for this recommendation.</param>
[SuppressMessage("Performance", "CA1812", Justification = "Used in GetAtmosphereActivityRecommendations.")]
internal sealed record GetAtmosphereActivityRecommendationsResponse(
    [property: JsonRequired] ICollection<AtmosphereActivityRecommendation> Items,
    [property: JsonRequired] string RecIdStr);
