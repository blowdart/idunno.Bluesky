// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto;

namespace idunno.Bluesky.Feed;

/// <summary>
/// Recording indicating specified post was not found.
/// </summary>
public record NotFoundPost : PostViewBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="NotFoundPost"/> class.
    /// </summary>
    /// <param name="uri">The URI of the post that was not found.</param>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    [JsonConstructor]
    public NotFoundPost(AtUri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);

        Uri = uri;
    }

    /// <summary>
    /// Flag indicating the post was not found.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="false"/>.</exception>
    [JsonRequired]
    public bool NotFound
    {
        get;
        init
        {
            if (!value)
            {
                throw new JsonException("A not-found post must have its notFound flag set.");
            }

            field = value;
        }
    } = true;

    /// <summary>
    /// The <see cref="AtUri"/> of the not found post.
    /// </summary>
    [JsonRequired]
    public AtUri Uri { get; init; }
}