// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto;
using idunno.Bluesky;
using idunno.Bluesky.Embed;

using Microsoft.Extensions.Logging;

using Samples.Common;

namespace Samples.EmbeddedCard;

public sealed class Program
{
    static async Task<int> Main(string[] args)
    {
        // Necessary to render emojis.
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        var parser = Helpers.ConfigureCommandLine(
            args,
            "BlueskyAgent Embedded Card Sample",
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
        using (ILoggerFactory? loggerFactory = Helpers.ConfigureConsoleLogging(LogLevel.Debug))

        // Create a new BlueskyAgent
        using (var agent = new BlueskyAgent(
          new BlueskyAgentOptions()
          {
              LoggerFactory = loggerFactory,

              HttpClientOptions = new HttpClientOptions()
              {
                  ProxyUri = proxyUri
              }
          }))
        {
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

            Uri pageUri = new("https://en.wikipedia.org/wiki/Baked_beans");
            OpenGraphEmbeddedCardGenerator openGraphCardGenerator = agent.CreateOpenGraphEmbeddedCardGenerator();

            // Embed with a PostBuilder
            var postBuilder = new PostBuilder("PostBuilder OpenCard Test");
            var openGraphCard = await openGraphCardGenerator.Generate(pageUri, cancellationToken);
            if (openGraphCard is not null)
            {
                postBuilder.WithEmbed(openGraphCard);
            }

            var postBuilderResult = await agent.Post(postBuilder, cancellationToken: cancellationToken);

            // Post an embedded card directly. Embedded card posts don't require post text.
            var post = new Post("Post OpenCard Test", embeddedRecord: openGraphCard);
            var postResult = await agent.Post(post, cancellationToken: cancellationToken);

            if (postBuilderResult.Succeeded)
            {
                await agent.DeletePost(Helpers.GetRequiredStrongReference(postBuilderResult.Result), cancellationToken: cancellationToken);
            }

            if (postResult.Succeeded)
            {
                await agent.DeletePost(Helpers.GetRequiredStrongReference(postResult.Result), cancellationToken: cancellationToken);
            }
        }
        return;
    }
}