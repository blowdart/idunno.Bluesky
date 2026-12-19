// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto;
using idunno.Bluesky.Feed;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.Bluesky;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>Indicates that a proposed post edit changes fields or values the AppView does not permit.</summary>
public sealed class InvalidPostEditError : BlueskyError
{
    internal const string ErrorTitle = "InvalidPostEdit";

    /// <summary>Initializes an error that preserves details about the rejected edit.</summary>
    /// <param name="detail">The original error details.</param>
    /// <exception cref="ArgumentNullException"><paramref name="detail"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="detail"/> does not describe this error.</exception>
    public InvalidPostEditError(AtErrorDetail detail) : base(detail)
    {
        if (detail.Error != ErrorTitle)
        {
            throw new ArgumentException($"The error title must be '{ErrorTitle}'.", nameof(detail));
        }
    }
}

/// <summary>Indicates that the post is past its edit deadline.</summary>
public sealed class PostEditWindowExpiredError : BlueskyError
{
    internal const string ErrorTitle = "PostEditWindowExpired";

    /// <summary>Initializes an error for an expired edit window.</summary>
    /// <param name="detail">The original error details.</param>
    /// <exception cref="ArgumentNullException"><paramref name="detail"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="detail"/> does not describe this error.</exception>
    public PostEditWindowExpiredError(AtErrorDetail detail) : base(detail)
    {
        if (detail.Error != ErrorTitle)
        {
            throw new ArgumentException($"The error title must be '{ErrorTitle}'.", nameof(detail));
        }
    }
}

/// <summary>Indicates that the AppView already indexed an edit to the post.</summary>
public sealed class PostEditLimitReachedError : BlueskyError
{
    internal const string ErrorTitle = "PostEditLimitReached";

    /// <summary>Initializes an error for an already edited post.</summary>
    /// <param name="detail">The original error details.</param>
    /// <exception cref="ArgumentNullException"><paramref name="detail"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="detail"/> does not describe this error.</exception>
    public PostEditLimitReachedError(AtErrorDetail detail) : base(detail)
    {
        if (detail.Error != ErrorTitle)
        {
            throw new ArgumentException($"The error title must be '{ErrorTitle}'.", nameof(detail));
        }
    }
}

/// <summary>Indicates that the SDK could not verify a post's editability from the AppView.</summary>
public sealed class PostEditStateUnknownError : BlueskyError
{
    internal const string ErrorTitle = "PostEditStateUnknown";

    /// <summary>Initializes an error without a known editability state.</summary>
    /// <param name="detail">The original error details.</param>
    /// <exception cref="ArgumentNullException"><paramref name="detail"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="detail"/> does not describe this error.</exception>
    public PostEditStateUnknownError(AtErrorDetail detail)
        : this(detail ?? throw new ArgumentNullException(nameof(detail)), PostEditabilityState.Unknown) { }

    /// <summary>Initializes an error with the state that prevented verification.</summary>
    internal PostEditStateUnknownError(AtErrorDetail detail, PostEditabilityState state) : base(detail)
    {
        if (detail.Error != ErrorTitle)
        {
            throw new ArgumentException($"The error title must be '{ErrorTitle}'.", nameof(detail));
        }

        State = state;
    }

    /// <summary>Gets the state that prevented verification.</summary>
    public PostEditabilityState State { get; }
}
