// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

using idunno.Bluesky.Feed;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.Bluesky.Unspecced;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Indicates that the thread item is blocked.
/// </summary>
public sealed record ThreadItemBlocked : ThreadItemValue
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ThreadItemBlocked"/> class.
    /// </summary>
    /// <param name="author">The blocked author.</param>
    /// <exception cref="ArgumentNullException"><paramref name="author"/> is <see langword="null"/>.</exception>
    [JsonConstructor]
    public ThreadItemBlocked(BlockedAuthor author)
    {
        ArgumentNullException.ThrowIfNull(author);

        Author = author;
    }

    /// <summary>
    /// Gets the <see cref="BlockedAuthor"/> whose post is blocked.
    /// </summary>
    [JsonRequired]
    [JsonInclude]
    public BlockedAuthor Author { get; init; }
}
