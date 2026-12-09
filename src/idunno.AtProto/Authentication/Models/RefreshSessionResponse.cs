// Copyright(c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License. See License.txt in the project root for license information.

using System.Text.Json.Serialization;

namespace idunno.AtProto.Authentication.Models;

/// <summary>
/// The results of a RefreshSession API call.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
internal sealed record RefreshSessionResponse : BaseSessionResponse
{
    [JsonConstructor]
    internal RefreshSessionResponse(string accessJwt, string refreshJwt, Handle handle, Did did, DidDocument? didDoc, bool? active, string? status)
        : base(handle, did, didDoc, active, status)
    {
        AccessJwt = accessJwt;
        RefreshJwt = refreshJwt;
    }

    /// <summary>
    /// The opaque access token from the protocol's <c>accessJwt</c> field.
    /// </summary>
    [JsonRequired]
    public string AccessJwt { get; init; }

    /// <summary>
    /// The opaque refresh token from the protocol's <c>refreshJwt</c> field.
    /// </summary>
    [JsonRequired]
    public string RefreshJwt { get; init; }
}