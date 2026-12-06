// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.AtProto.Space.Models;

/// <summary>
/// Contains the result of creating a space.
/// </summary>
internal sealed record CreateSpaceResponse([property: JsonRequired] SpaceAtUri Space);
