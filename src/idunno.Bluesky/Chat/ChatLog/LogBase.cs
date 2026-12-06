// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto.Json;
using idunno.AtProto.Repo;

#pragma warning disable IDE0130
namespace idunno.Bluesky.Chat;
#pragma warning restore IDE0130

/// <summary>
/// Base record for log entries.
/// </summary>
// The SDK preserves unknown union members without replacing these registrations. See devnotes/lexicon-open-unions.md.
[JsonPolymorphic(IgnoreUnrecognizedTypeDiscriminators = true, UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToNearestAncestor)]
[JsonDerivedType(typeof(AcceptConversation), typeDiscriminator: "chat.bsky.convo.defs#logAcceptConvo")]
[JsonDerivedType(typeof(AddMember), typeDiscriminator: "chat.bsky.convo.defs#logAddMember")]
[JsonDerivedType(typeof(AddReaction), typeDiscriminator: "chat.bsky.convo.defs#logAddReaction")]
[JsonDerivedType(typeof(ApproveJoinRequest), typeDiscriminator: "chat.bsky.convo.defs#logApproveJoinRequest")]
[JsonDerivedType(typeof(BeginConversation), typeDiscriminator: "chat.bsky.convo.defs#logBeginConvo")]
[JsonDerivedType(typeof(CreateJoinLink), typeDiscriminator: "chat.bsky.convo.defs#logCreateJoinLink")]
[JsonDerivedType(typeof(CreateMessage), typeDiscriminator: "chat.bsky.convo.defs#logCreateMessage")]
[JsonDerivedType(typeof(DeleteMessage), typeDiscriminator: "chat.bsky.convo.defs#logDeleteMessage")]
[JsonDerivedType(typeof(DisableJoinLink), typeDiscriminator: "chat.bsky.convo.defs#logDisableJoinLink")]
[JsonDerivedType(typeof(EditGroup), typeDiscriminator: "chat.bsky.convo.defs#logEditGroup")]
[JsonDerivedType(typeof(EditJoinLink), typeDiscriminator: "chat.bsky.convo.defs#logEditJoinLink")]
[JsonDerivedType(typeof(EnableJoinLink), typeDiscriminator: "chat.bsky.convo.defs#logEnableJoinLink")]
[JsonDerivedType(typeof(IncomingJoinRequest), typeDiscriminator: "chat.bsky.convo.defs#logIncomingJoinRequest")]
[JsonDerivedType(typeof(LeaveConversation), typeDiscriminator: "chat.bsky.convo.defs#logLeaveConvo")]
[JsonDerivedType(typeof(LockConversation), typeDiscriminator: "chat.bsky.convo.defs#logLockConvo")]
[JsonDerivedType(typeof(LockConversationPermanently), typeDiscriminator: "chat.bsky.convo.defs#logLockConvoPermanently")]
[JsonDerivedType(typeof(MemberJoin), typeDiscriminator: "chat.bsky.convo.defs#logMemberJoin")]
[JsonDerivedType(typeof(MemberLeave), typeDiscriminator: "chat.bsky.convo.defs#logMemberLeave")]
[JsonDerivedType(typeof(MuteConversation), typeDiscriminator: "chat.bsky.convo.defs#logMuteConvo")]
[JsonDerivedType(typeof(OutgoingJoinRequest), typeDiscriminator: "chat.bsky.convo.defs#logOutgoingJoinRequest")]
[JsonDerivedType(typeof(ReadConversation), typeDiscriminator: "chat.bsky.convo.defs#logReadConvo")]
[JsonDerivedType(typeof(ReadJoinRequests), typeDiscriminator: "chat.bsky.convo.defs#logReadJoinRequests")]
#pragma warning disable CS0618 // Type or member is obsolete - kept for compatibility with older log entries.
[JsonDerivedType(typeof(ReadMessage), typeDiscriminator: "chat.bsky.convo.defs#logReadMessage")]
#pragma warning restore CS0618 // Type or member is obsolete
[JsonDerivedType(typeof(RemoveReaction), typeDiscriminator: "chat.bsky.convo.defs#logRemoveReaction")]
[JsonDerivedType(typeof(RemoveMember), typeDiscriminator: "chat.bsky.convo.defs#logRemoveMember")]
[JsonDerivedType(typeof(RejectJoinRequest), typeDiscriminator: "chat.bsky.convo.defs#logRejectJoinRequest")]
[JsonDerivedType(typeof(UnlockConversation), typeDiscriminator: "chat.bsky.convo.defs#logUnlockConvo")]
[JsonDerivedType(typeof(UnmuteConversation), typeDiscriminator: "chat.bsky.convo.defs#logUnmuteConvo")]
[JsonDerivedType(typeof(WithdrawIncomingJoinRequest), typeDiscriminator: "chat.bsky.convo.defs#logWithdrawIncomingJoinRequest")]
[JsonDerivedType(typeof(WithdrawOutgoingJoinRequest), typeDiscriminator: "chat.bsky.convo.defs#logWithdrawOutgoingJoinRequest")]
public record LogBase : AtProtoObject, IOpenLexiconUnion, IConditionalJsonProperties
{
    private bool _writeConversationId = true;
    private bool _writeRevision = true;

    /// <summary>
    /// Initializes a new instance of the <see cref="LogBase"/> class.
    /// </summary>
    [JsonConstructor]
    public LogBase() : this(string.Empty, string.Empty)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="LogBase"/> class.
    /// </summary>
    /// <param name="conversationId">The conversation identifier.</param>
    /// <param name="revision">The conversation revision.</param>
    /// <exception cref="ArgumentNullException"><paramref name="conversationId"/> or <paramref name="revision"/> is <see langword="null"/>.</exception>
    protected LogBase(string conversationId, string revision)
    {
        ArgumentNullException.ThrowIfNull(conversationId);
        ArgumentNullException.ThrowIfNull(revision);

        ConversationId = conversationId;
        Revision = revision;
    }

    /// <summary>
    /// Gets the conversation identifier.
    /// </summary>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>For an unrecognized entry returned by the conversation log, this is an empty string when the wire field is absent or not a string.
    /// A non-string wire value is retained in <see cref="ExtensionData"/>.</para>
    /// </remarks>
    [JsonInclude]
    [JsonRequired]
    [JsonPropertyName("convoId")]
    public string ConversationId
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!_writeConversationId)
            {
                RemoveExtensionProperty("convoId");
            }
            _writeConversationId = true;
            field = value;
        }
    }

    /// <summary>
    /// Gets the conversation revision.
    /// </summary>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>For an unrecognized entry returned by the conversation log, this is an empty string when the wire field is absent or not a string.
    /// A non-string wire value is retained in <see cref="ExtensionData"/>.</para>
    /// </remarks>
    [JsonInclude]
    [JsonRequired]
    [JsonPropertyName("rev")]
    public string Revision
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!_writeRevision)
            {
                RemoveExtensionProperty("rev");
            }
            _writeRevision = true;
            field = value;
        }
    }

    /// <summary>
    /// Gets or sets properties that are not represented by strongly typed members.
    /// </summary>
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? ExtensionData { get; set; } = new Dictionary<string, JsonElement>();

    /// <summary>Records which shared fields were strings on an unrecognized log entry.</summary>
    /// <param name="conversationId">Whether the conversation identifier was a string.</param>
    /// <param name="revision">Whether the revision was a string.</param>
    internal void SetUnknownFieldPresence(bool conversationId, bool revision)
    {
        _writeConversationId = conversationId;
        _writeRevision = revision;
    }

    bool IConditionalJsonProperties.ShouldWriteJsonProperty(string name) => name switch
    {
        "convoId" => _writeConversationId,
        "rev" => _writeRevision,
        _ => true
    };

    /// <summary>Removes a superseded raw field without mutating a record copied with <c>with</c>.</summary>
    /// <param name="name">The JSON property name.</param>
    private void RemoveExtensionProperty(string name)
    {
        if (ExtensionData?.ContainsKey(name) is true)
        {
            Dictionary<string, JsonElement> copy = ExtensionData.ToDictionary(entry => entry.Key, entry => entry.Value);
            copy.Remove(name);
            ExtensionData = copy;
        }
    }
}