// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

using idunno.Bluesky.Chat.Actor;

#pragma warning disable IDE0130
namespace idunno.Bluesky.Chat;
#pragma warning restore IDE0130

/// <summary>
/// A log entry indicating a reaction was removed from a message.
/// </summary>
public sealed record RemoveReaction : MessageRelatedProfilesLogBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RemoveReaction"/> class.
    /// </summary>
    /// <param name="conversationId">The conversation identifier.</param>
    /// <param name="revision">The conversation revision.</param>
    /// <param name="message">The message associated with the log entry.</param>
    /// <param name="reaction">The reaction associated with the message.</param>
    /// <param name="relatedProfiles">The optional profiles referenced by the message.</param>
    /// <exception cref="ArgumentNullException"><paramref name="conversationId"/>, <paramref name="revision"/>, <paramref name="message"/> or <paramref name="reaction"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="relatedProfiles"/> contains a <see langword="null"/> entry.</exception>
    [JsonConstructor]
    public RemoveReaction(
        string conversationId,
        string revision,
        MessageViewBase message,
        ReactionView reaction,
        IReadOnlyCollection<ProfileViewBasic>? relatedProfiles = null)
        : base(
            conversationId: conversationId,
            revision: revision,
            message: message,
            relatedProfiles: relatedProfiles)
    {
        ArgumentNullException.ThrowIfNull(reaction);
        Reaction = reaction;
    }

    /// <summary>
    /// Gets the reaction that was added to the message.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public ReactionView Reaction { get; init; }
}