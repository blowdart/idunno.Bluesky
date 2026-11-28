// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

using idunno.AtProto.Repo;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Describes the latest known update to a repository in a space's writer set.</summary>
[Experimental("BSKYSpaces", UrlFormat = "https://bluesky.idunno.dev/docs/spaces.html")]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(SpaceRepoWrite), "com.atproto.space.defs#repoWrite")]
[JsonDerivedType(typeof(SpaceRepoRemoved), "com.atproto.space.defs#repoRemoved")]
public abstract record SpaceWriterUpdate : AtProtoObject
{
    /// <summary>Gets the repository DID.</summary>
    public abstract Did Repo { get; init; }

    /// <summary>Gets the space revision at which the update was sequenced.</summary>
    public abstract TimestampIdentifier SpaceRev { get; init; }
}
