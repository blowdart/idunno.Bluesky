// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>
/// Specifies the space management operations granted by an OAuth <c>space:</c> scope.
/// </summary>
[Flags]
[Experimental("BSKYSpaces", UrlFormat = "https://bluesky.idunno.dev/docs/spaces.html")]
public enum SpaceScopeManageOperations
{
    /// <summary>No management operations.</summary>
    None = 0,

    /// <summary>Create spaces (<c>manage=create</c>).</summary>
    Create = 1,

    /// <summary>Update spaces (<c>manage=update</c>).</summary>
    Update = 2,

    /// <summary>Delete spaces (<c>manage=delete</c>).</summary>
    Delete = 4,
}
