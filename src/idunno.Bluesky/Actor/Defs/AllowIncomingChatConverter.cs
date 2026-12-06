// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.Bluesky.Actor;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Converts an <see cref="AllowIncomingChat"/> to and from its JSON representation, mapping any value which is not
/// known to <see cref="AllowIncomingChat.Unknown"/>.
/// </summary>
/// <remarks>
/// <para>The lexicon definition of an actor's incoming chat configuration is an open string set, so the set of values is
/// decided by the service, not by this library. A value added upstream would otherwise make every profile carrying
/// it fail to deserialize. Unknown values are surfaced as <see cref="AllowIncomingChat.Unknown"/> so the rest of
/// the profile can still be read.</para>
/// <para><see cref="ProfileAssociatedChat"/> retains the original wire string in <see cref="ProfileAssociatedChat.AllowIncomingValue"/>,
/// so an unknown value round-trips even though <see cref="AllowIncomingChat.Unknown"/> itself cannot be written.</para>
/// </remarks>
public sealed class AllowIncomingChatConverter : JsonConverter<AllowIncomingChat>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AllowIncomingChatConverter"/> class.
    /// </summary>
    public AllowIncomingChatConverter()
    {
    }

    /// <summary>
    /// Maps a wire value to its <see cref="AllowIncomingChat"/>, returning <see cref="AllowIncomingChat.Unknown"/> for unrecognized values.
    /// </summary>
    /// <param name="value">The wire value.</param>
    /// <returns>The matching enumeration member, or <see cref="AllowIncomingChat.Unknown"/>.</returns>
    internal static AllowIncomingChat FromWireValue(string? value) => value switch
    {
        "none" => AllowIncomingChat.None,
        "all" => AllowIncomingChat.All,
        "following" => AllowIncomingChat.Following,
        _ => AllowIncomingChat.Unknown
    };

    /// <summary>
    /// Maps a recognized <see cref="AllowIncomingChat"/> to its wire value.
    /// </summary>
    /// <param name="value">The enumeration member.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="JsonException"><paramref name="value"/> is <see cref="AllowIncomingChat.Unknown"/> or not a defined member.</exception>
    /// <remarks>
    /// <para><see cref="AllowIncomingChat.Unknown"/> has no wire value. Owning types keep the original string in a raw string property
    /// so that unrecognized values still round-trip.</para>
    /// </remarks>
    internal static string ToWireValue(AllowIncomingChat value) => value switch
    {
        AllowIncomingChat.None => "none",
        AllowIncomingChat.All => "all",
        AllowIncomingChat.Following => "following",
        _ => throw new JsonException(
            $"{nameof(AllowIncomingChat)}.{nameof(AllowIncomingChat.Unknown)} cannot be serialized. It only exists to carry a value this library does not recognize.")
    };

    /// <summary>
    /// Reads an incoming-chat setting, mapping unrecognized values to <see cref="AllowIncomingChat.Unknown"/>.
    /// </summary>
    /// <param name="reader">The JSON reader positioned at the setting.</param>
    /// <param name="typeToConvert">The type being converted.</param>
    /// <param name="options">The serializer options in use.</param>
    /// <returns>The incoming-chat setting that was read.</returns>
    /// <exception cref="JsonException">The setting is not a JSON string.</exception>
    public override AllowIncomingChat Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException($"Expected a string when reading an {nameof(AllowIncomingChat)}, found {reader.TokenType}.");
        }

        return FromWireValue(reader.GetString());
    }

    /// <summary>
    /// Writes a recognized incoming-chat setting.
    /// </summary>
    /// <param name="writer">The JSON writer.</param>
    /// <param name="value">The setting to write.</param>
    /// <param name="options">The serializer options in use.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">The setting is not a recognized value.</exception>
    public override void Write(Utf8JsonWriter writer, AllowIncomingChat value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteStringValue(ToWireValue(value));
    }
}
