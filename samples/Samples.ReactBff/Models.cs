// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

using idunno.AtProto;

namespace Samples.ReactBff;

internal sealed record LoginRequest(string Handle);
internal sealed record PostRequest(string Text);
internal sealed record LoginResponse(string AuthorizationUrl);
internal sealed record CsrfResponse(string Token);
internal sealed record ApiError(string Error);
internal sealed record CreatedPost(string Uri, string Text);
internal sealed record SessionResponse(bool Authenticated, string? Did, DateTimeOffset? ExpiresAt, CreatedPost? CreatedPost);
internal sealed record TimelinePost(string Uri, string Author, string Text);
internal sealed record TimelineResponse(IReadOnlyList<TimelinePost> Posts);

[JsonSerializable(typeof(LoginRequest))]
[JsonSerializable(typeof(PostRequest))]
[JsonSerializable(typeof(LoginResponse))]
[JsonSerializable(typeof(CsrfResponse))]
[JsonSerializable(typeof(ApiError))]
[JsonSerializable(typeof(CreatedPost))]
[JsonSerializable(typeof(SessionResponse))]
[JsonSerializable(typeof(TimelineResponse))]
internal partial class BffJsonContext : JsonSerializerContext;

/// <summary>
/// Carries a sanitized upstream failure and any credential refresh outcome to the BFF.
/// </summary>
/// <param name="statusCode">The HTTP status to return to the browser.</param>
/// <param name="message">The sanitized error message.</param>
/// <param name="refreshStatus">The response-triggered refresh outcome, if one was attempted.</param>
/// <param name="refreshError">The refresh error code, if available.</param>
internal sealed class BffException(
    int statusCode,
    string message,
    CredentialRefreshStatus? refreshStatus = null,
    string? refreshError = null) : Exception(message)
{
    /// <summary>Gets the HTTP status to return to the browser.</summary>
    internal int StatusCode { get; } = statusCode;
    /// <summary>Gets the response-triggered refresh outcome, if one was attempted.</summary>
    internal CredentialRefreshStatus? RefreshStatus { get; } = refreshStatus;
    /// <summary>Gets the refresh error code, if available.</summary>
    internal string? RefreshError { get; } = refreshError;
}
