// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Globalization;
using System.Text.Json;

namespace idunno.AtProto.Jetstream.Spaces;

/// <summary>
/// The constants and wire rules of version 1 of the <c>jetstream-spaces</c> application control protocol.
/// </summary>
/// <remarks>
/// <para>The protocol is specified in the sidecar's <c>docs/APP_WEBSOCKET_PROTOCOL.md</c>.</para>
/// </remarks>
internal static class JetstreamSpacesProtocol
{
    /// <summary>The WebSocket subprotocol the sidecar must select.</summary>
    internal const string Subprotocol = "jetstreamspaces.app.v1";

    /// <summary>The path of the control WebSocket.</summary>
    internal const string Path = "/app";

    /// <summary>The largest message either side may send, in bytes.</summary>
    internal const int MaximumMessageSize = 4 * 1024 * 1024;

    /// <summary>The most calls each side may have outstanding, and the most requests each side may be handling.</summary>
    internal const int MaximumConcurrentOperations = 256;

    /// <summary>The most messages each side may have waiting to be written.</summary>
    internal const int MaximumQueuedWrites = 512;

    /// <summary>How long a request may take, including writing it.</summary>
    internal static readonly TimeSpan s_requestDeadline = TimeSpan.FromSeconds(12);

    /// <summary>How often the client pings the sidecar.</summary>
    internal static readonly TimeSpan s_keepAliveInterval = TimeSpan.FromSeconds(20);

    /// <summary>How long the client waits for the sidecar to answer a ping.</summary>
    internal static readonly TimeSpan s_keepAliveTimeout = TimeSpan.FromSeconds(10);

    internal const string ListManagedSpacesMethod = "listManagedSpaces";
    internal const string GetAuthorizationMethod = "getAuthorization";
    internal const string NotifySpaceAvailableMethod = "notifySpaceAvailable";

    /// <summary>The default page size of a catalogue listing.</summary>
    internal const int DefaultCatalogueLimit = 100;

    /// <summary>The largest page size of a catalogue listing.</summary>
    internal const int MaximumCatalogueLimit = 1000;

    /// <summary>The largest <c>getAuthorization</c> parameters object, in bytes.</summary>
    internal const int MaximumAuthorizationParametersSize = 16 * 1024;

    /// <summary>The largest <c>getAuthorization</c> result object, in bytes.</summary>
    internal const int MaximumAuthorizationResultSize = 64 * 1024;

    /// <summary>The largest <c>notifySpaceAvailable</c> parameters object, in bytes.</summary>
    internal const int MaximumNotifyParametersSize = 32 * 1024;

    /// <summary>The most grant identifiers a <c>getAuthorization</c> request may exclude.</summary>
    internal const int MaximumExcludedGrants = 8;

    /// <summary>The longest grant identifier, in UTF-16 characters for exclusions and Unicode code points for responses.</summary>
    internal const int MaximumGrantIdLength = 256;

    /// <summary>The largest delegation token or client attestation, in UTF-8 bytes.</summary>
    internal const int MaximumProofSize = 8192;

    /// <summary>
    /// Maps an error to its wire value.
    /// </summary>
    /// <param name="error">The error.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The error is not defined.</exception>
    internal static string ToWireValue(JetstreamSpacesAppError error) => error switch
    {
        JetstreamSpacesAppError.InvalidRequest => "InvalidRequest",
        JetstreamSpacesAppError.MethodNotFound => "MethodNotFound",
        JetstreamSpacesAppError.InternalServerError => "InternalServerError",
        JetstreamSpacesAppError.Unavailable => "Unavailable",
        JetstreamSpacesAppError.SpaceNotManaged => "SpaceNotManaged",
        JetstreamSpacesAppError.NoEligibleGrant => "NoEligibleGrant",
        JetstreamSpacesAppError.InsufficientScope => "InsufficientScope",
        _ => throw new ArgumentOutOfRangeException(nameof(error), error, "The error is not defined.")
    };

    /// <summary>
    /// Maps a wire value to an error.
    /// </summary>
    /// <param name="value">The wire value.</param>
    /// <param name="error">The error, if the value is one the protocol defines.</param>
    /// <returns><see langword="true"/> if the value is one the protocol defines.</returns>
    internal static bool TryParseError(string? value, out JetstreamSpacesAppError error)
    {
        (bool known, error) = value switch
        {
            "InvalidRequest" => (true, JetstreamSpacesAppError.InvalidRequest),
            "MethodNotFound" => (true, JetstreamSpacesAppError.MethodNotFound),
            "InternalServerError" => (true, JetstreamSpacesAppError.InternalServerError),
            "Unavailable" => (true, JetstreamSpacesAppError.Unavailable),
            "SpaceNotManaged" => (true, JetstreamSpacesAppError.SpaceNotManaged),
            "NoEligibleGrant" => (true, JetstreamSpacesAppError.NoEligibleGrant),
            "InsufficientScope" => (true, JetstreamSpacesAppError.InsufficientScope),
            _ => (false, default)
        };

        return known;
    }

    /// <summary>
    /// Maps a refusal to the error sent for it.
    /// </summary>
    /// <param name="refusal">The refusal.</param>
    /// <returns>The error.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The refusal is not defined.</exception>
    internal static JetstreamSpacesAppError ToError(JetstreamSpacesAuthorizationRefusal refusal) => refusal switch
    {
        JetstreamSpacesAuthorizationRefusal.SpaceNotManaged => JetstreamSpacesAppError.SpaceNotManaged,
        JetstreamSpacesAuthorizationRefusal.NoEligibleGrant => JetstreamSpacesAppError.NoEligibleGrant,
        JetstreamSpacesAuthorizationRefusal.InsufficientScope => JetstreamSpacesAppError.InsufficientScope,
        JetstreamSpacesAuthorizationRefusal.Unavailable => JetstreamSpacesAppError.Unavailable,
        _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, "The refusal is not defined.")
    };

    /// <summary>
    /// Parses a message identifier, which must be a canonical decimal string from 1 to <see cref="ulong.MaxValue"/>.
    /// </summary>
    /// <param name="value">The identifier.</param>
    /// <param name="id">The parsed identifier.</param>
    /// <returns><see langword="true"/> if the identifier is canonical.</returns>
    internal static bool TryParseId(string value, out ulong id)
    {
        id = 0;
        if (value.Length is 0 or > 20 || value[0] == '0')
        {
            return false;
        }

        if (value.Any(c => c is < '0' or > '9'))
        {
            return false;
        }

        return ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id);
    }

    /// <summary>
    /// Checks the broker secret shared with the sidecar is a valid token.
    /// </summary>
    /// <param name="brokerSecret">The secret.</param>
    /// <returns>The secret, trimmed.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="brokerSecret"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when the trimmed secret is empty or contains a character outside ASCII 33 to 126.</exception>
    internal static string ValidateBrokerSecret(string brokerSecret)
    {
        ArgumentNullException.ThrowIfNull(brokerSecret);

        string trimmed = brokerSecret.Trim();
        if (trimmed.Length == 0 || trimmed.Any(c => c is < '!' or > '~'))
        {
            // The secret itself is never included in the message.
            throw new ArgumentException("The broker secret must be a nonempty token of printable ASCII characters, without spaces.", nameof(brokerSecret));
        }

        return trimmed;
    }

    /// <summary>
    /// Checks a value is a space, not a record in one, with a DID authority, as the protocol requires.
    /// </summary>
    /// <param name="space">The value.</param>
    /// <returns><see langword="true"/> if the value is a space with a DID authority.</returns>
    internal static bool IsManageableSpace(SpaceAtUri? space) => space is { IsRecord: false, Authority: Did };

    /// <summary>
    /// Parses a space reference sent by the sidecar.
    /// </summary>
    /// <param name="value">The reference.</param>
    /// <param name="space">The space.</param>
    /// <returns><see langword="true"/> if the reference is a space with a DID authority.</returns>
    internal static bool TryParseSpace(string? value, out SpaceAtUri? space)
    {
        space = null;
        if (value is null || !SpaceAtUri.TryParse(value, out SpaceAtUri? parsed) || !IsManageableSpace(parsed))
        {
            return false;
        }

        space = parsed;
        return true;
    }

    /// <summary>
    /// Checks a JSON value has no object with a repeated property name, at any depth.
    /// </summary>
    /// <param name="element">The value.</param>
    /// <returns><see langword="true"/> if no object repeats a property name.</returns>
    internal static bool HasUniqueProperties(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                HashSet<string> names = [with(StringComparer.Ordinal)];
                return element.EnumerateObject().All(property => names.Add(property.Name) && HasUniqueProperties(property.Value));

            case JsonValueKind.Array:
                return element.EnumerateArray().All(HasUniqueProperties);

            default:
                return true;
        }
    }
}
