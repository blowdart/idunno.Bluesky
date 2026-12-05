// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.Notifications;
using idunno.Bluesky.Notifications.Model;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace idunno.Bluesky;

public static partial class BlueskyServer
{
    /// <summary>
    /// Gets the notifications for the requesting account.
    /// </summary>
    /// <param name="limit">The maximum number of notifications to return. If specified this should be greater than 1 and less than or equal to 100.</param>
    /// <param name="cursor">An optional cursor. See https://atproto.com/specs/xrpc#cursors-and-pagination.</param>
    /// <param name="reasons">An optional collection of <see cref="NotificationReason"/>s to limit the results to.</param>
    /// <param name="service">The <see cref="Uri"/> of the service to retrieve the profile from.</param>
    /// <param name="accessCredentials">The <see cref="AccessCredentials"/> used to authenticate to <paramref name="service"/>.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials in the request need updating.</param>
    /// <param name="loggerFactory">An instance of <see cref="ILoggerFactory"/> to use to create a logger.</param>
    /// <param name="subscribedLabelers">A optional list of labeler <see cref="Did"/>s to accept labels from.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the response body.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when any of <paramref name="service"/>, <paramref name="accessCredentials"/> or <paramref name="httpClient"/> are <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="limit"/> is less than 1 or greater than 100.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="reasons"/> contains <see cref="NotificationReason.Unknown"/>.</exception>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    public static async Task<AtProtoHttpResult<NotificationCollection>> ListNotifications(
        int? limit,
        string? cursor,
        IEnumerable<NotificationReason>? reasons,
        Uri service,
        AccessCredentials accessCredentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ILoggerFactory? loggerFactory = default,
        IEnumerable<Did>? subscribedLabelers = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        List<string>? reasonValues = null;
        if (reasons is not null)
        {
            reasonValues = [];
            foreach (NotificationReason reason in reasons)
            {
                if (reason == NotificationReason.Unknown)
                {
                    throw new ArgumentException($"cannot contain {nameof(NotificationReason.Unknown)}.", nameof(reasons));
                }

                reasonValues.Add(reason.ToNotificationReasonValue());
            }
        }

        return await ListNotificationsCore(
            limit: limit,
            cursor: cursor,
            reasons: reasonValues,
            service: service,
            accessCredentials: accessCredentials,
            httpClient: httpClient,
            onCredentialsUpdated: onCredentialsUpdated,
            loggerFactory: loggerFactory,
            subscribedLabelers: subscribedLabelers,
            maximumResponseSize: maximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets the notifications for the requesting account, limited to the specified wire <paramref name="reasonValues"/>.
    /// </summary>
    /// <param name="reasonValues">
    /// The notification reasons to limit the results to, as the strings the API uses, for example <c>like</c> or <c>follow</c>.
    /// </param>
    /// <param name="limit">The maximum number of notifications to return. If specified this should be greater than 1 and less than or equal to 100.</param>
    /// <param name="cursor">An optional cursor. See https://atproto.com/specs/xrpc#cursors-and-pagination.</param>
    /// <param name="service">The <see cref="Uri"/> of the service to retrieve the notifications from.</param>
    /// <param name="accessCredentials">The <see cref="AccessCredentials"/> used to authenticate to <paramref name="service"/>.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials in the request need updating.</param>
    /// <param name="loggerFactory">An instance of <see cref="ILoggerFactory"/> to use to create a logger.</param>
    /// <param name="subscribedLabelers">A optional list of labeler <see cref="Did"/>s to accept labels from.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the response body.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when any of <paramref name="reasonValues"/>, <paramref name="service"/>, <paramref name="accessCredentials"/> or <paramref name="httpClient"/> are <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="limit"/> is less than 1 or greater than 100.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="reasonValues"/> contains a <see langword="null"/>, empty or white-space entry.</exception>
    /// <remarks>
    /// <para>The lexicon declares <c>reasons</c> as an array of arbitrary strings; the known values are only a convention. Use this
    /// overload to filter on a reason that <see cref="NotificationReason"/> does not yet model, such as the
    /// <see cref="Notification.RawReason"/> of a notification whose <see cref="Notification.Reason"/> is
    /// <see cref="NotificationReason.Unknown"/>. Each value is sent unchanged, apart from URI escaping.</para>
    /// </remarks>
    [SuppressMessage(
        "ApiDesign",
        "RS0026:Do not add multiple public overloads with optional parameters",
        Justification = "The shipped overload only accepts NotificationReason values; the lexicon allows arbitrary reason strings. The required, differently named leading string collection keeps positional and named calls to the shipped overload bound to it.")]
    public static async Task<AtProtoHttpResult<NotificationCollection>> ListNotifications(
        IEnumerable<string> reasonValues,
        int? limit,
        string? cursor,
        Uri service,
        AccessCredentials accessCredentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ILoggerFactory? loggerFactory = default,
        IEnumerable<Did>? subscribedLabelers = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reasonValues);

        List<string> reasons = [.. reasonValues];
        if (reasons.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("cannot contain null, empty or white-space reasons.", nameof(reasonValues));
        }

        return await ListNotificationsCore(
            limit: limit,
            cursor: cursor,
            reasons: reasons,
            service: service,
            accessCredentials: accessCredentials,
            httpClient: httpClient,
            onCredentialsUpdated: onCredentialsUpdated,
            loggerFactory: loggerFactory,
            subscribedLabelers: subscribedLabelers,
            maximumResponseSize: maximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends <c>app.bsky.notification.listNotifications</c> and flattens the response, after the public overloads have
    /// converted and validated their reason filters.
    /// </summary>
    /// <param name="limit">The maximum number of notifications to return, validated here against the lexicon range 1 to 100.</param>
    /// <param name="cursor">An optional pagination cursor.</param>
    /// <param name="reasons">The validated wire reason strings to filter on, or <see langword="null"/> to apply no filter.</param>
    /// <param name="service">The <see cref="Uri"/> of the service to retrieve the notifications from.</param>
    /// <param name="accessCredentials">The <see cref="AccessCredentials"/> used to authenticate to <paramref name="service"/>.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials in the request need updating.</param>
    /// <param name="loggerFactory">An instance of <see cref="ILoggerFactory"/> to use to create a logger.</param>
    /// <param name="subscribedLabelers">A optional list of labeler <see cref="Did"/>s to accept labels from.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the response body.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    private static async Task<AtProtoHttpResult<NotificationCollection>> ListNotificationsCore(
        int? limit,
        string? cursor,
        IReadOnlyCollection<string>? reasons,
        Uri service,
        AccessCredentials accessCredentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated,
        ILoggerFactory? loggerFactory,
        IEnumerable<Did>? subscribedLabelers,
        int maximumResponseSize,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(accessCredentials);
        ArgumentNullException.ThrowIfNull(httpClient);

        if (limit is not null)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan((int)limit, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan((int)limit, 100);
        }

        StringBuilder queryString = new();
        if (limit is not null)
        {
            queryString.Append(CultureInfo.InvariantCulture, $"limit={limit}&");
        }

        if (!string.IsNullOrEmpty(cursor))
        {
            queryString.Append(CultureInfo.InvariantCulture, $"cursor={Uri.EscapeDataString(cursor)}&");
        }

        if (reasons is not null)
        {
            foreach (string reason in reasons)
            {
                queryString.Append(CultureInfo.InvariantCulture, $"reasons={Uri.EscapeDataString(reason)}&");
            }
        }

        if (queryString.Length > 0 && queryString[queryString.Length - 1] == '&')
        {
            queryString.Remove(queryString.Length - 1, 1);
        }

        BlueskyHttpClient<ListNotificationsResponse> request = new(AppViewProxy, loggerFactory) { MaximumResponseSize = maximumResponseSize };
        AtProtoHttpResult<ListNotificationsResponse> response = await request.Get(
            service: service,
            endpoint: $"/xrpc/app.bsky.notification.listNotifications?{queryString}",
            credentials: accessCredentials,
            httpClient: httpClient,
            jsonSerializerOptions: BlueskyJsonSerializerOptions,
            onCredentialsUpdated: onCredentialsUpdated,
            subscribedLabelers: subscribedLabelers,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        // Transform from DTO and flatten
        if (response.Succeeded)
        {
            ILogger logger = loggerFactory?.CreateLogger(nameof(BlueskyServer)) ?? NullLogger.Instance;

            List<Notification> notifications = [];
            foreach (NotificationResponse notificationResponse in response.Result.Notifications)
            {
                // A null entry is a protocol violation. Skip it rather than throwing, so a single bad
                // notification does not make the entire page unreadable.
                if (notificationResponse is null)
                {
                    Logger.ListNotificationsSkippedNullNotification(logger, service);
                    continue;
                }

                notifications.Add(new Notification(notificationResponse));
            }

            return new AtProtoHttpResult<NotificationCollection>(
                new NotificationCollection(notifications, response.Result.Cursor, response.Result.Priority, response.Result.SeenAt),
                response.StatusCode,
                response.HttpResponseHeaders,
                response.AtErrorDetail,
                response.RateLimit);
        }
        else
        {
            return new AtProtoHttpResult<NotificationCollection>(
                default,
                response.StatusCode,
                response.HttpResponseHeaders,
                response.AtErrorDetail,
                response.RateLimit);
        }
    }
}
