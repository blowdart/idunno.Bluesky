// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.Bluesky.Chat.Actor;

/// <summary>
/// Encapsulates properties of a member of a group conversation.
/// </summary>
public sealed record GroupConversationMember : MemberKind
{
    /// <summary>
    /// Initializes a new instance of the <see cref="GroupConversationMember"/> class.
    /// </summary>
    /// <param name="addedBy">The optional profile of the actor who added this member.</param>
    /// <param name="role">The member's role in the conversation.</param>
    /// <exception cref="ArgumentNullException"><paramref name="role"/> is <see langword="null"/>.</exception>
    [JsonConstructor]
    public GroupConversationMember(ProfileViewBasic? addedBy, string role)
    {
        ArgumentNullException.ThrowIfNull(role);

        AddedBy = addedBy;
        Role = role;
    }

    /// <summary>
    /// Gets the <see cref="ProfileViewBasic"/> of the member who added this member to the conversation.
    /// </summary>
    public ProfileViewBasic? AddedBy { get; init; }

    /// <summary>
    /// Gets the role of the member in the group conversation. Known values are contained in <see cref="MemberRole"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public string Role
    {
        get;
        init => field = value ?? throw new ArgumentNullException(nameof(value));
    }
}