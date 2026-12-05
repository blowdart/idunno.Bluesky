// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

namespace idunno.Bluesky.Chat.Actor;

/// <summary>
/// Represents a past group conversation member.
/// </summary>
[SuppressMessage("Minor Code Smell", "S2094:Classes should not be empty", Justification = "The discriminator identifies the conversation member kind.")]
public sealed record PastGroupConversationMember : MemberKind
{
}