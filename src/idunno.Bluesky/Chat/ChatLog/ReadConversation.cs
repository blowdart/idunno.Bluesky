// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

#pragma warning disable IDE0130
namespace idunno.Bluesky.Chat;
#pragma warning restore IDE0130

/// <summary>
/// A log entry indicating a message was read in a chat.
/// </summary>
public sealed record ReadConversation : MessageLogBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ReadConversation"/> class.
    /// </summary>
    /// <param name="conversationId">The conversation identifier.</param>
    /// <param name="revision">The conversation revision.</param>
    /// <param name="message">The message associated with the log entry.</param>
    /// <exception cref="ArgumentNullException"><paramref name="conversationId"/>, <paramref name="revision"/> or <paramref name="message"/> is <see langword="null"/>.</exception>
    [JsonConstructor]
    public ReadConversation(string conversationId, string revision, MessageViewBase message) : base(conversationId, revision, message)
    {
    }
}