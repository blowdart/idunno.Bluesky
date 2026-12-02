// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.AtProto.Space.Models;

/// <summary>
/// Contains a batch of member access changes.
/// </summary>
internal sealed record PutSpaceMembersRequest(
    [property: JsonRequired] SpaceAtUri Space,
    [property: JsonRequired] IReadOnlyList<SpaceMember> Members);
