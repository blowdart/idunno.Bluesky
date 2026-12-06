// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace idunno.AtProto.Repo.Models;

internal sealed record ListRecordsResponse
{
    [JsonConstructor]
    public ListRecordsResponse(ICollection<JsonObject>? records)
    {
        Records = records ?? throw new JsonException("The listRecords response must contain a non-null records array.");
    }

    public ICollection<JsonObject> Records { get; }

    public string? Cursor { get; set; }
}