// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

#pragma warning disable IDE0130 // Preserve the established namespace independently of folder layout.
namespace idunno.Bluesky.Notifications.PreferenceTypes;
#pragma warning restore IDE0130

/// <summary>
/// Encapsulates notification preferences for chats
/// </summary>
/// <remarks>
/// <para>Retained for compatibility with the legacy chat field in <see cref="idunno.Bluesky.Notifications.Preferences"/>.
/// Manage chat notifications through <see cref="BlueskyAgent.GetChatNotificationPreferences"/> and
/// <see cref="BlueskyAgent.PutChatNotificationPreferences(idunno.Bluesky.Chat.Notifications.Preferences, CancellationToken)"/>
/// using <see cref="idunno.Bluesky.Chat.Notifications.Preferences"/> and <see cref="idunno.Bluesky.Chat.Notifications.Preference"/>.
/// These use the separate <c>chat.bsky.notification</c> endpoints and are not drop-in replacements for this type.</para>
/// </remarks>
[Obsolete("Deprecated. Manage chat notifications through BlueskyAgent.GetChatNotificationPreferences() and PutChatNotificationPreferences(), using idunno.Bluesky.Chat.Notifications.Preferences and Preference. Retained for legacy notification preferences; the new APIs are not drop-in replacements.")]
[SuppressMessage("Info Code Smell", "S1133:Deprecated code should be removed", Justification = "Kept for compatibility")]
public sealed record ChatPreference
{
    /// <summary>
    /// Creates a new instance of <see cref="ChatPreference"/>.
    /// </summary>
    [JsonConstructor]
    public ChatPreference()
    {
        IncludeValue = "all";
    }

    /// <summary>
    /// Creates a new instance of <see cref="ChatPreference"/>.
    /// </summary>
    /// <param name="include">The type of chats to be notified for.</param>
    /// <param name="push">A flag indicating whether chat notifications should be pushed.</param>
    /// <exception cref="ArgumentOutOfRangeException">The include value is not a recognized enumeration value.</exception>
    public ChatPreference(ChatNotificationsFrom include, bool push)
    {
        IncludeValue = NotificationWireValues.FromChatNotificationsFrom(include, nameof(include));
        Push = push;
    }

    /// <summary>
    /// Gets or sets the type of chats to be notified for.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not recognized. Set <see cref="IncludeValue"/> to retain a service-defined value.</exception>
    [JsonIgnore]
    public ChatNotificationsFrom Include
    {
        get => NotificationWireValues.ToChatNotificationsFrom(IncludeValue);
        set => IncludeValue = NotificationWireValues.FromChatNotificationsFrom(value, nameof(value));
    }

    /// <summary>
    /// Gets or sets the service-defined wire value for the type of chats to be notified for.
    /// </summary>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    [JsonPropertyName("include")]
    public string IncludeValue
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    }

    /// <summary>
    /// Gets or sets a flag indicating whether chat notifications should be pushed.
    /// </summary>
    [JsonRequired]
    public bool Push { get; set; }

}

/// <summary>
/// The type of chats that should be included in notifications
/// </summary>
[JsonConverter(typeof(ChatNotificationsFromConverter))]
public enum ChatNotificationsFrom
{
    /// <summary>
    /// All chats
    /// </summary>
    [JsonStringEnumMemberName("all")]
    All,

    /// <summary>
    /// Only accepted chats
    /// </summary>
    [JsonStringEnumMemberName("accepted")]
    Accepted,

    /// <summary>
    /// The value is not one this library recognizes.
    /// </summary>
    /// <remarks>
    /// <para>The set of values is decided by the service, not by this library, so a value added upstream is
    /// surfaced as <see cref="Unknown"/> rather than causing the preferences to fail to deserialize. It cannot
    /// be sent to the service.</para>
    /// </remarks>
    Unknown
}
