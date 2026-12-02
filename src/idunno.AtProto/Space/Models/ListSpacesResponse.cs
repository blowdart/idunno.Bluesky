// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.AtProto.Space.Models;

/// <summary>
/// Contains the response to a list-spaces request.
/// </summary>
internal sealed record ListSpacesResponse(
    [property: JsonRequired] List<SpaceView> Spaces,
    string? Cursor);
