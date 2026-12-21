// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace idunno.AtProto.Plc;

/// <summary>Represents an operation in a PLC DID's operation log.</summary>
/// <remarks>
/// <para>Operations are decoded from directory-supplied JSON. Decoding does not verify signatures, key formats, or the operation's place in the DID's history.</para>
/// <para>String values, including <see cref="RawJson"/>, are chosen by the DID controller and are not sanitized. They may contain
/// control characters, terminal escape sequences, line breaks, or bidirectional formatting characters. Escape or replace these before
/// writing values to a console, log, or user interface, where they could alter or forge displayed output.</para>
/// </remarks>
public abstract class PlcOperation
{
    /// <summary>Initializes a new instance of the <see cref="PlcOperation"/> class.</summary>
    /// <param name="rawJson">The operation's original JSON.</param>
    private protected PlcOperation(string rawJson) => RawJson = rawJson;

    /// <summary>Gets the operation's original JSON, as received.</summary>
    /// <value>The unmodified JSON object, including any fields the SDK does not model.</value>
    public string RawJson { get; }

    /// <summary>Decodes a PLC operation from its JSON object.</summary>
    /// <param name="element">The operation object.</param>
    /// <returns>The typed operation, or an <see cref="UnknownOperation"/> for an unrecognized type.</returns>
    /// <exception cref="InvalidDataException">A recognized operation type is malformed or missing required fields.</exception>
    internal static PlcOperation FromJson(JsonElement element)
    {
        string rawJson = element.GetRawText();
        string? type = element.TryGetProperty("type", out JsonElement typeValue) && typeValue.ValueKind == JsonValueKind.String
            ? typeValue.GetString()
            : null;

        PlcOperation? operation;
        try
        {
            operation = type switch
            {
                "plc_operation" => ToUpdate(element.Deserialize(SourceGenerationContext.Default.UpdateMessage), rawJson),
                "plc_tombstone" => ToTombstone(element.Deserialize(SourceGenerationContext.Default.TombstoneMessage), rawJson),
                "create" => ToCreate(element.Deserialize(SourceGenerationContext.Default.CreateMessage), rawJson),
                _ => new UnknownOperation(type, rawJson)
            };
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"The PLC directory sent a malformed {type} operation.", exception);
        }

        return operation ?? throw new InvalidDataException($"The PLC directory sent a {type} operation with missing or invalid fields.");
    }

    /// <summary>Validates a <c>plc_operation</c> wire message.</summary>
    /// <param name="message">The deserialized message.</param>
    /// <param name="rawJson">The operation's original JSON.</param>
    /// <returns>The operation, or <see langword="null"/> when a required field is missing or invalid.</returns>
    private static Update? ToUpdate(UpdateMessage? message, string rawJson)
    {
        // JSON deserialization does not enforce non-nullable collection elements.
        if (message is not { RotationKeys: not null, VerificationMethods: not null, AlsoKnownAs: not null, Services: not null, Sig: not null } ||
            message.RotationKeys.Any(key => key is null) ||
            message.VerificationMethods.Values.Any(method => method is null) ||
            message.AlsoKnownAs.Any(alias => alias is null) ||
            message.Services.Values.Any(service => service is not { Type: not null, Endpoint: not null }))
        {
            return null;
        }

        Cid? prev = null;
        if (message.Prev is not null && !Cid.TryParse(message.Prev, out prev))
        {
            return null;
        }

        return new Update(
            rotationKeys: message.RotationKeys.AsReadOnly(),
            verificationMethods: message.VerificationMethods.AsReadOnly(),
            alsoKnownAs: message.AlsoKnownAs.AsReadOnly(),
            services: message.Services.ToDictionary(
                pair => pair.Key,
                pair => new Service(pair.Value.Type!, pair.Value.Endpoint!),
                StringComparer.Ordinal).AsReadOnly(),
            prev: prev,
            signature: message.Sig,
            rawJson: rawJson);
    }

    /// <summary>Validates a <c>plc_tombstone</c> wire message.</summary>
    /// <param name="message">The deserialized message.</param>
    /// <param name="rawJson">The operation's original JSON.</param>
    /// <returns>The operation, or <see langword="null"/> when a required field is missing or invalid.</returns>
    private static Tombstone? ToTombstone(TombstoneMessage? message, string rawJson) =>
        message is { Prev: not null, Sig: not null } && Cid.TryParse(message.Prev, out Cid? prev)
            ? new Tombstone(prev, message.Sig, rawJson)
            : null;

    /// <summary>Validates a legacy <c>create</c> wire message.</summary>
    /// <param name="message">The deserialized message.</param>
    /// <param name="rawJson">The operation's original JSON.</param>
    /// <returns>The operation, or <see langword="null"/> when a required field is missing.</returns>
    #pragma warning disable CS0618 // The decoder retains support for deprecated legacy PLC create operations.
    private static Create? ToCreate(CreateMessage? message, string rawJson) =>
        message is { SigningKey: not null, RecoveryKey: not null, Handle: not null, Service: not null, Prev: null, Sig: not null }
            ? new Create(
                signingKey: message.SigningKey,
                recoveryKey: message.RecoveryKey,
                handle: message.Handle,
                service: message.Service,
                signature: message.Sig,
                rawJson: rawJson)
            : null;
#pragma warning restore CS0618
}

/// <summary>Represents the wire shape of a <c>plc_operation</c> before validation.</summary>
internal sealed record UpdateMessage(
    List<string>? RotationKeys,
    Dictionary<string, string>? VerificationMethods,
    List<string>? AlsoKnownAs,
    Dictionary<string, ServiceMessage>? Services,
    [property: JsonRequired] string? Prev,
    string? Sig);

/// <summary>Represents the wire shape of a service entry before validation.</summary>
internal sealed record ServiceMessage(string? Type, string? Endpoint);

/// <summary>Represents the wire shape of a <c>plc_tombstone</c> before validation.</summary>
internal sealed record TombstoneMessage(string? Prev, string? Sig);

/// <summary>Represents the wire shape of a legacy <c>create</c> operation before validation.</summary>
internal sealed record CreateMessage(
    string? SigningKey,
    string? RecoveryKey,
    string? Handle,
    string? Service,
    [property: JsonRequired] string? Prev,
    string? Sig);
