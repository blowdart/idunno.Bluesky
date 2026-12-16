// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Text;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky;

using Microsoft.Extensions.Logging;

using Samples.Common;

namespace Samples.AgentEvents;

public sealed class Program
{
    static async Task<int> Main(string[] args)
    {
        // Necessary to render emojis.
        Console.OutputEncoding = Encoding.UTF8;

        var parser = Helpers.ConfigureCommandLine(
            args,
            "Demonstrate AtProtoAgent authentication events",
            PerformOperations);

        return await parser.InvokeAsync();
    }

    static async Task<int> PerformOperations(string? handle, string? password, string? authCode, Uri? proxyUri, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(handle);
        ArgumentException.ThrowIfNullOrEmpty(password);

        // This approximates a token store for the purposes of the sample.
        StoredAuthenticationState? persistedLoginState = null;

        // Uncomment the next line to route all requests through Fiddler Everywhere
        // proxyUri = new Uri("http://localhost:8866");

        // Uncomment the next line to route all requests  through Fiddler Classic
        // proxyUri = new Uri("http://localhost:8888");


        // Setting logs to error only so you can see the event output.
        using (ILoggerFactory? loggerFactory = Helpers.ConfigureConsoleLogging(LogLevel.Error))
        {
            using (var agent = new AtProtoAgent(new Uri("https://bsky.social"),
                options: new AtProtoAgentOptions
                {
                    LoggerFactory = loggerFactory,
                    HttpClientOptions = new HttpClientOptions()
                    {
                        ProxyUri = proxyUri
                    }
                }))
            {
                agent.Authenticated += (sender, e) =>
                {
                    // Here you would save the DID, refresh token and service to the appropriate secure
                    // storage location for your platform (Windows Credential store for Windows,
                    // Keyring for Apple platforms, and for Linux the user's profile directory and hope
                    // the permissions are correct.
                    //
                    // Saving the access token is optional. Restore saved credentials with RefreshCredentials().
                    persistedLoginState = new StoredAuthenticationState(e.Did, e.AccessCredentials);

                    Console.WriteLine($"EVENT: {e.Did} authenticated on {e.AccessCredentials.Service}");
                };

                agent.CredentialsUpdatedAsync = (e, cancellationToken) =>
                {
                    // Here you update your saved state. Saving the access token is optional.
                    //
                    // The agent awaits this handler before completing the refresh, and exceptions surface to the caller.
                    // There is nothing to await in this sample, so it returns a completed task.
                    //
                    // When your app restarts you can then use the RefreshCredentials(AtProtoCredential, Did?, CancellationToken) method on the Agent
                    // to try to restore the session you had.
                    persistedLoginState = new StoredAuthenticationState(e.Did, e.AccessCredentials);

                    Console.WriteLine($"EVENT: Credentials updated for : {e.Did}");

                    return Task.CompletedTask;
                };

                agent.Unauthenticated += (sender, e) =>
                {
                    // Here you would clear any saved authentication state for the DID.
                    persistedLoginState = null;

                    Console.WriteLine($"EVENT: {e.Did} logged out from {e.Service}.");
                };

                agent.TokenRefreshFailed += (sender, e) =>
                {
                    // A failure does not by itself mean the stored credentials are invalid.

                    Console.WriteLine($"EVENT: Token Refresh for {e.Did} failed API returned {e.StatusCode}");

                    if (e.Error is not null)
                    {
                        Console.WriteLine($"       {e.Error.Error}");

                        if (!string.IsNullOrEmpty(e.Error.Message))
                        {
                            Console.WriteLine($"       {e.Error.Message}");
                        }
                    }
                };

                Console.WriteLine("Logging in");

                var loginResult = await agent.Login(handle, password, authCode, cancellationToken: cancellationToken).ConfigureAwait(false);

                Console.WriteLine($"Login result: {loginResult.StatusCode}");

                Console.WriteLine("Refreshing credentials");

                CredentialRefreshResult refreshSessionResult = await agent.RefreshCredentials(cancellationToken: cancellationToken);

                Console.WriteLine($"Refresh credentials result: {refreshSessionResult.Status}");

                Console.WriteLine("Logging out");

                await agent.Logout(cancellationToken: cancellationToken);

                Console.WriteLine("Refreshing the credentials once the agent has logged out.");

                // We know this will throw an exception.
                try
                {
                    var refreshCredentialsResult = await agent.RefreshCredentials(cancellationToken: cancellationToken);

                    if (refreshCredentialsResult.Status != CredentialRefreshStatus.Succeeded)
                    {
                        Console.WriteLine($"✔\tRefresh failed as expected, {refreshCredentialsResult.Status}.");
                    }
                }
                catch (AuthenticationRequiredException e)
                {
                    Console.WriteLine($"Exception Thrown : {e.Message}");
                }

                // Login again
                _ = await agent.Login(handle, password, authCode, cancellationToken: cancellationToken).ConfigureAwait(false);

                // Now mess with the refresh token to cause the refresh call to fail
                if (agent.Credentials is not null)
                {
                    agent.Credentials.RefreshToken = "invalid";

                    Console.WriteLine("Refreshing the credentials with an invalid refresh token.");
                    var refreshCredentialsResult = await agent.RefreshCredentials(cancellationToken: cancellationToken);

                    if (refreshCredentialsResult.Status != CredentialRefreshStatus.Succeeded)
                    {
                        Console.WriteLine($"✔\tRefresh failed as expected, {refreshCredentialsResult.Status}.");
                    }
                }
            }

            // Now let's try to recreate credentials from the persisted state
            if (persistedLoginState is null)
            {
                Console.WriteLine("❌\tNo persisted state to restore");
                return -1;
            }

            using (var agent = new BlueskyAgent(
                options: new BlueskyAgentOptions
                {
                    LoggerFactory = loggerFactory,
                    HttpClientOptions = new HttpClientOptions()
                    {
                        ProxyUri = proxyUri
                    }
                }))
            {
                agent.Authenticated += (sender, e) =>
                {
                    // Here you would save the DID, refresh token and service to the appropriate secure
                    // storage location for your platform (Windows Credential store for Windows,
                    // Keyring for Apple platforms, and for Linux the user's profile directory and hope
                    // the permissions are correct.
                    //
                    // Saving the access token is optional. Restore saved credentials with RefreshCredentials().
                    persistedLoginState = new StoredAuthenticationState(e.Did, e.AccessCredentials);

                    Console.WriteLine($"EVENT: {e.Did} authenticated on {e.Service}");
                };

                agent.CredentialsUpdatedAsync = (e, cancellationToken) =>
                {
                    // Here you update your saved state. Saving the access token is optional.
                    //
                    // The agent awaits this handler before completing the refresh, and exceptions surface to the caller.
                    // There is nothing to await in this sample, so it returns a completed task.
                    //
                    // When your app restarts you can then use the RefreshCredentials(AtProtoCredential, Did?, CancellationToken) method on the Agent
                    // to try to restore the session you had.
                    persistedLoginState = new StoredAuthenticationState(e.Did, e.AccessCredentials);

                    Console.WriteLine($"EVENT: Credentials updated for : {e.Did}");

                    return Task.CompletedTask;
                };

                agent.Unauthenticated += (sender, e) =>
                {
                    // Here you would clear any saved authentication state for the DID.
                    persistedLoginState = null;

                    Console.WriteLine($"EVENT: {e.Did} logged out from {e.Service}.");
                };

                agent.TokenRefreshFailed += (sender, e) =>
                {
                    // A failure does not by itself mean the stored credentials are invalid.

                    Console.WriteLine($"EVENT: Token Refresh for {e.Did} failed API returned {e.StatusCode}");

                    if (e.Error is not null)
                    {
                        Console.WriteLine($"       {e.Error.Error}");

                        if (!string.IsNullOrEmpty(e.Error.Message))
                        {
                            Console.WriteLine($"       {e.Error.Message}");
                        }
                    }
                };

                // First let's rebuild an access / refresh pair

                var savedState = persistedLoginState;

                AtProtoCredential restoredCredential = AtProtoCredential.Create(
                    service: persistedLoginState.Service,
                    authenticationType: persistedLoginState.AuthenticationType,
                    accessToken: persistedLoginState.AccessToken,
                    refreshToken: persistedLoginState.RefreshToken,
                    dPoPProofKey: persistedLoginState.DPoPProofKey,
                    dPoPNonce: persistedLoginState.DPoPNonce,
                    did: persistedLoginState.Did,
                    expiresOn: persistedLoginState.ExpiresOn);

                if (!(await agent.RefreshCredentials(restoredCredential, cancellationToken: cancellationToken)).Succeeded || !agent.HasCredentials)
                {
                    Console.WriteLine("❌\tRestore failed for access/refresh pair");
                    return -1;
                }

                if (savedState.Equals(persistedLoginState))
                {
                    Console.WriteLine("❌\tPersisted state did not change");
                    return -1;
                }

                // Now try just a refresh token
                AtProtoCredential refreshOnlyCredential = AtProtoCredential.Create(
                    service: persistedLoginState.Service,
                    authenticationType: persistedLoginState.AuthenticationType,
                    refreshToken: persistedLoginState.RefreshToken);

                var refreshCredentialsResult = await agent.RefreshCredentials(refreshOnlyCredential, expectedDid: persistedLoginState.Did, cancellationToken: cancellationToken);

                if (!refreshCredentialsResult.Succeeded || !agent.HasCredentials)
                {
                    Console.WriteLine("❌\tRestore failed for refresh only");
                    return -1;
                }
            }

            Debugger.Break();

            // Now let's do OAuth

            using (var agent = new BlueskyAgent(
                new BlueskyAgentOptions()
                {
                    LoggerFactory = loggerFactory,

                    HttpClientOptions = new HttpClientOptions()
                    {
                        ProxyUri = proxyUri
                    },

                    OAuthOptions = new OAuthOptions()
                    {
                        ClientId = "http://localhost",
                        Scopes = ["atproto", "transition:generic"]
                    }
                }))
            {
                // same event code as before

                agent.Authenticated += (sender, e) =>
                {
                    // Here you would save the DID, refresh token and service to the appropriate secure
                    // storage location for your platform (Windows Credential store for Windows,
                    // Keyring for Apple platforms, and for Linux the user's profile directory and hope
                    // the permissions are correct.
                    //
                    // Saving the access token is optional. Restore saved credentials with RefreshCredentials().
                    persistedLoginState = new StoredAuthenticationState(e.Did, e.AccessCredentials);

                    Console.WriteLine($"EVENT: {e.AccessCredentials.Did} authenticated on {e.AccessCredentials.Service}");
                };

                agent.CredentialsUpdatedAsync = (e, cancellationToken) =>
                {
                    // Here you update your saved state. Saving the access token is optional.
                    //
                    // The agent awaits this handler before completing the refresh, and exceptions surface to the caller.
                    // There is nothing to await in this sample, so it returns a completed task.
                    //
                    // When your app restarts you can then use the RefreshCredentials(AtProtoCredential, Did?, CancellationToken) method on the Agent
                    // to try to restore the session you had.
                    persistedLoginState = new StoredAuthenticationState(e.Did, e.AccessCredentials);

                    Console.WriteLine($"EVENT: Credentials updated for : {e.AccessCredentials.Did}");

                    return Task.CompletedTask;
                };

                agent.Unauthenticated += (sender, e) =>
                {
                    // Here you would clear any saved authentication state for the DID.
                    persistedLoginState = null;

                    Console.WriteLine($"EVENT: {e.Did} logged out from {e.Service}.");
                };

                agent.TokenRefreshFailed += (sender, e) =>
                {
                    // A failure does not by itself mean the stored credentials are invalid.

                    Console.WriteLine($"EVENT: Token Refresh for  {e.Did}  failed API returned {e.StatusCode}");

                    if (e.Error is not null)
                    {
                        Console.WriteLine($"       {e.Error.Error}");

                        if (!string.IsNullOrEmpty(e.Error.Message))
                        {
                            Console.WriteLine($"       {e.Error.Message}");
                        }
                    }
                };

                await using (var callbackServer = await idunno.AtProto.OAuthCallback.CallbackServer.CreateAsync(
                    loggerFactory: loggerFactory,
                    cancellationToken: cancellationToken))
                {
                    OAuthClient oAuthClient = agent.CreateOAuthClient();

                    Uri startUri = await agent.BuildOAuth2LoginUri(oAuthClient, handle, returnUri: callbackServer.Uri, cancellationToken: cancellationToken);

                    OAuthClient.OpenBrowser(startUri);

                    string callbackData = await callbackServer.WaitForCallbackAsync(cancellationToken: cancellationToken).ConfigureAwait(false);

                    if (string.IsNullOrEmpty(callbackData))
                    {
                        ConsoleColor oldColor = Console.ForegroundColor;
                        Console.ForegroundColor = ConsoleColor.Red;
                        Console.WriteLine("Received no login response");
                        Console.ForegroundColor = oldColor;
                        return -1;
                    }

                    Console.WriteLine("Logging in");

                    if (!await agent.ProcessOAuth2LoginResponse(oAuthClient, callbackData, cancellationToken) || !agent.HasCredentials)
                    {
                        ConsoleColor oldColor = Console.ForegroundColor;
                        Console.ForegroundColor = ConsoleColor.Red;
                        Console.WriteLine("Error parsing oauth callback data");
                        Console.ForegroundColor = oldColor;
                        return -1;
                    }
                }

                Console.WriteLine("Refreshing credentials");

                CredentialRefreshResult refreshSessionResult = await agent.RefreshCredentials(cancellationToken: cancellationToken);

                Console.WriteLine($"Refresh credentials result: {refreshSessionResult.Status}");

                Console.WriteLine("Logging out");

                await agent.Logout(cancellationToken: cancellationToken);

                Console.WriteLine("Refreshing the credentials once the agent has logged out.");

                // We know this will throw an exception.
                try
                {
                    var refreshCredentialsResult = await agent.RefreshCredentials(cancellationToken: cancellationToken);

                    if (refreshCredentialsResult.Status != CredentialRefreshStatus.Succeeded)
                    {
                        Console.WriteLine($"✔\tRefresh failed as expected, {refreshCredentialsResult.Status}.");
                    }
                }
                catch (AuthenticationRequiredException e)
                {
                    Console.WriteLine($"Exception Thrown : {e.Message}");
                }

                // Login again
                Console.WriteLine("Logging in again");
                await using (var callbackServer = await idunno.AtProto.OAuthCallback.CallbackServer.CreateAsync(
                    loggerFactory: loggerFactory,
                    cancellationToken: cancellationToken))
                {
                    OAuthClient oAuthClient = agent.CreateOAuthClient();

                    Uri startUri = await agent.BuildOAuth2LoginUri(oAuthClient, handle, returnUri: callbackServer.Uri, cancellationToken: cancellationToken);

                    OAuthClient.OpenBrowser(startUri);

                    string callbackData = await callbackServer.WaitForCallbackAsync(cancellationToken: cancellationToken).ConfigureAwait(false);

                    if (string.IsNullOrEmpty(callbackData))
                    {
                        ConsoleColor oldColor = Console.ForegroundColor;
                        Console.ForegroundColor = ConsoleColor.Red;
                        Console.WriteLine("Received no login response");
                        Console.ForegroundColor = oldColor;
                        return -1;
                    }

                    Console.WriteLine("Logging in");

                    if (!await agent.ProcessOAuth2LoginResponse(oAuthClient, callbackData, cancellationToken) || !agent.HasCredentials)
                    {
                        ConsoleColor oldColor = Console.ForegroundColor;
                        Console.ForegroundColor = ConsoleColor.Red;
                        Console.WriteLine("Error parsing oauth callback data");
                        Console.ForegroundColor = oldColor;
                        return -1;
                    }
                }

                // Now mess with the refresh token to cause the refresh call to fail
                if (agent.Credentials is not null)
                {
                    agent.Credentials.RefreshToken = "invalid";

                    Console.WriteLine("Refreshing the credentials with an invalid refresh token.");

                    var refreshCredentialsResult = await agent.RefreshCredentials(cancellationToken: cancellationToken);

                    if (refreshCredentialsResult.Status != CredentialRefreshStatus.Succeeded)
                    {
                        Console.WriteLine($"✔\tRefresh failed as expected, {refreshCredentialsResult.Status}.");
                    }

                }
            }

            // Now let's try to recreate credentials from the persisted state
            if (persistedLoginState is null)
            {
                Console.WriteLine("❌\tNo persisted state to restore");
                return -1;
            }

            if (persistedLoginState.AuthenticationType != AuthenticationType.OAuth)
            {
                Console.WriteLine("❌\tPersisted state AuthenticationType is not OAuth");
                return -1;
            }

            if (persistedLoginState.DPoPNonce is null || persistedLoginState.DPoPProofKey is null)
            {
                Console.WriteLine("\tNo DPoP state to restore");
                return -1;
            }

            Console.Write("Attempting to restore session...");

            using (var agent = new BlueskyAgent(
                options: new BlueskyAgentOptions
                {
                    LoggerFactory = loggerFactory,
                    HttpClientOptions = new HttpClientOptions()
                    {
                        ProxyUri = proxyUri
                    },

                    OAuthOptions = new OAuthOptions()
                    {
                        ClientId = "http://localhost",
                        Scopes = ["atproto", "transition:generic"]
                    }
                }))
            {
                agent.Authenticated += (sender, e) =>
                {
                    // Here you would save the DID, refresh token and service to the appropriate secure
                    // storage location for your platform (Windows Credential store for Windows,
                    // Keyring for Apple platforms, and for Linux the user's profile directory and hope
                    // the permissions are correct.
                    //
                    // Saving the access token is optional. Restore saved credentials with RefreshCredentials().
                    persistedLoginState = new StoredAuthenticationState(e.Did, e.AccessCredentials);

                    Console.WriteLine($"EVENT: {e.AccessCredentials.Did} authenticated on {e.AccessCredentials.Service}");
                };

                agent.CredentialsUpdatedAsync = (e, cancellationToken) =>
                {
                    // Here you update your saved state. Saving the access token is optional.
                    //
                    // The agent awaits this handler before completing the refresh, and exceptions surface to the caller.
                    // There is nothing to await in this sample, so it returns a completed task.
                    //
                    // When your app restarts you can then use the RefreshCredentials(AtProtoCredential, Did?, CancellationToken) method on the Agent
                    // to try to restore the session you had.
                    persistedLoginState = new StoredAuthenticationState(e.Did, e.AccessCredentials);

                    Console.WriteLine($"EVENT: Credentials updated for : {e.AccessCredentials.Did}");

                    return Task.CompletedTask;
                };

                agent.Unauthenticated += (sender, e) =>
                {
                    // Here you would clear any saved authentication state for the DID.
                    persistedLoginState = null;

                    Console.WriteLine($"EVENT: {e.Did} logged out from {e.Service}.");
                };

                agent.TokenRefreshFailed += (sender, e) =>
                {
                    // A failure does not by itself mean the stored credentials are invalid.

                    Console.WriteLine($"EVENT: Token Refresh failed API returned {e.StatusCode}");

                    if (e.Error is not null)
                    {
                        Console.WriteLine($"       {e.Error.Error}");

                        if (!string.IsNullOrEmpty(e.Error.Message))
                        {
                            Console.WriteLine($"       {e.Error.Message}");
                        }
                    }
                };

                // First let's rebuild an access / refresh pair

                StoredAuthenticationState savedState = persistedLoginState;

                DPoPAccessCredentials restoredCredential = new(
                    service: persistedLoginState.Service,
                    accessToken: persistedLoginState.AccessToken,
                    refreshToken: persistedLoginState.RefreshToken,
                    dPoPProofKey: persistedLoginState.DPoPProofKey ?? throw new InvalidOperationException("The saved DPoP proof key is missing."),
                    dPoPNonce: persistedLoginState.DPoPNonce ?? throw new InvalidOperationException("The saved DPoP nonce is missing."),
                    did: persistedLoginState.Did,
                    expiresOn: persistedLoginState.ExpiresOn)
                {
                    OAuthClientId = persistedLoginState.OAuthClientId,
                    RequestedScope = persistedLoginState.RequestedScope,
                    GrantedScope = persistedLoginState.GrantedScope,
                    ClientSigningKeyId = persistedLoginState.ClientSigningKeyId,
                    DPoPNonces = persistedLoginState.DPoPNonces
                };

                if (!(await agent.RefreshCredentials(restoredCredential, cancellationToken: cancellationToken)).Succeeded || !agent.HasCredentials)
                {
                    Console.WriteLine("❌\tRestore failed for access/refresh pair");
                    return -1;
                }

                Console.WriteLine("✔\tRestore succeeded for access/refresh pair");

                if (persistedLoginState.Equals(savedState))
                {
                    Console.WriteLine("❌\tPersisted state did not change.");
                    return -1;
                }

                DPoPRefreshCredential refreshOnlyCredential = new(
                    service: persistedLoginState.Service,
                    refreshToken: persistedLoginState.RefreshToken,
                    dPoPProofKey: persistedLoginState.DPoPProofKey ?? throw new InvalidOperationException("The saved DPoP proof key is missing."),
                    dPoPNonce: persistedLoginState.DPoPNonce ?? throw new InvalidOperationException("The saved DPoP nonce is missing."))
                {
                    OAuthClientId = persistedLoginState.OAuthClientId,
                    RequestedScope = persistedLoginState.RequestedScope,
                    ClientSigningKeyId = persistedLoginState.ClientSigningKeyId,
                    DPoPNonces = persistedLoginState.DPoPNonces
                };

                if (!(await agent.RefreshCredentials(refreshOnlyCredential, expectedDid: persistedLoginState.Did, cancellationToken: cancellationToken)).Succeeded || !agent.HasCredentials)
                {
                    Console.WriteLine("❌\tRestore failed for refresh only");
                    return -1;
                }

                Console.WriteLine("✔\tRestore succeeded for refresh only");
            }

        }

        return 0;
    }
}

/// <summary>
/// An in-memory store for session information.
/// </summary>
sealed record StoredAuthenticationState
{
    /// <summary>
    /// Captures the session metadata needed to reconstruct credentials.
    /// </summary>
    /// <param name="did">The authenticated account.</param>
    /// <param name="credentials">The credentials to capture.</param>
    public StoredAuthenticationState(Did did, AccessCredentials credentials)
    {
        Did = did;
        AccessToken = credentials.AccessToken;
        AuthenticationType = credentials.AuthenticationType;
        RefreshToken = credentials.RefreshToken;
        Service = credentials.Service;
        ExpiresOn = credentials.ExpiresOn;

        if (credentials is DPoPAccessCredentials dPoPCredentials)
        {
            DPoPProofKey = dPoPCredentials.DPoPProofKey;
            DPoPNonce = dPoPCredentials.DPoPNonce;
            DPoPNonces = dPoPCredentials.DPoPNonces;
            OAuthClientId = dPoPCredentials.OAuthClientId;
            RequestedScope = dPoPCredentials.RequestedScope;
            GrantedScope = dPoPCredentials.GrantedScope;
            ClientSigningKeyId = dPoPCredentials.ClientSigningKeyId;
        }
    }

    /// <summary>
    /// Gets the <see cref="Did"/> the tokens belong to.
    /// </summary>
    public Did Did { get; }

    /// <summary>
    /// Gets the access token.
    /// </summary>
    public string AccessToken { get; }

    /// <summary>
    /// Gets the type of authentication.
    /// </summary>
    public AuthenticationType AuthenticationType { get; }

    /// <summary>
    /// Gets the refresh token used to update the access token.
    /// </summary>
    public string RefreshToken { get; }

    /// <summary>
    /// Gets the <see cref="Uri"/> of the service that issued the tokens.
    /// </summary>
    public Uri Service { get; }

    /// <summary>
    /// Gets the access-token expiry supplied by the server, or <see cref="DateTimeOffset.MaxValue"/> if unknown.
    /// </summary>
    public DateTimeOffset ExpiresOn { get; }

    /// <summary>
    /// Gets the DPoP proof key, if OAuth authentication was used.
    /// </summary>
    public string? DPoPProofKey { get; }

    /// <summary>
    /// Gets the service's DPoP nonce, if OAuth authentication was used.
    /// </summary>
    public string? DPoPNonce { get; }

    /// <summary>
    /// Gets the captured DPoP nonces keyed by origin.
    /// </summary>
    public IReadOnlyDictionary<string, string> DPoPNonces { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// Gets the OAuth client identifier, if known.
    /// </summary>
    public string? OAuthClientId { get; }

    /// <summary>
    /// Gets the originally requested OAuth scope, if known.
    /// </summary>
    public string? RequestedScope { get; }

    /// <summary>
    /// Gets the OAuth scope granted by the server, if known.
    /// </summary>
    public string? GrantedScope { get; }

    /// <summary>
    /// Gets the client signing-key identifier, if known.
    /// </summary>
    public string? ClientSigningKeyId { get; }

    /// <summary>
    /// Prevents credential values from being written when the state is formatted.
    /// </summary>
    /// <returns>A redacted representation.</returns>
    public override string ToString() => "[REDACTED]";
}
