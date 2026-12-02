// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace idunno.AtProto.Space.Models;

/// <summary>
/// The request body for <c>com.atproto.space.applyWrites</c>.
/// </summary>
/// <param name="Space">The space to write to.</param>
/// <param name="Repo">The authenticated author repository.</param>
/// <param name="Validate">The validation setting, or <see langword="null"/> to validate known lexicons only.</param>
/// <param name="Writes">The ordered batch of writes. The server applies all of them or none.</param>
internal sealed record SpaceApplyWritesRequest(
    [property: JsonRequired] SpaceAtUri Space,
    [property: JsonRequired] Did Repo,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Validate,
    [property: JsonRequired] IReadOnlyList<SpaceApplyWritesOperation> Writes);

/// <summary>
/// The closed union of write operations accepted by <c>com.atproto.space.applyWrites</c>.
/// </summary>
/// <param name="Collection">The collection the operation applies to.</param>
[JsonPolymorphic(IgnoreUnrecognizedTypeDiscriminators = false, UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(SpaceApplyWritesCreate), typeDiscriminator: "com.atproto.space.applyWrites#create")]
[JsonDerivedType(typeof(SpaceApplyWritesUpdate), typeDiscriminator: "com.atproto.space.applyWrites#update")]
[JsonDerivedType(typeof(SpaceApplyWritesDelete), typeDiscriminator: "com.atproto.space.applyWrites#delete")]
internal abstract record SpaceApplyWritesOperation([property: JsonRequired] Nsid Collection);

/// <summary>
/// A space write that creates a record.
/// </summary>
/// <param name="Collection">The collection to create the record in.</param>
/// <param name="Rkey">The record key, or <see langword="null"/> to let the server generate one.</param>
/// <param name="Value">The serialized record value.</param>
internal sealed record SpaceApplyWritesCreate(
    Nsid Collection,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RecordKey? Rkey,
    [property: JsonRequired] JsonNode Value) : SpaceApplyWritesOperation(Collection);

/// <summary>
/// A space write that replaces an existing record.
/// </summary>
/// <param name="Collection">The collection containing the record.</param>
/// <param name="Rkey">The record key.</param>
/// <param name="Value">The serialized replacement value.</param>
internal sealed record SpaceApplyWritesUpdate(
    Nsid Collection,
    [property: JsonRequired] RecordKey Rkey,
    [property: JsonRequired] JsonNode Value) : SpaceApplyWritesOperation(Collection);

/// <summary>
/// A space write that deletes an existing record.
/// </summary>
/// <param name="Collection">The collection containing the record.</param>
/// <param name="Rkey">The record key.</param>
internal sealed record SpaceApplyWritesDelete(
    Nsid Collection,
    [property: JsonRequired] RecordKey Rkey) : SpaceApplyWritesOperation(Collection);

/// <summary>
/// The response body for <c>com.atproto.space.applyWrites</c>.
/// </summary>
/// <param name="Results">The per-operation results, which the lexicon declares optional.</param>
internal sealed record SpaceApplyWritesResponse(IReadOnlyList<SpaceApplyWritesResult>? Results);

/// <summary>
/// The closed union of per-operation results returned by <c>com.atproto.space.applyWrites</c>.
/// </summary>
[JsonPolymorphic(IgnoreUnrecognizedTypeDiscriminators = false, UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(SpaceApplyWritesCreateResult), typeDiscriminator: "com.atproto.space.applyWrites#createResult")]
[JsonDerivedType(typeof(SpaceApplyWritesUpdateResult), typeDiscriminator: "com.atproto.space.applyWrites#updateResult")]
[JsonDerivedType(typeof(SpaceApplyWritesDeleteResult), typeDiscriminator: "com.atproto.space.applyWrites#deleteResult")]
internal abstract record SpaceApplyWritesResult;

/// <summary>
/// The result of a space create operation.
/// </summary>
/// <param name="Uri">The space record URI.</param>
/// <param name="Cid">The record CID.</param>
/// <param name="ValidationStatus">The optional validation status.</param>
internal sealed record SpaceApplyWritesCreateResult(
    [property: JsonRequired] AtUri Uri,
    [property: JsonRequired] Cid Cid,
    string? ValidationStatus) : SpaceApplyWritesResult;

/// <summary>
/// The result of a space update operation.
/// </summary>
/// <param name="Uri">The space record URI.</param>
/// <param name="Cid">The record CID.</param>
/// <param name="ValidationStatus">The optional validation status.</param>
internal sealed record SpaceApplyWritesUpdateResult(
    [property: JsonRequired] AtUri Uri,
    [property: JsonRequired] Cid Cid,
    string? ValidationStatus) : SpaceApplyWritesResult;

/// <summary>
/// The result of a space delete operation.
/// </summary>
internal sealed record SpaceApplyWritesDeleteResult : SpaceApplyWritesResult;
