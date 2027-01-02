// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;
using System.Net.WebSockets;

using Microsoft.Extensions.Logging;

namespace idunno.AtProto.Jetstream.Spaces;

/// <summary>
/// Log messages for a <see cref="JetstreamSpacesAppClient"/>. None of them include the broker secret, delegations or attestations.
/// </summary>
internal static partial class JetstreamSpacesAppLogger
{
    [LoggerMessage(1, LogLevel.Information, "Connecting to the jetstream-spaces control endpoint {uri}")]
    internal static partial void Connecting(ILogger logger, Uri uri);

    [LoggerMessage(2, LogLevel.Information, "Connected to the jetstream-spaces control endpoint")]
    internal static partial void Connected(ILogger logger);

    [LoggerMessage(3, LogLevel.Warning, "Connecting to the jetstream-spaces control endpoint failed with HTTP status {statusCode}")]
    internal static partial void ConnectFailed(ILogger logger, HttpStatusCode statusCode, Exception exception);

    [LoggerMessage(4, LogLevel.Error, "The sidecar selected subprotocol {subprotocol} rather than " + JetstreamSpacesProtocol.Subprotocol)]
    internal static partial void WrongSubprotocol(ILogger logger, string? subprotocol);

    [LoggerMessage(5, LogLevel.Information, "The control connection closed with status {status} and description {description}")]
    internal static partial void Closed(ILogger logger, WebSocketCloseStatus? status, string? description);

    [LoggerMessage(6, LogLevel.Warning, "The control connection failed")]
    internal static partial void ConnectionFailed(ILogger logger, Exception exception);

    [LoggerMessage(7, LogLevel.Debug, "Reconnecting in {delay}")]
    internal static partial void Reconnecting(ILogger logger, TimeSpan delay);

    [LoggerMessage(8, LogLevel.Warning, "Closing the control connection with status {status}: {reason}")]
    internal static partial void ProtocolViolation(ILogger logger, WebSocketCloseStatus status, string reason);

    [LoggerMessage(9, LogLevel.Error, "The application's catalogue could not be listed")]
    internal static partial void CatalogueFailed(ILogger logger, Exception exception);

    [LoggerMessage(10, LogLevel.Error, "The application's catalogue is invalid: {reason}")]
    internal static partial void CatalogueInvalid(ILogger logger, string reason);

    [LoggerMessage(11, LogLevel.Error, "Authorizing the sidecar to read {space} failed")]
    internal static partial void AuthorizationFailed(ILogger logger, SpaceAtUri space, Exception exception);

    [LoggerMessage(12, LogLevel.Error, "The application neither responded to nor refused the request to authorize the sidecar to read {space}")]
    internal static partial void AuthorizationNotAnswered(ILogger logger, SpaceAtUri space);

    [LoggerMessage(13, LogLevel.Warning, "The application refused to authorize the sidecar to read {space} as {refusal} after responding; the refusal was ignored")]
    internal static partial void RefusalAfterResponse(ILogger logger, SpaceAtUri space, JetstreamSpacesAuthorizationRefusal refusal);

    [LoggerMessage(14, LogLevel.Debug, "The sidecar sent the unknown method {method}")]
    internal static partial void UnknownMethod(ILogger logger, string method);

    [LoggerMessage(15, LogLevel.Warning, "A response to the sidecar could not be written")]
    internal static partial void ResponseFailed(ILogger logger, Exception exception);
}
