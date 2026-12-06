// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

#pragma warning disable IDE0130
namespace idunno.Bluesky.Chat;
#pragma warning restore IDE0130

/// <summary>
/// A log entry indicating the unmuting of a conversation. Can be direct or group."
/// </summary>
public sealed record UnmuteConversation : LogBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="UnmuteConversation"/> class.
    /// </summary>
    /// <param name="conversationId">The conversation identifier.</param>
    /// <param name="revision">The conversation revision.</param>
    /// <exception cref="ArgumentNullException"><paramref name="conversationId"/> or <paramref name="revision"/> is <see langword="null"/>.</exception>
    [JsonConstructor]
    public UnmuteConversation(string conversationId, string revision) : base(conversationId, revision)
    {
    }
}