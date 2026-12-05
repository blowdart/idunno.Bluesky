// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.AtProto.Repo.Models;

/// <summary>
/// Encapsulates the result from a update operation to the applyWrites API.
/// </summary>
internal sealed record ApplyWritesUpdateResponse(
    [property: JsonRequired] AtUri Uri,
    [property: JsonRequired] Cid Cid) : ApplyWritesResponseBase
{
    /// <summary>Gets the server's optional validation status.</summary>
    public string? ValidationStatus { get; init; }
}