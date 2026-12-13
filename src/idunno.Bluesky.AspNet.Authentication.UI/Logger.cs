// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Extensions.Logging;

namespace idunno.Bluesky.AspNet.Authentication.UI;

/// <summary>
/// Logging for the Bluesky authentication UI pages.
/// </summary>
internal static partial class Logger
{
    [LoggerMessage(290, LogLevel.Critical, "Sign-in failed for request {requestId} because the authentication database is not at the required schema version. The user was shown the sign-in unavailable page.")]
    public static partial void SignInUnavailable(this ILogger logger, string requestId, Exception exception);
}
