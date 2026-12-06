// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.Bluesky.Chat.Actor;

#pragma warning disable IDE0130
namespace idunno.Bluesky.Chat;
#pragma warning restore IDE0130

/// <summary>
/// Base record for chat log message entries, which also includes the profiles referred to in the message.
/// </summary>
public abstract record MessageRelatedProfilesLogBase : MessageLogBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MessageRelatedProfilesLogBase"/> class.
    /// </summary>
    /// <param name="conversationId">The conversation identifier.</param>
    /// <param name="revision">The conversation revision.</param>
    /// <param name="message">A <see cref="MessageViewBase">view</see> over the message the log entry refers to.</param>
    /// <param name="relatedProfiles">The optional profiles referenced by the message.</param>
    /// <exception cref="ArgumentNullException"><paramref name="conversationId"/>, <paramref name="revision"/> or <paramref name="message"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="relatedProfiles"/> contains a <see langword="null"/> entry.</exception>
    private protected MessageRelatedProfilesLogBase(string conversationId, string revision, MessageViewBase message, IReadOnlyCollection<ProfileViewBasic>? relatedProfiles)
        : base(conversationId, revision, message)
    {
        RelatedProfiles = relatedProfiles ?? [];
    }

    /// <summary>
    /// Gets Profiles referred to in the system message.
    /// </summary>
    /// <exception cref="ArgumentNullException">The collection is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The collection contains a <see langword="null"/> entry.</exception>
    public IReadOnlyCollection<ProfileViewBasic> RelatedProfiles
    {
        get;
        init => field = ChatCollection.Copy(value);
    } = null!;
}
