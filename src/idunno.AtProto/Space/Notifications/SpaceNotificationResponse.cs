// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>
/// Describes the HTTP response to return for a space notification callback.
/// </summary>
public sealed class SpaceNotificationResponse
{
    /// <summary>
    /// The media type of a non-empty <see cref="Body"/>.
    /// </summary>
    public const string ContentType = "application/json";

    /// <summary>
    /// Initializes a new instance of the <see cref="SpaceNotificationResponse"/> class.
    /// </summary>
    /// <param name="statusCode">The HTTP status code.</param>
    /// <param name="body">The UTF-8 JSON body, or empty for no content.</param>
    /// <param name="error">The XRPC error name for a failed response.</param>
    /// <param name="message">The error message for a failed response.</param>
    private SpaceNotificationResponse(int statusCode, ReadOnlyMemory<byte> body, string? error, string? message)
    {
        StatusCode = statusCode;
        Body = body;
        Error = error;
        Message = message;
    }

    /// <summary>
    /// Gets the HTTP status code.
    /// </summary>
    /// <value>The status code to send.</value>
    public int StatusCode { get; }

    /// <summary>
    /// Gets the UTF-8 JSON response body.
    /// </summary>
    /// <value>The method output, an XRPC <c>{"error":…,"message":…}</c> body, or empty for <c>204 No Content</c>.</value>
    public ReadOnlyMemory<byte> Body { get; }

    /// <summary>
    /// Gets the XRPC error name.
    /// </summary>
    /// <value>The error name, or <see langword="null"/> when the callback succeeded.</value>
    public string? Error { get; }

    /// <summary>
    /// Gets the error message.
    /// </summary>
    /// <value>The error message, or <see langword="null"/> when the callback succeeded.</value>
    public string? Message { get; }

    /// <summary>
    /// Gets a value that indicates whether the callback succeeded.
    /// </summary>
    /// <value><see langword="true"/> if the callback was accepted; otherwise, <see langword="false"/>.</value>
    [MemberNotNullWhen(false, nameof(Error), nameof(Message))]
    public bool Succeeded => Error is null;

    /// <summary>
    /// Creates a successful registration confirmation that echoes the authority's challenge.
    /// </summary>
    /// <param name="challenge">The challenge to echo.</param>
    /// <returns>A 200 response containing <c>{"challenge":…}</c>.</returns>
    internal static SpaceNotificationResponse Challenge(string challenge) =>
        new(statusCode: 200, body: Write(writer => writer.WriteString("challenge", challenge)), error: null, message: null);

    /// <summary>
    /// Creates a successful update acknowledgement with no body.
    /// </summary>
    /// <returns>A 204 response.</returns>
    internal static SpaceNotificationResponse NoContent() =>
        new(statusCode: 204, body: ReadOnlyMemory<byte>.Empty, error: null, message: null);

    /// <summary>
    /// Creates a failed response.
    /// </summary>
    /// <param name="statusCode">The HTTP status code.</param>
    /// <param name="error">The XRPC error name.</param>
    /// <param name="message">The error message.</param>
    /// <returns>A response containing an XRPC error body.</returns>
    internal static SpaceNotificationResponse Failure(int statusCode, string error, string message) =>
        new(
            statusCode: statusCode,
            body: Write(writer =>
            {
                writer.WriteString("error", error);
                writer.WriteString("message", message);
            }),
            error: error,
            message: message);

    /// <summary>
    /// Writes a single JSON object whose properties are produced by <paramref name="writeProperties"/>.
    /// </summary>
    /// <param name="writeProperties">Writes the object's properties.</param>
    /// <returns>The UTF-8 encoded object.</returns>
    private static ReadOnlyMemory<byte> Write(Action<Utf8JsonWriter> writeProperties)
    {
        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writeProperties(writer);
            writer.WriteEndObject();
        }

        return buffer.WrittenMemory;
    }
}
