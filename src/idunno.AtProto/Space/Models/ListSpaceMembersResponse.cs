// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.AtProto.Space.Models;

/// <summary>
/// Contains a page of space members.
/// </summary>
internal sealed record ListSpaceMembersResponse(
    [property: JsonRequired] List<SpaceMember> Members,
    string? Cursor);
