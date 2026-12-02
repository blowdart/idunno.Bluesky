// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

using idunno.AtProto.Repo;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Describes an update a space authority delivers through <c>com.atproto.space.notifySpaceUpdate</c>.</summary>
/// <remarks>
/// <para>An update is a hint, not proof. Confirm writes, removals and deletions with credentialed sync reads or
/// <see cref="AtProtoAgent.AuthorizeSpaceSync"/> before acting on them.</para>
/// </remarks>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(SpaceRepoWrite), "com.atproto.space.defs#repoWrite")]
[JsonDerivedType(typeof(SpaceRepoRemoved), "com.atproto.space.defs#repoRemoved")]
[JsonDerivedType(typeof(SpaceDeletedUpdate), "com.atproto.space.notifySpaceUpdate#spaceDeleted")]
[JsonDerivedType(typeof(SpaceRegistrationExpired), "com.atproto.space.notifySpaceUpdate#registrationExpired")]
public abstract record SpaceUpdate : AtProtoObject
{
}
