// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace idunno.Bluesky.Unspecced.Model;

/// <summary>
/// The wire format of the response from <c>app.bsky.unspecced.getAtmosphereExploreGalleryRecommendations</c>.
/// </summary>
/// <param name="Galleries">The recommended galleries.</param>
/// <param name="RecIdStr">The snowflake identifier for this recommendation.</param>
[SuppressMessage("Performance", "CA1812", Justification = "Used in GetAtmosphereExploreGalleryRecommendations.")]
internal sealed record GetAtmosphereExploreGalleryRecommendationsResponse(
    [property: JsonRequired] ICollection<AtmosphereExploreGallery> Galleries,
    [property: JsonRequired] string RecIdStr);
