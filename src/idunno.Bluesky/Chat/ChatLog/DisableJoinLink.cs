// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

#pragma warning disable IDE0130
namespace idunno.Bluesky.Chat;
#pragma warning restore IDE0130

/// <summary>
/// A log entry indicating  settings about a join link was disabled for a group conversation.
/// </summary>
public sealed record DisableJoinLink : MessageLogBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DisableJoinLink"/> class.
    /// </summary>
    /// <param name="conversationId">The conversation identifier.</param>
    /// <param name="revision">The conversation revision.</param>
    /// <param name="message">The message associated with the log entry.</param>
    /// <exception cref="ArgumentNullException"><paramref name="conversationId"/>, <paramref name="revision"/> or <paramref name="message"/> is <see langword="null"/>.</exception>
    [JsonConstructor]
    public DisableJoinLink(string conversationId, string revision, MessageViewBase message) : base(conversationId, revision, message)
    {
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
