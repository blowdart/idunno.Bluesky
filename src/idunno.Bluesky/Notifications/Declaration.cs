// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.Bluesky.Record;

namespace idunno.Bluesky.Notifications;

/// <summary>
/// A declaration of the user's choices for notification subscriptions from other actors.
/// </summary>
[JsonPolymorphic(IgnoreUnrecognizedTypeDiscriminators = true,
                 UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToBaseType)]
[JsonDerivedType(typeof(Declaration), typeDiscriminator: RecordType.NotificationDeclaration)]
public record Declaration : BlueskyRecord
{
    /// <summary>
    /// Creates a new instance of <see cref="Declaration"/> with <see cref="AllowSubscriptions"/> set to <see cref="NotificationAllowedFrom.Followers"/>.
    /// </summary>
    [JsonConstructor]
    public Declaration() : this(declaration: NotificationAllowedFrom.Followers)
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="Declaration"/> with the specified <paramref name="declaration"/>.
    /// </summary>
    /// <param name="declaration">The declaration of the user's choices for notification subscriptions from other actors.</param>
    /// <exception cref="ArgumentOutOfRangeException">The declaration is not a recognized enumeration value. Set <see cref="AllowSubscriptionsValue"/> to retain a service-defined value.</exception>
    /// <remarks>
    /// <para>Specifying a <see langword="null"/> value for <paramref name="declaration"/> will result in the default value of <see cref="NotificationAllowedFrom.Followers"/> being used.</para>
    /// </remarks>
    public Declaration(NotificationAllowedFrom? declaration)
    {
        AllowSubscriptions = declaration;
    }

    /// <summary>
    /// Gets or sets the declaration of the user's choices for notification subscriptions from other actors.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a recognized enumeration value. Set <see cref="AllowSubscriptionsValue"/> to retain a service-defined value.</exception>
    /// <remarks>
    /// <para>Specifying a <see langword="null"/> value will result in the default value of <see cref="NotificationAllowedFrom.Followers"/> being used.</para>
    /// <para>Unrecognized wire values are available through <see cref="AllowSubscriptionsValue"/> and are retained when serialized.</para>
    /// </remarks>
    [JsonIgnore]
    public NotificationAllowedFrom? AllowSubscriptions
    {
        get => AllowSubscriptionsValue is null ? null : NotificationWireValues.ToNotificationAllowedFrom(AllowSubscriptionsValue);
        set => AllowSubscriptionsValue = NotificationWireValues.FromNotificationAllowedFrom(value ?? NotificationAllowedFrom.Followers, nameof(value));
    }

    /// <summary>
    /// Gets or sets the service-defined wire value for notification subscriptions.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    [JsonPropertyName("allowSubscriptions")]
    public string? AllowSubscriptionsValue
    {
        get;
        set => field = value ?? throw new JsonException("The subscription declaration must have a non-null allowSubscriptions value.");
    }

}

/// <summary>
/// Who is allowed to subscribe to notifications about account posts and reposts.
/// </summary>
[JsonConverter(typeof(NotificationAllowedFromConverter))]
public enum NotificationAllowedFrom
{
    /// <summary>
    /// No-one.
    /// </summary>
    [JsonStringEnumMemberName("none")]
    None,

    /// <summary>
    /// Users who follow the account.
    /// </summary>
    [JsonStringEnumMemberName("followers")]
    Followers,

    /// <summary>
    /// Users who follow the account and the account follows.
    /// </summary>
    [JsonStringEnumMemberName("mutuals")]
    Mutuals,

    /// <summary>
    /// The value is not one this library recognizes.
    /// </summary>
    /// <remarks>
    /// <para>The set of values is decided by the service, not by this library, so a value added upstream is
    /// surfaced as <see cref="Unknown"/> rather than causing the declaration to fail to deserialize. It cannot
    /// be sent to the service.</para>
    /// </remarks>
    Unknown
}