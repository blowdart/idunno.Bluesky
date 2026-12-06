// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>
/// Handles the <c>com.atproto.space.confirmRegistration</c> and <c>com.atproto.space.notifySpaceUpdate</c> callbacks a space
/// authority makes to a syncing service, independently of any web framework.
/// </summary>
/// <remarks>
/// <para>A syncing service registers for notifications by passing a <see cref="SpaceNotificationRegistration"/> to
/// <see cref="AtProtoAgent.AuthorizeSpaceSync"/>. The authority then calls <see cref="ConfirmRegistrationPath"/> on the
/// registered endpoint to prove that the service controls it, and <see cref="NotifySpaceUpdatePath"/> whenever the space changes.
/// Both callbacks present the registered token in their JSON body.</para>
/// <para>Hosts must serve the handler over HTTPS, accept only <c>POST</c> with an <c>application/json</c> body and no query
/// string, and reject bodies larger than <see cref="MaximumRequestBodySize"/> before calling the handler.</para>
/// <para>Updates are hints. They do not prove that a write happened; verify writes with credentialed sync reads.</para>
/// </remarks>
public sealed class SpaceNotificationHandler
{
    /// <summary>
    /// The XRPC method a space authority calls to confirm a notification registration.
    /// </summary>
    public const string ConfirmRegistrationMethodName = "com.atproto.space.confirmRegistration";

    /// <summary>
    /// The request path at which <see cref="ConfirmRegistrationMethodName"/> must be served.
    /// </summary>
    public const string ConfirmRegistrationPath = "/xrpc/" + ConfirmRegistrationMethodName;

    /// <summary>
    /// The XRPC method a space authority calls to deliver a space update.
    /// </summary>
    public const string NotifySpaceUpdateMethodName = "com.atproto.space.notifySpaceUpdate";

    /// <summary>
    /// The request path at which <see cref="NotifySpaceUpdateMethodName"/> must be served.
    /// </summary>
    public const string NotifySpaceUpdatePath = "/xrpc/" + NotifySpaceUpdateMethodName;

    /// <summary>
    /// The largest request body, in bytes, the handler accepts.
    /// </summary>
    public const int MaximumRequestBodySize = 32 * 1024;

    private const int MaximumSpaceLength = 8192;
    private const int MaximumTokenLength = 512;
    private const int MaximumChallengeLength = 512;
    private const int RepoWriteDataLength = 32;

    private static readonly JsonDocumentOptions s_documentOptions = new() { MaxDepth = 16 };

    private readonly ISpaceNotificationReceiver _receiver;
    private readonly ILogger<SpaceNotificationHandler> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="SpaceNotificationHandler"/> class.
    /// </summary>
    /// <param name="receiver">The receiver that supplies registered tokens and retains updates.</param>
    /// <param name="loggerFactory">The factory used to create the handler's logger, or <see langword="null"/> to disable logging.</param>
    /// <exception cref="ArgumentNullException"><paramref name="receiver"/> is <see langword="null"/>.</exception>
    public SpaceNotificationHandler(ISpaceNotificationReceiver receiver, ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(receiver);

        _receiver = receiver;
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<SpaceNotificationHandler>();
    }

    /// <summary>
    /// Authenticates a <c>com.atproto.space.confirmRegistration</c> callback and echoes its challenge.
    /// </summary>
    /// <param name="body">The UTF-8 JSON request body.</param>
    /// <param name="cancellationToken">A cancellation token for the operation.</param>
    /// <returns>The response to send, including its status code and JSON body.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    /// <remarks>
    /// <para>Returns 200 with <c>{"challenge":…}</c> on success, 413 <c>InvalidRequest</c> for an oversized body,
    /// 400 <c>InvalidRequest</c> for a malformed body, 400 <c>SpaceNotFound</c> when the receiver does not know the space,
    /// and 401 <c>AuthenticationRequired</c> when the token does not match. Exceptions thrown by the receiver are not caught.</para>
    /// </remarks>
    public async Task<SpaceNotificationResponse> ConfirmRegistration(
        ReadOnlyMemory<byte> body,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        SpaceNotificationResponse response;
        if (body.Length > MaximumRequestBodySize)
        {
            response = TooLarge();
        }
        else if (!TryParseConfirmRegistration(body, out SpaceAtUri? space, out string? token, out string? challenge))
        {
            response = InvalidRequest("Invalid registration confirmation.");
        }
        else
        {
            response = await Authenticate(space, token, cancellationToken).ConfigureAwait(false) ??
                SpaceNotificationResponse.Challenge(challenge);
        }

        Log(ConfirmRegistrationMethodName, response);
        return response;
    }

    /// <summary>
    /// Authenticates a <c>com.atproto.space.notifySpaceUpdate</c> callback and passes the update to the receiver.
    /// </summary>
    /// <param name="body">The UTF-8 JSON request body.</param>
    /// <param name="cancellationToken">A cancellation token for the operation.</param>
    /// <returns>The response to send, including its status code and JSON body.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    /// <remarks>
    /// <para>Returns 204 once the receiver retains the update, 413 <c>InvalidRequest</c> for an oversized body,
    /// 400 <c>InvalidRequest</c> for a malformed body or unrecognized update, 400 <c>SpaceNotFound</c> when the receiver does
    /// not know the space, 401 <c>AuthenticationRequired</c> when the token does not match, and 503 <c>Unavailable</c> when the
    /// receiver cannot retain the update. Exceptions thrown by the receiver are not caught.</para>
    /// </remarks>
    public async Task<SpaceNotificationResponse> NotifySpaceUpdate(
        ReadOnlyMemory<byte> body,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        SpaceNotificationResponse response;
        if (body.Length > MaximumRequestBodySize)
        {
            response = TooLarge();
        }
        else if (!TryParseNotifySpaceUpdate(body, out SpaceAtUri? space, out string? token, out SpaceUpdate? update))
        {
            response = InvalidRequest("Invalid space update.");
        }
        else if (await Authenticate(space, token, cancellationToken).ConfigureAwait(false) is SpaceNotificationResponse failure)
        {
            response = failure;
        }
        else if (update is null)
        {
            response = InvalidRequest("Invalid space update.");
        }
        else if (!await _receiver.ReceiveUpdate(space, update, cancellationToken).ConfigureAwait(false))
        {
            response = SpaceNotificationResponse.Failure(503, "Unavailable", "The space update could not be retained.");
        }
        else
        {
            response = SpaceNotificationResponse.NoContent();
        }

        Log(NotifySpaceUpdateMethodName, response);
        return response;
    }

    /// <summary>
    /// Compares the presented token with the receiver's registered token for the space.
    /// </summary>
    /// <param name="space">The space named in the callback.</param>
    /// <param name="token">The presented token.</param>
    /// <param name="cancellationToken">A cancellation token for the lookup.</param>
    /// <returns><see langword="null"/> when the token matches; otherwise, the failure response.</returns>
    private async Task<SpaceNotificationResponse?> Authenticate(SpaceAtUri space, string token, CancellationToken cancellationToken)
    {
        string? expected = await _receiver.GetNotificationToken(space, cancellationToken).ConfigureAwait(false);
        if (expected is null)
        {
            return SpaceNotificationResponse.Failure(400, "SpaceNotFound", "The space is not registered.");
        }

        if (!TokensMatch(expected, token))
        {
            return SpaceNotificationResponse.Failure(401, "AuthenticationRequired", "The notification token is invalid.");
        }

        return null;
    }

    /// <summary>
    /// Compares tokens in constant time. Hashing first gives equal-length inputs, so the comparison does not reveal the
    /// registered token's length.
    /// </summary>
    /// <param name="expected">The registered token.</param>
    /// <param name="presented">The presented token.</param>
    /// <returns><see langword="true"/> if the tokens are equal.</returns>
    private static bool TokensMatch(string expected, string presented)
    {
        Span<byte> expectedHash = stackalloc byte[SHA256.HashSizeInBytes];
        Span<byte> presentedHash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes(expected), expectedHash);
        SHA256.HashData(Encoding.UTF8.GetBytes(presented), presentedHash);
        return CryptographicOperations.FixedTimeEquals(expectedHash, presentedHash);
    }

    /// <summary>
    /// Parses and validates a registration confirmation body.
    /// </summary>
    private static bool TryParseConfirmRegistration(
        ReadOnlyMemory<byte> body,
        [NotNullWhen(true)] out SpaceAtUri? space,
        [NotNullWhen(true)] out string? token,
        [NotNullWhen(true)] out string? challenge)
    {
        space = null;
        token = null;
        challenge = null;

        try
        {
            using JsonDocument document = JsonDocument.Parse(body, s_documentOptions);
            JsonElement root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                TryGetSpaceAndToken(root, out space, out token) &&
                TryGetString(root, "challenge", MaximumChallengeLength, out challenge);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Parses and validates an update notification body. An unrecognized but well-formed update variant parses successfully
    /// with a <see langword="null"/> <paramref name="update"/>, so it can be rejected after authentication.
    /// </summary>
    private static bool TryParseNotifySpaceUpdate(
        ReadOnlyMemory<byte> body,
        [NotNullWhen(true)] out SpaceAtUri? space,
        [NotNullWhen(true)] out string? token,
        out SpaceUpdate? update)
    {
        space = null;
        token = null;
        update = null;

        try
        {
            using JsonDocument document = JsonDocument.Parse(body, s_documentOptions);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !TryGetSpaceAndToken(root, out space, out token) ||
                !root.TryGetProperty("update", out JsonElement updateElement) ||
                updateElement.ValueKind != JsonValueKind.Object ||
                !updateElement.TryGetProperty("$type", out JsonElement typeElement) ||
                typeElement.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            update = typeElement.GetString() switch
            {
                "com.atproto.space.defs#repoWrite" => Deserialize<SpaceRepoWrite>(updateElement),
                "com.atproto.space.defs#repoRemoved" => Deserialize<SpaceRepoRemoved>(updateElement),
                "com.atproto.space.notifySpaceUpdate#spaceDeleted" => Deserialize<SpaceDeletedUpdate>(updateElement),
                "com.atproto.space.notifySpaceUpdate#registrationExpired" => Deserialize<SpaceRegistrationExpired>(updateElement),
                _ => null
            };

            return update is not SpaceRepoWrite write || write.Data.ToBytes().Length == RepoWriteDataLength;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException or FormatException)
        {
            space = null;
            token = null;
            update = null;
            return false;
        }
    }

    /// <summary>
    /// Deserializes a known update variant with the SDK's source-generated serializer options.
    /// </summary>
    private static T Deserialize<T>(JsonElement element) where T : SpaceUpdate =>
        element.Deserialize((JsonTypeInfo<T>)AtProtoServer.AtProtoJsonSerializerOptions.GetTypeInfo(typeof(T))) ??
            throw new JsonException("The space update was null.");

    /// <summary>
    /// Reads the required space URI and token properties shared by both callbacks.
    /// </summary>
    private static bool TryGetSpaceAndToken(
        JsonElement root,
        [NotNullWhen(true)] out SpaceAtUri? space,
        [NotNullWhen(true)] out string? token)
    {
        space = null;
        token = null;

        if (!TryGetString(root, "space", MaximumSpaceLength, out string? spaceValue) ||
            !SpaceAtUri.TryParse(spaceValue, out SpaceAtUri? parsed) ||
            parsed.IsRecord ||
            !TryGetString(root, "token", MaximumTokenLength, out string? tokenValue))
        {
            return false;
        }

        space = parsed;
        token = tokenValue;
        return true;
    }

    /// <summary>
    /// Reads a required, non-empty string property no longer than <paramref name="maximumLength"/>.
    /// </summary>
    private static bool TryGetString(
        JsonElement element,
        string name,
        int maximumLength,
        [NotNullWhen(true)] out string? value)
    {
        value = null;
        if (!element.TryGetProperty(name, out JsonElement property) || property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string? candidate = property.GetString();
        if (string.IsNullOrEmpty(candidate) || candidate.Length > maximumLength)
        {
            return false;
        }

        value = candidate;
        return true;
    }

    /// <summary>
    /// Creates the response for an oversized body.
    /// </summary>
    private static SpaceNotificationResponse TooLarge() =>
        SpaceNotificationResponse.Failure(413, "InvalidRequest", "The request body is too large.");

    /// <summary>
    /// Creates a 400 <c>InvalidRequest</c> response.
    /// </summary>
    private static SpaceNotificationResponse InvalidRequest(string message) =>
        SpaceNotificationResponse.Failure(400, "InvalidRequest", message);

    /// <summary>
    /// Logs a callback outcome using only bounded values; tokens, challenges and space references are never logged.
    /// </summary>
    private void Log(string method, SpaceNotificationResponse response)
    {
        if (response.Succeeded)
        {
            SpaceLogger.NotificationAccepted(_logger, method, response.StatusCode);
        }
        else
        {
            SpaceLogger.NotificationRejected(_logger, method, response.StatusCode, response.Error);
        }
    }
}
