// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

using idunno.AtProto;

#pragma warning disable IDE0130
namespace idunno.Bluesky;
#pragma warning restore IDE0130

/// <summary>
/// Base class for all Bluesky errors.
/// </summary>
[SuppressMessage("Minor Code Smell", "S2094:Classes should not be empty", Justification = "Base class for all Bluesky errors")]
public abstract class BlueskyError : AtErrorDetail
{
    /// <summary>
    /// Creates a new instance of the <see cref="BlueskyError"/> from an instance of <see cref="AtErrorDetail"/>.
    /// </summary>
    /// <param name="other">The <see cref="AtErrorDetail"/> instance to copy.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="other"/> is <see langword="null"/>.</exception>
    protected BlueskyError(AtErrorDetail other) : base(other)
    {
        ArgumentNullException.ThrowIfNull(other);
    }

    /// <summary>
    /// Maps the <see cref="AtErrorDetail"/> to a <see cref="BlueskyError"/>, if possible.
    /// </summary>
    /// <param name="atErrorDetail">The <see cref="AtErrorDetail"/> instance to map.</param>
    /// <returns>A <see cref="BlueskyError"/> instance if mapping is possible; otherwise, <see langword="null"/>.</returns>
    public static AtErrorDetail? Map(AtErrorDetail? atErrorDetail)
    {
        if (atErrorDetail is null)
        {
            return null;
        }

        return atErrorDetail.Error switch
        {
            AccountSuspended.ErrorTitle => new AccountSuspended(atErrorDetail),
            ActorNotFound.ErrorTitle => new ActorNotFound(atErrorDetail),
            AlreadyLeftConvo.ErrorTitle => new AlreadyLeftConvo(atErrorDetail),
            BadAspectRatio.ErrorTitle => new BadAspectRatio(atErrorDetail),
            BadQueryString.ErrorTitle => new BadQueryString(atErrorDetail),
            BlockedActor.ErrorTitle => new BlockedActor(atErrorDetail),
            BlockedByActor.ErrorTitle => new BlockedByActor(atErrorDetail),
            BlockedSubject.ErrorTitle => new BlockedSubject(atErrorDetail),
            ConversationLocked.ErrorTitle => new ConversationLocked(atErrorDetail),
            ConvoLockedByModeration.ErrorTitle => new ConvoLockedByModeration(atErrorDetail),
            DailyLimitExceeded.ErrorTitle => new DailyLimitExceeded(atErrorDetail),
            DraftLimitReached.ErrorTitle => new DraftLimitReached(atErrorDetail),
            EnabledJoinLinkAlreadyExists.ErrorTitle => new EnabledJoinLinkAlreadyExists(atErrorDetail),
            FollowRequired.ErrorTitle => new FollowRequired(atErrorDetail),
            InsufficientRole.ErrorTitle => new InsufficientRole(atErrorDetail),
            InternalError.ErrorTitle => new InternalError(atErrorDetail),
            InvalidCode.ErrorTitle => new InvalidCode(atErrorDetail),
            InvalidContacts.ErrorTitle => new InvalidContacts(atErrorDetail),
            InvalidConversation.ErrorTitle => new InvalidConversation(atErrorDetail),
            InvalidCursor.ErrorTitle => new InvalidCursor(atErrorDetail),
            InvalidDid.ErrorTitle => new InvalidDid(atErrorDetail),
            InvalidJoinRequest.ErrorTitle => new InvalidJoinRequest(atErrorDetail),
            InvalidLimit.ErrorTitle => new InvalidLimit(atErrorDetail),
            InvalidPartNumber.ErrorTitle => new InvalidPartNumber(atErrorDetail),
            InvalidPhone.ErrorTitle => new InvalidPhone(atErrorDetail),
            InvalidPostEditError.ErrorTitle => new InvalidPostEditError(atErrorDetail),
            LinkAlreadyEnabled.ErrorTitle => new LinkAlreadyEnabled(atErrorDetail),
            LinkDisabled.ErrorTitle => new LinkDisabled(atErrorDetail),
            MemberLimitReached.ErrorTitle => new MemberLimitReached(atErrorDetail),
            MessageDeleteNotAllowed.ErrorTitle => new MessageDeleteNotAllowed(atErrorDetail),
            MessagesDisabled.ErrorTitle => new MessagesDisabled(atErrorDetail),
            MissingParts.ErrorTitle => new MissingParts(atErrorDetail),
            NewAccountCannotCreateGroup.ErrorTitle => new NewAccountCannotCreateGroup(atErrorDetail),
            NoJoinLink.ErrorTitle => new NoJoinLink(atErrorDetail),
            NotFollowedBySender.ErrorTitle => new NotFollowedBySender(atErrorDetail),
            NotFound.ErrorTitle => new NotFound(atErrorDetail),
            OwnerCannotLeave.ErrorTitle => new OwnerCannotLeave(atErrorDetail),
            PartSizeMismatch.ErrorTitle => new PartSizeMismatch(atErrorDetail),
            PostEditLimitReachedError.ErrorTitle => new PostEditLimitReachedError(atErrorDetail),
            PostEditStateUnknownError.ErrorTitle => new PostEditStateUnknownError(atErrorDetail),
            PostEditWindowExpiredError.ErrorTitle => new PostEditWindowExpiredError(atErrorDetail),
            ReactionInvalidValue.ErrorTitle => new ReactionInvalidValue(atErrorDetail),
            ReactionLimitReached.ErrorTitle => new ReactionLimitReached(atErrorDetail),
            ReactionMessageDeleted.ErrorTitle => new ReactionMessageDeleted(atErrorDetail),
            ReactionNotAllowed.ErrorTitle => new ReactionNotAllowed(atErrorDetail),
            RecipientNotFound.ErrorTitle => new RecipientNotFound(atErrorDetail),
            ReplyTargetNotFound.ErrorTitle => new ReplyTargetNotFound(atErrorDetail),
            ServiceOverloaded.ErrorTitle => new ServiceOverloaded(atErrorDetail),
            TooManyContacts.ErrorTitle => new TooManyContacts(atErrorDetail),
            TooManyOpenUploads.ErrorTitle => new TooManyOpenUploads(atErrorDetail),
            UnknownFeed.ErrorTitle => new UnknownFeed(atErrorDetail),
            UnknownList.ErrorTitle => new UnknownList(atErrorDetail),
            UnsupportedCollection.ErrorTitle => new UnsupportedCollection(atErrorDetail),
            UnsupportedContentType.ErrorTitle => new UnsupportedContentType(atErrorDetail),
            UploadAborted.ErrorTitle => new UploadAborted(atErrorDetail),
            UploadAlreadyCompleted.ErrorTitle => new UploadAlreadyCompleted(atErrorDetail),
            UploadExpired.ErrorTitle => new UploadExpired(atErrorDetail),
            UploadFailed.ErrorTitle => new UploadFailed(atErrorDetail),
            UploadForbidden.ErrorTitle => new UploadForbidden(atErrorDetail),
            UploadNotFound.ErrorTitle => new UploadNotFound(atErrorDetail),
            UploadNotReady.ErrorTitle => new UploadNotReady(atErrorDetail),
            UserForbidsGroups.ErrorTitle => new UserForbidsGroups(atErrorDetail),
            UserKicked.ErrorTitle => new UserKicked(atErrorDetail),
            VideoTooLarge.ErrorTitle => new VideoTooLarge(atErrorDetail),
            VideoTooLong.ErrorTitle => new VideoTooLong(atErrorDetail),
            _ => atErrorDetail
        };
    }
}
