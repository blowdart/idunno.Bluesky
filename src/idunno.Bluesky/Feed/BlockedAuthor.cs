// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

using idunno.AtProto;

namespace idunno.Bluesky.Feed;

/// <summary>
/// A record indicating that the author specified by <see cref="Did"/> is blocked.
/// </summary>
/// <remarks>
/// <para>The Lexicon (<c>app.bsky.feed.defs#blockedAuthor</c>) types <c>viewer</c> as <c>app.bsky.actor.defs#viewerState</c>,
/// which is surfaced by <see cref="ActorViewer"/>. The shipped <see cref="Viewer"/> property used the post viewer state by mistake;
/// it is retained for compatibility, is not serialized and is never populated from JSON.</para>
/// </remarks>
public sealed record BlockedAuthor
{
    /// <summary>
    /// Initializes a new instance of the <see cref="BlockedAuthor"/> class.
    /// </summary>
    /// <param name="did">The blocked author's DID.</param>
    /// <param name="actorViewer">The viewer's relationship with the author, if available.</param>
    /// <exception cref="ArgumentNullException"><paramref name="did"/> is <see langword="null"/>.</exception>
    public BlockedAuthor(Did did, Actor.ViewerState? actorViewer)
    {
        ArgumentNullException.ThrowIfNull(did);

        Did = did;
        ActorViewer = actorViewer;
    }

    /// <summary>
    /// Creates an instance for JSON deserialization.
    /// </summary>
    /// <remarks>
    /// <para>The serializer sets the required <see cref="Did"/> and optional <see cref="ActorViewer"/> properties after construction.</para>
    /// </remarks>
    [JsonConstructor]
    internal BlockedAuthor()
    {
        Did = null!;
    }

    /// <summary>
    /// The <see cref="Did"/> of the blocked author.
    /// </summary>
    [JsonRequired]
    [JsonInclude]
    public Did Did { get; init; }

    /// <summary>
    /// Metadata about the requesting account's relationship with the author.
    /// </summary>
    [JsonInclude]
    [JsonPropertyName("viewer")]
    public Actor.ViewerState? ActorViewer { get; init; }

    /// <summary>
    /// Obsolete. This property used the wrong viewer state type and is never populated from JSON. Use <see cref="ActorViewer"/> instead.
    /// </summary>
    [JsonIgnore]
    // .NET 8/9 source generation still binds ignored init-only members as constructor parameters.
    [JsonPropertyName("viewerProjection")]
    [SuppressMessage("Info Code Smell", "S1133:Deprecated code should be removed", Justification = "Retained for compatibility with the shipped API.")]
    [Obsolete("The Lexicon types a blocked author's viewer as an actor viewer state. Use ActorViewer instead.")]
    public ViewerState? Viewer { get; init; }
}
