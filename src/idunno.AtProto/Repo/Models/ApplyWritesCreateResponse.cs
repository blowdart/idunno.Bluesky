// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.AtProto.Repo.Models;

/// <summary>
/// Encapsulates the result from a create operation to the applyWrites API.
/// </summary>
internal sealed record ApplyWritesCreateResponse(
    [property: JsonRequired] AtUri Uri,
    [property: JsonRequired] Cid Cid) : ApplyWritesResponseBase
{
    public string? ValidationStatus { get; init; }
}