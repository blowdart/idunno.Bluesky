// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

namespace idunno.Bluesky.Chat.Actor;

/// <summary>
/// Represents a member of a direct conversation.
/// </summary>
[SuppressMessage("Minor Code Smell", "S2094:Classes should not be empty", Justification = "The discriminator identifies the conversation member kind.")]
public sealed record DirectConversationMember : MemberKind
{
}