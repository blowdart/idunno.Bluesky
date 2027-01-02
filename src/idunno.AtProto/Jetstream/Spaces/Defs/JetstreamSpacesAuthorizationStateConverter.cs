// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.AtProto.Jetstream.Spaces;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Converts a <see cref="JetstreamSpacesAuthorizationState"/> to and from its JSON representation, mapping any state
/// which is not known to <see cref="JetstreamSpacesAuthorizationState.Unknown"/>.
/// </summary>
/// <remarks>
/// <para>The lexicon definition of the state is an open list of known values. Writing this converter by hand also
/// avoids the trimming problems of the reflection based enum converter. See https://github.com/dotnet/runtime/issues/114307.</para>
/// </remarks>
internal sealed class JetstreamSpacesAuthorizationStateConverter : JsonConverter<JetstreamSpacesAuthorizationState>
{
    /// <inheritdoc/>
    public override JetstreamSpacesAuthorizationState Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException($"Expected a string when reading a {nameof(JetstreamSpacesAuthorizationState)}, found {reader.TokenType}.");
        }

        return Parse(reader.GetString());
    }

    /// <summary>Maps a wire value to a known state.</summary>
    /// <param name="value">The state sent by the sidecar.</param>
    /// <returns>The known state, or <see cref="JetstreamSpacesAuthorizationState.Unknown"/>.</returns>
    internal static JetstreamSpacesAuthorizationState Parse(string? value) => value switch
        {
            "pending" => JetstreamSpacesAuthorizationState.Pending,
            "authorized" => JetstreamSpacesAuthorizationState.Authorized,
            "renewing" => JetstreamSpacesAuthorizationState.Renewing,
            "idle" => JetstreamSpacesAuthorizationState.Idle,
            "noEligibleGrant" => JetstreamSpacesAuthorizationState.NoEligibleGrant,
            "insufficientScope" => JetstreamSpacesAuthorizationState.InsufficientScope,
            "spaceNotManaged" => JetstreamSpacesAuthorizationState.SpaceNotManaged,
            "providerInvalidResponse" => JetstreamSpacesAuthorizationState.ProviderInvalidResponse,
            "providerUnavailable" => JetstreamSpacesAuthorizationState.ProviderUnavailable,
            "userNotAuthorized" => JetstreamSpacesAuthorizationState.UserNotAuthorized,
            "appNotAuthorized" => JetstreamSpacesAuthorizationState.AppNotAuthorized,
            "notAuthorized" => JetstreamSpacesAuthorizationState.NotAuthorized,
            "delegationInvalid" => JetstreamSpacesAuthorizationState.DelegationInvalid,
            "attestationInvalid" => JetstreamSpacesAuthorizationState.AttestationInvalid,
            "spaceNotFound" => JetstreamSpacesAuthorizationState.SpaceNotFound,
            "spaceDeleted" => JetstreamSpacesAuthorizationState.SpaceDeleted,
            "authorityUnavailable" => JetstreamSpacesAuthorizationState.AuthorityUnavailable,
            "authorityRefused" => JetstreamSpacesAuthorizationState.AuthorityRefused,
            "credentialInvalid" => JetstreamSpacesAuthorizationState.CredentialInvalid,
            "credentialRejected" => JetstreamSpacesAuthorizationState.CredentialRejected,
            _ => JetstreamSpacesAuthorizationState.Unknown
        };

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, JetstreamSpacesAuthorizationState value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteStringValue(ToWireValue(value));
    }

    /// <summary>Maps a known state to its wire value.</summary>
    /// <param name="value">The state.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="JsonException">The state has no known wire value.</exception>
    internal static string ToWireValue(JetstreamSpacesAuthorizationState value) => value switch
        {
            JetstreamSpacesAuthorizationState.Pending => "pending",
            JetstreamSpacesAuthorizationState.Authorized => "authorized",
            JetstreamSpacesAuthorizationState.Renewing => "renewing",
            JetstreamSpacesAuthorizationState.Idle => "idle",
            JetstreamSpacesAuthorizationState.NoEligibleGrant => "noEligibleGrant",
            JetstreamSpacesAuthorizationState.InsufficientScope => "insufficientScope",
            JetstreamSpacesAuthorizationState.SpaceNotManaged => "spaceNotManaged",
            JetstreamSpacesAuthorizationState.ProviderInvalidResponse => "providerInvalidResponse",
            JetstreamSpacesAuthorizationState.ProviderUnavailable => "providerUnavailable",
            JetstreamSpacesAuthorizationState.UserNotAuthorized => "userNotAuthorized",
            JetstreamSpacesAuthorizationState.AppNotAuthorized => "appNotAuthorized",
            JetstreamSpacesAuthorizationState.NotAuthorized => "notAuthorized",
            JetstreamSpacesAuthorizationState.DelegationInvalid => "delegationInvalid",
            JetstreamSpacesAuthorizationState.AttestationInvalid => "attestationInvalid",
            JetstreamSpacesAuthorizationState.SpaceNotFound => "spaceNotFound",
            JetstreamSpacesAuthorizationState.SpaceDeleted => "spaceDeleted",
            JetstreamSpacesAuthorizationState.AuthorityUnavailable => "authorityUnavailable",
            JetstreamSpacesAuthorizationState.AuthorityRefused => "authorityRefused",
            JetstreamSpacesAuthorizationState.CredentialInvalid => "credentialInvalid",
            JetstreamSpacesAuthorizationState.CredentialRejected => "credentialRejected",
            _ => throw new JsonException(
                $"{nameof(JetstreamSpacesAuthorizationState)}.{nameof(JetstreamSpacesAuthorizationState.Unknown)} cannot be serialized. It only exists to carry a value this library does not recognize.")
        };
}
