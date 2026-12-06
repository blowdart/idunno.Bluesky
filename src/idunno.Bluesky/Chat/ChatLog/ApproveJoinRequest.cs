// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

using idunno.Bluesky.Chat.Actor;

#pragma warning disable IDE0130
namespace idunno.Bluesky.Chat;
#pragma warning restore IDE0130

/// <summary>
/// Event indicating a join request was approved by the viewer. Only the owner gets this. The approved member gets a <see cref="BeginConversation"/>.
/// </summary>
public sealed record ApproveJoinRequest : LogBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ApproveJoinRequest"/> class.
    /// </summary>
    /// <param name="conversationId">The conversation identifier.</param>
    /// <param name="revision">The conversation revision.</param>
    /// <param name="member">The prospective member.</param>
    /// <exception cref="ArgumentNullException"><paramref name="conversationId"/>, <paramref name="revision"/> or <paramref name="member"/> is <see langword="null"/>.</exception>
    [JsonConstructor]
    public ApproveJoinRequest(string conversationId, string revision, ProfileViewBasic member) : base(conversationId, revision)
    {
        ArgumentNullException.ThrowIfNull(member);
        Member = member;
    }

    /// <summary>
    /// Gets the orospective member who requested to join.
    /// </summary>
    [JsonRequired]
    public ProfileViewBasic Member { get; init; }
}