// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using System.Text.Json;

using idunno.AtProto.Space;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace idunno.AtProto.AspNet.Spaces;

/// <summary>
/// Adds ASP.NET Core hosting support for receiving space registration confirmations and update notifications.
/// </summary>
public static class SpaceNotificationEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Registers a space notification receiver and the <see cref="SpaceNotificationHandler"/> that uses it.
    /// </summary>
    /// <typeparam name="TReceiver">The application's space notification receiver type.</typeparam>
    /// <param name="services">The service collection to add the services to.</param>
    /// <returns>The service collection.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddSpaceNotificationReceiver<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TReceiver>(
        this IServiceCollection services)
        where TReceiver : class, ISpaceNotificationReceiver
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddScoped<TReceiver>();
        services.TryAddScoped<ISpaceNotificationReceiver>(
            provider => provider.GetRequiredService<TReceiver>());
        services.TryAddScoped(
            provider => new SpaceNotificationHandler(
                receiver: provider.GetRequiredService<ISpaceNotificationReceiver>(),
                loggerFactory: provider.GetService<ILoggerFactory>()));

        return services;
    }

    /// <summary>
    /// Maps the <c>com.atproto.space.confirmRegistration</c> and <c>com.atproto.space.notifySpaceUpdate</c> XRPC endpoints.
    /// </summary>
    /// <param name="endpoints">The endpoint route builder.</param>
    /// <returns>A convention builder that applies to both mapped endpoints.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="endpoints"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>Both endpoints accept only <c>POST</c> over HTTPS with an <c>application/json</c> body of at most
    /// <see cref="SpaceNotificationHandler.MaximumRequestBodySize"/> bytes and no query string, and mark responses as
    /// non-cacheable. Pass the host's public base URI as the notification endpoint when calling
    /// <see cref="AtProtoAgent.AuthorizeSpaceSync"/>; the space authority appends these XRPC paths.</para>
    /// </remarks>
    public static IEndpointConventionBuilder MapSpaceNotificationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        IEndpointConventionBuilder confirm = endpoints.MapPost(
            SpaceNotificationHandler.ConfirmRegistrationPath,
            (RequestDelegate)HandleConfirmRegistrationAsync);
        IEndpointConventionBuilder notify = endpoints.MapPost(
            SpaceNotificationHandler.NotifySpaceUpdatePath,
            (RequestDelegate)HandleNotifySpaceUpdateAsync);

        return new CompositeEndpointConventionBuilder(confirm, notify);
    }

    /// <summary>
    /// Validates and dispatches a <c>com.atproto.space.confirmRegistration</c> request.
    /// </summary>
    /// <param name="context">The HTTP request context.</param>
    /// <returns>A task that represents the endpoint operation.</returns>
    private static Task HandleConfirmRegistrationAsync(HttpContext context) =>
        HandleRequestAsync(
            context,
            static (handler, body, cancellationToken) => handler.ConfirmRegistration(body, cancellationToken));

    /// <summary>
    /// Validates and dispatches a <c>com.atproto.space.notifySpaceUpdate</c> request.
    /// </summary>
    /// <param name="context">The HTTP request context.</param>
    /// <returns>A task that represents the endpoint operation.</returns>
    private static Task HandleNotifySpaceUpdateAsync(HttpContext context) =>
        HandleRequestAsync(
            context,
            static (handler, body, cancellationToken) => handler.NotifySpaceUpdate(body, cancellationToken));

    /// <summary>
    /// Applies transport checks, reads the bounded request body and writes the handler's response.
    /// </summary>
    /// <param name="context">The HTTP request context.</param>
    /// <param name="handle">The handler method that processes the body.</param>
    /// <returns>A task that represents the endpoint operation.</returns>
    private static async Task HandleRequestAsync(
        HttpContext context,
        Func<SpaceNotificationHandler, ReadOnlyMemory<byte>, CancellationToken, Task<SpaceNotificationResponse>> handle)
    {
        context.Response.Headers.CacheControl = "no-store";

        if (!context.Request.IsHttps)
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status403Forbidden,
                "HttpsRequired",
                "HTTPS is required.").ConfigureAwait(false);
            return;
        }

        if (context.Request.QueryString.HasValue)
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status400BadRequest,
                "InvalidRequest",
                "Query parameters are not allowed.").ConfigureAwait(false);
            return;
        }

        if (!IsJsonContentType(context.Request.ContentType))
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status415UnsupportedMediaType,
                "InvalidRequest",
                "The request body must be application/json.").ConfigureAwait(false);
            return;
        }

        if (context.Request.ContentLength > SpaceNotificationHandler.MaximumRequestBodySize)
        {
            await WriteTooLargeAsync(context).ConfigureAwait(false);
            return;
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(SpaceNotificationHandler.MaximumRequestBodySize + 1);
        try
        {
            int length = await ReadBodyAsync(
                context.Request.Body,
                buffer.AsMemory(0, SpaceNotificationHandler.MaximumRequestBodySize + 1),
                context.RequestAborted).ConfigureAwait(false);

            if (length > SpaceNotificationHandler.MaximumRequestBodySize)
            {
                await WriteTooLargeAsync(context).ConfigureAwait(false);
                return;
            }

            SpaceNotificationHandler handler = context.RequestServices.GetRequiredService<SpaceNotificationHandler>();
            SpaceNotificationResponse response = await handle(
                handler,
                buffer.AsMemory(0, length),
                context.RequestAborted).ConfigureAwait(false);

            context.Response.StatusCode = response.StatusCode;
            if (!response.Body.IsEmpty)
            {
                context.Response.ContentType = SpaceNotificationResponse.ContentType;
                await context.Response.Body.WriteAsync(response.Body, context.RequestAborted).ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    /// <summary>
    /// Reads the request body into <paramref name="destination"/> until it is full or the body ends.
    /// </summary>
    /// <param name="body">The request body stream.</param>
    /// <param name="destination">The buffer to fill. Its length is one byte more than the permitted body size, so a full buffer
    /// indicates an oversized body.</param>
    /// <param name="cancellationToken">A cancellation token for the read.</param>
    /// <returns>The number of bytes read.</returns>
    private static async Task<int> ReadBodyAsync(Stream body, Memory<byte> destination, CancellationToken cancellationToken)
    {
        int total = 0;
        while (total < destination.Length)
        {
            int read = await body.ReadAsync(destination[total..], cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    /// <summary>
    /// Determines whether a request content type is <c>application/json</c>, ignoring parameters such as <c>charset</c>.
    /// </summary>
    /// <param name="contentType">The request's <c>Content-Type</c> header value.</param>
    /// <returns><see langword="true"/> if the media type is <c>application/json</c>; otherwise <see langword="false"/>.</returns>
    private static bool IsJsonContentType(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out MediaTypeHeaderValue? parsed) &&
        string.Equals(parsed.MediaType, "application/json", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Writes the 413 response for a body larger than <see cref="SpaceNotificationHandler.MaximumRequestBodySize"/>.
    /// </summary>
    /// <param name="context">The request context.</param>
    /// <returns>A task that represents the response write.</returns>
    private static Task WriteTooLargeAsync(HttpContext context) =>
        WriteErrorAsync(
            context,
            StatusCodes.Status413PayloadTooLarge,
            "InvalidRequest",
            "The request body is too large.");

    /// <summary>
    /// Writes an XRPC error response for a request rejected by the ASP.NET endpoint layer.
    /// </summary>
    /// <param name="context">The request context.</param>
    /// <param name="statusCode">The HTTP status code.</param>
    /// <param name="error">The XRPC error name.</param>
    /// <param name="message">The error message.</param>
    /// <returns>A task that represents the response write.</returns>
    private static Task WriteErrorAsync(HttpContext context, int statusCode, string error, string message)
    {
        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("error", error);
            writer.WriteString("message", message);
            writer.WriteEndObject();
        }

        context.Response.StatusCode = statusCode;
        context.Response.ContentType = SpaceNotificationResponse.ContentType;
        return context.Response.Body.WriteAsync(buffer.WrittenMemory, context.RequestAborted).AsTask();
    }

    /// <summary>
    /// Applies endpoint conventions to every mapped notification endpoint.
    /// </summary>
    /// <param name="builders">The convention builders for the individual endpoints.</param>
    private sealed class CompositeEndpointConventionBuilder(params IEndpointConventionBuilder[] builders) : IEndpointConventionBuilder
    {
        /// <inheritdoc/>
        public void Add(Action<EndpointBuilder> convention)
        {
            foreach (IEndpointConventionBuilder builder in builders)
            {
                builder.Add(convention);
            }
        }

        /// <inheritdoc/>
        public void Finally(Action<EndpointBuilder> finallyConvention)
        {
            foreach (IEndpointConventionBuilder builder in builders)
            {
                builder.Finally(finallyConvention);
            }
        }
    }
}
