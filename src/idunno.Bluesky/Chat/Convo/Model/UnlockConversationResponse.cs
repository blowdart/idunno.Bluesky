// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace idunno.Bluesky.Chat.Convo.Model;

/// <summary>
/// The response from chat.bsky.convo.unlockConvo.
/// </summary>
/// <param name="Convo">The <see cref="ConversationView"/> of the unlocked conversation, which the lexicon requires.</param>
internal record UnlockConversationResponse(ConversationView Convo)
{
    /// <summary>
    /// Gets the <see cref="ConversationView"/> of the unlocked conversation.
    /// </summary>
    /// <exception cref="JsonException">Thrown during deserialization when the response contains a <see langword="null"/> <c>convo</c>.</exception>
    /// <remarks>
    /// <para>Missing and <see langword="null"/> values are both rejected, so a response the lexicon declares invalid surfaces as an
    /// <c>InvalidResponse</c> error rather than a successful result with no conversation.</para>
    /// </remarks>
    [JsonRequired]
    public ConversationView Convo { get; init; } = Convo ?? throw new JsonException("The unlockConvo response must contain a convo.");
}