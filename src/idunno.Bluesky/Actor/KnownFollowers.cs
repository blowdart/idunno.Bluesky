// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.Bluesky.Actor;

/// <summary>
/// Followers that the current user has in common with the actor whose profile has been retrieved.
/// </summary>
public sealed record KnownFollowers
{
    /// <summary>
    /// Creates a new instance of <see cref="KnownFollowers"/>
    /// </summary>
    /// <param name="count">The count of known followers.</param>
    /// <param name="followers">The list of known followers the authenticated user shares with another actor.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="followers"/> is <see langword="null"/>.</exception>
    [JsonConstructor]
    public KnownFollowers(int count, IReadOnlyList<ProfileViewBasic> followers)
    {
        ArgumentNullException.ThrowIfNull(followers);

        Count = count;
        Followers = followers;
    }

    /// <summary>
    /// The count of known followers.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public int Count { get; init; }

    /// <summary>
    /// The list of known followers the authenticated user shares with another actor.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when the value set is <see langword="null"/>.</exception>
    [JsonInclude]
    [JsonRequired]
    public IReadOnlyList<ProfileViewBasic> Followers
    {
        get;

        init
        {
            ArgumentNullException.ThrowIfNull(value);

            field = new List<ProfileViewBasic>(value).AsReadOnly();
        }
    }
}