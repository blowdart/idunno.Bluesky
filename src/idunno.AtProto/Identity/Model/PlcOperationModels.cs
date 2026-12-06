// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Nodes;

#pragma warning disable IDE0130
namespace idunno.AtProto.Identity.Model;
#pragma warning restore IDE0130

/// <summary>Contains optional replacements for the PDS-signed PLC operation.</summary>
internal sealed record SignPlcOperationRequest(
    string? Token,
    IReadOnlyCollection<string>? RotationKeys,
    IReadOnlyCollection<string>? AlsoKnownAs,
    JsonObject? VerificationMethods,
    JsonObject? Services);

/// <summary>Preserves the complete signed operation, including fields unknown to the SDK.</summary>
internal sealed record SignPlcOperationResponse(JsonElement Operation);

/// <summary>Distinguishes an invalid operation from a response that could not be decoded.</summary>
internal sealed class InvalidPlcOperationResponseError(JsonValueKind operationKind)
    : AtErrorDetail("InvalidResponse", "The PDS returned no valid signed PLC operation.")
{
    /// <summary>Gets the kind of operation returned, or <see cref="JsonValueKind.Undefined"/> when it was omitted.</summary>
    internal JsonValueKind OperationKind { get; } = operationKind;
}

/// <summary>Forwards the signed operation without imposing labeler-specific requirements.</summary>
internal sealed record SubmitPlcOperationRequest(JsonElement Operation);
