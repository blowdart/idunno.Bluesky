// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

#pragma warning disable IDE0130
namespace idunno.Bluesky.Chat;
#pragma warning restore IDE0130

/// <summary>
/// Event indicating a join request was made by the requester. Only requester actor gets this.
/// </summary>
public sealed record OutgoingJoinRequest : LogBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="OutgoingJoinRequest"/> class.
    /// </summary>
    /// <param name="conversationId">The conversation identifier.</param>
    /// <param name="revision">The conversation revision.</param>
    /// <exception cref="ArgumentNullException"><paramref name="conversationId"/> or <paramref name="revision"/> is <see langword="null"/>.</exception>
    [JsonConstructor]
    public OutgoingJoinRequest(string conversationId, string revision) : base(conversationId, revision)
    {
    }
}