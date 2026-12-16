# <a name="makingRequests">Making requests to Bluesky</a>

Making requests to Bluesky is done through the `BlueskyAgent` class. Once you authenticate using `agent.Login()` or via [OAuth](connecting.md#oauth),
the agent manages your "session", the tokens necessary to make authenticated requests are stored, refreshed automatically
and added to any authenticated API requests.

[!include[Untrusted data warning](includes/untrusted-data-warning.md)]

## <a name="understandingResults">Understanding responses from Bluesky</a>

Almost every API call through an agent returns an `AtProtoHttpResult<T>`. This approach, which you may recognize from ASP.NET Core,
avoids the use of exceptions should the HTTP call fail, and allows you to view any extra error information the Bluesky APIs may return.

`AtProtoHttpResult<T>` has properties to help you determine the success or failure of the call. These include

* The `Succeeded` property, a `boolean` indicating whether the API call was successful or not,
* The `StatusCode` property containing the HTTP status code from the API call,
* The `Result` property, containing the result of the API call. This may be null if a call was unsuccessful,
* The `AtErrorDetail` property, containing any detailed error messages from the API if any were returned,
* The `CredentialRefresh` property, containing the outcome if an expired-token response triggered a refresh.

If a request is **successful** the `Succeeded` property on the returned result instance will be `true`, the `Result` property will not be null, and
the `StatusCode` property will be `HttpStatusCode.OK`.

If a request has **failed**, either at the HTTP or the API layer then the `Succeeded` property on the returned result will be `false`, and
the `Result` property will likely be `null`. The `StatusCode` property will contain the HTTP status code that was returned by the API call, and,
if the API call reached the API endpoint the `AtErrorDetail` property will probably contain any error message returned by the endpoint.

When an agent receives `ExpiredToken` for its current credentials, or, for OAuth credentials, a `401 Unauthorized` response
with a `WWW-Authenticate: DPoP error="invalid_token"` challenge, it may refresh them before returning the original failure.
The original request is **not replayed**. Check `CredentialRefresh.Status` before deciding whether to retry; an
`OutcomeUnknown` refresh may have spent the refresh token. Persistence callback exceptions propagate even though the
new credentials have already been published.

For example, a login call returns an `AtProtoHttpResult<bool>`. To check the login succeeded you would

1. Check that the `Succeeded` property is true, which indicates the underlying request returned a `HttpStatusCode.OK` status code, and an available result.
2. If `Succeeded` is `true` you can continue on your way

   If `Succeeded` is `false` you use the `StatusCode` property to examine the HTTP status code returned by the API, then
   1. If the `StatusCode` property is `HttpStatusCode.OK` then the API call succeeded but no result was returned.
   2. Use the `AtErrorDetail` property to view any extended error information returned by the API, which may have an `Error` and a `Message` set.

Let's add some basic error checking to the Hello World code you wrote in [getting started.](../index.md)

[!code-csharp[](./code/helloWorldErrorChecked.cs?highlight=9,13-16,19-25)]

* Line 9 you can see a call to `loginResult.Succeeded`, ensuring that any attempt to post only happens if the call to `Login` was successful,
* Lines 13-16 show a reaction if the call to `Post()` failed, and
* Lines 19-25 show how you can check for any API errors that might be returned.

> [!TIP]
> `AtProtoHttpResult<T>` has an `EnsureSucceeded()` method which will throw an `AtProtoHttpRequestException` if the `Succeeded` property is false.
> This can be used while testing code, or even during development before you implement error handling.

## Handling errors

The `AtProtoHttpResult<T>` class provides a way to handle errors returned by the API. You can use the `AtErrorDetail` property to access detailed error information,
if an error occurred at the API layer.

`AtErrorDetail` is a base class for errors, and the API may return a more specific error type, such as `AuthenticationRequired` or `RecordNotFound`.
You can check for these types using [pattern matching](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/operators/patterns).

Supported error types for AtProto API calls include:

* `AccountNotFound`
* `AccountTakedown`
* `AuthenticationRequired`
* `AuthFactorTokenRequired`
* `BadExpiration`
* `BlobNotFound`
* `BlockNotFound`
* `ConsumerTooSlow`
* `DidDeactivated`
* `DidNotFound`
* `DuplicateCreate`
* `ExpiredToken`
* `Forbidden`
* `FutureCursor`
* `HandleNotAvailable`
* `HandleNotFound`
* `HeadNotFound`
* `HostBanned`
* `HostNotFound`
* `IncompatibleDidDoc`
* `InternalServerError`
* `InvalidEmail`
* `InvalidHandle`
* `InvalidInviteCode`
* `InvalidPassword`
* `InvalidRequest`
* `InvalidSwap`
* `InvalidToken`
* `MethodNotImplemented`
* `NotAcceptable`
* `NotEnoughResources`
* `PayloadTooLarge`
* `RateLimitExceeded`
* `RecordNotFound`
* `RepoDeactivated`
* `RepoNotFound`
* `RepoSuspended`
* `RepoTakenDown`
* `TokenRequired`
* `UnresolvableDid`
* `UnsupportedDomain`
* `UnsupportedMediaType`
* `UpstreamFailure`
* `UpstreamTimeout`
* `XrpcNotSupported`

Supported error types for Bluesky API calls include:

* `AccountSuspended`
* `ActorNotFound`
* `BadAspectRatio`
* `BadQueryString`
* `BlockedActor`
* `BlockedByActor`
* `BlockedSubject`
* `ConversationLocked`
* `ConvoLockedByModeration`
* `DailyLimitExceeded`
* `DraftLimitReached`
* `EnabledJoinLinkAlreadyExists`
* `FollowRequired`
* `InsufficientRole`
* `InvalidCode`
* `InvalidConversation`
* `InvalidJoinRequest`
* `InvalidPartNumber`
* `LinkAlreadyEnabled`
* `LinkDisabled`
* `MemberLimitReached`
* `MessageDeleteNotAllowed`
* `MessagesDisabled`
* `MissingParts`
* `NewAccountCannotCreateGroup`
* `NoJoinLink`
* `NotFollowedBySender`
* `NotFound`
* `OwnerCannotLeave`
* `PartSizeMismatch`
* `ReactionInvalidValue`
* `ReactionLimitReached`
* `ReactionMessageDeleted`
* `ReactionNotAllowed`
* `RecipientNotFound`
* `ReplyTargetNotFound`
* `ServiceOverloaded`
* `TooManyOpenUploads`
* `UnknownFeed`
* `UnknownList`
* `UnsupportedCollection`
* `UnsupportedContentType`
* `UploadAborted`
* `UploadAlreadyCompleted`
* `UploadExpired`
* `UploadFailed`
* `UploadForbidden`
* `UploadNotFound`
* `UploadNotReady`
* `UserForbidsGroups`
* `UserKicked`
* `VideoTooLarge`
* `VideoTooLong`
