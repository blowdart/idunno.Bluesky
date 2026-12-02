// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.AtProto.Space.Models;

/// <summary>
/// Contains the information required to update a space.
/// </summary>
internal sealed record UpdateSpaceRequest(
    [property: JsonRequired] SpaceAtUri Space,
    [property: JsonRequired] SpacePolicy Policy);
