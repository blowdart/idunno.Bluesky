// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto;

namespace idunno.Bluesky;

/// <summary>
/// Default URIs for Bluesky Services.
/// </summary>
public static class DefaultServiceUris
{
    /// <summary>
    /// The default read/write Bluesky API URI.
    /// </summary>
    /// <remarks>
    /// <para>See <see href="https://docs.bsky.app/docs/advanced-guides/api-directory#bluesky-services">Bluesky Services</see>.</para>
    /// </remarks>
    public static readonly Uri BlueskyApiUri = new("https://api.bsky.app");

    /// <summary>
    /// The default read only Bluesky API URI.
    /// </summary>
    /// <para>See <see href="https://docs.bsky.app/docs/advanced-guides/api-directory#bluesky-services">Bluesky Services</see>.</para>
    public static readonly Uri PublicAppViewUri = new("https://public.api.bsky.app");
}

/// <summary>
/// Various maximum constants
/// </summary>
public static class Maximum
{
    /// <summary>
    /// The maximum length for a post, in UTF-8 bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>. Text outside the ASCII range encodes to more bytes than it has characters, so a post
    /// can exceed this limit while remaining within <see cref="PostLengthInGraphemes"/>.
    /// </para>
    /// </remarks>
    public static readonly int PostLengthInBytes = 3000;

    /// <summary>
    /// The maximum length for a post, in graphemes.
    /// </summary>
    public static readonly int PostLengthInGraphemes = 300;

    /// <summary>
    /// The maximum number of images a post can contain.
    /// </summary>
    public static readonly int ImagesInPost = 4;

    /// <summary>
    /// The number of external tags that a post can contain.
    /// </summary>
    public static readonly int ExternalTagsInPost = 8;

    /// <summary>
    /// The maximum length of a tag, in UTF-8 bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>.
    /// </para>
    /// </remarks>
    public static readonly int TagLengthInBytes = 640;

    /// <summary>
    /// The maximum length of an tag, in graphemes.
    /// </summary>
    public static readonly int TagLengthInGraphemes = 64;

    /// <summary>
    /// The maximum length of a list name, in UTF-8 bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>.
    /// </para>
    /// </remarks>
    public static readonly int ListNameLengthInBytes = 64;

    /// <summary>
    /// The maximum length of a list description, in UTF-8 bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>.
    /// </para>
    /// </remarks>
    public static readonly int ListDescriptionLengthInBytes = 3000;

    /// <summary>
    /// The maximum length of a list description, in graphemes.
    /// </summary>
    public static readonly int ListDescriptionLengthInGraphemes = 300;

    /// <summary>
    /// The maximum length of a starter pack name, in UTF-8 bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>.
    /// </para>
    /// </remarks>
    public static readonly int StarterPackNameLengthInBytes = 500;

    /// <summary>
    /// The maximum length of a starter pack name, in graphemes.
    /// </summary>
    public static readonly int StarterPackNameLengthInGraphemes = 50;

    /// <summary>
    /// The maximum length of a starter pack description, in UTF-8 bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>.
    /// </para>
    /// </remarks>
    public static readonly int StarterPackDescriptionLengthInBytes = 3000;

    /// <summary>
    /// The maximum length of a starter pack description, in graphemes.
    /// </summary>
    public static readonly int StarterPackDescriptionLengthInGraphemes = 300;

    /// <summary>
    /// The maximum number of feeds a starter pack can contain.
    /// </summary>
    public static readonly int FeedsInStarterPack = 3;

    /// <summary>
    /// The maximum number of rules a thread gate can contain.
    /// </summary>
    public static readonly int ThreadGateRules = 5;

    /// <summary>
    /// The maximum number of replies that can be hidden in a thread gate.
    /// </summary>
    public static readonly int ThreadGateHiddenReplies = 300;

    /// <summary>
    /// The maximum number of rules a post gate can contain.
    /// </summary>
    public static readonly int PostGateRules = 5;

    /// <summary>
    /// The maximum number of embedding posts that can be detached in a post gate.
    /// </summary>
    public static readonly int PostGateDetachedEmbeddingPosts = 50;

    /// <summary>
    /// The maximum number of posts a feed endpoint will return in a single page.
    /// </summary>
    public static readonly int PostsToList = 100;

    /// <summary>
    /// The maximum number of posts that can be requested by <see cref="AtUri"/> in a single call.
    /// </summary>
    public static readonly int PostsToGet = 25;

    /// <summary>
    /// The maximum depth of replies a post thread can be retrieved to.
    /// </summary>
    public static readonly int PostThreadDepth = 1000;

    /// <summary>
    /// The maximum number of parent posts a post thread can be retrieved to.
    /// </summary>
    public static readonly int PostThreadParentHeight = 1000;

    /// <summary>
    /// The maximum number of actors that can suggested 
    /// </summary>
    public static readonly int SuggestedActors = 100;

    /// <summary>
    /// The maximum number of actor profiles that can be retrieved in a single call.
    /// </summary>
    public static readonly int ProfilesToGet = 25;

    /// <summary>
    /// The maximum number of actors that can be returned by an actor search.
    /// </summary>
    public static readonly int ActorSearchResults = 100;

    /// <summary>
    /// The maximum number of actors that can be returned by an actor typeahead search.
    /// </summary>
    public static readonly int ActorTypeaheadSearchResults = 100;

    /// <summary>
    /// The maximum number of tags that can be saved in an actor's interests.
    /// </summary>
    public static readonly int InterestTags = 100;

    /// <summary>
    /// The maximum length, in bytes, of a muted word.
    /// </summary>
    public static readonly int MutedWordLengthInBytes = 10000;

    /// <summary>
    /// The maximum length, in graphemes, of a muted word.
    /// </summary>
    public static readonly int MutedWordLengthInGraphemes = 1000;

    /// <summary>
    /// The maximum number of conversations to list.
    /// </summary>
    public static readonly int ConversationsToList = 100;

    /// <summary>
    /// The maximum number of members in a conversation.
    /// </summary>
    public static readonly int ConversationMembers = 10;

    /// <summary>
    /// The maximum number of messages to list.
    /// </summary>
    public static readonly int MessagesToList = 100;

    /// <summary>
    /// The maximum number of UTF-8 bytes in a direct message.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>.
    /// </para>
    /// </remarks>
    public static readonly int MessageLengthInBytes = 10000;

    /// <summary>
    /// The maximum number of graphemes in a direct message.
    /// </summary>
    public static readonly int MessageLengthInGraphemes = 1000;

    /// <summary>
    /// The maximum number of conversation requests to list.
    /// </summary>
    public static readonly int ConversationRequestsToList = 100;

    /// <summary>
    /// The maximum number of group join requests to list.
    /// </summary>
    public static readonly int JoinRequestsToList = 100;

    /// <summary>
    /// The maximum number of members that can be specified when creating a group conversation.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the limit from the lexicon schema. Implementations may enforce a lower limit;
    /// Bluesky currently supports up to 100 total members in a group conversation.
    /// </para>
    /// </remarks>
    public static readonly int GroupMembers = 10000;

    /// <summary>
    /// The maximum number of UTF-8 bytes in a group conversation name.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>.
    /// </para>
    /// </remarks>
    public static readonly int GroupNameLengthInBytes = 500;

    /// <summary>
    /// The maximum number of graphemes in a group conversation name.
    /// </summary>
    public static readonly int GroupNameLengthInGraphemes = 50;

    /// <summary>
    /// The maximum number of group join link codes that previews can be requested for in a single call.
    /// </summary>
    public static readonly int JoinLinkPreviewCodes = 50;

    /// <summary>
    /// The maximum number of messages in a message batch.
    /// </summary>
    public static readonly int BatchedMessages = 100;

    /// <summary>
    /// The maximum number of UTF-8 bytes in a reaction to a direct message.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A reaction is limited to a single grapheme, but a single grapheme has no upper bound on its encoded length. A sequence of emoji
    /// joined by zero width joiners is one grapheme cluster and can be arbitrarily long, so this limit is reachable independently of
    /// the grapheme check.
    /// </para>
    /// </remarks>
    public static readonly int ReactionLengthInBytes = 64;

    /// <summary>
    /// The maximum number of bookmarks that can be returned from GetBookmarks.
    /// </summary>
    public static readonly int Bookmarks = 100;

    /// <summary>
    /// The maximum number of tags that a post can contain.
    /// </summary>
    public static readonly int TagsInPost = 8;

    /// <summary>
    /// The maximum number of trending topics that can be requested.
    /// </summary>
    public static readonly int TrendingTopics = 25;

    /// <summary>
    /// The maximum number of suggested feeds that can be requested.
    /// </summary>
    public static readonly int SuggestedFeeds = 25;

    /// <summary>
    /// The maximum number of popular feed generators that can be requested.
    /// </summary>
    public static readonly int PopularFeedGenerators = 100;

    /// <summary>
    /// The maximum number of suggested users that can be requested.
    /// </summary>
    public static readonly int SuggestedUsers = 50;

    /// <summary>
    /// The maximum number of Atmosphere Explore article recommendations that can be requested.
    /// </summary>
    public static readonly int AtmosphereExploreArticleRecommendations = 100;

    /// <summary>
    /// The maximum number of Atmosphere Explore gallery recommendations that can be requested.
    /// </summary>
    public static readonly int AtmosphereExploreGalleryRecommendations = 100;

    /// <summary>
    /// The maximum number of Atmosphere activity recommendations that can be requested.
    /// </summary>
    public static readonly int AtmosphereActivityRecommendations = 100;

    /// <summary>
    /// The maximum number of hydrated Atmosphere activity recommendations that can be requested.
    /// </summary>
    public static readonly int AtmosphereRecommendedActivity = 100;

    /// <summary>
    /// The maximum number of Atmosphere record views that can be requested in a single call.
    /// </summary>
    public static readonly int AtmosphereRecordViews = 25;

    /// <summary>
    /// The maximum length, in UTF-8 bytes, of the category used to filter Atmosphere applications.
    /// </summary>
    public static readonly int AtmosphereAppCategoryLengthInBytes = 100;

    /// <summary>
    /// The maximum number of suggested start packs that can be requested.
    /// </summary>
    public static readonly int SuggestedStarterPacks = 25;

    /// <summary>
    /// The maximum number of trends that can be requested.
    /// </summary>
    public static readonly int Trends = 25;

    /// <summary>
    /// The maximum number of levels of replies that can be requested below the anchor post of a v2 post thread.
    /// </summary>
    public static readonly int PostThreadV2Below = 20;

    /// <summary>
    /// The maximum number of replies that can be requested at each level of a v2 post thread.
    /// </summary>
    public static readonly int PostThreadV2BranchingFactor = 100;

    /// <summary>
    /// The maximum length of a profile pronoun, in UTF-8 bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>.
    /// </para>
    /// </remarks>
    public static readonly int PronounLengthInBytes = 200;

    /// <summary>
    /// The maximum length of a profile pronoun, in graphemes.
    /// </summary>
    public static readonly int PronounLengthInGraphemes = 20;

    /// <summary>
    /// The maximum length of a profile display name, in UTF-8 bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>.
    /// </para>
    /// </remarks>
    public static readonly int DisplayNameLengthInBytes = 640;

    /// <summary>
    /// The maximum length of a profile display name, in graphemes.
    /// </summary>
    public static readonly int DisplayNameLengthInGraphemes = 64;

    /// <summary>
    /// The maximum length of a profile description, in UTF-8 bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>.
    /// </para>
    /// </remarks>
    public static readonly int DescriptionLengthInBytes = 2560;

    /// <summary>
    /// The maximum length of a profile description, in graphemes.
    /// </summary>
    public static readonly int DescriptionLengthInGraphemes = 256;

    /// <summary>
    /// The maximum number of drafts that can be requested from GetDrafts().
    /// </summary>
    public static readonly int ListedDrafts = 100;

    /// <summary>
    /// The maximum length of text in an individual draft, in UTF-8 bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>.
    /// </para>
    /// </remarks>
    public static readonly int DraftTextLengthInBytes = 10000;

    /// <summary>
    /// The maximum length of text in an individual draft, in graphemes.
    /// </summary>
    public static readonly int DraftTextLengthInGraphemes = 1000;

    /// <summary>
    /// The maximum number of posts in a draft.
    /// </summary>
    public static readonly int DraftPosts = 100;

    /// <summary>
    /// The maximum length of the identifier of the device which created a draft, in UTF-8 bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>.
    /// </para>
    /// </remarks>
    public static readonly int DraftDeviceIdLengthInBytes = 100;

    /// <summary>
    /// The maximum length of the name of the device which created a draft, in UTF-8 bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>.
    /// </para>
    /// </remarks>
    public static readonly int DraftDeviceNameLengthInBytes = 100;

    /// <summary>
    /// The maximum number of languages a draft can declare.
    /// </summary>
    public static readonly int DraftLangs = 3;

    /// <summary>
    /// The maximum number of post gate embedding rules a draft can declare.
    /// </summary>
    public static readonly int DraftPostGateEmbeddingRules = 5;

    /// <summary>
    /// The maximum number of thread gate allow rules a draft can declare.
    /// </summary>
    public static readonly int DraftThreadGateAllowRules = 5;

    /// <summary>
    /// The maximum number of images which can be embedded in a draft post.
    /// </summary>
    public static readonly int DraftEmbedImages = 4;

    /// <summary>
    /// The maximum number of videos which can be embedded in a draft post.
    /// </summary>
    public static readonly int DraftEmbedVideos = 1;

    /// <summary>
    /// The maximum number of external embeds which can be embedded in a draft post.
    /// </summary>
    public static readonly int DraftEmbedExternals = 1;

    /// <summary>
    /// The maximum number of records which can be embedded in a draft post.
    /// </summary>
    public static readonly int DraftEmbedRecords = 1;

    /// <summary>
    /// The maximum length of the local path of a file embedded in a draft post, in UTF-8 bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>.
    /// </para>
    /// </remarks>
    public static readonly int DraftEmbedLocalRefPathLengthInBytes = 1024;

    /// <summary>
    /// The minimum length of the local path of a file embedded in a draft post, in UTF-8 bytes.
    /// </summary>
    public static readonly int DraftEmbedLocalRefPathMinimumLengthInBytes = 1;

    /// <summary>
    /// The maximum length of the alt text of an image or video embedded in a draft post, in graphemes.
    /// </summary>
    public static readonly int DraftEmbedAltTextLengthInGraphemes = 2000;

    /// <summary>
    /// The maximum length of the content of a caption embedded in a draft post, in UTF-8 bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>.
    /// </para>
    /// </remarks>
    public static readonly int DraftEmbedCaptionContentLengthInBytes = 10000;

    /// <summary>
    /// The maximum number of captions which can be attached to a video embedded in a draft post.
    /// </summary>
    public static readonly int DraftEmbedVideoCaptions = 20;

    /// <summary>
    /// The maximum number of items in a gallery.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The <see href="https://github.com/bluesky-social/atproto/blob/main/packages/api/lexicons/app/bsky/embed/gallery.json">app.bsky.embed.gallery</see>
    /// lexicon recommends a soft limit of ten items in authoring UIs, while reserving a schema-level ceiling of twenty for future use.
    /// Constructors and authoring helpers enforce ten; validation of existing records accepts up to twenty.
    /// </para>
    /// </remarks>
    public static readonly int GalleryItems = 10;

    /// <summary>
    /// The maximum number of AT URIs which can be resolved in a single call to app.bsky.embed.getEmbedExternalView.
    /// </summary>
    public static readonly int EmbedExternalViewUris = 4;

    /// <summary>
    /// The maximum number of captions which can be attached to a video embed.
    /// </summary>
    public static readonly int EmbedVideoCaptions = 20;

    /// <summary>
    /// The minimum length of the declared MIME type of a video upload, in UTF-8 bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>.
    /// </para>
    /// </remarks>
    public static readonly int VideoMimeTypeMinimumLengthInBytes = 3;

    /// <summary>
    /// The maximum length of the declared MIME type of a video upload, in UTF-8 bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>.
    /// </para>
    /// </remarks>
    public static readonly int VideoMimeTypeLengthInBytes = 255;

    /// <summary>
    /// The maximum length of the client provided file name for a video upload, in UTF-8 bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>.
    /// </para>
    /// </remarks>
    public static readonly int VideoUploadNameLengthInBytes = 256;

    /// <summary>
    /// The maximum length of a video upload job identifier, in UTF-8 bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lexicon expresses this limit in UTF-8 bytes, which is not the same as the number of characters in a
    /// <see cref="string"/>.
    /// </para>
    /// </remarks>
    public static readonly int VideoJobIdLengthInBytes = 256;
}

/// <summary>
/// Well known <see cref="Did"/>s for various actors.
/// </summary>
public static class WellKnownDistributedIdentifiers
{
    /// <summary>
    /// The <see cref="Did"/> for at://moderation.bsky.app.
    /// </summary>
    public static Did BlueskyModerationLabeler => new(@"did:plc:ar7c4by46qjdydhdevvrndac");

    /// <summary>
    /// The <see cref="Did"/> for the video processing system.
    /// </summary>
    public static Did Video => new("did:web:video.bsky.app");
}

/// <summary>
/// Well-known NSIDs of Bluesky record collection used in record creation, deletion and updating.
/// </summary>
/// <remarks>
/// <para>See https://atproto.com/specs/nsid for a description of NSIDs.</para>
/// </remarks>
public static class CollectionNsid
{
    /// <summary>
    /// The NSID for a user's post collection.
    /// </summary>
    public static Nsid Post => new("app.bsky.feed.post");

    /// <summary>
    /// The NSID for a user's likes collection.
    /// </summary>
    public static Nsid Like => new("app.bsky.feed.like");

    /// <summary>
    /// The NSID for a user's reposts collection.
    /// </summary>
    public static Nsid Repost => new("app.bsky.feed.repost");

    /// <summary>
    /// The NSID for a user's follows collection.
    /// </summary>
    public static Nsid Follow => new("app.bsky.graph.follow");

    /// <summary>
    /// The NSID for a user's block collection.
    /// </summary>
    public static Nsid Block => new("app.bsky.graph.block");

    /// <summary>
    /// The NSID for a user's thread gates collection.
    /// </summary>
    public static Nsid ThreadGate => new("app.bsky.feed.threadgate");

    /// <summary>
    /// The NSID for a user's post gates collection.
    /// </summary>
    public static Nsid PostGate => new("app.bsky.feed.postgate");

    /// <summary>
    /// The NSID for a user's feed generators collection.
    /// </summary>
    public static Nsid Generator => new("app.bsky.feed.generator");

    /// <summary>
    /// The NSID for an actor's profile.
    /// </summary>
    public static Nsid Profile => new("app.bsky.actor.profile");

    /// <summary>
    /// The NSID for an actor's profile link collection.
    /// </summary>
    public static Nsid Link => new("app.bsky.actor.link");

    /// <summary>
    /// The NSID for a user's verification collection.
    /// </summary>
    public static Nsid Verification => new("app.bsky.graph.verification");

    /// <summary>
    /// The NSID for a user's list collection.
    /// </summary>
    public static Nsid List => new("app.bsky.graph.list");

    /// <summary>
    /// The NSID for a user's starter pack collection.
    /// </summary>
    public static Nsid StarterPack => new("app.bsky.graph.starterpack");

    /// <summary>
    /// The NSID for the user's collection of users added to their own lists.
    /// </summary>
    public static Nsid ListItem => new("app.bsky.graph.listitem");

    /// <summary>
    /// The NSID for an actor's status record.
    /// </summary>
    public static Nsid Status => new("app.bsky.actor.status");

    /// <summary>
    /// The NSID for an actor's content visibility declaration record.
    /// </summary>
    public static Nsid ContentVisibilityDeclaration => new("app.bsky.actor.contentVisibilityDeclaration");

    /// <summary>
    /// The NSID for an actor's notification declaration record.
    /// </summary>
    public static Nsid NotificationDeclaration => new("app.bsky.notification.declaration");

    /// <summary>
    /// Gets the NSID for a labeler's service declaration record.
    /// </summary>
    public static Nsid LabelerDeclaration => new(RecordType.LabelerDeclaration);

    /// <summary>
    /// The NSID for an actor's chat declaration record.
    /// </summary>
    public static Nsid ChatDeclaration => new("chat.bsky.actor.declaration");

    /// <summary>
    /// The NSID for an actor's list blocks.
    /// </summary>
    public static Nsid ListBlock => new("app.bsky.graph.listblock");

    /// <summary>
    /// The NSID for an actor's reference list opt out records.
    /// </summary>
    public static Nsid ReferenceListOptOut => new("app.bsky.graph.referencelistoptout");
}

/// <summary>
/// The type discriminators used for various records in a feed or thread.
/// </summary>
public static class RecordType
{
    /// <summary>
    /// Indicates a post in a thread view.
    /// </summary>
    public const string ThreadViewPost = "app.bsky.feed.defs#threadViewPost";

    /// <summary>
    /// Indicates an post in a feed view.
    /// </summary>
    public const string PostView = "app.bsky.feed.defs#postView";

    /// <summary>
    /// Indicates a not found post in a feed view.
    /// </summary>
    public const string NotFoundPost = "app.bsky.feed.defs#notFoundPost";

    /// <summary>
    /// Indicates a post in a feed view that is blocked to or by the current user.
    /// </summary>
    public const string BlockedPost = "app.bsky.feed.defs#blockedPost";

    /// <summary>
    /// Indicates a post record.
    /// </summary>
    public const string Post = "app.bsky.feed.post";

    /// <summary>
    /// Indicates a feed generator record.
    /// </summary>
    public const string Generator = "app.bsky.feed.generator";

    /// <summary>
    /// Indicates a like record.
    /// </summary>
    public const string Like = "app.bsky.feed.like";

    /// <summary>
    /// Indicates a repost record.
    /// </summary>
    public const string Repost = "app.bsky.feed.repost";

    /// <summary>
    /// Indicates a thread gate record
    /// </summary>
    public const string ThreadGate = "app.bsky.feed.threadgate";

    /// <summary>
    /// Indicates a post gate record
    /// </summary>
    public const string PostGate = "app.bsky.feed.postgate";

    /// <summary>
    /// Indicates a follow record.
    /// </summary>
    public const string Follow = "app.bsky.graph.follow";

    /// <summary>
    /// Indicates a block record.
    /// </summary>
    public const string Block = "app.bsky.graph.block";

    /// <summary>
    /// Indicates a profile record.
    /// </summary>
    public const string Profile = "app.bsky.actor.profile";

    /// <summary>
    /// Indicates a link record shown on an actor's profile.
    /// </summary>
    public const string ActorLink = "app.bsky.actor.link";

    /// <summary>
    /// Indicates a starter pack record.
    /// </summary>
    public const string StarterPack = "app.bsky.graph.starterpack";

    /// <summary>
    /// Indicates the declaration report for a labeler.
    /// </summary>
    public const string LabelerDeclaration = "app.bsky.labeler.service";

    /// <summary>
    /// Indicates a verification record.
    /// </summary>
    public const string Verification = "app.bsky.graph.verification";

    /// <summary>
    /// Indicates a list record.
    /// </summary>
    public const string List = "app.bsky.graph.list";

    /// <summary>
    /// Indicates a record of an item in a list.
    /// </summary>
    public const string ListItem = "app.bsky.graph.listitem";

    /// <summary>
    /// Indicates a declaration of notification preferences.
    /// </summary>
    public const string NotificationDeclaration = "app.bsky.notification.declaration";

    /// <summary>
    /// Indicates a status record
    /// </summary>
    public const string Status = "app.bsky.actor.status";

    /// <summary>
    /// Indicates a request to opt out of a reference list.
    /// </summary>
    public const string ReferenceListOptOut = "app.bsky.graph.referencelistoptout";

    /// <summary>
    /// Indicates a record representing a block relationship against an entire an entire list of accounts (actors).
    /// </summary>
    public const string ListBlock = "app.bsky.graph.listblock";

    /// <summary>
    /// Indicates a record representing a declaration of content visibility preferences.
    /// </summary>
    public const string ContentVisibilityDeclaration = "app.bsky.actor.contentVisibilityDeclaration";
}

/// <summary>
/// The type discriminators used for rich text facets.
/// </summary>
public static class FacetTypeDiscriminators
{
    /// <summary>
    /// Indicates the facet feature for a poll
    /// </summary>
    public const string Poll = "blue.poll.post.facet#option";
}

/// <summary>
/// The type discriminators used for embedded records in posts.
/// </summary>
public static class EmbeddedRecordTypeDiscriminators
{
    /// <summary>
    /// The json type discriminator for an embedded record.
    /// </summary>
    public const string Record = "app.bsky.embed.record";

    /// <summary>
    /// The json type discriminator for an embedded record with media attachments
    /// </summary>
    public const string RecordWithMedia = "app.bsky.embed.recordWithMedia";

    /// <summary>
    /// The json type discriminator for embedded images.
    /// </summary>
    public const string Images = "app.bsky.embed.images";

    /// <summary>
    /// The json type discriminator for embedded external references.
    /// </summary>
    public const string External = "app.bsky.embed.external";

    /// <summary>
    /// The json type discriminator for embedded video.
    /// </summary>
    public const string Video = "app.bsky.embed.video";

    /// <summary>
    /// The json discriminator for an embedded image gallery.
    /// </summary>
    public const string Gallery = "app.bsky.embed.gallery";
}

/// <summary>
/// Type discriminators for views over embedded records.
/// </summary>
public static class EmbeddedViewTypeDiscriminators
{
    /// <summary>
    /// The json type discriminator for a view record.
    /// </summary>
    public const string ViewRecord = "app.bsky.embed.record#viewRecord";

    /// <summary>
    /// The json type discriminator for an view of an embedded record.
    /// </summary>
    public const string EmbedView = "app.bsky.embed.record#view";

    /// <summary>
    /// The json type discriminator for an view of an embedded record that cannot be found.
    /// </summary>
    public const string EmbedViewNotFound = "app.bsky.embed.record#viewNotFound";

    /// <summary>
    /// The json type discriminator for a view over a record that is blocked
    /// </summary>
    public const string EmbedViewBlocked = "app.bsky.embed.record#viewBlocked";

    /// <summary>
    /// The json type discriminator for a view over a record that is detached
    /// </summary>
    public const string EmbedViewDetached = "app.bsky.embed.record#viewDetached";

    /// <summary>
    /// The json type discriminator for a view over embedded images
    /// </summary>
    public const string ImagesView = "app.bsky.embed.images#view";

    /// <summary>
    /// The json type discriminator for a view over an embedded external link
    /// </summary>
    public const string ExternalView = "app.bsky.embed.external#view";

    /// <summary>
    /// The json type discriminator for a view over an embedded video
    /// </summary>
    public const string VideoView = "app.bsky.embed.video#view";

    /// <summary>
    /// The json type discriminator for a view over an embedded record with media
    /// </summary>
    public const string RecordWithMediaView = "app.bsky.embed.recordWithMedia#view";

    /// <summary>
    /// The json type discriminator for a view over an embedded gallery
    /// </summary>
    public const string GalleryView = "app.bsky.embed.gallery#view";

    /// <summary>
    /// The json type discriminator for a view over a feed generator
    /// </summary>
    public const string GeneratorView = "app.bsky.feed.defs#generatorView";

    /// <summary>
    /// The json type discriminator for a view over a list
    /// </summary>
    public const string ListViewBasic = "app.bsky.graph.defs#listViewBasic";

    /// <summary>
    /// The json type discriminator for a view over a list
    /// </summary>
    public const string ListView = "app.bsky.graph.defs#listView";

    /// <summary>
    /// The json type discriminator for a view over a list
    /// </summary>
    public const string LabelerView = "app.bsky.labeler.defs#labelerView";

    /// <summary>
    /// The json type discriminator for a basic view over a starter pack
    /// </summary>
    public const string StarterPackViewBasic = "app.bsky.graph.defs#starterPackViewBasic";

}

/// <summary>
/// Type discriminators for thread gate rules.
/// </summary>
public static class ThreadGateTypeDiscriminators
{
    /// <summary>
    /// Allow mentioned users to reply.
    /// </summary>
    public const string MentionedUsers = "app.bsky.feed.threadgate#mentionRule";

    /// <summary>
    /// Allow followed users to reply.
    /// </summary>
    public const string FollowedUsers = "app.bsky.feed.threadgate#followingRule";

    /// <summary>
    /// Allow list members to reply.
    /// </summary>
    public const string ListMembers = "app.bsky.feed.threadgate#listRule";
}

/// <summary>
/// Labels values that can be self applied to posts.
/// </summary>
public static class SelfLabelValues
{
    /// <summary>
    /// A self label indicating that the content of a post contains porn.
    /// </summary>
    public const string Porn = "porn";

    /// <summary>
    /// A self label indicating that the content of a post contains sexual content.
    /// </summary>
    public const string Sexual = "sexual";

    /// <summary>
    /// A self label indicating that the content of a post contains nudity.
    /// </summary>
    public const string Nudity = "nudity";

    /// <summary>
    /// A self label indicating that the content of a post contains graphic media content.
    /// </summary>
    public const string GraphicMedia = "graphic-media";

    /// <summary>
    /// A label that indicates that the content should not be shown to logged out users.
    /// </summary>
    /// <remarks>
    /// <para>This setting only limits the visibility of your content on the Bluesky app and website, and other apps may not respect this setting.</para>
    /// </remarks>
    public const string DiscourageShowingToLoggedOutUser = "!no-unauthenticated";

    /// <summary>
    /// A label that indicates the profile self identifies as a bot account.
    /// </summary>
    public const string Bot = "bot";
}
