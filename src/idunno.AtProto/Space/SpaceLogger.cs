// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;

using Microsoft.Extensions.Logging;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>
/// Log messages for Spaces operations. Messages contain only bounded values; never space URIs, DIDs, record keys, tokens or key material.
/// </summary>
internal static partial class SpaceLogger
{
    [LoggerMessage(3000, LogLevel.Debug, "Managed space access check answered with outcome {outcome}")]
    internal static partial void AccessCheckAnswered(ILogger logger, string outcome);

    [LoggerMessage(3001, LogLevel.Warning, "Managed space access check rejected with outcome {outcome}")]
    internal static partial void AccessCheckRejected(ILogger logger, string outcome);

    [LoggerMessage(3002, LogLevel.Error, "Managed space access check failed with exception type {exceptionType}")]
    internal static partial void AccessCheckFailed(ILogger logger, string exceptionType);

    [LoggerMessage(3010, LogLevel.Debug, "Space session credential {outcome}")]
    internal static partial void CredentialObtained(ILogger logger, string outcome);

    [LoggerMessage(3011, LogLevel.Warning, "Space session credential request failed with status {statusCode}")]
    internal static partial void CredentialRequestFailed(ILogger logger, HttpStatusCode statusCode);

    [LoggerMessage(3012, LogLevel.Warning, "Space session credential request threw {exceptionType}")]
    internal static partial void CredentialRequestThrew(ILogger logger, string exceptionType);

    [LoggerMessage(3020, LogLevel.Warning, "Space {operation} verification failed with code {code}")]
    internal static partial void VerificationFailed(ILogger logger, string operation, string code);

    [LoggerMessage(3030, LogLevel.Debug, "Space notification {method} accepted with status {statusCode}")]
    internal static partial void NotificationAccepted(ILogger logger, string method, int statusCode);

    [LoggerMessage(3031, LogLevel.Warning, "Space notification {method} rejected with status {statusCode} and error {error}")]
    internal static partial void NotificationRejected(ILogger logger, string method, int statusCode, string error);
}
