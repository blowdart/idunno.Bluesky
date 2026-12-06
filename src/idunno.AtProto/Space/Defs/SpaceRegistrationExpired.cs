// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Notifies a syncing service that its notification registration has expired.</summary>
/// <remarks>
/// <para>The authority sends this in place of the first update after expiry. Call
/// <see cref="AtProtoAgent.AuthorizeSpaceSync"/> with the same registration to keep receiving notifications,
/// then catch up from <see cref="SpaceRev"/>.</para>
/// </remarks>
public sealed record SpaceRegistrationExpired : SpaceUpdate
{
    /// <summary>Gets the space revision at which the registration expired.</summary>
    [JsonRequired]
    public required TimestampIdentifier SpaceRev { get; init; }
}
