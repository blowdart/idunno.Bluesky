// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

using idunno.AtProto.Space;

using Microsoft.AspNetCore.Diagnostics;

namespace Samples.AspNetCalendar;

/// <summary>Reports expected protocol and verification failures without leaking event data or tokens.</summary>
/// <param name="logger">The application logger.</param>
public sealed partial class CalendarExceptionHandler(ILogger<CalendarExceptionHandler> logger) : IExceptionHandler
{
    /// <summary>Writes an explicit problem response for a rejected or unverified calendar operation.</summary>
    /// <param name="httpContext">The failed request.</param>
    /// <param name="exception">The operation failure.</param>
    /// <param name="cancellationToken">A token that can cancel the response.</param>
    /// <returns><see langword="true"/> if handled; otherwise, <see langword="false"/>.</returns>
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        bool timedOut = exception is OperationCanceledException && !httpContext.RequestAborted.IsCancellationRequested;
        if (!timedOut && exception is not (CalendarRequestException or HttpRequestException or SpaceException or
            StarParseException or InvalidDataException or JsonException or CalendarAccessDeniedException))
        {
            return false;
        }

        OperationFailed(logger, exception.GetType().Name);
        int status = exception is CalendarAccessDeniedException
            ? StatusCodes.Status403Forbidden
            : timedOut ? StatusCodes.Status504GatewayTimeout : StatusCodes.Status502BadGateway;
        await TypedResults.Problem(
            statusCode: status,
            title: "The calendar operation could not be completed.",
            detail: exception is CalendarAccessDeniedException
                ? "Your account no longer has the required calendar access."
                : "No successful result is being reported. A write might have reached the PDS; check the calendar before retrying. The response could also have failed integrity verification.")
            .ExecuteAsync(httpContext);
        return true;
    }

    /// <summary>Logs the failure category without private record or credential contents.</summary>
    /// <param name="logger">The application logger.</param>
    /// <param name="failureType">The exception type, without its potentially private message.</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Calendar operation failed with {FailureType}.")]
    private static partial void OperationFailed(ILogger logger, string failureType);
}
