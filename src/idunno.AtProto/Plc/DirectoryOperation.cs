// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace idunno.AtProto.Plc;

/// <summary>Represents a sequenced operation reported by a PLC directory.</summary>
/// <remarks>
/// <para>These values are supplied by the directory. Reading an operation does not verify its signature, content identifier, or place in the DID's history.</para>
/// </remarks>
public sealed class DirectoryOperation
{
    /// <summary>Initializes a new instance of the <see cref="DirectoryOperation"/> class from a decoded stream message.</summary>
    /// <param name="sequence">The directory-assigned sequence number.</param>
    /// <param name="did">The DID associated with the operation.</param>
    /// <param name="cid">The content identifier reported for the operation.</param>
    /// <param name="createdAt">The time the directory accepted the operation.</param>
    /// <param name="operation">The decoded operation.</param>
    internal DirectoryOperation(long sequence, Did did, Cid cid, DateTimeOffset createdAt, PlcOperation operation)
    {
        Sequence = sequence;
        Did = did;
        Cid = cid;
        CreatedAt = createdAt;
        Operation = operation;
    }

    /// <summary>Gets the sequence number assigned by this directory.</summary>
    /// <value>The sequence number to use as an exclusive cursor on the same directory after processing the operation.</value>
    public long Sequence { get; }

    /// <summary>Gets the DID associated with the operation.</summary>
    /// <value>The PLC DID reported by the directory.</value>
    public Did Did { get; }

    /// <summary>Gets the content identifier reported for the operation.</summary>
    /// <value>The operation's reported content identifier.</value>
    public Cid Cid { get; }

    /// <summary>Gets the time the directory accepted the operation.</summary>
    /// <value>The directory's acceptance timestamp, which does not determine stream order.</value>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>Gets the decoded operation.</summary>
    /// <value>An <see cref="Update"/>, <see cref="Tombstone"/>, <see cref="Create"/>, or <see cref="UnknownOperation"/>.</value>
    public PlcOperation Operation { get; }
}

/// <summary>Represents the wire envelope before validating its required values.</summary>
internal sealed record DirectoryOperationMessage(
    string? Type,
    string? Did,
    string? Cid,
    DateTimeOffset? CreatedAt,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] long? Seq,
    JsonElement Operation);
