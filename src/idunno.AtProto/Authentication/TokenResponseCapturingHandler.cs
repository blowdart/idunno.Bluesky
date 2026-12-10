// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System.Net;
using System.Text.Json;

namespace idunno.AtProto.Authentication;

/// <summary>
/// Holds OAuth token-response fields required by the agent.
/// </summary>
internal sealed class TokenResponseCapture
{
    /// <summary>
    /// Gets or sets an action invoked immediately before a token request is sent.
    /// </summary>
    internal Action? OnTokenRequestSending { get; set; }

    /// <summary>
    /// Gets a value indicating whether a token request entered the transport.
    /// </summary>
    internal bool RequestStarted { get; set; }

    /// <summary>
    /// Gets the status of the most recent token response, if one was received.
    /// </summary>
    internal HttpStatusCode? StatusCode { get; set; }

    /// <summary>
    /// Gets the error reported by the OAuth client, if any.
    /// </summary>
    internal string? Error { get; set; }

    /// <summary>
    /// Gets the error description reported by the OAuth client, if any.
    /// </summary>
    internal string? ErrorDescription { get; set; }

    /// <summary>
    /// Gets the top-level <c>token_type</c> value of the most recent successful token response, if any.
    /// </summary>
    public string? TokenType { get; set; }

    /// <summary>
    /// Gets the top level <c>scope</c> value of the most recent successful token response, if any.
    /// </summary>
    public string? Scope { get; set; }

    /// <summary>
    /// Gets the top-level <c>sub</c> value of the most recent successful token response, if any.
    /// </summary>
    public string? Subject { get; set; }

    /// <summary>
    /// Gets the top-level <c>expires_in</c> value of the most recent successful token response, if any.
    /// </summary>
    public long? ExpiresIn { get; set; }
}

/// <summary>
/// A handler which records metadata from successful token responses without interpreting the opaque access token.
/// The body is parsed whatever its <c>Content-Type</c>, because the token response is parsed that way by the token client.
/// </summary>
/// <param name="capture">Where captured values are stored.</param>
/// <param name="innerHandler">The handler that sends the request.</param>
/// <param name="maximumResponseSize">The maximum number of response bytes to buffer.</param>
internal sealed class TokenResponseCapturingHandler(
    TokenResponseCapture capture,
    HttpMessageHandler innerHandler,
    int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize) : DelegatingHandler(innerHandler)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Post)
        {
            cancellationToken.ThrowIfCancellationRequested();
            capture.OnTokenRequestSending?.Invoke();
            capture.RequestStarted = true;
            capture.StatusCode = null;
        }

        HttpResponseMessage response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (request.Method == HttpMethod.Post)
        {
            capture.StatusCode = response.StatusCode;
        }

        if (request.Method == HttpMethod.Post && response.IsSuccessStatusCode)
        {
            try
            {
#if NET9_0_OR_GREATER
                await response.Content.LoadIntoBufferAsync(maximumResponseSize, cancellationToken).ConfigureAwait(false);
#else
                await response.Content.LoadIntoBufferAsync(maximumResponseSize).ConfigureAwait(false);
#endif
                using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                if (document.RootElement.ValueKind == JsonValueKind.Object &&
                    document.RootElement.TryGetProperty("access_token", out _))
                {
                    capture.TokenType = document.RootElement.TryGetProperty("token_type", out JsonElement tokenType) && tokenType.ValueKind == JsonValueKind.String
                        ? tokenType.GetString()
                        : null;
                    capture.Scope = document.RootElement.TryGetProperty("scope", out JsonElement scope) && scope.ValueKind == JsonValueKind.String
                        ? scope.GetString()
                        : null;
                    capture.Subject = document.RootElement.TryGetProperty("sub", out JsonElement subject) && subject.ValueKind == JsonValueKind.String
                        ? subject.GetString()
                        : null;
                    if (document.RootElement.TryGetProperty("expires_in", out JsonElement expiresIn))
                    {
                        if (expiresIn.ValueKind != JsonValueKind.Number || !expiresIn.TryGetInt64(out long lifetime))
                        {
                            throw new OAuthException("Token response expires_in is not an integer.");
                        }

                        capture.ExpiresIn = lifetime;
                    }
                    else
                    {
                        capture.ExpiresIn = null;
                    }
                }
            }
            catch (JsonException)
            {
                // Not a token response; Duende reports its own error for malformed bodies.
            }
            catch
            {
                // The caller never receives the response if reading it fails or is cancelled, so it must be disposed here.
                response.Dispose();
                throw;
            }
        }

        return response;
    }
}
