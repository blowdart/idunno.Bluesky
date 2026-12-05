// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.Bluesky.Chat;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Gets a view of the message and a reaction to it.
/// </summary>
/// <remarks>
/// <para>This type self-registers its discriminator so it can also be read where the lexicon references it directly, without a <c>$type</c>.</para>
/// </remarks>
[JsonPolymorphic(UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToBaseType)]
[JsonDerivedType(typeof(MessageAndReactionView), typeDiscriminator: "chat.bsky.convo.defs#messageAndReactionView")]
public record MessageAndReactionView : MessageAndReactionViewBase
{
    /// <summary>
    /// Creates a new instance of <see cref="MessageAndReactionView"/>
    /// </summary>
    /// <param name="message">The <see cref="MessageView"/> of the message.</param>
    /// <param name="reaction">The <see cref="ReactionView"/> of the reaction.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="message"/> or <paramref name="reaction"/> is <see langword="null"/>.</exception>
    public MessageAndReactionView(MessageView message, ReactionView reaction)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(reaction);

        Message = message;
        Reaction = reaction;
    }

    /// <summary>
    /// Gets the <see cref="MessageView"/> of the message.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public MessageView Message { get; init; }

    /// <summary>
    /// Gets the <see cref="ReactionView"/> of the reaction.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public ReactionView Reaction { get; init; }
}