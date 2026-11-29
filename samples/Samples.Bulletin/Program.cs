// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.
//
// Bulletin is an app for sharing posts on a board: https://bulletin.my/
// Its source code is at https://github.com/bluesky-social/bulletin
// To get an alpha account, follow https://atproto.com/blog/atproto-spaces-alpha#a-hosted-pds-for-experimenting

#pragma warning disable BSKYSpaces // Spaces are experimental.

using System.CommandLine;
using System.Text.Json;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.AtProto.OAuthCallback;
using idunno.AtProto.Repo;
using idunno.AtProto.Space;

using Samples.Common;

namespace Samples.Bulletin;

/// <summary>
/// Lists existing posts, then creates and removes a post on the signed-in user's Bulletin board.
/// </summary>
internal static class Program
{
    /// <summary>
    /// Reads the account handle and starts the sample.
    /// </summary>
    /// <param name="args">The command-line arguments.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> Main(string[] args)
    {
        int sampleExitCode = 0;
        ParseResult parser = Helpers.ConfigureCommandLine(
            args,
            "List, create and remove Bulletin posts",
            async (handle, proxyUri, cancellationToken) =>
            {
                sampleExitCode = await Run(handle, proxyUri, cancellationToken);
            });

        int parserExitCode = await parser.InvokeAsync();
        return parserExitCode == 0 ? sampleExitCode : parserExitCode;
    }

    /// <summary>
    /// Signs in, lists existing posts, creates a post, and removes it when the user presses Enter.
    /// </summary>
    /// <param name="handle">The account handle.</param>
    /// <param name="proxyUri">An optional proxy address.</param>
    /// <param name="cancellationToken">A token that can cancel the sample.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> Run(string? handle, Uri? proxyUri, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(handle);

        handle = "blowdart.spaces-alpha.bsky.network";

        Nsid boardType = new("my.bulletin.board");
        Nsid postCollection = new("my.bulletin.post");

        // Ask to read your board and add and remove posts.
        string spaceScope = SpaceScopeBuilder.ForSpaceType(boardType)
            .WithSpaceKey("self")
            .WithCollections(postCollection)
            .WithActions(SpaceScopeActions.Read | SpaceScopeActions.Create | SpaceScopeActions.Delete)
            .Build();

        using AtProtoAgent agent = new(new AtProtoAgentOptions
        {
            HttpClientOptions = new HttpClientOptions { ProxyUri = proxyUri },
            OAuthOptions = new OAuthOptions
            {
                ClientId = "http://localhost",
                Scopes = ["atproto", spaceScope]
            }
        });

        // Sign in with your alpha account in a browser.
        OAuthClient client = agent.CreateOAuthClient();
        string callbackData;
        await using (CallbackServer callback = await CallbackServer.CreateAsync(cancellationToken: cancellationToken))
        {
            Uri loginUri = await agent.BuildOAuth2LoginUri(
                oAuthClient: client,
                handle: handle,
                returnUri: callback.Uri,
                cancellationToken: cancellationToken);

            Console.WriteLine($"Sign in at {loginUri}");
            OAuthClient.OpenBrowser(loginUri);
            callbackData = await callback.WaitForCallbackAsync(cancellationToken: cancellationToken);
        }

        if (string.IsNullOrEmpty(callbackData) ||
            !await agent.ProcessOAuth2LoginResponse(client, callbackData, cancellationToken) ||
            !agent.IsAuthenticated)
        {
            Console.Error.WriteLine("Could not sign in.");
            return 1;
        }

        try
        {
            // Check that you already have a Bulletin board.
            Did did = agent.Credentials.Did;
            SpaceAtUri board = new(did, boardType, "self");
            AtProtoHttpResult<SpaceDescription> boardResult = await agent.GetSpace(board, cancellationToken: cancellationToken);
            if (!boardResult.Succeeded)
            {
                Console.Error.WriteLine($"Could not open your Bulletin board ({boardResult.StatusCode}): {boardResult.AtErrorDetail?.Message}");
                Console.Error.WriteLine("Open Bulletin and create a board before running this sample.");
                return 1;
            }

            // Show the posts already on your board.
            if (!await ShowBoardPosts(
                agent: agent,
                board: board,
                postCollection: postCollection,
                cancellationToken: cancellationToken))
            {
                return 1;
            }

            // Add a post with the current local date and time.
            DateTimeOffset now = DateTimeOffset.Now;
            BulletinPost post = new($"Created by idunno.AtProto on {now:G}", now);
            JsonSerializerOptions jsonOptions = AtProtoJsonSerializerOptions.Create(
                options => options.TypeInfoResolverChain.Insert(0, BulletinJsonContext.Default));
            RecordKey recordKey = TimestampIdentifier.Next();
            SpaceAtUri postUri = new(
                spaceDid: did,
                spaceType: boardType,
                spaceKey: "self",
                authorDid: did,
                collection: postCollection,
                recordKey: recordKey);

            Console.WriteLine($"Post reference: {postUri}");
            AtProtoHttpResult<CreateRecordResult> createResult = await agent.CreateSpaceRecord(
                space: board,
                record: post,
                jsonSerializerOptions: jsonOptions,
                collection: postCollection,
                rkey: recordKey,
                validate: false,
                cancellationToken: cancellationToken);

            if (!createResult.Succeeded)
            {
                Console.Error.WriteLine($"Could not create the post ({createResult.StatusCode}): {createResult.AtErrorDetail?.Message}");
                Console.Error.WriteLine($"If the request reached the server, check {postUri}.");
                return 1;
            }

            if (createResult.Result.Uri != postUri)
            {
                Console.Error.WriteLine($"The server returned a different post reference: {createResult.Result.Uri}");
                Console.Error.WriteLine($"No post was deleted. Check {postUri} and the returned reference.");
                return 1;
            }

            Console.WriteLine("Post created. Press Enter to delete it.");
            if (await Console.In.ReadLineAsync(cancellationToken) is null)
            {
                Console.Error.WriteLine($"No input was received. The post remains at {postUri}.");
                return 1;
            }

            // Remove only the post this sample created.
            AtProtoHttpResult<DeleteResult> deleteResult = await agent.DeleteSpaceRecord(
                space: board,
                collection: postCollection,
                rkey: recordKey,
                cancellationToken: cancellationToken);

            if (!deleteResult.Succeeded)
            {
                Console.Error.WriteLine($"Could not delete the post ({deleteResult.StatusCode}): {deleteResult.AtErrorDetail?.Message}");
                Console.Error.WriteLine($"The post may remain at {postUri}.");
                return 1;
            }

            Console.WriteLine("Post deleted.");
            return 0;
        }
        finally
        {
            // Sign out even if something went wrong.
            await agent.Logout(cancellationToken: CancellationToken.None);
        }
    }

    /// <summary>
    /// Obtains read access and lists posts from each repository contributing to the board.
    /// </summary>
    /// <param name="agent">The signed-in account agent.</param>
    /// <param name="board">The board's space reference.</param>
    /// <param name="postCollection">The Bulletin post collection.</param>
    /// <param name="cancellationToken">A token that can cancel the operation.</param>
    /// <returns><see langword="true"/> if every listing succeeds; otherwise, <see langword="false"/>.</returns>
    private static async Task<bool> ShowBoardPosts(
        AtProtoAgent agent,
        SpaceAtUri board,
        Nsid postCollection,
        CancellationToken cancellationToken)
    {
        await using SpaceSession session = agent.BeginSpaceSession(board);

        // Find everyone who has contributed to the board.
        HashSet<Did> writers = [];
        string? writerCursor = null;
        do
        {
            AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>> writersResult = await session.ListWriters(
                cursor: writerCursor,
                cancellationToken: cancellationToken);
            if (!writersResult.Succeeded)
            {
                Console.Error.WriteLine($"Could not list board contributors ({writersResult.StatusCode}): {writersResult.AtErrorDetail?.Message}");
                return false;
            }

            foreach (SpaceWriterUpdate update in writersResult.Result)
            {
                switch (update)
                {
                    case SpaceRepoWrite:
                        writers.Add(update.Repo);
                        break;

                    case SpaceRepoRemoved:
                        writers.Remove(update.Repo);
                        break;
                }
            }

            writerCursor = writersResult.Result.Cursor;
        }
        while (writerCursor is not null);

        // Read each contributor's posts, including your own.
        Console.WriteLine("Existing Bulletin posts:");
        bool hasPosts = false;
        foreach (Did writer in writers)
        {
            string? recordCursor = null;
            do
            {
                AtProtoHttpResult<PagedReadOnlyCollection<AtProtoRepositoryRecord>> recordsResult = await session.ListRecords(
                    repo: writer,
                    collection: postCollection,
                    cursor: recordCursor,
                    cancellationToken: cancellationToken);
                if (!recordsResult.Succeeded)
                {
                    Console.Error.WriteLine($"Could not list posts from {writer} ({recordsResult.StatusCode}): {recordsResult.AtErrorDetail?.Message}");
                    return false;
                }

                foreach (AtProtoRepositoryRecord record in recordsResult.Result)
                {
                    if (record.Value is null)
                    {
                        Console.Error.WriteLine($"The server returned no value for {record.Uri}.");
                        return false;
                    }

                    Console.WriteLine(record.Uri);
                    Console.WriteLine(record.Value.ToJsonString());
                    hasPosts = true;
                }

                recordCursor = recordsResult.Result.Cursor;
            }
            while (recordCursor is not null);
        }

        if (!hasPosts)
        {
            Console.WriteLine("No posts on your board.");
        }

        return true;
    }
}
