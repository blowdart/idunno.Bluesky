// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.Bluesky.Notifications.PreferenceTypes;

#pragma warning disable IDE0130 // Preserve the established namespace independently of folder layout.
namespace idunno.Bluesky.Notifications;
#pragma warning restore IDE0130

/// <summary>
/// Encapsulates a user's notification settings.
/// </summary>
/// <param name="Chat">Notification settings for chat.</param>
/// <param name="Follow">Notification settings for follows.</param>
/// <param name="Like">Notification settings for likes.</param>
/// <param name="LikeViaRepost">Notification settings for likes of reposts.</param>
/// <param name="Mention">Notification settings for mentions.</param>
/// <param name="Quote">Notification settings for quotes of posts.</param>
/// <param name="Reply">Notification settings for replies.</param>
/// <param name="Repost">Notification settings for reposts.</param>
/// <param name="RepostViaRepost">Notification settings for when a user reposts a post via your repost.</param>
/// <param name="StarterPackJoined">Notification settings for when a user joins via a starter pack the user created.</param>
/// <param name="SubscribedPost">Notifications for when a user whose posts you subscribed to posts or replies.</param>
/// <param name="Unverified">Undocumented</param>
/// <param name="Verified">Undocumented</param>
[SuppressMessage("Documentation", "CSENSE020:Potential ghost parameter reference in documentation", Justification = "Repost reference in RepostViaRepost is not a ghost parameter reference.")]
public sealed record Preferences(
#pragma warning disable CS0618 // Type or member is obsolete - kept for compatibility with older log entries.
    [property: JsonRequired] ChatPreference Chat,
#pragma warning restore CS0618 // Type or member is obsolete
    [property: JsonRequired] FilterablePreference Follow,
    [property: JsonRequired] FilterablePreference Like,
    [property: JsonRequired] FilterablePreference LikeViaRepost,
    [property: JsonRequired] FilterablePreference Mention,
    [property: JsonRequired] FilterablePreference Quote,
    [property: JsonRequired] FilterablePreference Reply,
    [property: JsonRequired] FilterablePreference Repost,
    [property: JsonRequired] FilterablePreference RepostViaRepost,
    [property: JsonPropertyName("starterpackJoined")]
    [property: JsonRequired] NonFilterablePreference StarterPackJoined,
    [property: JsonRequired] NonFilterablePreference SubscribedPost,
    [property: JsonRequired] NonFilterablePreference Unverified,
    [property: JsonRequired] NonFilterablePreference Verified)
{
    /// <summary>
    /// A list of keys and element data that do not map to any strongly typed properties.
    /// </summary>
    [NotNull]
    [SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "Must be writable for JSON deserialization.")]
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? ExtensionData { get; set; } = new Dictionary<string, JsonElement>();
}
