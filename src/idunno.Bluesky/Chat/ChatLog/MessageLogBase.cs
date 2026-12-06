// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

#pragma warning disable IDE0130
namespace idunno.Bluesky.Chat;
#pragma warning restore IDE0130

/// <summary>
/// Base record for chat log message entries.
/// </summary>
public abstract record MessageLogBase : LogBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MessageLogBase"/> class.
    /// </summary>
    /// <param name="conversationId">The conversation identifier.</param>
    /// <param name="revision">The conversation revision.</param>
    /// <param name="message">A <see cref="MessageViewBase">view</see> over the message the log entry refers to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="conversationId"/>, <paramref name="revision"/> or <paramref name="message"/> is <see langword="null"/>.</exception>
    private protected MessageLogBase(string conversationId, string revision, MessageViewBase message) : base(conversationId, revision)
    {
        ArgumentNullException.ThrowIfNull(message);

        Message = message;
    }

    /// <summary>
    /// Gets the <see cref="MessageViewBase">view</see> over the message the log entry refers to
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public MessageViewBase Message { get; init; }
}