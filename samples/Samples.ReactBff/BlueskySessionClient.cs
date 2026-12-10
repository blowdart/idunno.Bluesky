// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto;
using idunno.AtProto.Repo;
using idunno.Bluesky;

namespace Samples.ReactBff;

internal interface ISessionClient : IDisposable
{
    string Did { get; }
    bool HasCredentials { get; }
    DateTimeOffset TokenExpiresAt { get; }
    /// <summary>
    /// Refreshes the credentials and returns their outcome without exposing tokens.
    /// </summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The refresh status and any error code.</returns>
    Task<(CredentialRefreshStatus Status, string? Error)> RefreshAsync(CancellationToken cancellationToken);
    Task<TimelineResponse> GetTimelineAsync(CancellationToken cancellationToken);
    Task<StrongReference> CreatePostAsync(string text, CancellationToken cancellationToken);
    Task DeletePostAsync(StrongReference post, CancellationToken cancellationToken);
    Task LogoutAsync(CancellationToken cancellationToken);
}

internal sealed class BlueskySessionClient(BlueskyAgent agent) : ISessionClient
{
    public string Did => agent.Did!.Value;
    public bool HasCredentials => agent.HasCredentials;
    public DateTimeOffset TokenExpiresAt => agent.Credentials!.ExpiresOn;

    public async Task<(CredentialRefreshStatus Status, string? Error)> RefreshAsync(CancellationToken cancellationToken)
    {
        CredentialRefreshResult result = await agent.RefreshCredentials(cancellationToken: cancellationToken);

        return (result.Status, result.Error?.Error);
    }

    public async Task<TimelineResponse> GetTimelineAsync(CancellationToken cancellationToken)
    {
        var result = await agent.GetTimeline(limit: 20, cancellationToken: cancellationToken);
        if (!result.Succeeded)
        {
            throw UpstreamFailure("Timeline retrieval", (int)result.StatusCode, result.CredentialRefresh);
        }

        return new TimelineResponse([.. result.Result.Select(entry => new TimelinePost(
            entry.Post.Uri.ToString(),
            entry.Post.Author.Handle.ToString(),
            entry.Post.Record.Text ?? string.Empty))]);
    }

    public async Task<StrongReference> CreatePostAsync(string text, CancellationToken cancellationToken)
    {
        var result = await agent.Post(text, extractFacets: false, cancellationToken: cancellationToken);
        if (!result.Succeeded)
        {
            throw UpstreamFailure("Post creation (check your account before retrying)", (int)result.StatusCode, result.CredentialRefresh);
        }

        return result.Result.StrongReference
            ?? throw new InvalidOperationException("The server omitted the optional write result, so the created post cannot be referenced.");
    }

    public async Task DeletePostAsync(StrongReference post, CancellationToken cancellationToken)
    {
        var result = await agent.DeletePost(post, cancellationToken: cancellationToken);
        if (!result.Succeeded)
        {
            throw UpstreamFailure("Post deletion", (int)result.StatusCode, result.CredentialRefresh);
        }
    }

    public Task LogoutAsync(CancellationToken cancellationToken) => agent.Logout(cancellationToken);
    public void Dispose() => agent.Dispose();

    /// <summary>
    /// Describes an upstream failure and its refresh outcome without repeating the original request.
    /// </summary>
    /// <param name="operation">The name of the failed operation.</param>
    /// <param name="status">The upstream HTTP status.</param>
    /// <param name="refresh">The response-triggered refresh outcome, if any.</param>
    /// <returns>A sanitized error carrying the refresh classification.</returns>
    private static BffException UpstreamFailure(string operation, int status, CredentialRefreshResult? refresh)
    {
        string refreshMessage = refresh?.Status switch
        {
            CredentialRefreshStatus.Succeeded => " Credentials were refreshed; the request was not repeated.",
            CredentialRefreshStatus.NotSent => " Credential refresh was not sent.",
            CredentialRefreshStatus.OutcomeUnknown => " The credential refresh outcome is unknown.",
            CredentialRefreshStatus.Rejected => " Credential refresh was rejected.",
            CredentialRefreshStatus.InvalidResponse => " The credential refresh response was unusable.",
            CredentialRefreshStatus.Superseded => " The credential refresh was superseded.",
            null => string.Empty,
            _ => " Credential refresh failed."
        };

        return new BffException(
            statusCode: StatusCodes.Status502BadGateway,
            message: $"{operation} failed (upstream HTTP {status}).{refreshMessage}",
            refreshStatus: refresh?.Status,
            refreshError: refresh?.Error?.Error);
    }
}
