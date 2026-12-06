// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.AtProto.Repo.Models;

internal sealed record CreateRecordResponse(
    [property: JsonRequired] AtUri Uri,
    [property: JsonRequired] Cid Cid)
{
    public Commit? Commit { get; init; }

    public string? ValidationStatus { get; init; }
}