// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.Bluesky.Feed;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Describes whether a post can be edited at the time it was checked.
/// </summary>
public enum PostEditabilityState
{
    /// <summary>The post has not been edited and its edit window is open.</summary>
    Editable,
    /// <summary>The AppView has indexed an edit.</summary>
    AlreadyEdited,
    /// <summary>The edit window has expired.</summary>
    WindowExpired,
    /// <summary>The AppView did not return the post.</summary>
    NotIndexed,
    /// <summary>The AppView and repository disagree on the current record CID.</summary>
    CidMismatch,
    /// <summary>The repository does not contain the post.</summary>
    NotFound,
    /// <summary>The editability of the post could not be determined.</summary>
    Unknown,
    /// <summary>The AppView deadline is open, but the verified-write safety allowance has been reached.</summary>
    InsufficientTime = 7
}

/// <summary>
/// Describes a point-in-time comparison of a post's repository and AppView records.
/// </summary>
public sealed class PostEditStatus
{
    /// <summary>Initializes a snapshot from the repository CID and the corresponding AppView lookup.</summary>
    internal PostEditStatus(AtUri uri, PostEditabilityState state, Cid? recordCid, PostView? view, DateTimeOffset serverTime)
    {
        Uri = uri;
        State = state;
        RecordCid = recordCid;
        AppViewCid = view?.Cid;
        IndexedAt = view?.IndexedAt;
        EditedAt = view?.EditedAt;
        ServerTime = serverTime;
        EditDeadline = view?.IndexedAt.AddMinutes(5);
    }

    /// <summary>Gets the URI of the post.</summary>
    public AtUri Uri { get; }
    /// <summary>Gets the observed editability of the post.</summary>
    public PostEditabilityState State { get; }
    /// <summary>Gets the current repository CID, if available.</summary>
    public Cid? RecordCid { get; }
    /// <summary>Gets the CID reported by the AppView, if available.</summary>
    public Cid? AppViewCid { get; }
    /// <summary>Gets the time the AppView first indexed the post, if available.</summary>
    public DateTimeOffset? IndexedAt { get; }
    /// <summary>Gets the time the AppView indexed an edit, if available.</summary>
    public DateTimeOffset? EditedAt { get; }
    /// <summary>Gets the AppView deadline, if available. Indexing delays can prevent an edit sent before it from being accepted.</summary>
    public DateTimeOffset? EditDeadline { get; }
    /// <summary>Gets the time used to evaluate the deadline.</summary>
    public DateTimeOffset ServerTime { get; }
    /// <summary>Gets the time remaining at evaluation while the AppView deadline is open.</summary>
    public TimeSpan? TimeRemaining =>
        State is PostEditabilityState.Editable or PostEditabilityState.InsufficientTime
            ? EditDeadline - ServerTime
            : null;
}
