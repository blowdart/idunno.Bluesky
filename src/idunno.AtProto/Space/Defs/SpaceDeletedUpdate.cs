// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Notifies a syncing service that a space has been deleted.</summary>
/// <remarks>
/// <para>Confirm the deletion with <see cref="AtProtoAgent.AuthorizeSpaceSync"/>, which fails with <see cref="SpaceDeleted"/>,
/// before dropping the space's data.</para>
/// </remarks>
public sealed record SpaceDeletedUpdate : SpaceUpdate
{
}
