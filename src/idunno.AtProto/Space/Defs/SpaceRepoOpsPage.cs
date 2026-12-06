// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Describes one operation in a space repository's synchronization history.</summary>
public sealed class SpaceRepoOp
{
    /// <summary>Gets the operation's repository revision.</summary>
    [JsonRequired]
    public required TimestampIdentifier Rev { get; init; }

    /// <summary>Gets the record collection.</summary>
    [JsonRequired]
    public required Nsid Collection { get; init; }

    /// <summary>Gets the record key.</summary>
    [JsonRequired]
    public required RecordKey Rkey { get; init; }

    /// <summary>Gets the new record CID, or <see langword="null"/> when the operation deletes the record.</summary>
    [JsonRequired]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public required Cid? Cid { get; init; }

    /// <summary>Gets the replaced record CID, or <see langword="null"/> when the operation creates a record.</summary>
    [JsonRequired]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public required Cid? Prev { get; init; }

    /// <summary>Gets the optional record value when the response includes values.</summary>
    public JsonElement? Value { get; init; }
}

/// <summary>Contains one authenticated page of space repository operations and its current commit.</summary>
public sealed class SpaceRepoOpsPage
{
    /// <summary>Gets the repository operations in this page.</summary>
    [JsonRequired]
    public required IReadOnlyList<SpaceRepoOp> Ops { get; init; }

    /// <summary>Gets the authenticated current repository commit.</summary>
    [JsonRequired]
    public required SpaceCommit Commit { get; init; }

    /// <summary>Gets the cursor for the next page, if one exists.</summary>
    public string? Cursor { get; init; }
}
