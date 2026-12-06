// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

#pragma warning disable IDE0130 // Preserve the established namespace independently of folder layout.
namespace idunno.Bluesky.Actor;
#pragma warning restore IDE0130

/// <summary>
/// Encapsulates the chat configuration for an actor.
/// </summary>
public record ProfileAssociatedChat
{
    /// <summary>
    /// Creates an instance of <see cref="ProfileAssociatedChat"/>
    /// </summary>
    /// <param name="allowIncoming">Value indicating type of chats that will be allowed.</param>
    /// <exception cref="System.Text.Json.JsonException"><paramref name="allowIncoming"/> is <see cref="AllowIncomingChat.Unknown"/>.</exception>
    public ProfileAssociatedChat(AllowIncomingChat allowIncoming) => AllowIncomingValue = AllowIncomingChatConverter.ToWireValue(allowIncoming);

    /// <summary>
    /// Creates an instance of <see cref="ProfileAssociatedChat"/> for JSON deserialization.
    /// </summary>
    /// <remarks>
    /// <para>The placeholder <see cref="AllowIncomingValue"/> is always replaced, because the JSON property is required.</para>
    /// </remarks>
    [JsonConstructor]
    internal ProfileAssociatedChat() => AllowIncomingValue = string.Empty;

    /// <summary>
    /// Gets the rules for incoming chats.
    /// </summary>
    /// <exception cref="System.Text.Json.JsonException">The value being set is <see cref="AllowIncomingChat.Unknown"/>. Set <see cref="AllowIncomingValue"/> to retain a service-defined value.</exception>
    /// <remarks>
    /// <para>This is a projection of <see cref="AllowIncomingValue"/>. Values this library does not recognize are returned as
    /// <see cref="AllowIncomingChat.Unknown"/>, while the original string is kept in <see cref="AllowIncomingValue"/> and written back unchanged.</para>
    /// </remarks>
    [JsonIgnore]
    // .NET 8/9 source generation still binds ignored init-only members as constructor parameters.
    [JsonPropertyName("allowIncomingProjection")]
    public AllowIncomingChat AllowIncoming
    {
        get => AllowIncomingChatConverter.FromWireValue(AllowIncomingValue);
        init => AllowIncomingValue = AllowIncomingChatConverter.ToWireValue(value);
    }

    /// <summary>
    /// Gets the service-defined wire value for the incoming chat rules, retaining values this library does not recognize.
    /// </summary>
    /// <exception cref="ArgumentNullException">The value being set is <see langword="null"/>.</exception>
    [JsonRequired]
    [JsonPropertyName("allowIncoming")]
    public string AllowIncomingValue
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    }

    /// <summary>
    /// Gets the optional group invitation policy.
    /// </summary>
    /// <remarks>
    /// <para>Known values are <c>all</c>, <c>none</c> and <c>following</c>. Unrecognized values are preserved unchanged.</para>
    /// </remarks>
    public string? AllowGroupInvites { get; init; }
}

/// <summary>
/// Configuration values for an actor's incoming chat configuration.
/// </summary>
[JsonConverter(typeof(AllowIncomingChatConverter))]
public enum AllowIncomingChat
{
    /// <summary>
    /// No incoming chats are allowed.
    /// </summary>
    None = 0,

    /// <summary>
    /// Chats from anyone are allowed.
    /// </summary>
    All = 1,

    /// <summary>
    /// Chats are only allowed from the actor's followers.
    /// </summary>
    Following = 2,

    /// <summary>
    /// The chat configuration is one this library does not recognize.
    /// </summary>
    /// <remarks>
    /// <para>This value only ever comes from the service and cannot be serialized on its own; the original string is kept in
    /// <see cref="ProfileAssociatedChat.AllowIncomingValue"/>.</para>
    /// </remarks>
    Unknown = 3
}
