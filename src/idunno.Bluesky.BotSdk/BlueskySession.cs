// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;

using idunno.AtProto;

using idunno.Bluesky.BotSdk.DataProviders;

namespace idunno.Bluesky.BotSdk;

// Prefer restoring and refreshing a saved session to repeated createSession calls, which have
// their own account limits. The sender is the single caller of this long-lived session wrapper.
/// <summary>Restores encrypted refresh credentials and reuses one authenticated agent across action attempts.</summary>
/// <param name="agent">The long-lived protected SDK client owned by this session.</param>
/// <param name="database">The chosen provider storing encrypted refresh credentials.</param>
/// <param name="vault">The credential encryption helper.</param>
/// <param name="options">The expected account identity and login configuration.</param>
/// <param name="logger">The authentication diagnostic logger.</param>
internal sealed class BlueskySession(
    BlueskyAgent agent,
    IDatabaseProvider database,
    CredentialVault vault,
    BotOptions options,
    ILogger<BlueskySession> logger) : IDisposable
{
    private bool _credentialsPersistencePending;
    public BlueskyAgent Agent { get; } = agent;

    /// <summary>Restores or refreshes the saved session before creating a new login and verifies the expected DID.</summary>
    /// <param name="cancellationToken">The active ownership/shutdown token.</param>
    public async Task AuthenticateAsync(CancellationToken cancellationToken)
    {
        Agent.CredentialsUpdatedAsync = async (args, token) =>
        {
            // Refresh tokens rotate. Persist the latest credentials at the SDK's notification
            // boundary; if storage fails, remember to retry the current in-memory credentials.
            _credentialsPersistencePending = true;
            await database.SaveCredentialsAsync(vault.Encrypt(args.AccessCredentials), token).ConfigureAwait(false);
            _credentialsPersistencePending = false;
            BotLog.CredentialsSaved(logger, args.Did.ToString());
        };

        if (Agent.HasCredentials)
        {
            if (_credentialsPersistencePending)
            {
                // Save before another refresh can rotate the token again. This repairs a storage
                // outage while the process survives; a crash in that gap may require a fresh login.
                await database.SaveCredentialsAsync(
                    vault.Encrypt(Agent.Credentials
                    ?? throw new InvalidOperationException("Authenticated without credentials.")),
                    cancellationToken).ConfigureAwait(false);
                _credentialsPersistencePending = false;
            }

            if (Agent.Credentials?.ExpiresOn <= DateTimeOffset.UtcNow.AddMinutes(2))
            {
                CredentialRefreshResult refresh = await Agent.RefreshCredentials(cancellationToken).ConfigureAwait(false);
                if (!refresh.Succeeded)
                {
                    if (IsInvalidRefreshToken(refresh))
                    {
                        await database.SaveCredentialsAsync(null, cancellationToken).ConfigureAwait(false);
                    }

                    throw RefreshFailure(refresh);
                }

                await database.SaveCredentialsAsync(
                    vault.Encrypt(Agent.Credentials
                    ?? throw new InvalidOperationException("Refreshed without credentials.")),
                    cancellationToken).ConfigureAwait(false);
                _credentialsPersistencePending = false;
            }

            return;
        }

        bool restored = false;
        byte[]? encrypted = await database.LoadCredentialsAsync(cancellationToken).ConfigureAwait(false);

        if (encrypted is not null)
        {
            // Saved refresh tokens are opaque and do not identify the account, so require the refresh to be issued for
            // Bot:Did. A refresh for another account is then rejected before the agent holds that account's credentials.
            CredentialRefreshResult refresh = await Agent.RefreshCredentials(
                vault.Decrypt(encrypted),
                new Did(options.Did),
                cancellationToken).ConfigureAwait(false);
            restored = refresh.Succeeded;

            if (!restored)
            {
                if (!IsInvalidRefreshToken(refresh))
                {
                    throw RefreshFailure(refresh);
                }

                await database.SaveCredentialsAsync(null, cancellationToken).ConfigureAwait(false);
                BotLog.Recovering(logger, "sender", "stored refresh token rejected; creating a new session", DateTimeOffset.UtcNow);
            }
        }

        if (!restored)
        {
            AtProtoHttpResult<bool> result = await Agent.Login(options.Handle, options.AppPassword, cancellationToken: cancellationToken).ConfigureAwait(false);

            if (!result.Succeeded || !result.Result)
            {
                if (result.StatusCode == HttpStatusCode.Unauthorized)
                {
                    throw new InvalidOperationException("Bot login was rejected. Check Bot:Handle and Bot:AppPassword.");
                }

                throw new RemoteFailureException(result.StatusCode, result.AtErrorDetail?.Error, "authenticating the bot account");
            }
        }

        if (Agent.Did?.ToString() != options.Did)
        {
            // A handle is a login aid, not the durable account identity. Refuse a different DID
            // before any reply is sent, even if those credentials authenticated successfully.
            throw new InvalidOperationException("The authenticated account does not match Bot:Did.");
        }

        // Login also invokes the callback, but explicitly await storage here even if an SDK login notification failed.
        await database.SaveCredentialsAsync(
            vault.Encrypt(Agent.Credentials
            ?? throw new InvalidOperationException("Login succeeded without credentials.")),
            cancellationToken).ConfigureAwait(false);
        BotLog.Authenticated(logger, options.Did, restored);
    }

    /// <summary>Identifies an explicit rejection of the password-session refresh token.</summary>
    /// <param name="result">The failed credential refresh.</param>
    /// <returns><see langword="true"/> if the server identified the refresh token as invalid or expired; otherwise, <see langword="false"/>.</returns>
    private static bool IsInvalidRefreshToken(CredentialRefreshResult result) =>
        result.Status == CredentialRefreshStatus.Rejected &&
        result.Error?.Error is "InvalidToken" or "ExpiredToken";

    /// <summary>Retains saved credentials after nonterminal failures and avoids retrying an uncertain exchange.</summary>
    /// <param name="result">The failed credential refresh.</param>
    /// <returns>An exception describing whether the failure is safe to retry.</returns>
    private static Exception RefreshFailure(CredentialRefreshResult result)
    {
        string message = $"Bot session refresh failed ({result.Status}).";

        if (result.Status == CredentialRefreshStatus.NotSent)
        {
            return result.Exception is null
                ? new RemoteFailureException(message)
                : new RemoteFailureException(message, result.Exception);
        }

        return new InvalidOperationException(message, result.Exception);
    }

    /// <inheritdoc/>
    public void Dispose() => Agent.Dispose();
}
