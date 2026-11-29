// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

using idunno.AtProto.Repo;

namespace Samples.Bulletin;

/// <summary>
/// Represents a post on a Bulletin board.
/// </summary>
/// <param name="Text">The text shown on the board.</param>
/// <param name="CreatedAt">The time the post was created.</param>
[JsonPolymorphic]
[JsonDerivedType(typeof(BulletinPost), "my.bulletin.post")]
[SuppressMessage("Performance", "CA1852:Seal internal types", Justification = "System.Text.Json polymorphism requires a non-sealed type.")]
internal record BulletinPost(
    [property: JsonRequired] string Text,
    [property: JsonRequired] DateTimeOffset CreatedAt) : AtProtoRecord;

/// <summary>
/// Provides the information needed to write Bulletin posts as JSON.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(BulletinPost))]
internal sealed partial class BulletinJsonContext : JsonSerializerContext;
