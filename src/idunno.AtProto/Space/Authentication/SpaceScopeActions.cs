// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>
/// Specifies the record actions granted by an OAuth <c>space:</c> scope.
/// </summary>
/// <remarks>
/// <para><see cref="Read"/> implies <see cref="ReadSelf"/>. Write actions apply only to the collections granted by the scope,
/// or, for a named space type with no collections specified, to the collections an authorization server expands from its declaration.</para>
/// </remarks>
[Flags]
[Experimental("BSKYSpaces", UrlFormat = "https://bluesky.idunno.dev/docs/spaces.html")]
public enum SpaceScopeActions
{
    /// <summary>No actions.</summary>
    None = 0,

    /// <summary>Read the account's own records in the space (<c>read_self</c>).</summary>
    ReadSelf = 1,

    /// <summary>Read all records in the space (<c>read</c>).</summary>
    Read = 2,

    /// <summary>Create records (<c>create</c>).</summary>
    Create = 4,

    /// <summary>Update records (<c>update</c>).</summary>
    Update = 8,

    /// <summary>Delete records (<c>delete</c>).</summary>
    Delete = 16,
}
