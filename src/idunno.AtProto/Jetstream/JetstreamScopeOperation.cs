// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.AtProto.Jetstream;

/// <summary>
/// The lifecycle operation a <see cref="JetstreamScopeEvent"/> describes.
/// </summary>
[JsonConverter(typeof(JetstreamScopeOperationConverter))]
public enum JetstreamScopeOperation
{
    /// <summary>
    /// The operation is unknown.
    /// </summary>
    /// <remarks>
    /// <para>An operation added upstream is reported as unknown rather than making the event unreadable.</para>
    /// </remarks>
    Unknown = 0,

    /// <summary>
    /// An author's records were removed from a space.
    /// </summary>
    RepoRemoved,

    /// <summary>
    /// A whole space was deleted.
    /// </summary>
    SpaceDeleted
}
