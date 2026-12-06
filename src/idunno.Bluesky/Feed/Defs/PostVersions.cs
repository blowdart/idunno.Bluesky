// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.Bluesky.Feed;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Contains the version history of a post.
/// </summary>
public sealed class PostVersions
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PostVersions"/> class.
    /// </summary>
    /// <param name="uri">The AT URI of the post.</param>
    /// <param name="versions">The post versions, newest first.</param>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> or <paramref name="versions"/> is <see langword="null"/>.</exception>
    internal PostVersions(AtUri uri, IReadOnlyCollection<PostView> versions)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(versions);

        Uri = uri;
        Versions = versions;
    }

    /// <summary>
    /// Gets the AT URI of the post.
    /// </summary>
    public AtUri Uri { get; }

    /// <summary>
    /// Gets the post versions, newest first.
    /// </summary>
    public IReadOnlyCollection<PostView> Versions { get; }
}
