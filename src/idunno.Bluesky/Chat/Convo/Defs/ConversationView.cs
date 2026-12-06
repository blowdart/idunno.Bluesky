// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

using idunno.Bluesky.Actor;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.Bluesky.Chat;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Presents a view over a conversation.
/// </summary>
public sealed record ConversationView : ConversationViewBase
{
    /// <summary>
    /// Creates a new instance of <see cref="ConversationView"/>.
    /// </summary>
    /// <param name="id">The conversation identifier.</param>
    /// <param name="revision">The conversation revision.</param>
    /// <param name="members">The <see cref="ProfileViewBasic"/> of the members of the conversation.</param>
    /// <param name="lastMessage">A view over the last message in the conversation, if any.</param>
    /// <param name="lastReaction">A view of the last message and reaction to it in a conversation, if any.</param>
    /// <param name="muted">A flag indicating whether the conversation is muted.</param>
    /// <param name="unreadCount">A count of the number of unread messages in the conversation.</param>
    /// <param name="status">The status of the conversation. Known values are defined in <see cref="ConversationStatus"/>.</param>
    /// <param name="kind">The kind of conversation, if any.</param>
    /// <exception cref="ArgumentNullException"><paramref name="id"/>, <paramref name="revision"/> or <paramref name="members"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="members"/> contains a <see langword="null"/> entry.</exception>
    public ConversationView(
        string id,
        string revision,
        IReadOnlyCollection<Actor.ProfileViewBasic> members,
        MessageViewBase? lastMessage,
        MessageAndReactionView? lastReaction,
        bool muted,
        long unreadCount,
        string? status,
        ConversationKind? kind)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(revision);

        ArgumentNullException.ThrowIfNull(members);

        Id = id;
        Revision = revision;
        Members = members;
        LastMessage = lastMessage;
        LastReaction = lastReaction;
        Muted = muted;
        UnreadCount = unreadCount;
        Status = status;
        Kind = kind;
    }

    /// <summary>
    /// Creates a new instance of <see cref="ConversationView"/> for JSON deserialization.
    /// </summary>
    /// <remarks>
    /// <para>The serializer replaces the required-property placeholders and populates the init-only properties, including the
    /// open-union <see cref="LastReactionValue"/>.</para>
    /// </remarks>
    [JsonConstructor]
    internal ConversationView()
    {
        Id = string.Empty;
        Revision = string.Empty;
    }

    /// <summary>
    /// Creates a new instance of <see cref="ConversationView"/> from JSON, accepting any variant of the <c>lastReaction</c> open union.
    /// </summary>
    /// <param name="id">The conversation identifier.</param>
    /// <param name="revision">The conversation revision.</param>
    /// <param name="members">The <see cref="ProfileViewBasic"/> of the members of the conversation.</param>
    /// <param name="lastMessage">A view over the last message in the conversation, if any.</param>
    /// <param name="lastReactionValue">The last reaction union value, if any, which may be a variant this library does not recognize.</param>
    /// <param name="muted">A flag indicating whether the conversation is muted.</param>
    /// <param name="unreadCount">A count of the number of unread messages in the conversation.</param>
    /// <param name="status">The status of the conversation.</param>
    /// <param name="kind">The kind of conversation, if any.</param>
    /// <exception cref="ArgumentNullException"><paramref name="id"/>, <paramref name="revision"/> or <paramref name="members"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="members"/> contains a <see langword="null"/> entry.</exception>
    /// <remarks>
    /// <para>The parameter names bind to <see cref="LastReactionValue"/> rather than <see cref="LastReaction"/>, so unknown variants are not rejected
    /// by the narrower type of the public constructor.</para>
    /// </remarks>
    internal ConversationView(
        string id,
        string revision,
        IReadOnlyCollection<Actor.ProfileViewBasic> members,
        MessageViewBase? lastMessage,
        MessageAndReactionViewBase? lastReactionValue,
        bool muted,
        long unreadCount,
        string? status,
        ConversationKind? kind)
        : this(
            id: id,
            revision: revision,
            members: members,
            lastMessage: lastMessage,
            lastReaction: null,
            muted: muted,
            unreadCount: unreadCount,
            status: status,
            kind: kind)
    {
        LastReactionValue = lastReactionValue;
    }

    /// <summary>
    /// Gets the conversation identifier.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public string Id { get; init; }

    /// <summary>
    /// Gets the conversation revision.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    [JsonPropertyName("rev")]
    public string Revision { get; init; }

    /// <summary>
    /// Gets the <see cref="ProfileViewBasic"/> of the members of the conversation.
    /// For group convos, it will be a collection of important members (the first few members, the viewer,
    /// the member who added the viewer, the member who sent the last message, the member who sent the last reaction),
    /// but will not contain the full list of members. Use <see cref="BlueskyAgent.GetConversationMembers(string, int?, string?, CancellationToken)"/> to list all members.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when the value set is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The collection contains a <see langword="null"/> entry.</exception>
    /// <remarks>
    /// <para>
    /// The value supplied is copied, so later changes to the collection assigned are not reflected here.
    /// </para>
    /// </remarks>
    [JsonInclude]
    [JsonRequired]
    public IReadOnlyCollection<Actor.ProfileViewBasic> Members
    {
        get;

        init
        {
            ArgumentNullException.ThrowIfNull(value);

            field = ChatCollection.Copy(value);
        }
    } = null!;

    /// <summary>
    /// Gets a <see cref="MessageViewBase">view</see> over the last message in the conversation, if any.
    /// </summary>
    [JsonInclude]
    public MessageViewBase? LastMessage { get; init; }

    /// <summary>
    /// Gets a <see cref="MessageAndReactionView"/> of the last reaction to a conversation, if any.
    /// </summary>
    /// <remarks>
    /// <para>This is <see langword="null"/> when the last reaction is a variant this library does not recognize; use
    /// <see cref="LastReactionValue"/> to read it. Setting this property also sets <see cref="LastReactionValue"/>.</para>
    /// </remarks>
    [JsonIgnore]
    // .NET 8/9 source generation still binds ignored init-only members as constructor parameters.
    [JsonPropertyName("lastReactionProjection")]
    public MessageAndReactionView? LastReaction
    {
        get => LastReactionValue as MessageAndReactionView;
        init => LastReactionValue = value;
    }

    /// <summary>
    /// Gets the value of the last reaction to a conversation, if any.
    /// </summary>
    /// <remarks>
    /// <para>The lexicon declares this as an open union. Known variants are returned as their concrete type, such as <see cref="MessageAndReactionView"/>.
    /// Unknown variants are returned as a <see cref="MessageAndReactionViewBase"/> whose <see cref="MessageAndReactionViewBase.ExtensionData"/> retains their fields
    /// and original <c>$type</c>.</para>
    /// </remarks>
    [JsonInclude]
    [JsonPropertyName("lastReaction")]
    public MessageAndReactionViewBase? LastReactionValue { get; init; }

    /// <summary>
    /// Gets a flag indicating whether the conversation is muted.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public bool Muted { get; init; }

    /// <summary>
    /// Gets a count of the number of unread messages in the conversation.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public long UnreadCount { get; init; }

    /// <summary>
    /// Gets the status of the conversation. Known values are defined in <see cref="ConversationStatus"/>.
    /// </summary>
    [JsonInclude]
    public string? Status { get; init; }

    /// <summary>
    /// Gets the kind of conversation, if any.
    /// </summary>
    public ConversationKind? Kind { get; init; }
}
