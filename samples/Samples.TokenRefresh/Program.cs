// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Cryptography;
using System.Text;

using idunno.AtProto;
using idunno.Bluesky;

using Microsoft.Extensions.Logging;

using Samples.Common;

namespace Samples.TokenRefresh;

public sealed class Program
{
    static async Task<int> Main(string[] args)
    {
        // Necessary to render emojis.
        Console.OutputEncoding = Encoding.UTF8;

        var parser = Helpers.ConfigureCommandLine(
            args,
            "BlueskyAgent Token Refresh Demonstration",
            PerformOperations);

        return await parser.InvokeAsync();
    }

    static async Task PerformOperations(string? handle, string? password, string? authCode, Uri? proxyUri, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(handle);
        ArgumentException.ThrowIfNullOrEmpty(password);

        // Uncomment the next line to route all requests through Fiddler Everywhere
        // proxyUri = new Uri("http://localhost:8866");

        // Uncomment the next line to route all requests  through Fiddler Classic
        // proxyUri = new Uri("http://localhost:8888");

        // Change the log level in the ConfigureConsoleLogging() to enable logging
        using (ILoggerFactory? loggerFactory = Helpers.ConfigureConsoleLogging(LogLevel.Error))

        // Create a new BlueskyAgent
        using (var agent = new BlueskyAgent(
            options: new BlueskyAgentOptions()
            {
                LoggerFactory = loggerFactory,
                CredentialRefreshFallbackInterval = TimeSpan.FromMinutes(15),

                HttpClientOptions = new HttpClientOptions()
                {
                    ProxyUri = proxyUri
                },
            }))
        {
            agent.Authenticated += (sender, e) =>
            {
                Console.WriteLine($"EVENT: {e.AccessCredentials.Did} authenticated on {e.AccessCredentials.Service}");
            };

            agent.CredentialsUpdatedAsync = (e, cancellationToken) =>
            {
                Console.WriteLine($"EVENT: Credentials updated for : {e.Did}");

                return Task.CompletedTask;
            };

            agent.Unauthenticated += (sender, e) =>
            {
                Console.WriteLine($"EVENT: {e.Did} unauthenticated on {e.Service}");
            };

            agent.TokenRefreshFailed += (sender, e) =>
            {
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


            // START-AUTHENTICATION
            var loginResult = await agent.Login(handle, password, authCode, cancellationToken: cancellationToken);
            if (!loginResult.Succeeded)
            {
                if (loginResult.AtErrorDetail is not null &&
                    string.Equals(loginResult.AtErrorDetail.Error!, "AuthFactorTokenRequired", StringComparison.OrdinalIgnoreCase))
                {
                    ConsoleColor oldColor = Console.ForegroundColor;

                    Console.ForegroundColor = ConsoleColor.Red;
                    Console.WriteLine("Login requires an authentication code.");
                    Console.WriteLine("Check your email and use --authCode to specify the authentication code.");
                    Console.ForegroundColor = oldColor;

                    return;
                }
                else
                {
                    ConsoleColor oldColor = Console.ForegroundColor;

                    Console.ForegroundColor = ConsoleColor.Red;
                    Console.WriteLine("Login failed.");
                    Console.ForegroundColor = oldColor;

                    if (loginResult.AtErrorDetail is not null)
                    {
                        Console.ForegroundColor = ConsoleColor.Red;

                        Console.WriteLine($"Server returned {loginResult.AtErrorDetail.Error} / {loginResult.AtErrorDetail.Message}");
                        Console.ForegroundColor = oldColor;

                        return;
                    }
                }
            }

            if (agent.HasCredentials)
            {
                Console.WriteLine($"Authenticated : Access token SHA256 {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(agent.Credentials.AccessToken)))}");

                CredentialRefreshResult refresh = await agent.RefreshCredentials(cancellationToken);
                if (!refresh.Succeeded || !agent.HasCredentials)
                {
                    Console.WriteLine($"Could not refresh credentials: {refresh.Status}.");
                    return;
                }

                Console.WriteLine($"Refreshed :     Access token SHA256 {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(agent.Credentials.AccessToken)))}");
                Console.WriteLine("Background refresh uses a 15-minute fallback when the expiry is unknown.");
                Console.WriteLine("Waiting for credential update events. Press Ctrl+C to exit.");
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    Console.WriteLine("Stopped waiting for credential updates.");
                }
            }
        }
    }
}