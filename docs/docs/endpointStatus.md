# API Endpoint Implementation Status

A check mark indicates SDK implementation, not availability on every service. Some AppViews return `MethodNotImplemented` for post versions or the recommendation skeleton endpoints.

## Bluesky Endpoints

| Group | Endpoint | Class / Method | Status |
| ----- | -------- | -------------- | ------ |
| **Age Assurance** | [app.bsky.ageassurance.getConfig](https://github.com/bluesky-social/atproto/blob/main/lexicons/app/bsky/ageassurance/getConfig.json) | `BlueskyAgent.GetAgeAssuranceConfig()` | ✔ |
| | [app.bsky.ageassurance.getState](https://github.com/bluesky-social/atproto/blob/main/lexicons/app/bsky/ageassurance/getState.json) | `BlueskyAgent.GetAgeAssuranceStateForRegion()` | ✔ |
| **Actor** | [app.bsky.actor.getProfile](https://endpoints.bsky.app/#bluesky-app/tag/appbskyactor/GET/xrpc/app.bsky.actor.getProfile) | `BlueskyAgent.GetProfile()` | ✔ |
| | [app.bsky.actor.getProfiles](https://endpoints.bsky.app/#bluesky-app/tag/appbskyactor/GET/xrpc/app.bsky.actor.getProfiles) | `BlueskyAgent.GetProfiles()` | ✔ |
| | [app.bsky.actor.getPreferences](https://endpoints.bsky.app/#bluesky-app/tag/appbskyactor/GET/xrpc/app.bsky.actor.getPreferences) | `BlueskyAgent.GetPreferences()` | ✔ |
| | [app.bsky.actor.getSuggestions](https://endpoints.bsky.app/#bluesky-app/tag/appbskyactor/GET/xrpc/app.bsky.actor.getSuggestions) | `BlueskyAgent.GetSuggestions()` | ✔ |
| | [app.bsky.actor.putPreferences](https://endpoints.bsky.app/#bluesky-app/tag/appbskyactor/POST/xrpc/app.bsky.actor.putPreferences) | `BlueskyAgent.PutPreferences()` | ✔ |
| | [app.bsky.actor.searchActors](https://endpoints.bsky.app/#bluesky-app/tag/appbskyactor/GET/xrpc/app.bsky.actor.searchActors) | `BlueskyAgent.SearchActors()` | ✔ |
| | [app.bsky.actor.searchActorsTypeahead](https://endpoints.bsky.app/#bluesky-app/tag/appbskyactor/GET/xrpc/app.bsky.actor.searchActorsTypeahead) | `BlueskyAgent.SearchActorsTypeahead()` | ✔ |
| **Bookmarks** | [app.bsky.bookmark.createBookmark](https://endpoints.bsky.app/#bluesky-app/tag/appbskybookmark/POST/xrpc/app.bsky.bookmark.createBookmark) | `BlueskyAgent.CreateBookmark()` | ✔ |
| | [app.bsky.bookmark.deleteBookmark](https://endpoints.bsky.app/#bluesky-app/tag/appbskybookmark/POST/xrpc/app.bsky.bookmark.deleteBookmark) | `BlueskyAgent.DeleteBookmark()` | ✔ |
| | [app.bsky.bookmark.getBookmarks](https://endpoints.bsky.app/#bluesky-app/tag/appbskybookmark/GET/xrpc/app.bsky.bookmark.getBookmarks) | `BlueskyAgent.GetBookmarks()` | ✔ |
| **Contact** | [app.bsky.contact.dismissMatch](https://github.com/bluesky-social/atproto/blob/main/packages/api/lexicons/app/bsky/contact/dismissMatch.json) | `BlueskyAgent.DismissContactMatch()` | ✔ |
| | [app.bsky.contact.getMatches](https://github.com/bluesky-social/atproto/blob/main/packages/api/lexicons/app/bsky/contact/getMatches.json) | `BlueskyAgent.GetContactMatches()` | ✔ |
| | [app.bsky.contact.getSyncStatus](https://github.com/bluesky-social/atproto/blob/main/packages/api/lexicons/app/bsky/contact/getSyncStatus.json) | `BlueskyAgent.GetContactSyncStatus()` | ✔ |
| | [app.bsky.contact.importContacts](https://github.com/bluesky-social/atproto/blob/main/packages/api/lexicons/app/bsky/contact/importContacts.json) | `BlueskyAgent.ImportContacts()` | ✔ |
| | [app.bsky.contact.removeData](https://github.com/bluesky-social/atproto/blob/main/packages/api/lexicons/app/bsky/contact/removeData.json) | `BlueskyAgent.RemoveContactData()` | ✔ |
| | [app.bsky.contact.sendNotification](https://github.com/bluesky-social/atproto/blob/main/packages/api/lexicons/app/bsky/contact/sendNotification.json) | N/A - role-authenticated system endpoint | ❌ |
| | [app.bsky.contact.startPhoneVerification](https://github.com/bluesky-social/atproto/blob/main/packages/api/lexicons/app/bsky/contact/startPhoneVerification.json) | `BlueskyAgent.StartPhoneVerification()` | ✔ |
| | [app.bsky.contact.verifyPhone](https://github.com/bluesky-social/atproto/blob/main/packages/api/lexicons/app/bsky/contact/verifyPhone.json) | `BlueskyAgent.VerifyPhone()` | ✔ |
| **Drafts** | [app.bsky.draft.createDraft](https://endpoints.bsky.app/#bluesky-app/tag/appbskydraft/POST/xrpc/app.bsky.draft.createDraft) | `BlueskyAgent.CreateDraft()` | ✔ |
| | [app.bsky.draft.deleteDraft](https://endpoints.bsky.app/#bluesky-app/tag/appbskydraft/POST/xrpc/app.bsky.draft.deleteDraft) | `BlueskyAgent.DeleteDraft()` | ✔ |
| | [app.bsky.draft.getDrafts](https://endpoints.bsky.app/#bluesky-app/tag/appbskydraft/GET/xrpc/app.bsky.draft.getDrafts) | `BlueskyAgent.GetDrafts()` | ✔ |
| | [app.bsky.draft.updateDraft](https://endpoints.bsky.app/#bluesky-app/tag/appbskydraft/POST/xrpc/app.bsky.draft.updateDraft) | `BlueskyAgent.UpdateDraft()` | ✔ |
| **Embed** | [app.bsky.embed.getEmbedExternalView](https://github.com/bluesky-social/atproto/blob/main/lexicons/app/bsky/embed/getEmbedExternalView.json) | `BlueskyAgent.GetEmbedExternalView()` | ✔ |
| **Feed** | [app.bsky.feed.describeFeedGenerator](https://endpoints.bsky.app/#bluesky-app/tag/appbskyfeed/GET/xrpc/app.bsky.feed.describeFeedGenerator) | `BlueskyAgent.GetFeedGeneratorDescription()` | ✔ |
| | [app.bsky.feed.getActorFeeds](https://endpoints.bsky.app/#bluesky-app/tag/appbskyfeed/GET/xrpc/app.bsky.feed.getActorFeeds) | `BlueskyAgent.GetActorFeeds()` | ✔ |
| | [app.bsky.feed.getActorLikes](https://endpoints.bsky.app/#bluesky-app/tag/appbskyfeed/GET/xrpc/app.bsky.feed.getActorLikes) | `BlueskyAgent.GetActorLikes()` | ✔ |
| | [app.bsky.feed.getAuthorFeed](https://endpoints.bsky.app/#bluesky-app/tag/appbskyfeed/GET/xrpc/app.bsky.feed.getAuthorFeed) | `BlueskyAgent.GetAuthorFeed()` | ✔ |
| | [app.bsky.feed.getFeed](https://endpoints.bsky.app/#bluesky-app/tag/appbskyfeed/GET/xrpc/app.bsky.feed.getFeed) | `BlueskyAgent.GetFeed()` | ✔ |
| | [app.bsky.feed.getFeedGenerator](https://endpoints.bsky.app/#bluesky-app/tag/appbskyfeed/GET/xrpc/app.bsky.feed.getFeedGenerator) | `BlueskyAgent.GetFeedGenerator()` | ✔ |
| | [app.bsky.feed.getFeedGenerators](https://endpoints.bsky.app/#bluesky-app/tag/appbskyfeed/GET/xrpc/app.bsky.feed.getFeedGenerators) | `BlueskyAgent.GetFeedGenerators()` | ✔ |
| | [app.bsky.feed.getFeedSkeleton](https://github.com/bluesky-social/bsky/blob/fe2ebbed667cc71e7c5acb832e717201570d801b/lexicons/app/bsky/feed/getFeedSkeleton.json) | `BlueskyAgent.GetFeedSkeleton()` | ✔ |
| | [app.bsky.feed.getLikes](https://endpoints.bsky.app/#bluesky-app/tag/appbskyfeed/GET/xrpc/app.bsky.feed.getLikes) | `BlueskyAgent.GetLikes()` | ✔ |
| | [app.bsky.feed.getListFeed](https://endpoints.bsky.app/#bluesky-app/tag/appbskyfeed/GET/xrpc/app.bsky.feed.getListFeed) | `BlueskyAgent.GetListFeed()` | ✔ |
| | [app.bsky.feed.getPostThread](https://endpoints.bsky.app/#bluesky-app/tag/appbskyfeed/GET/xrpc/app.bsky.feed.getPostThread) | `BlueskyAgent.GetPostThread()` | ✔ |
| | [app.bsky.feed.getPostVersions](https://github.com/bluesky-social/bsky/blob/2310874c7d20d3eb4735d0e22c6f434d347a58f5/lexicons/app/bsky/feed/getPostVersions.json) | `BlueskyAgent.GetPostVersions()` | ✔ |
| | [app.bsky.feed.getPosts](https://endpoints.bsky.app/#bluesky-app/tag/appbskyfeed/GET/xrpc/app.bsky.feed.getPosts) | `BlueskyAgent.GetPosts()` | ✔ |
| | [app.bsky.feed.getQuotes](https://endpoints.bsky.app/#bluesky-app/tag/appbskyfeed/GET/xrpc/app.bsky.feed.getQuotes) | `BlueskyAgent.GetQuotes()` | ✔ |
| | [app.bsky.feed.getRepostedBy](https://endpoints.bsky.app/#bluesky-app/tag/appbskyfeed/GET/xrpc/app.bsky.feed.getRepostedBy) | `BlueskyAgent.GetRepostedBy()` | ✔ |
| | [app.bsky.feed.getSuggestedFeeds](https://endpoints.bsky.app/#bluesky-app/tag/appbskyfeed/GET/xrpc/app.bsky.feed.getSuggestedFeeds) | `BlueskyAgent.GetSuggestedFeeds()` | ✔ |
| | [app.bsky.feed.getTimeline](https://endpoints.bsky.app/#bluesky-app/tag/appbskyfeed/GET/xrpc/app.bsky.feed.getTimeline) | `BlueskyAgent.GetTimeline()` | ✔ |
| | [app.bsky.feed.searchPosts](https://endpoints.bsky.app/#bluesky-app/tag/appbskyfeed/GET/xrpc/app.bsky.feed.searchPosts) | `BlueskyAgent.SearchPosts()` | ✔ |
| | [app.bsky.feed.searchPostsV2](https://github.com/bluesky-social/bsky/blob/2310874c7d20d3eb4735d0e22c6f434d347a58f5/lexicons/app/bsky/feed/searchPostsV2.json) | `BlueskyAgent.SearchPostsV2()` | ✔ |
| | [app.bsky.feed.sendInteractions](https://github.com/bluesky-social/bsky/blob/fe2ebbed667cc71e7c5acb832e717201570d801b/lexicons/app/bsky/feed/sendInteractions.json) | `BlueskyAgent.SendInteractions()` | ✔ |
| **Graph** | [app.bsky.graph.getActorStarterPacks](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/GET/xrpc/app.bsky.graph.getActorStarterPacks) | `BlueskyAgent.GetActorStarterPacks()` | ✔ |
| | [app.bsky.graph.getBlocks](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/GET/xrpc/app.bsky.graph.getBlocks) | `BlueskyAgent.GetBlocks()` | ✔ |
| | [app.bsky.graph.getFollowers](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/GET/xrpc/app.bsky.graph.getFollowers) | `BlueskyAgent.GetFollowers()` | ✔ |
| | [app.bsky.graph.getFollows](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/GET/xrpc/app.bsky.graph.getFollows) | `BlueskyAgent.GetFollows()` | ✔ |
| | [app.bsky.graph.getKnownFollowers](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/GET/xrpc/app.bsky.graph.getKnownFollowers) | `BlueskyAgent.GetKnownFollowers()` | ✔ |
| | [app.bsky.graph.getList](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/GET/xrpc/app.bsky.graph.getList) | `BlueskyAgent.GetList()` | ✔ |
| | [app.bsky.graph.getListBlocks](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/GET/xrpc/app.bsky.graph.getListBlocks) | `BlueskyAgent.GetListBlocks()` | ✔ |
| | [app.bsky.graph.getListMutes](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/GET/xrpc/app.bsky.graph.getListMutes) | `BlueskyAgent.GetListMutes()` | ✔ |
| | [app.bsky.graph.getLists](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/GET/xrpc/app.bsky.graph.getLists) | `BlueskyAgent.GetLists()` | ✔ |
| | [app.bsky.graph.getListsWithMembership](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/GET/xrpc/app.bsky.graph.getListsWithMembership) | `BlueskyAgent.GetListsWithMembership()` | ✔ |
| | [app.bsky.graph.getMutes](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/GET/xrpc/app.bsky.graph.getMutes) | `BlueskyAgent.GetMutes()` | ✔ |
| | [app.bsky.graph.getRelationships](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/GET/xrpc/app.bsky.graph.getRelationships) | `BlueskyAgent.GetRelationships()` [*](https://github.com/bluesky-social/atproto/issues/2919) | ✔ |
| | [app.bsky.graph.getStarterPack](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/GET/xrpc/app.bsky.graph.getStarterPack) | `BlueskyAgent.GetStarterPack()` [*](https://github.com/bluesky-social/atproto/issues/2920) | ✔ |
| | [app.bsky.graph.getStarterPacks](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/GET/xrpc/app.bsky.graph.getStarterPacks) | `BlueskyAgent.GetStarterPacks()` [*](https://github.com/bluesky-social/atproto/issues/2920) | ✔ |
| | [app.bsky.graph.getStarterPacksWithMembership](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/GET/xrpc/app.bsky.graph.getStarterPacksWithMembership) | `BlueskyAgent.GetStarterPacksWithMembership()` | ✔ |
| | [app.bsky.graph.getSuggestedFollowsByActor](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/GET/xrpc/app.bsky.graph.getSuggestedFollowsByActor) | `BlueskyAgent.GetSuggestedFollowsByActor()` | ✔ |
| | [app.bsky.graph.muteActor](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/POST/xrpc/app.bsky.graph.muteActor) | `BlueskyAgent.Mute()` | ✔ |
| | [app.bsky.graph.muteActorList](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/POST/xrpc/app.bsky.graph.muteActorList) | `BlueskyAgent.MuteActorList()` | ✔ |
| | [app.bsky.graph.muteThread](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/POST/xrpc/app.bsky.graph.muteThread) | `BlueskyAgent.MuteThread()` | ✔ |
| | [app.bsky.graph.searchStarterPacks](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/GET/xrpc/app.bsky.graph.searchStarterPacks) | `BlueskyAgent.SearchStarterPacks()` | ✔ |
| | [app.bsky.graph.searchStarterPacksV2](https://github.com/bluesky-social/bsky/blob/2310874c7d20d3eb4735d0e22c6f434d347a58f5/lexicons/app/bsky/graph/searchStarterPacksV2.json) | `BlueskyAgent.SearchStarterPacksV2()` | ✔ |
| | [app.bsky.graph.unmuteActor](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/POST/xrpc/app.bsky.graph.unmuteActor) | `BlueskyAgent.Unmute()` | ✔ |
| | [app.bsky.graph.unmuteActorList](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/POST/xrpc/app.bsky.graph.unmuteActorList) | `BlueskyAgent.UnmuteActorList()` | ✔ |
| | [app.bsky.graph.unmuteThread](https://endpoints.bsky.app/#bluesky-app/tag/appbskygraph/POST/xrpc/app.bsky.graph.unmuteThread) | `BlueskyAgent.UnmuteThread()` | ✔ |
| **Labelers** | [app.bsky.labeler.getServices](https://endpoints.bsky.app/#bluesky-app/tag/appbskylabeler/GET/xrpc/app.bsky.labeler.getServices) | `BlueskyAgent.GetLabelerServices()`; AppView-owned, not a labeler hosting endpoint | ✔ |
| **Notifications** | [app.bsky.notifications.getPreferences](https://endpoints.bsky.app/#bluesky-app/tag/appbskynotification/GET/xrpc/app.bsky.notification.getPreferences) | `BlueskyAgent.GetNotificationPreferences()` | ✔ |
| | [app.bsky.notification.getUnreadCount](https://endpoints.bsky.app/#bluesky-app/tag/appbskynotification/GET/xrpc/app.bsky.notification.getUnreadCount) | `BlueskyAgent.GetNotificationUnreadCount()` | ✔ |
| | [app.bsky.notification.listActivitySubscriptions](https://endpoints.bsky.app/#bluesky-app/tag/appbskynotification/GET/xrpc/app.bsky.notification.listActivitySubscriptions) | `BlueskyAgent.ListActivitySubscriptions()` | ✔ |
| | [app.bsky.notification.listNotifications](https://endpoints.bsky.app/#bluesky-app/tag/appbskynotification/GET/xrpc/app.bsky.notification.listNotifications) | `BlueskyAgent.ListNotifications()` | ✔ |
| | [app.bsky.notification.putActivitySubscription](https://endpoints.bsky.app/#bluesky-app/tag/appbskynotification/POST/xrpc/app.bsky.notification.putActivitySubscription) | `BlueskyAgent.SetActivitySubscription()` | ✔ |
| | [app.bsky.notifications.putPreferencesV2](https://endpoints.bsky.app/#bluesky-app/tag/appbskynotification/POST/xrpc/app.bsky.notification.putPreferencesV2) | `BlueskyAgent.SetNotificationPreferences()` | ✔ |
| | [app.bsky.notification.updateSeen](https://endpoints.bsky.app/#bluesky-app/tag/appbskynotification/POST/xrpc/app.bsky.notification.updateSeen) | `BlueskyAgent.UpdateNotificationSeenAt()` | ✔ |
| **Unspecced** | app.bsky.unspecced.getAgeAssuranceState | `BlueskyAgent.GetAgeAssuranceState()` | ✔ |
| | [app.bsky.unspecced.getAtmosphereExploreArticleRecommendations](https://github.com/bluesky-social/bsky/blob/fe2ebbed667cc71e7c5acb832e717201570d801b/lexicons/app/bsky/unspecced/getAtmosphereExploreArticleRecommendations.json) | `BlueskyAgent.GetAtmosphereExploreArticleRecommendations()` | ✔ |
| | [app.bsky.unspecced.getAtmosphereExploreTab](https://github.com/bluesky-social/atproto/blob/main/lexicons-overrides/app/bsky/unspecced/getAtmosphereExploreTab.json) | `BlueskyAgent.GetAtmosphereExploreTab()` | ✔ |
| | app.bsky.unspecced.getConfig | | ❌ |
| | [app.bsky.unspecced.getOnboardingSuggestedStarterPacks](https://github.com/bluesky-social/bsky/blob/main/lexicons/app/bsky/unspecced/getOnboardingSuggestedStarterPacks.json) | `BlueskyAgent.GetOnboardingSuggestedStarterPacks()` | ✔ |
| | [app.bsky.unspecced.getOnboardingSuggestedStarterPacksSkeleton](https://github.com/bluesky-social/bsky/blob/main/lexicons/app/bsky/unspecced/getOnboardingSuggestedStarterPacksSkeleton.json) | `BlueskyAgent.GetOnboardingSuggestedStarterPacksSkeleton()` | ✔ |
| | app.bsky.unspecced.getPopularFeedGenerators | `BlueskyAgent.GetPopularFeedGenerators()` | ✔ |
| | app.bsky.unspecced.getPostThreadOtherV2 | `BlueskyAgent.GetPostThreadOtherV2()` | ✔ |
| | app.bsky.unspecced.getPostThreadV2 | `BlueskyAgent.GetPostThreadV2()` | ✔ |
| | [app.bsky.unspecced.getSuggestedFeeds](https://github.com/bluesky-social/atproto/blob/9318bf15b89c4a4c8a070c7e5034d796383cff94/lexicons-overrides/app/bsky/unspecced/getSuggestedFeeds.json) | `BlueskyAgent.GetSuggestedFeedsWithRecommendation()` | ✔ |
| | [app.bsky.unspecced.getSuggestedFeedsSkeleton](https://github.com/bluesky-social/bsky/blob/main/lexicons/app/bsky/unspecced/getSuggestedFeedsSkeleton.json) | `BlueskyAgent.GetSuggestedFeedsSkeleton()` | ✔ |
| | app.bsky.unspecced.getSuggestedStarterPacks | `BlueskyAgent.GetSuggestedStarterPacks()` / `GetSuggestedStarterPacksWithRecommendation()` | ✔ |
| | [app.bsky.unspecced.getSuggestedStarterPacksSkeleton](https://github.com/bluesky-social/bsky/blob/main/lexicons/app/bsky/unspecced/getSuggestedStarterPacksSkeleton.json) | `BlueskyAgent.GetSuggestedStarterPacksSkeleton()` | ✔ |
| | app.bsky.unspecced.getSuggestedUsers | `BlueskyAgent.GetSuggestedUsers()` | ✔ |
| | app.bsky.unspecced.getSuggestedUsersSkeleton | | ❌ |
| | app.bsky.unspecced.getSuggestionsSkeleton | | ❌ |
| | app.bsky.unspecced.getTaggedSuggestions | `BlueskyAgent.GetTaggedSuggestions()` | ✔ |
| | app.bsky.unspecced.getTrendingTopics | `BlueskyAgent.GetTrendingTopics()` | ✔ |
| | app.bsky.unspecced.getTrends | `BlueskyAgent.GetTrends()` | ✔ |
| | app.bsky.unspecced.getTrendsSkeleton | | ❌ |
| | app.bsky.unspecced.initAgeAssurance | | ❌ |
| | app.bsky.unspecced.searchActorsSkeleton | | ❌ |
| | app.bsky.unspecced.searchPostsSkeleton | | ❌ |
| | app.bsky.unspecced.searchStarterPacksSkeleton | | ❌ |
| **Video** | [app.bsky.video.abortUpload](https://endpoints.bsky.app/#bluesky-app/tag/appbskyvideo/GET/xrpc/app.bsky.video.abortUpload) | `BlueskyAgent.AbortUpload()` | ✔ |
| | [app.bsky.video.finishUpload](https://endpoints.bsky.app/#bluesky-app/tag/appbskyvideo/GET/xrpc/app.bsky.video.finishUpload) | `BlueskyAgent.FinishUpload()` | ✔ |
| | [app.bsky.video.getJobStatus](https://endpoints.bsky.app/#bluesky-app/tag/appbskyvideo/GET/xrpc/app.bsky.video.getJobStatus) | `BlueskyAgent.GetJobStatus()` | ✔ |
| | [app.bsky.video.getUploadLimits](https://endpoints.bsky.app/#bluesky-app/tag/appbskyvideo/GET/xrpc/app.bsky.video.getUploadLimits) | `BlueskyAgent.GetUploadLimits()` | ✔ |
| | [app.bsky.video.getUploadStatus](https://endpoints.bsky.app/#bluesky-app/tag/appbskyvideo/GET/xrpc/app.bsky.video.getUploadStatus) | `BlueskyAgent.GetUploadStatus()` | ✔ |
| | [app.bsky.video.startUpload](https://endpoints.bsky.app/#bluesky-app/tag/appbskyvideo/POST/xrpc/app.bsky.video.startUpload) | `BlueskyAgent.StartUpload()` | ✔ |
| | [app.bsky.video.uploadPart](https://endpoints.bsky.app/#bluesky-app/tag/appbskyvideo/POST/xrpc/app.bsky.video.uploadPart) | `BlueskyAgent.UploadPart()` | ✔ |
| | [app.bsky.video.uploadVideo](https://endpoints.bsky.app/#bluesky-app/tag/appbskyvideo/POST/xrpc/app.bsky.video.uploadVideo) | `BlueskyAgent.UploadVideo()` | ✔ |

## Chat Endpoints
| Group | Endpoint | Class / Method | Status |
| ----- | -------- | -------------- | ------ |
| **Actor** | [chat.bsky.actor.deleteAccount](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/actor/deleteAccount.json) | `BlueskyAgent.DeleteChatAccount()` | ✔ |
| | [chat.bsky.actor.exportAccountData](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/actor/exportAccountData.json) | `BlueskyAgent.ExportChatAccountData()` | ✔ |
| | [chat.bsky.actor.getStatus](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/actor/getStatus.json) | `BlueskyAgent.GetActorChatStatus()` | ✔ |
| **Convo** | [chat.bsky.convo.acceptConvo](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/acceptConvo.json) | `BlueskyAgent.AcceptConversation()` | ✔ |
| | [chat.bsky.convo.addReaction](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/addReaction.json) | `BlueskyAgent.AddReaction()` | ✔ |
| | [chat.bsky.convo.deleteMessageForSelf](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/deleteMessageForSelf.json) | `BlueskyAgent.DeleteMessageForSelf()` | ✔ |
| | [chat.bsky.convo.getConvo](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/getConvo.json) | `BlueskyAgent.GetConversation()` | ✔ |
| | [chat.bsky.convo.getConvoAvailability](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/getConvoAvailability.json) | `BlueskyAgent.GetConversationAvailability()` | ✔ |
| | [chat.bsky.convo.getConvoForMembers](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/getConvoForMembers.json) | `BlueskyAgent.GetConversationForMembers()` | ✔ |
| | [chat.bsky.convo.getConvoMembers](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/getConvoMembers.json) | `BlueskyAgent.GetConversationMembers()` | ✔ |
| | [chat.bsky.convo.getLog](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/getLog.json) | `BlueskyAgent.GetConversationLog()` | ✔ |
| | [chat.bsky.convo.getMessages](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/getMessages.json) | `BlueskyAgent.GetMessages()` | ✔ |
| | [chat.bsky.convo.getUnreadCounts](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/getUnreadCounts.json) | `BlueskyAgent.GetUnreadCounts()` | ✔ |
| | [chat.bsky.convo.leaveConvo](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/leaveConvo.json) | `BlueskyAgent.LeaveConversation()` | ✔ |
| | [chat.bsky.convo.listConvoRequests](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/listConvoRequests.json) | `BlueskyAgent.ListConversationRequests()` [*](https://github.com/bluesky-social/atproto/issues/5175) | ✔ |
| | [chat.bsky.convo.listConvos](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/listConvos.json) | `BlueskyAgent.ListConversations()` | ✔ |
| | [chat.bsky.convo.lockConvo](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/lockConvo.json) | `BlueskyAgent.LockConversation()` | ✔ |
| | [chat.bsky.convo.muteConvo](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/muteConvo.json) | `BlueskyAgent.MuteConversation()` | ✔ |
| | [chat.bsky.convo.removeReaction](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/removeReaction.json) | `BlueskyAgent.RemoveReaction()` | ✔ |
| | [chat.bsky.convo.sendMessage](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/sendMessage.json) | `BlueskyAgent.SendMessage()` | ✔ |
| | [chat.bsky.convo.sendMessageBatch](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/sendMessageBatch.json) | `BlueskyAgent.SendMessageBatch()` | ✔ |
| | [chat.bsky.convo.unlockConvo](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/unlockConvo.json) | `BlueskyAgent.UnlockConversation()` | ✔ |
| | [chat.bsky.convo.unmuteConvo](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/unmuteConvo.json) | `BlueskyAgent.UnmuteConversation()` | ✔ |
| | [chat.bsky.convo.updateAllRead](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/updateAllRead.json) | `BlueskyAgent.UpdateAllRead()` | ✔ |
| | [chat.bsky.convo.updateRead](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/convo/updateRead.json) | `BlueskyAgent.UpdateRead()` | ✔ |
| **Group** | [chat.bsky.group.addMembers](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/group/addMembers.json) | `BlueskyAgent.AddMembersToGroup()` | ✔ |
| | [chat.bsky.group.approveJoinRequest](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/group/approveJoinRequest.json) | `BlueskyAgent.ApproveJoinGroupRequest()` | ✔ |
| | [chat.bsky.group.createGroup](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/group/createGroup.json) | `BlueskyAgent.CreateGroup()` | ✔ |
| | [chat.bsky.group.createJoinLink](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/group/createJoinLink.json) | `BlueskyAgent.CreateJoinGroupLink()` | ✔ |
| | [chat.bsky.group.disableJoinLink](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/group/disableJoinLink.json) | `BlueskyAgent.DisableJoinGroupLink()` | ✔ |
| | [chat.bsky.group.editGroup](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/group/createGroup.json) | `BlueskyAgent.EditGroup()` | ✔ |
| | [chat.bsky.group.editJoinLink](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/group/editJoinLink.json) | `BlueskyAgent.EditJoinGroupLink()` | ✔ |
| | [chat.bsky.group.enableJoinLink](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/group/enableJoinLink.json) | `BlueskyAgent.EnableJoinGroupLink()` | ✔ |
| | [chat.bsky.group.getJoinLinkPreviews](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/group/getJoinLinkPreviews.json) | `BlueskyAgent.GetJoinGroupLinkPreviews()` | ✔ |
| | [chat.bsky.group.listJoinRequests](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/group/listJoinRequests.json) | `BlueskyAgent.ListJoinGroupRequests()` | ✔ |
| | [chat.bsky.group.listMutualGroups](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/group/listMutualGroups.json) | `BlueskyAgent.ListMutualGroups()` | ✔ |
| | [chat.bsky.group.rejectJoinRequest](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/group/rejectJoinRequest.json) | `BlueskyAgent.RejectJoinGroupRequest()` | ✔ |
| | [chat.bsky.group.removeMembers](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/group/removeMembers.json) | `BlueskyAgent.RemoveGroupMembers()` | ✔ |
| | [chat.bsky.group.requestJoin](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/group/requestJoin.json) | `BlueskyAgent.RequestJoinGroup()` | ✔ |
| | [chat.bsky.group.updateJoinRequestsRead](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/group/updateJoinRequestsRead.json) | `BlueskyAgent.UpdateJoinGroupRequestsRead()` | ✔ |
| | [chat.bsky.group.withdrawJoinRequest](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/group/withdrawJoinRequest.json) | `BlueskyAgent.WithdrawJoinGroupRequest()` | ✔ |
| **Notification** | [chat.bsky.notification.getPreferences](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/notification/getPreferences.json) | `BlueskyAgent.GetChatNotificationPreferences()` | ✔ |
| | [chat.bsky.notification.putPreferences](https://github.com/bluesky-social/atproto/blob/main/lexicons/chat/bsky/notification/putPreferences.json) | `BlueskyAgent.PutChatNotificationPreferences()` | ✔ |

## AT Protocol Endpoints
| Group        | Endpoint                                                     | Class / Method                | Status |
| ------------ | ------------------------------------------------------------ | ----------------------------- | ------ |
| **Identity** | * _Uses DNS and `.well-known/` endpoint resolution not the API  | `AtProtoAgent.ResolveHandle()` | ✔ |
| | [com.atproto.identity.requestPlcOperationSignature](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/identity/requestPlcOperationSignature.json) | `AtProtoAgent.RequestPlcOperationSignature()` | ✔ |
| | [com.atproto.identity.signPlcOperation](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/identity/signPlcOperation.json) | `AtProtoAgent.SignPlcOperation()` | ✔ |
| | [com.atproto.identity.submitPlcOperation](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/identity/submitPlcOperation.json) | `AtProtoAgent.SubmitPlcOperation()` | ✔ |
| **Labels**   | [com.atproto.label.queryLabels](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/label/queryLabels.json) | `AtProtoAgent.QueryLabels()`; [hosted by `MapBlueskyLabeler()`](labeler/hosting.md) | ✔ |
| | [com.atproto.label.subscribeLabels](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/label/subscribeLabels.json) | `AtProtoFirehose.SubscribeLabelsAsync()`; [hosted by `MapBlueskyLabeler()`](labeler/hosting.md) | ✔ |
| **Labeler issuance** | [dev.idunno.labeler.issuance.getIssuanceStatus](https://github.com/blowdart/idunno.Bluesky/blob/main/lexicons/dev/idunno/labeler/issuance/getIssuanceStatus.json) | `LabelerAgent.GetIssuanceStatus()`; hosted by `MapLabelerAdministration()` | ✔ |
| **Managed space** | [com.atproto.managedspace.checkAccess](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/managedspace/checkAccess.json) | `AtProtoServer.CheckManagedSpaceAccess()` | ✔ |
| **Member space** | [com.atproto.memberspace.listMembers](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/memberspace/listMembers.json) | `AtProtoAgent.ListSpaceMembers()` | ✔ |
| | [com.atproto.memberspace.putMembers](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/memberspace/putMembers.json) | `AtProtoAgent.PutSpaceMembers()` | ✔ |
| | [com.atproto.memberspace.removeMembers](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/memberspace/removeMembers.json) | `AtProtoAgent.RemoveSpaceMembers()` | ✔ |
| **Moderation**   | [com.atproto.moderation.createReport](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/moderation/createReport.json) | `AtProtoAgent.CreateModerationReport()`; [optionally hosted by `MapLabelerModeration()`](labeler/moderation.md) | ✔ |
| | [tools.ozone.inbox.appealActionedSubject](https://github.com/bluesky-social/atproto/blob/main/lexicons/tools/ozone/inbox/appealActionedSubject.json) | `MapLabelerModeration()` label-appeal intake | ✔ |
| **Ozone Moderation** | [tools.ozone.moderation.emitEvent](https://github.com/bluesky-social/atproto/blob/main/lexicons/tools/ozone/moderation/emitEvent.json) | `MapOzoneCompatibility()` label/acknowledgment events only | Partial |
| | [tools.ozone.moderation.getEvent](https://github.com/bluesky-social/atproto/blob/main/lexicons/tools/ozone/moderation/getEvent.json) | `MapOzoneCompatibility()` labeler event inspection | ✔ |
| | [tools.ozone.moderation.getRecord](https://github.com/bluesky-social/atproto/blob/main/lexicons/tools/ozone/moderation/getRecord.json) | `MapOzoneCompatibility()` record display | Partial |
| | [tools.ozone.moderation.getRecords](https://github.com/bluesky-social/atproto/blob/main/lexicons/tools/ozone/moderation/getRecords.json) | `MapOzoneCompatibility()` bounded record display | Partial |
| | [tools.ozone.moderation.getRepo](https://github.com/bluesky-social/atproto/blob/main/lexicons/tools/ozone/moderation/getRepo.json) | `MapOzoneCompatibility()` repository display | Partial |
| | [tools.ozone.moderation.getRepos](https://github.com/bluesky-social/atproto/blob/main/lexicons/tools/ozone/moderation/getRepos.json) | `MapOzoneCompatibility()` bounded repository display | Partial |
| | [tools.ozone.moderation.queryEvents](https://github.com/bluesky-social/atproto/blob/main/lexicons/tools/ozone/moderation/queryEvents.json) | `MapOzoneCompatibility()` labeler event history | Partial |
| | [tools.ozone.moderation.queryStatuses](https://github.com/bluesky-social/atproto/blob/main/lexicons/tools/ozone/moderation/queryStatuses.json) | `MapOzoneCompatibility()` native case status | Partial |
| **Ozone Preview** | [app.bsky.feed.getPostThread](https://github.com/bluesky-social/atproto/blob/main/lexicons/app/bsky/feed/getPostThread.json) | `MapOzoneCompatibility()` authenticated public AppView preview, not original report evidence | Partial |
| **Ozone Report** | [tools.ozone.report.closeReports](https://github.com/bluesky-social/atproto/blob/main/lexicons/tools/ozone/report/closeReports.json) | `MapOzoneCompatibility()` bounded subject closure | Partial |
| | [tools.ozone.report.createActivity](https://github.com/bluesky-social/atproto/blob/main/lexicons/tools/ozone/report/createActivity.json) | `MapOzoneCompatibility()` close activities only | Partial |
| | [tools.ozone.report.getReport](https://github.com/bluesky-social/atproto/blob/main/lexicons/tools/ozone/report/getReport.json) | `MapOzoneCompatibility()` retained report evidence | ✔ |
| | [tools.ozone.report.listActivities](https://github.com/bluesky-social/atproto/blob/main/lexicons/tools/ozone/report/listActivities.json) | `MapOzoneCompatibility()` adapter-created closure history | Partial |
| | [tools.ozone.report.queryReports](https://github.com/bluesky-social/atproto/blob/main/lexicons/tools/ozone/report/queryReports.json) | `MapOzoneCompatibility()` native report inspection | Partial |
| **Ozone Server** | [tools.ozone.server.getConfig](https://github.com/bluesky-social/atproto/blob/main/lexicons/tools/ozone/server/getConfig.json) | `MapOzoneCompatibility()` opt-in host adapter | ✔ |
| **Ozone Setting** | [tools.ozone.setting.listOptions](https://github.com/bluesky-social/atproto/blob/main/lexicons/tools/ozone/setting/listOptions.json) | `MapOzoneCompatibility()` personal media preferences only | Partial |
| | [tools.ozone.setting.upsertOption](https://github.com/bluesky-social/atproto/blob/main/lexicons/tools/ozone/setting/upsertOption.json) | `MapOzoneCompatibility()` personal media preferences only | Partial |
| **Ozone Team** | [tools.ozone.team.listMembers](https://github.com/bluesky-social/atproto/blob/main/lexicons/tools/ozone/team/listMembers.json) | `MapOzoneCompatibility()` opt-in host adapter | ✔ |
| | [tools.ozone.team.listOnlineMembers](https://github.com/bluesky-social/atproto/blob/main/lexicons/tools/ozone/team/listOnlineMembers.json) | `MapOzoneCompatibility()` host-local five-minute authenticated activity | Partial |
| **Repo**     | [com.atproto.repo.applyWrites](https://endpoints.bsky.app/#bluesky-app/tag/comatprotorepo/POST/xrpc/com.atproto.repo.applyWrites) | `AtProtoAgent.ApplyWrites()` | ✔ |
| | [com.atproto.repo.createRecord](https://endpoints.bsky.app/#bluesky-app/tag/comatprotorepo/POST/xrpc/com.atproto.repo.createRecord) | `AtProtoAgent.CreateRecord()` | ✔ |
| | [com.atproto.repo.deleteRecord](https://endpoints.bsky.app/#bluesky-app/tag/comatprotorepo/POST/xrpc/com.atproto.repo.deleteRecord) | `AtProtoAgent.DeleteRecord()` | ✔ |
| | [com.atproto.repo.describeRepo](https://endpoints.bsky.app/#bluesky-app/tag/comatprotorepo/GET/xrpc/com.atproto.repo.describeRepo) | `AtProtoAgent.DescribeRepo()` | ✔ |
| | [com.atproto.repo.getRecord](https://endpoints.bsky.app/#bluesky-app/tag/comatprotorepo/GET/xrpc/com.atproto.repo.getRecord) | `AtProtoAgent.GetRecord()` | ✔ |
| | [com.atproto.repo.importRepo](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/repo/importRepo.json) | `AtProtoAgent.ImportRepo()` | ✔ |
| | [com.atproto.repo.listMissingBlobs](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/repo/listMissingBlobs.json) | `AtProtoAgent.ListMissingBlobs()` | ✔ |
| | [com.atproto.repo.listRecords](https://endpoints.bsky.app/#bluesky-app/tag/comatprotorepo/GET/xrpc/com.atproto.repo.listRecords) | `AtProtoAgent.ListRecords()` | ✔ |
| | [com.atproto.repo.putRecord](https://endpoints.bsky.app/#bluesky-app/tag/comatprotorepo/POST/xrpc/com.atproto.repo.putRecord) | `AtProtoAgent.PutRecord()` | ✔ |
| | [com.atproto.repo.uploadBlob](https://endpoints.bsky.app/#bluesky-app/tag/comatprotorepo/POST/xrpc/com.atproto.repo.uploadBlob) | `AtProtoAgent.UploadBlob()` | ✔ |
| **Server** | [com.atproto.server.createSession](https://endpoints.bsky.app/#bluesky-app/tag/comatprotoserver/POST/xrpc/com.atproto.server.createSession) | `AtProtoAgent.Login()` | ✔ |
| | [com.atproto.server.deleteSession](https://endpoints.bsky.app/#bluesky-app/tag/comatprotoserver/POST/xrpc/com.atproto.server.deleteSession) | `AtProtoAgent.Logout()` | ✔ |
| | [com.atproto.server.describeServer](https://endpoints.bsky.app/#bluesky-app/tag/comatprotoserver/GET/xrpc/com.atproto.server.describeServer) | `AtProtoAgent.DescribeServer()`; also hosted by `MapBlueskyLabeler()` | ✔ |
| | [com.atproto.server.getServiceAuth](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/server/getServiceAuth.json) | `AtProtoAgent.GetServiceAuth()` (DID or exact `AtProtoServiceReference` audience) | ✔ |
| | [com.atproto.server.getSession](https://endpoints.bsky.app/#bluesky-app/tag/comatprotoserver/GET/xrpc/com.atproto.server.getSession) | `AtProtoAgent.GetSession()` | ✔ |
| | [com.atproto.server.refreshSession](https://endpoints.bsky.app/#bluesky-app/tag/comatprotoserver/POST/xrpc/com.atproto.server.refreshSession) | `AtProtoAgent.RefreshSession()` | ✔ |
| **Space** | [com.atproto.space.applyWrites](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/applyWrites.json) | `AtProtoAgent.ApplySpaceWrites()` | ✔ |
| | [com.atproto.space.authorizeSpaceSync](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/authorizeSpaceSync.json) | `AtProtoAgent.AuthorizeSpaceSync()` | ✔ |
| | [com.atproto.space.clearRecords](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/clearRecords.json) | `AtProtoAgent.ClearSpaceRecords()` | ✔ |
| | [com.atproto.space.createRecord](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/createRecord.json) | `AtProtoAgent.CreateSpaceRecord()` | ✔ |
| | [com.atproto.space.createSpace](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/createSpace.json) | `AtProtoAgent.CreateSpace()` | ✔ |
| | [com.atproto.space.deleteRecord](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/deleteRecord.json) | `AtProtoAgent.DeleteSpaceRecord()` | ✔ |
| | [com.atproto.space.deleteSpace](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/deleteSpace.json) | `AtProtoAgent.DeleteSpace()` | ✔ |
| | [com.atproto.space.exportSpaceMeta](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/exportSpaceMeta.json) | `AtProtoAgent.ExportSpaceMeta()` | ✔ |
| | [com.atproto.space.getBlob](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/getBlob.json) | `AtProtoAgent.GetSpaceBlob()` | ✔ |
| | [com.atproto.space.getDelegationToken](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/getDelegationToken.json) | `AtProtoAgent.GetSpaceDelegationToken()` | ✔ |
| | [com.atproto.space.getLatestCommit](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/getLatestCommit.json) | `AtProtoAgent.GetSpaceLatestCommit()` | ✔ |
| | [com.atproto.space.getRecord](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/getRecord.json) | `AtProtoAgent.GetSpaceRecord()` | ✔ |
| | [com.atproto.space.getRepo](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/getRepo.json) | `AtProtoAgent.GetSpaceRepo()` | ✔ |
| | [com.atproto.space.getSpace](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/getSpace.json) | `AtProtoAgent.GetSpace()` | ✔ |
| | [com.atproto.space.importRepo](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/importRepo.json) | `AtProtoAgent.ImportSpaceRepo()` | ✔ |
| | [com.atproto.space.importSpaceMeta](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/importSpaceMeta.json) | `AtProtoAgent.ImportSpaceMeta()` | ✔ |
| | [com.atproto.space.listBlobs](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/listBlobs.json) | `AtProtoAgent.ListSpaceBlobs()` | ✔ |
| | [com.atproto.space.listRecords](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/listRecords.json) | `AtProtoAgent.ListSpaceRecords()` | ✔ |
| | [com.atproto.space.listRepoOps](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/listRepoOps.json) | `AtProtoAgent.ListSpaceRepoOps()` | ✔ |
| | [com.atproto.space.listSpaces](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/listSpaces.json) | `AtProtoAgent.ListSpaces()` | ✔ |
| | [com.atproto.space.listWriters](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/listWriters.json) | `AtProtoAgent.ListSpaceWriters()` | ✔ |
| | [com.atproto.space.putRecord](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/putRecord.json) | `AtProtoAgent.PutSpaceRecord()` | ✔ |
| | [com.atproto.space.removeWriter](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/removeWriter.json) | `AtProtoAgent.RemoveSpaceWriter()` | ✔ |
| | [com.atproto.space.updateSpace](https://github.com/bluesky-social/atproto/blob/62331a5da19d7f89334540e7196e4a6f84c6ca83/lexicons/com/atproto/space/updateSpace.json) | `AtProtoAgent.UpdateSpace()` | ✔ |
| **Sync** | [com.atproto.sync.getBlob](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/sync/getBlob.json) | `AtProtoAgent.GetBlob()` | ✔ |
| | [com.atproto.sync.getBlocks](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/sync/getBlocks.json) | `AtProtoAgent.GetBlocks()` | ✔ |
| | [com.atproto.sync.getHostStatus](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/sync/getHostStatus.json) | `AtProtoAgent.GetHostStatus()` | ✔ |
| | [com.atproto.sync.getLatestCommit](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/sync/getLatestCommit.json) | `AtProtoAgent.GetLatestCommit()` | ✔ |
| | [com.atproto.sync.getRecord](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/sync/getRecord.json) | `AtProtoAgent.GetSyncRecord()` | ✔ |
| | [com.atproto.sync.getRepo](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/sync/getRepo.json) | `AtProtoAgent.GetRepo()` | ✔ |
| | [com.atproto.sync.getRepoStatus](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/sync/getRepoStatus.json) | `AtProtoAgent.GetRepoStatus()` | ✔ |
| | [com.atproto.sync.listBlobs](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/sync/listBlobs.json) | `AtProtoAgent.ListBlobs()` | ✔ |
| | [com.atproto.sync.listHosts](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/sync/listHosts.json) | `AtProtoAgent.ListHosts()` | ✔ |
| | [com.atproto.sync.listRepos](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/sync/listRepos.json) | `AtProtoAgent.ListRepos()` | ✔ |
| | [com.atproto.sync.listReposByCollection](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/sync/listReposByCollection.json) | `AtProtoAgent.ListReposByCollection()` | ✔ |
| | [com.atproto.sync.requestCrawl](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/sync/requestCrawl.json) | `AtProtoAgent.RequestCrawl()` | ✔ |
| | [com.atproto.sync.subscribeRepos](https://github.com/bluesky-social/atproto/blob/main/lexicons/com/atproto/sync/subscribeRepos.json) | `AtProtoFirehose.SubscribeReposAsync()` | ✔ |

## Jetstream v2 Archive Endpoints

| Group | Endpoint | Class / Method | Status |
| ----- | -------- | -------------- | ------ |
| **Archive** | [network.bsky.jetstream.getBlock](https://github.com/bluesky-social/jetstream/blob/main/lexicons/network/bsky/jetstream/getBlock.json) | `AtProtoServer.GetBlock()` | ✔ |
| | [network.bsky.jetstream.getSegment](https://github.com/bluesky-social/jetstream/blob/main/lexicons/network/bsky/jetstream/getSegment.json) | `AtProtoServer.GetSegment()` | ✔ |
| | [network.bsky.jetstream.listSegments](https://github.com/bluesky-social/jetstream/blob/main/lexicons/network/bsky/jetstream/listSegments.json) | `AtProtoServer.ListSegments()` | ✔ |
| | [network.bsky.jetstream.planSnapshot](https://github.com/bluesky-social/jetstream/blob/main/lexicons/network/bsky/jetstream/planSnapshot.json) | `AtProtoServer.PlanSnapshot()`; `AtProtoJetstream.SnapshotAsync()` / `ReplayAsync()` | ✔ |

## Jetstream Spaces Endpoints

| Group | Endpoint | Class / Method | Status |
| ----- | -------- | -------------- | ------ |
| **Spaces** | [network.bsky.jetstream.spaces.getStatus](https://github.com/bluesky-social/jetstream-spaces/blob/main/lexicons/network/bsky/jetstream/spaces/getStatus.json) | `AtProtoServer.GetJetstreamSpacesStatus()` | ✔ |
