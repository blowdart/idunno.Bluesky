// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

using idunno.Bluesky.Chat.Actor;

#pragma warning disable IDE0130
namespace idunno.Bluesky.Chat;
#pragma warning restore IDE0130

/// <summary>
/// Event indicating a member joined a group conversation via a join link.
/// The member who was added gets a <see cref="BeginConversation"/> (to create the conversation) but also a <see cref="MemberJoin"/>
/// (to show the system message as the first message the user sees).
/// </summary>
public sealed record MemberJoin : MessageRelatedProfilesLogBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MemberJoin"/> class.
    /// </summary>
    /// <param name="conversationId">The conversation identifier.</param>
    /// <param name="revision">The conversation revision.</param>
    /// <param name="message">The message associated with the log entry.</param>
    /// <param name="relatedProfiles">The profiles referenced by the message.</param>
    /// <exception cref="ArgumentNullException"><paramref name="conversationId"/>, <paramref name="revision"/>, <paramref name="message"/> or <paramref name="relatedProfiles"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="relatedProfiles"/> contains a <see langword="null"/> entry.</exception>
    [JsonConstructor]
    public MemberJoin(
        string conversationId,
        string revision,
        MessageViewBase message,
        IReadOnlyCollection<ProfileViewBasic> relatedProfiles)
        : base(
            conversationId: conversationId,
            revision: revision,
            message: message,
            relatedProfiles: relatedProfiles)
    {
        ArgumentNullException.ThrowIfNull(relatedProfiles);
    }

    /// <summary>
    /// Gets the view over the system message the log entry refers to, binding the JSON <c>message</c> field for this log kind.
    /// </summary>
    /// <remarks>
    /// <para>The lexicon declares this field as a direct reference to <c>chat.bsky.convo.defs#systemMessageView</c>, so it may omit <c>$type</c>.
    /// This internal property hides the inherited one for serialization only, attaching <see cref="Json.SystemMessageViewReferenceConverter"/>
    /// so such values are read as a <see cref="SystemMessageView"/>. It shares the inherited property's storage.</para>
    /// </remarks>
    [JsonInclude]
    [JsonRequired]
    [JsonPropertyName("message")]
    [JsonConverter(typeof(Json.SystemMessageViewReferenceConverter))]
    internal new MessageViewBase Message
    {
        get => base.Message;
        init => base.Message = value;
    }
}
