// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.AtProto.Repo;
using idunno.Bluesky.Labeler.Moderation;

namespace idunno.Bluesky.Labeler.Cli;

internal static partial class Program
{
    private const int MaximumDeclarationFileBytes = 1024 * 1024;

    /// <summary>Creates commands for publishing a labeler declaration without Xenon moderation.</summary>
    private static Command CreateDeclarationCommand()
    {
        Command command = new("declaration", "Publish the labeler's app.bsky.labeler.service declaration without Xenon moderation.");
        command.Subcommands.Add(CreateDeclarationPublishCommand());
        return command;
    }

    /// <summary>Creates the create-only declaration publication command.</summary>
    private static Command CreateDeclarationPublishCommand()
    {
        Command command = new("publish", "Create the labeler declaration from a JSON file. Never replaces an existing declaration.");
        Option<string> handle = new("--account-handle") { Description = "The labeler account that owns the declaration.", Required = true };
        Option<string> clientId = new("--oauth-client-id") { Description = "The labeler host's HTTPS native OAuth client metadata URL.", Required = true };
        Option<FileInfo> file = new("--file") { Description = "The declaration JSON file prepared by the setup wizard.", Required = true };
        Option<bool> yes = new("--yes") { Description = "Confirm without an interactive prompt." };
        Option<bool> rememberMe = AddRememberMeOption(command);
        command.Options.Add(handle);
        command.Options.Add(clientId);
        command.Options.Add(file);
        command.Options.Add(yes);
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            string? account = parseResult.GetValue(handle);
            string? metadata = parseResult.GetValue(clientId);
            if (account is null ||
                !Handle.TryParse(account.TrimStart('@'), out Handle? parsedHandle) ||
                !Uri.TryCreate(metadata, UriKind.Absolute, out Uri? metadataUri) ||
                metadataUri.Scheme != Uri.UriSchemeHttps ||
                !string.IsNullOrEmpty(metadataUri.UserInfo) ||
                !string.IsNullOrEmpty(metadataUri.Query) ||
                !string.IsNullOrEmpty(metadataUri.Fragment))
            {
                await Console.Error.WriteLineAsync("✖   Supply a valid labeler handle and HTTPS native OAuth metadata URL.").ConfigureAwait(false);
                return 2;
            }

            LabelPolicyDefinition? declaration = await ReadDeclarationFileAsync(parseResult.GetValue(file), cancellationToken).ConfigureAwait(false);
            if (declaration is null)
            {
                return 2;
            }

            if (!await ConfirmAsync(parseResult.GetValue(yes), $"Create the labeler declaration for '{parsedHandle}'?", cancellationToken).ConfigureAwait(false))
            {
                return 2;
            }

            return await PublishDeclarationAsync(
                handle: parsedHandle,
                clientId: metadataUri,
                declaration: declaration,
                rememberMe: parseResult.GetValue(rememberMe),
                cancellationToken: cancellationToken).ConfigureAwait(false);
        });
        return command;
    }

    /// <summary>Reads and validates a bounded declaration file with the rules Xenon applies to policy declarations.</summary>
    /// <param name="file">The declaration file.</param>
    /// <param name="cancellationToken">A token to cancel reading.</param>
    /// <returns>The validated declaration, or <see langword="null"/> after reporting why the file was rejected.</returns>
    internal static async Task<LabelPolicyDefinition?> ReadDeclarationFileAsync(FileInfo? file, CancellationToken cancellationToken)
    {
        if (file is null || !file.Exists || file.Length > MaximumDeclarationFileBytes)
        {
            await Console.Error.WriteLineAsync("✖   The declaration file does not exist or exceeds 1 MiB.").ConfigureAwait(false);
            return null;
        }

        try
        {
            byte[] content = await File.ReadAllBytesAsync(file.FullName, cancellationToken).ConfigureAwait(false);
            using JsonDocument document = JsonDocument.Parse(content);
            return new LabelPolicyDefinition(
                version: "declaration",
                declaration: document.RootElement,
                allowAccounts: false,
                allowRecords: false,
                rules: "Declaration publication.");
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            await Console.Error.WriteLineAsync($"✖   The declaration file is not a valid labeler declaration: {exception.Message}").ConfigureAwait(false);
            return null;
        }
    }

    /// <summary>Signs in as the labeler account and creates its declaration, never replacing an existing record.</summary>
    private static async Task<int> PublishDeclarationAsync(
        Handle handle,
        Uri clientId,
        LabelPolicyDefinition declaration,
        bool rememberMe,
        CancellationToken cancellationToken)
    {
        OAuthOptions oauth = CreatePolicyOAuthOptions(clientId, create: true);
        CliSignInLifetime signInLifetime = new();
        await using ConfiguredAsyncDisposable signInCleanup = signInLifetime.ConfigureAwait(false);
        using AtProtoAgent labeler = new(new Uri(DefaultPds), new AtProtoAgentOptions { OAuthOptions = oauth });
        if (!await SignInAsync(
            agent: labeler,
            handle: handle,
            options: oauth,
            purpose: "Labeler-account authority to create app.bsky.labeler.service/self. This is separate from administrator sign-in.",
            rememberMe: rememberMe,
            labelerOrigin: null,
            lifetime: signInLifetime,
            cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            return 4;
        }

        JsonNode? intended = JsonNode.Parse(declaration.DeclarationJson);
        AtProtoHttpResult<AtProtoRepositoryRecord> existing = await labeler.GetRawRecord(
            repo: labeler.Did!, collection: new("app.bsky.labeler.service"), rKey: new("self"),
            cid: null, service: labeler.Service, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (existing.Succeeded)
        {
            if (JsonNode.DeepEquals(existing.Result.Value, intended))
            {
                await Console.Out.WriteLineAsync("✅  The labeler declaration is already published.").ConfigureAwait(false);
                return 0;
            }

            await Console.Error.WriteLineAsync("✖   A different labeler declaration already exists. This command never replaces one. If you use Xenon moderation, publish changes with the policy commands.").ConfigureAwait(false);
            return 5;
        }

        if (existing.AtErrorDetail?.Error != "RecordNotFound")
        {
            await Console.Error.WriteLineAsync($"✖   The existing declaration could not be read ({(int)existing.StatusCode}). No PDS write was attempted.").ConfigureAwait(false);
            return 5;
        }

        (bool succeeded, System.Net.HttpStatusCode status, string? error) = await WritePolicyRecordAsync(
            labeler: labeler, policy: declaration, previousCid: null, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!succeeded)
        {
            await Console.Error.WriteLineAsync($"✖   The declaration was not created ({(int)status}, {error ?? "no AT error"}). Run the command again to check whether it was published.").ConfigureAwait(false);
            return 5;
        }

        AtProtoHttpResult<AtProtoRepositoryRecord> published = await labeler.GetRawRecord(
            repo: labeler.Did!, collection: new("app.bsky.labeler.service"), rKey: new("self"),
            cid: null, service: labeler.Service, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!published.Succeeded || !JsonNode.DeepEquals(published.Result.Value, intended))
        {
            await Console.Error.WriteLineAsync("⚠   The declaration was created, but reading it back did not confirm the expected content. Run the command again to check it.").ConfigureAwait(false);
            return 5;
        }

        await Console.Out.WriteLineAsync("✅  The labeler declaration is published.").ConfigureAwait(false);
        return 0;
    }
}
