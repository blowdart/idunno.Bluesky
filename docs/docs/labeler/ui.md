# Xenon moderation web UI

The optional `idunno.Bluesky.AspNet.Labeler.UI` package provides a server-rendered,
accessible Xenon administration interface for reports, moderation cases and appeals,
manual account and record labels, audit, policy, team administration, and labeler
lifecycle operations. It uses the shared label administration dispatcher: it does not
create a separate authorization, issuance, or audit path.

Xenon uses the locally bundled Inter variable font, including its italic face,
with system-font fallbacks and non-blocking font loading. No font requests go to
Google Fonts or a CDN. The public Acknowledgements page credits The Inter Project Authors and links to
the bundled SIL Open Font License 1.1. JSON displays and editors, code blocks,
and fixed-width identifiers use locally bundled Google Sans Code with programming
ligatures disabled. Its normal and italic variable fonts, SIL Open Font License
1.1, and trademark notice are also included and linked from the Acknowledgements page.
The footer links to `/Xenon/Acknowledgements` rather than repeating these credits.
The same page renders the third-party software notices embedded from `THIRD-PARTY-NOTICES.txt`
and offers them as a plain-text download at `/Xenon/Acknowledgements?handler=Text`, which the
CLI Downloads page also links. Host containers include the file at `/app/THIRD-PARTY-NOTICES.txt`.

On Team, select a member's verified handle to fill the
Change member form with their handle and current role. Select an action,
provide a reason, and choose **Update**. Enrollment and membership updates use the
submit button without an additional confirmation checkbox.
The current owner also has a **Labeler ownership** panel at the bottom of Team, collapsed
by default. Expand it, enter another active
Administrator's handle and a reason, confirm the handover, and choose **Transfer ownership**.
The new owner receives protection from removal, suspension and demotion, along with control
of the remote administration and issuance switch. The former owner remains an ordinary Administrator. Only the
new owner can transfer ownership back; the handover does not change roles or local bindings.
Role names have clipboard-check (Issuer), eye (Viewer), gavel (Moderator) and user-gear (Administrator)
glyphs. Removed members use muted text while retaining their identity links and
explicit Removed status. A single Status column distinguishes Active, Suspended
and Removed members instead of separate boolean columns, with circle-check,
circle-pause and circle-xmark glyphs beside the respective state names.
Search accepts a complete DID or verified handle (with or without `@`) and includes
removed members. Filtering applies before counting and paging and is retained
when sorting. With JavaScript enabled, the role label and selector are hidden
unless the selected membership action is Change role; without scripting, the
role remains available and is used only for Change role.

Policy pages describe checks, publication and label withdrawals in plain language.
The publication confirmation explicitly warns that completed withdrawals are not
undone if publishing the new policy fails. Technical identifiers remain available
for troubleshooting; progress counts refer to label-history entries, not labels
removed or confirmation that other apps have received them.

Lifecycle uses plain-language retirement actions and calls the grace period the
waiting period. Detailed progress counters are available under **Technical details**.
Permanent retirement, label-history deletion and signing-key removal retain separate
warnings and confirmation steps. Recording a stopped process or removed key is
the operator's account of their checks, not independent verification by Xenon.

Team and manual-label pages explain account permissions and account-versus-content
labels in plain language. Content-version identifiers (CIDs) remain visible, with
guidance distinguishing a specific version from labels applying across future edits.
Edited posts show **Post history** on report and case pages. Separate cards put
the reported version first and keep each version's text and available media
together. The cards sit side by side when space allows and stack on narrower
screens. **Open current version of post on Bluesky** opens the live post.
The reported and current CIDs are shown together under **Technical details**,
along with AppView metadata.
Labels pinned to multiple post versions display
their CIDs; a URI-wide manual withdrawal or case withdrawal removes the selected
value from every active version in one atomic decision, while a CID-pinned manual
withdrawal affects only that version. Case report choices and history use the same terminology. UI errors and
confirmations explain the next action without changing confirmation requirements.
Uncertain-result messages preserve instructions to retry unchanged requests with
their original tracking IDs; completed account writes and withdrawals are not
described as rolled back. Shared administration-service errors use the same
plain-language terminology in Xenon and the CLI, retaining their error codes
and diagnostic details.

Home, search, report and appeal lists, and audit history use plain-language labels.
Standard report reasons have readable names; custom reason identifiers are preserved.
Audit actions have readable names with their original identifiers in tooltips.
List counts use singular wording for one item. Terms and Privacy explain operator
responsibilities, sign-in storage, external requests and data retention in plain
language without replacing the operator's required service-specific disclosures.

## Browser security headers

Xenon HTML and its Bluesky sign-in pages send a restrictive Content Security Policy (CSP).
Scripts, styles, fonts and media must come from the same origin; inline scripts/styles,
`eval`, embedding frames, document base URLs and plugins are not allowed.
Images may also use `data:` previews and external HTTPS account images. Connections are
limited to the same origin and `https://public.api.bsky.app` for team handle suggestions.
The default for every other resource type is `default-src 'none'`.

Forms normally submit only to the same origin. The sign-in and Policy pages additionally
allow HTTPS form navigation because browsers can apply `form-action` to OAuth redirects
after a POST, and the authorization server is discovered from the submitted account.
This exception does not allow external scripts, styles or arbitrary network connections.
The policy does not require `unsafe-inline` or `unsafe-eval`.
JSON APIs, OAuth metadata, downloads and callback redirects are unchanged by this HTML-only
policy. The canonical host also configures production HTTPS
[HSTS and trusted proxy handling](deployment.md#native-oauth-and-tls-forwarding).

## Account reports and reason compatibility

Loading a current policy or saved draft shows its stored report scope unchanged.
**Match policy reporting scope**, under **Where moderators can apply labels**,
copies the current editor declaration's account, content and content-type permissions
to the label-issuance controls. An omitted content-type restriction allows all types;
an empty restriction allows none. Save or update the draft to retain the change;
the button neither saves nor publishes it.
Draft save/update results return to the page introduction so confirmation and error
messages remain visible, while retaining the submitting editor tab.
Account-report compatibility normalization is applied when editing report controls
or saving a draft, not when loading it. Adding `app.bsky.actor.profile` to a draft
does not change the public policy until that draft is published.

Loading an unpublished draft prefills its Policy ID and changes the section heading
to **Update a draft policy**, with an **Update draft** save action. Updates replace that draft's current contents while preserving
prior audit and operation history. **Delete draft** is also available in the editor.
Loading the current policy or clearing the editor starts a new draft instead.
Policies already selected for publication cannot be edited or deleted.
Saving or updating a draft retains the Labels, Moderation Policy, or Advanced tab
from which it was submitted. The Current State tab lists unpublished drafts for
loading, publication, and deletion; listed drafts are not necessarily active policies.
The editor identifies its shared working copy as **Working on policy draft:**
across Labels, Moderation Policy, and Advanced. Its action row contains **Clear all**,
**Delete draft** (when editing a saved draft), and **Reset to current policy**.
Resetting starts a new draft based on the current policy without changing saved drafts.
For a saved draft, **Publish policy** opens Publication with that draft preselected.
It does not publish automatically; save any unsaved edits before publication.

The policy editor automatically includes `app.bsky.actor.profile` in a restricted
report collection list when account reports are selected, because Bluesky applies
that filter to account report destinations too. This also permits profile-record
reports when record reports are enabled. Unrestricted collection lists remain
unrestricted, and label-issuance permissions are unchanged. Removing account report
support does not remove explicitly listed profile-record support.

In report reasons, **General Other** is `tools.ozone.report.defs#reasonOther` and
**Other (legacy)** is `com.atproto.moderation.defs#reasonOther`. They express the same
reason using different identifiers; select both to accept either.

## Account and record details

Use the arrow-up-right-from-square glyph beside an account or record in Cases,
Reports, Appeals, Search or Mutes to open its read-only Xenon details in a new
tab. The glyph matches Ozone's arrow-out-of-a-square navigation. Details separate
the handle, DID, collection, record key, URI and current CID, and include expandable
formatted record JSON. Account subjects show account-level labels; record subjects
show this labeler's labels applying to the current record version, not labels for
another version. Self-labels and Bluesky moderation labels are shown separately;
failed checks are not reported as "None".

Account details include the public profile record and preview without treating
profile-record labels as account labels. Posts, profiles, lists and starter packs
also have rendered previews using personal media-warning preferences. Other record
collections have metadata, labels and JSON without a rendered preview. The current
CID appears only in the metadata, and the standalone preview has no separator line.

These pages require active team membership and do not change moderation state.
They display current public content, not archived report evidence. The original
reported URI and any supplied CID remain on the report and case pages.

## Escalated review

Moderators can choose **Escalate case**, optionally supplying a reason, to flag an
unresolved case for further review. Escalation keeps the current assignee, reports,
appeals and labels unchanged; it does not restrict the case to administrators.
The **Escalated** filter is available in Cases, Reports and Appeals. An amber
Font Awesome `triangle-exclamation` badge and explicit **Escalated** text highlight
the case in lists and details, alongside any independent appeal/report outcome.
Normal moderation decisions can handle the escalated work and resolve the case;
if selected work remains, the case returns to **In review**.

**Acknowledge and close case** marks the exact case's reports as reviewed without
changing labels. It also ends escalation. Pending appeals are not decided by
acknowledgment and keep the case in review; use the appeal decision controls to
review them explicitly. The optional reason, protected case revision and stable
operation identity use the same atomic decision and unchanged-retry handling as
label review.

## Enabling the UI in the standalone host

The canonical labeler host keeps the UI disabled by default. Enable optional
moderation and the UI with:

```text
LabelerModeration__Enabled=true
LabelerUI__Enabled=true
```

The UI requires `LabelerModeration__Enabled=true`; the host rejects a configuration
that enables the UI without the moderation backend. Existing local administration
and remote administration, including remote CLI and bot issuance, remain independently configurable.
When enabling Xenon, also supply the secret
`Labeler__DataProtection__Certificate` as a base64 PKCS#12 RSA bundle so persisted
authentication keys are encrypted; the host fails startup if it is missing. The
[deployment guide](deployment.md#required-configuration) documents certificate rotation and recovery.

Set `LabelerAdministration__RemoteMode=WebUiControlled` or `LabelerAdministration__IssuanceMode=WebUiControlled`
in the standalone host to let the owner control remote administration or bot issuance from Xenon. The
**Team and membership** page shows, under **Remote administration and bot issuance**, whether each
feature is enabled and whether server settings or the owner switch controls it. It offers the durable
switch only to the current owner, initially the DID that completed the one-time local bootstrap. Administrator
role alone is insufficient. One switch controls every feature set to `WebUiControlled`: remote
administration covers the remote CLI and authenticated Ozone methods, and bot issuance covers
[bot label issuance](agent.md#prerequisites-for-label-issuance). Every change is committed with its audit event; protected
local administration remains available when the switch is off. See the
[remote administration control modes](administration.md#remote-administration-control-modes)
for configuration precedence and owner identity details.

The host registers Bluesky authentication and its sign-in pages only when the UI is
enabled. Browse to `/Xenon` and sign in through the Bluesky authentication pages. The
host must be served over HTTPS in production. If it is behind a proxy, configure only
the trusted forwarded-header proxies described in the
[standalone deployment guide](deployment.md).

When enabled, the host also serves the website's OAuth metadata at
`/oauth-client-metadata.json`. Its client ID and `/Bluesky/Callback` redirect default
to the configured `Labeler:PublicEndpoint` origin. Sign-in requests `atproto` and
`rpc:app.bsky.actor.getProfile?aud=did%3Aweb%3Aapi.bsky.app%23bsky_appview`
to establish identity and populate the signed-in user's profile claims. The same OAuth options drive sign-in and
metadata generation. Host configuration under `BlueskyAgent:OAuthOptions` can
override these defaults, including client signing keys; metadata publishes only
their public components. Invalid metadata configuration fails at startup.

The separate `/native-client-metadata.json` document remains available for the
desktop CLI, with its native application type, loopback callback and administrative
scope superset. Both documents are public and are served before authentication.
For a development HTTPS tunnel, set `Labeler:PublicEndpoint` to its stable HTTPS
origin and make the metadata publicly fetchable without a tunnel access-login
page. Configure trusted forwarding as for any other reverse proxy.

## Adding the UI to another host

Register label administration, the Bluesky authentication handler, and its sign-in
UI before adding the Xenon pages. Then put authentication and authorization middleware
before the mapped Razor Pages:

```csharp
builder.Services
    .AddAuthentication(BlueskyAuthenticationDefaults.AuthenticationScheme)
    .AddBluesky()
    .AddBlueskyAuthenticationUI();
builder.Services.AddAuthorization();
builder.Services.AddBlueskyClaimsTransformer();
builder.Services.AddBlueskyOAuthClientMetadata();
builder.Services.AddLabelerUI();

// After building the application:
app.UseBlueskyOAuthClientMetadata();
app.UseAuthentication();
app.UseAuthorization();
app.MapStaticAssets();
app.MapRazorPages().WithStaticAssets();
```

Configure `BlueskyAgent:OAuthOptions` with the custom host's HTTPS metadata client ID,
callback URI and required scopes before publishing its metadata.
Include the read-only profile permission above when using the claims transformer.
The header displays the transformed handle and a rounded avatar; clicking either
opens an accessible account dropdown containing Sign out. When profile claims are
unavailable, it shows Account and a neutral avatar placeholder instead of inventing
a handle. The avatar uses the authentication library's safe URI accessor and loads
without a referrer. Existing sessions need a fresh sign-in to grant the added profile
permission. Profile enrichment does not grant moderation authority.
The UI package does not enable or configure authentication for custom hosts. A host
must configure its authentication cookie/data-protection lifecycle, HTTPS, and
forwarded headers according to its deployment needs.

For the optional `/Xenon/ForwardedHeaders` diagnostic page to show values received before
forwarded-header processing, call `app.UseLabelerForwardedHeadersDiagnostics()` after any
path-base middleware and before `app.UseForwardedHeaders()`. The middleware captures only
GET requests for that page; the page remains restricted to signed-in team members.
It does not configure proxy trust. See the [standalone deployment guide](deployment.md)
for how to interpret the untrusted values.

## Authorization and operations

Every administrative page requires an authenticated Bluesky DID. The UI derives the actor only from
the authenticated principal; forms cannot choose the acting identity. A trusted
server-side adapter asks the administration store to create short-lived browser
caller evidence for an active team member. The evidence expires after ten minutes,
and the shared dispatcher rechecks membership, role, revocation, operation-specific
permissions, and concurrency at the point of each operation. Removing or suspending
a member therefore prevents further administrative actions even while their browser
cookie remains valid.

Navigation is role-aware, but it is not the security boundary: page handlers and the
shared dispatcher enforce authorization server-side. Mutating forms use Razor Pages
antiforgery validation, explicit confirmation for sensitive operations, durable
operation IDs, and backend revision/conflict results. A failed or disconnected
request can be retried using its operation ID; lifecycle work can be inspected and
advanced again after a host restart because progress is stored by the backend.

Lifecycle uses [action-specific retirement preflight](retirement.md) followed by a separate
confirmation submission, not the former generic checkbox. It shows saved scan/negation/publication
checkpoints, activity versus actual progress, pause reasons, maintenance blockers and recovery.
Begin/resume authorize server-side background work independently of browser lifetime. Grace
requires an explicit 1-365 day choice with no pre-filled value; completion records a nonblank
availability attestation. Purge and key-removal request/attestation have separate previews and
challenges. Purge retains moderation and administrative audit; key removal is operator-attested,
not verified deletion. Neither action erases backups or downstream copies.
Retired/Purged Lifecycle also offers a separately challenged stopped-process attestation for
each exact registered host. Independently verify shutdown first; stale heartbeat or missing
contact is not evidence. Recording it invalidates prior previews, so prepare a fresh key-removal
attestation afterwards. This does not start rotation, stop a process or verify secret deletion.

While the labeler is active and has never issued a label, Lifecycle also shows **Start the label
stream at a later number**. Use it only when a new database replaces a
[lost or reset one](troubleshooting.md#if-you-lose-or-reset-the-label-database). An Administrator
enters the first label number, a tracking ID and a reason, reviews the change, then types the number
again to confirm. It's the same audited, forward-only operation as the CLI's
[`stream start-at`](cli.md#label-stream-start), and the section disappears once the first label is issued.

Identity displays use `DidHandleCache` to show bidirectionally verified handles.
Lists expose the canonical DID (or exact record URI) on hover and keyboard focus;
Escape dismisses the tooltip. Details show the handle followed by the canonical
identifier. When resolution fails, the DID remains visible with "Handle unavailable."
Handles are cached for one hour and failed resolutions for one minute; they are
display aids, never replacements for persisted DIDs, authorization or record targets.
A custom host can register its own `IDidHandleResolver` before `AddLabelerUI`.

List tables show 16 rows per page, with right-aligned Previous/Next navigation and
the current/total page count. Column headers sort the complete filtered dataset,
not just the visible rows; received dates default to newest first. Subject sorting
uses the canonical DID or AT URI, not a mutable display handle. Case queues expose
workflow tabs and expandable filters. Each author summary counts all retained
reports to this labeler, including handled reports, and distinct record URIs
regardless of CID. Account reports contribute to the report total, not the record
count. Hover or keyboard focus explains both counts; report volume is not a finding
of wrongdoing.
The Cases list shows these counts in a compact author-card icon's hover/focus
details. Subject lists show a target icon and a readable description such as
"Post by @handle" or "List by @handle"; profiles/accounts show just the handle
beside a person icon. Feeds, starter packs and other records have distinct
descriptions, while the full canonical identifier remains available in the
identity tooltip. Icons are decorative; the text and canonical identifiers
carry the meaning. Subject icons are unmodified Font Awesome Free 7.3.1 SVGs
bundled locally under CC BY 4.0, with their upstream license notice and Acknowledgements page
credit. No Font Awesome CDN, external font or icon script is requested.
The same local icons provide author cards, search, workflow statuses, the
UTC/Local globe, account controls and verified-account cautions. In-review work
uses a clipboard-check icon, distinct from unresolved work's exclamation circle.
The status column is globally sortable. Checks distinguish resolved/handled work,
an exclamation circle identifies unresolved work, and scales identify pending
appeals; visible text carries the meaning without relying on color. Only Cases,
Reports and Appeals display live open-work totals in the navigation.
Every authorized page also prefixes its browser title with `C:<cases> R:<reports>
A:<appeals>`. JavaScript refreshes these totals and the navigation every 30 seconds,
including in background tabs, and when a tab becomes visible. Browsers may throttle
or suspend background tabs, so updates are best effort rather than notifications.
Failed refreshes mark the title and displayed counts as stale; expired sign-in or
revoked team access stops updates and asks the operator to reload. Without JavaScript,
counts reflect the last page load.
The Appeals list defaults to Pending; selecting All includes completed appeals and
is preserved when sorting or paging. Completed outcomes display as "Labels withdrawn",
"Labels changed" and "Labels kept" rather than Withdrawn, Replaced and Upheld.
Reports default to Unresolved, with Handled and All status filters. Filtering happens
before counting and paging, and sorting or paging preserves the selected status.
Reports and Appeals use a filter-icon button with an accessible action label.

The top-bar search box has a magnifying-glass submit button and searches reports
and appeals together. It matches case-insensitive partial subject handles,
canonical DIDs/record URIs, original report text, externally submitted appeal
messages and retained resolution reasons. Punctuation such as `%` and `_` is
literal, not a wildcard. Results are globally ordered newest first, counted and
paged in groups of 16.
Verified subject handles are indexed in the database by a bounded background
worker, not resolved synchronously for every search. Observations expire after
one hour and failed verification removes the previous handle match. Search
explicitly reports pending or unavailable handle coverage; original text remains
searchable. Handle indexing resolves public identities only and never sends report
or appeal text to an identity service. Search itself always rechecks live team
authority. Search terms appear in the browser's URL/history: deployers should
exclude query strings from access logs and treat browser history as confidential.

Report numbers open details with direct Bluesky links and locally rendered current
content. Record subjects show their AT URI beneath the subject summary and above
the reported CID, with both identifier values aligned in a shared column.
Previews include
post/profile previews and list/starter pack names and descriptions. The server resolves the author's DID document and reads
the current post, profile, list or starter pack record anonymously from its HTTPS PDS, including
record-referenced raster blobs. Moderator block relationships and AppView filtering
do not gate this content. The fixed anonymous public AppView supplies supplementary
handle/verification metadata and profile counts; an AppView failure does not hide repository content.
Profile previews use a full-width banner and overlapping circular avatar above the
name, handle and bio. Anonymous AppView metadata also supplies follower, following
and post counts when available; these counts are omitted if AppView is unavailable.
The read-only card does not show viewer relationships or follow/message controls.
No third-party embeds or remote browser media requests are used for reported content.
PDS resolution and media reads use a handler that checks resolved destination IP
addresses at connection time and rejects loopback, link-local and private
addresses, including cloud metadata endpoints. Automatic redirects and cookies
are disabled. The signed-in user's
own header avatar is separate and loads from its transformed profile URI.
Missing/deleted/restricted content produces
an explicit unavailable preview, not a failed moderation action. A differing record
CID is highlighted: current content is not preserved evidence of the reported version.
The general current-content disclaimer and duplicate current CID are omitted when the fetched record CID
matches the reported CID; it remains when no comparison is possible or the CIDs differ.
Images are limited to ten MiB each, with up to four post images or twenty gallery
images. Profile avatars and banners come from their repository blob references.
Media starts blurred when the current record self-labels adult, sexual, nude or
graphic content, or Bluesky moderation applies those warnings or `!hide`/`!warn`.
Xenon also respects Bluesky's custom label definitions marked adult-only or
media-blurring (including sensitive content and self-harm); ordinary spam and
impersonation labels alone do not blur images. Anonymous label reads go to the
fixed Bluesky moderation service, not a subject-selected endpoint, and match the
account or exact record URI and current CID. Negated, expired, unrelated and
different-CID labels are not applied.

The smaller warning below the preview has an exclamation-circle icon and identifies
self-labels separately from Bluesky moderation, without repeating control instructions.
Videos use inline, viewport-bounded native controls with `preload="none"` and no autoplay.
The browser does not need to open a dialog; playback starts only at the moderator's request.
The existing authorized, expiring local media route still fetches the bounded MP4 blob;
the browser never receives an arbitrary upstream media URL.

**Preferences** under the user dropdown configures **Blur**, **Grayscale** and
**Translucent** independently for `graphic-media`, `porn`, `nudity`, `sexual` and
`self-harm`. Settings are private to the authenticated team member on this labeler,
persist on the server across browsers and restarts, and default to blur only.
They apply to trusted Bluesky moderation labels and corresponding record self-labels.
Other supported content warnings keep their blur protection. When several warnings
apply, the filters are combined. These choices do not change labels or report evidence
and are not published to Bluesky. They are also available through the personal
Ozone-compatible `dev.idunno.labeler.mediaPreferences` setting described in
[administration](administration.md). Stock Ozone's preference screen remains
browser-local and does not synchronize with this setting.

Cases, reports and appeals lists refresh every 30 seconds while the page is visible,
using the same submitted filters, sort order and page. Filter controls are not replaced.
Updates pause while a result has keyboard focus or an expanded details panel, so
reading is not interrupted. Failed updates show an explicit stale-results notice;
lost access clears the results and stops updates. Background reads do not submit
moderation actions.

Case/report decisions and Manual labels offer an optional **New label duration** with
a clock glyph: **No expiry** (the default), **1 hour**, **6 hours**, **12 hours**,
**1 day**, **3 days**, **7 days** or **30 days**. The duration applies only to newly
added labels, starting at submission. Keeping an existing label selected preserves
its original expiry; removing it is immediate. Applied timed labels display a clock,
**Time limited** and their expiry timestamp, including labels created through Ozone.
Retries retain the originally submitted absolute expiry rather than extending it.
For record labels, the label summary on reports and cases (including closed
cases) and the CID field in Manual labels explain that a CID records the version
targeted by the label. Bluesky's AppView may still return that label with a newer
edited post. This does not make the label URI-wide; apps decide how to display it.

An eye button reveals filtered media in that preview only, then changes to
a crossed-out eye to restore the saved filters. These buttons support keyboard activation
and accessible Show media / Restore media filters labels; clicking an image itself does nothing.
Image descriptions, when supplied, appear beneath the images. Temporary revealing is
not saved across page loads. Filtered media stays filtered without JavaScript and is
excluded from the accessibility tree until revealed. A filtered video's controls are
available only after revealing it; restoring filters also pauses the video. If a bounded
moderation lookup fails or is incomplete, a visible notice explains that labels
could not be fully checked: known warnings still use the chosen filters, while media without
a known warning remain visible. This is a viewing aid, not a moderation decision,
and does not change any labels, reports or audit records.
Gallery images stay in one horizontally scrollable row, which can also receive
keyboard focus. Bluesky links preserve DID colons, include the locally hosted
Font Awesome Bluesky logo, and open in a new tab.
Case/review subjects and assignees show handles with canonical DIDs or record
URIs available on hover or keyboard focus rather than repeated beneath them.
Author-summary cards have a visible border and list separate open-report counts for
posts, profiles, lists, feeds, starter packs and other records. Profile counts
include account-level reports. The separate account total includes all of its
record reports and previously handled reports; repeated reports count separately.
Case, report, appeal and search lists show relative ages such as "5 minutes ago",
refreshed every minute. Hover or keyboard-focus the date to see its exact timestamp,
using the selected UTC/local time zone. Without JavaScript, the exact UTC date
remains visible.
In appeal review, changing the label selection selects **Remove labels** when
all applicable labels are cleared, or **Replace labels** for any other changed
selection, including partial removal. **Replace labels** is omitted when the selected
policy has only one distinct label. Returning to the original selection selects
**Keep the existing decision**; outcomes remain manually selectable.
The page compares each appeal's captured label sequences with current active labels.
When any challenged label has changed, been removed or expired, it selects
**Challenged labels changed** and explains why. Close that appeal without label
changes; staged changes keep Submit disabled until the original selection is restored.
Clicking Submit confirms the case/appeal decision; there is no separate confirmation
checkbox. Opening an appeal from the Appeals list or search results preselects
that appeal for review. Case/appeal decision and assignment reasons are optional;
leaving one blank records "No reason provided." in the audit history.
Resolved cases retain their recorded assignee but no longer show the assignment form.
The form is also hidden when reviewing a handled report or resolved appeal, even
if its case remains open for other work.
Taking a case, report or appeal action assigns an unassigned case to the acting
moderator as part of the same saved action. Existing assignments are retained.
Opening a workflow or explicitly clearing its assignment does not claim it.
Cases, Reports and Appeals share **Unresolved**, **In review**, **Resolved** and
**All** workflow tabs. Reports and appeals are in review when they remain unresolved
and their case is in review. Resolved includes all handled reports and all completed
appeal outcomes, even if the case has other outstanding work. Appeal outcomes can
also be filtered individually. Counts, sorting and pagination use the selected filters.
If a submission is rejected, its label selections, appeal outcome,
reason and report-handling choice remain visible while the observed case, policy
and labels are unchanged. Incompatible outcomes produce a validation message, not
an exception page. Changed observations require fresh review instead of silently
rebasing the rejected decision.
**Challenged labels changed** records that newer outcomes have overtaken
the appeal's captured labels, resolving that appeal without changing current labels.
When an appeal decision commits, other pending appeals for the same subject and
CID are automatically marked superseded only if every captured outcome is no
longer current. Partly current appeals and appeals with no captured labels remain
pending. Original evidence and submissions are retained; each automatic closure
records the triggering operation and a reason in moderation history, in the same
transaction as label changes. Retrying the decision does not duplicate closures.
Videos appear as a placeholder: clicking opens a modal player, without inline
playback, preloading or autoplay. The player reads the referenced MP4 blob through
an authenticated same-origin endpoint; each request rechecks live team membership.
Media references expire after ten minutes and transfers are capped at 100 MiB and
two minutes, with no shared caching. Close or Escape stops playback and releases
the media. Reload the details page if a reference expires. Quoted posts and
external cards are not expanded.

Report and case review pages place a newest-first moderation timeline on the right,
stacking it below the review on narrow screens. It combines original submissions,
shared case events and case-decision label changes, showing actor, date, reason and
the selected report where available. History is counted and paged in batches of
16; it is scoped to the current case, not an assertion that every event acts on the
selected report. Independent manual-label operations remain in Audit.

Review shows compact, separately labeled account and exact-record label badges,
including retained active values no longer declared by the current policy.
Record decisions never change the author's account labels. Actual valid AppView
verification state produces a prominent amber caution above the review controls:
"The user has been verified by Bluesky. They may be high profile, take care in
applying or removing labels."

Moderators select configured labels to add them and clear currently applied labels
to remove them. Chips distinguish current state from pending additions/removals;
policy versions and issuance/negation plumbing are not editable fields.
Observed state is integrity-protected and commits fence case revision and label
sequence, including the absence of earlier label history. Labels active on a
different CID are explicitly identified and cannot be changed through this form.

Opening review from a report retains that report's ID. A checked-by-default option
also marks other open reports for the exact subject and CID handled, without
dismissing them as unfounded. Clearing it handles only the selected report,
irrespective of its age. A case-level decision without a selected report handles no
reports when the option is cleared. Pending reports or appeals keep the case in
review. Label changes and report-handling metadata commit atomically and retain
the original report evidence. Same-operation recovery does not handle reports that
arrive later. If a commit outcome is unknown, the UI retains the original protected
form and offers an unchanged retry rather than issuing a new decision.

While moderation is enabled, a shared background worker also checks open post
reports and pending appeals at the author's authoritative PDS. Only an explicit
`RecordNotFound` response, or confirmation from the PDS or PLC directory that the
author's account was deleted, closes work with the exact resolution reason
`Post deleted`; missing AppView previews, generic 404s, unavailable servers,
deactivated or taken-down accounts and timeouts do not. Existing labels remain
unchanged. Pending appeals become
Superseded, unresolved reports are handled, and the case resolves atomically.
The history identifies the action as automatic deleted-post review rather than
attributing it to a human moderator. Checks are revision-fenced, persisted and
resumed after restart; a changed post CID alone is not deletion. Account and
non-post record reviews are unaffected.

A keyboard-accessible clock button at the right of the top navigation, before
the account dropdown, switches all displayed
dates between UTC and the browser's local time zone without changing stored
timestamps. It includes list dates, report details, previews, history and deadlines,
and remains available on pages without dates. The choice is saved in browser-local storage
and restored on subsequent pages and visits; UTC is the default until a choice is
saved. Clearing browser storage resets it, and storage failures are reported
visibly without preventing the toggle from working on the current page. Assignment choices are active
moderators/administrators displayed by verified handle, and mutation buttons align
to the right. Assignment routes work, but does not restrict decision authority:
another authorized moderator can decide the case, with the actual actor retained
in history and stale revisions rejected.

With one active moderator/administrator, new cases are automatically assigned to
that member. Existing unresolved cases are reconciled during team changes or the
next authorized inspection, including after an upgrade/restart. Changes persist
with revision increments and explicit automatic-assignment history/audit, with
one audit event for each batch of up to 128 cases that lists the cases it
assigned; resolved
cases and original receipts remain unchanged. Assignment controls are hidden while
there is only one eligible member. Adding another eligible member restores manual
routing without unassigning existing cases.

Every Xenon page includes a footer with copyright, a GitHub source link, the UI
assembly's three-part version and its informational build identifier (including
prerelease and commit information when present). These identify the installed UI
package rather than the application's unrelated host assembly.

The footer's Theme selector offers System, Light and Dark. System is the default
and follows operating-system appearance changes. An explicit light/dark choice is
stored locally in that browser, applied before rendering, and synchronized across
open tabs on the same origin; choosing System removes the override. This preference
does not synchronize across devices or require a server-side user profile. If browser
storage is unavailable, the page reports that the choice could not be remembered.
Without JavaScript, appearance follows the operating system.

Registering Xenon also applies this shared shell and theme selector to the Bluesky
sign-in, sign-out and authentication error pages. Hosts without Xenon retain the
authentication UI's standalone layout.

The logo-only Xenon home link in the header and the favicon share the Xe element-tile SVG mark. Its violet tile,
light X and mint e remain the same in both themes, and its vector paths do not
depend on installed fonts or external image services.

The footer also links public `/Xenon/Terms` and `/Xenon/Privacy` pages. These are
operator-neutral baseline notices, not a complete deployment-specific agreement
or privacy policy. Before exposing a service, the operator must provide its
identity/contact details, actual data-processing practices, applicable legal
bases, retention periods, providers and other legally required disclosures, and
obtain appropriate legal review. Reading these pages requires neither sign-in nor team
membership; it does not grant access to any administrative page.

### Replacing the Terms and Privacy pages

The canonical host can render operator-authored HTML fragments in the stock pages
without changing the Xenon layout. Configure either or both optional paths:

```text
LabelerUI__TermsFile=/etc/labeler/notices/terms.html
LabelerUI__PrivacyFile=/etc/labeler/notices/privacy.html
```

With a setting absent or empty, that page uses its built-in baseline notice. The
other page can be customized independently. Paths can be absolute or relative to
the application's content root. The host reads configured files once at startup;
restart the host to apply edits. A configured file that is missing, unreadable,
or empty prevents startup, and startup logs identify whether each page uses its
built-in or configured content.

Each file supplies only the HTML inside the existing `<section class="panel">`;
the Xenon title, shared layout, footer links, anonymous access and security headers
remain in place. Use ordinary links such as `<a href="/Xenon/Privacy">` to link
between the notices; Razor tag helpers are not evaluated in the files. The HTML
is rendered as trusted content without sanitization. Only configure files
controlled by the operator. Keep scripts and styles in the application's
supported static assets; the existing restrictive Content Security Policy
continues to apply.

For example, a derived image can copy the fragments without adding code:

```dockerfile
FROM ghcr.io/blowdart/idunno-bluesky-labeler-postgresql@sha256:<digest>
COPY notices/ /etc/labeler/notices/
```

Set the corresponding paths in the container's protected configuration. The
SQLite, PostgreSQL and MySQL canonical hosts support these file settings.

A custom application can also replace a page with its own Razor Page at
`Areas/Xenon/Pages/Terms.cshtml` or `Privacy.cshtml`. ASP.NET Core prefers
application pages to those in a Razor class library. Such a page should retain
the `/Xenon/Terms` or `/Xenon/Privacy` path to keep the stock anonymous-access
and security-header conventions, footer links, and the `TermsOfService` and
`PrivacyPolicy` links published in `LabelerHostingOptions.Links`. The canonical
host does not define a stable page-replacement contract for assemblies injected
through startup hooks or hosting-startup assemblies. Although .NET supports
those mechanisms, use the canonical host's file settings above for operator
notices.

Manual account labels target a DID. Manual record labels target an AT URI and may
include a CID to scope the label to a specific record version. Both use the same
label issuance, authorization, policy, and audit services as moderation decisions.
The manual page presents policy values as selectable label buttons rather than
free-text values. Entering a target or changing its optional CID refreshes this
labeler's active labels in the background; **Load labels** provides an explicit
alternative and works without JavaScript.
For records, **Look up current CID** beside the optional CID input fetches the
current version from the account's data server and refreshes the label selection
for that version. This is explicit: ordinary label lookup leaves an omitted CID
blank, and fetching a CID does not issue labels. A failed version lookup displays
an error and keeps submission disabled until labels are loaded again.
The target type is inferred on the server: DID/handle means account, and a complete
AT URI means record. With JavaScript, the optional CID field is shown only for record
targets. Repository-only AT URIs such as `at://did:plc:example` or `at://handle.example`
are accepted as account targets and displayed as resolved bare DIDs; incomplete
record paths remain validation errors. The CID field is cleared when switching
to an account. **Load labels** is normally hidden
when automatic lookup is available, appearing when lookup fails so it can be retried.
Pasted HTTPS `bsky.app` post, list, feed and starter-pack links are converted to
canonical DID-based AT URIs after lookup. Profile links become account DIDs, not
profile records. The input displays the converted target; share queries and fragments
are ignored. Unsupported routes and non-Bluesky URLs are rejected without fetching
the pasted URL. Conversion also works through **Load labels** without JavaScript.
No public moderation labeler is queried for this selection. Lookup failures keep submission disabled and are displayed
explicitly. Account handles are resolved to verified DIDs before staging changes.
With no CID, active labels on any version of that record are selected; with an
explicit CID, active labels scoped differently are identified and cannot be changed
from that selection. An applicable URI-wide label remains selected and locked in a
CID-specific view; clear the CID and reload to withdraw it across all versions.
Account labels remain separate from record labels.

Selecting a label stages an addition; clearing a selected label stages a negation.
**Submit label changes** and **Reason for labelling** replace the old action/value
fields and redundant confirmation checkbox. Each changed label uses shared live
authorization, policy, maintenance and audit checks, and its observed sequence is
fenced against concurrent edits. Multiple changes are individual durable operations,
not an atomic batch: partial or uncertain failures identify confirmed progress and
provide an unchanged retry using the original operation identities. Loading labels
again discards staged intent and requires reviewing the current state.
The UI performs no privileged PDS or AppView actions and does not provide Ozone
compatibility.

Administrative audit entries capture the database UTC time when written, retaining
the original time when an operation receipt is recovered or retried. The Audit
table uses the shared UTC/local-time controls. Older events without persisted
timestamps show **Time unavailable**; no historical times are fabricated.
Filter the Audit table by actor DID or handle (with an optional leading `@`), outcome, and
inclusive from/to date-times. Choose UTC or local time using the radio buttons;
local time uses the browser time zone shown on hover or keyboard focus over **Local**.
The switch sits beside the date/time limits. This choice is
independent of the display time zone. Invalid or ambiguous daylight-saving times
are rejected; use UTC to select a boundary during a repeated hour.
Either date boundary may be omitted. Date
filters exclude historical entries without timestamps. Filters apply to the
provider count and selected page and remain in effect when sorting or paging.
The visible audit table uses sortable timestamps rather than sequence numbers;
sequence numbers remain internal ordering tie-breakers.
Handles are verified and resolved to DIDs before filtering or exporting; local OS
identities and system identifiers are not accepted as actor filters. Resolution
failures are shown explicitly rather than returning an unfiltered log.

The **Target** column shows what each label issue or withdrawal concerned: the
account, or the post or record and, when the label was pinned to one version, a
shortened record version (hover for the full CID). The label value appears
beside the action. The outcome says whether a label was created
(**Created label #44**), the request matched an existing label without creating
one (**Matched existing label #4 (no change)**), or there was nothing to withdraw.
Unresolved label targets on denied requests show as **Requested:**.
Other events show the account or post they concerned:

- Team membership, role, ownership, local access and notification-email changes
  show the affected member's DID, not their email address or credential.
- Case actions, case decisions, Ozone events (including mutes), deleted-post
  closures, received reports and report policy checks show the reported account
  or post, and its version when one was reported.
- Automatic case assignment lists each case it assigned.
- Policy publication, abandonment, checks, verification failures, paused or
  resumed withdrawals, withdrawal steps that withdrew no labels, and draft saves
  and deletions show the labeler's declaration record
  (`at://<labeler DID>/app.bsky.labeler.service/self`) and the policy version
  they concerned. Policy inspections also show the version.
- Retirement events, including status inspections, scans that recorded no labels,
  paused retirement and retained-history deletion batches, show the labeler's DID.
- Case reads, case history, case decisions and their reads, and record
  resolution show the case's reported account or post, including when the
  request was denied. Subject label reads show the subject.

Sign-ins, other inspections and rejected appeals have no target.
Policy withdrawal and retirement batches show how many labels they recorded and
link to a page listing each one. Events recorded before the upgrade that added
targets are not backfilled; label events among them show **Not recorded**.

Actions have specific names. Case changes show what happened (**Case opened**,
**Case assignment changed**, **Case note added**, **Case resolved** and so on)
rather than a generic case action, and reads are named for what was read
(**Case viewed**, **Report viewed**, **Appeal viewed**, **Policy viewed**, **Mutes viewed**,
**Ozone events viewed**, **Audit download page read** and so on). Every read records its own name,
so a denied read is recorded under the name of what it tried to read; a denied Ozone event read,
for example, is never shown as a case view. Older events keep their original names.

Permission checks are shown as **Permission check: issue labels** (or inspect,
moderate, manage team, maintain, manage policy) with an **Allowed** or **Denied** outcome,
never as a label outcome. Label issues and withdrawals record their permission
checks with the operation's tracking ID; a successful check on a specific
account or post records that target. On each page, checks are collapsed under
the action they authorized as **N permission checks**; expand it to see each
check's outcome and time. A check is collapsed only under the label issue or
withdrawal it authorized: the same account (and local identity), the same
tracking ID and the same request. Callers choose tracking IDs and can reuse one
for a retry, even while the first request is still running, so each request
records its own identifier and a denied request, or a retry that only returned
the original result, is not shown as part of the action that succeeded. Checks
whose action is on another page or filtered out, denied checks, checks from
requests that recorded no label action, checks made by a different caller,
checks made outside a label operation, and checks recorded before request
identifiers were introduced appear as their own rows.

Select an entry's tracking ID, or enter one in the **Tracking ID** filter, to
show every event recorded for that operation, including all its permission
checks. Selecting a tracking ID also selects **Include views**, so reads made
under that tracking ID are shown. Tracking ID filtering compares stored event
details exactly, and is slower than the other filters on very large audit
histories.

Successful reads of a case, its history or activity, or a case decision are
recorded as **Case viewed**, **Case activity viewed** or **Case decision viewed**,
with the case's account or post as the target. This includes those reads made through the Ozone
compatibility endpoints, which can record one view per case in a queue listing.
Views are hidden by default; select **Include views** to show them, for example
with a **Target** filter to see who viewed a case. Denied reads are always shown.
Downloads follow the same setting.

Filter by **Target** with an account DID or handle, or a record `at://` URI. A
handle is resolved to its DID, and the filter also matches denied requests that
recorded the handle itself because they were denied before it was resolved. If the
handle can't be verified, only those denied requests are shown. An
account target matches events about that account. Select
**Include this account's posts and other records** to also match events about its posts
and other records. The **Matched an existing label (no change)** outcome finds
successful requests that created nothing. Downloads include these fields, and
each batch event lists all its targets in `targets`.

Boundary authentication and malformed/insecure invocation denials retain the latest 256
events across all clients in the built-in stores. Older boundary denials expire, leaving
sequence gaps; successful and operation-specific audit events are unaffected.

The download glyph exports every retained event matching the applied filters, not just
the current page, as a JSON array in sequence order. JSON retains sequence numbers
and timestamps for machine processing. Downloads negotiate Brotli or gzip using
`Accept-Encoding`, or send uncompressed JSON. Responses are not cached.

Downloads require antiforgery protection and live inspection authority. Each
download first records an `audit-export-started` event with the actor, filters
and sequence cutoff. This records the start, not confirmation that the browser
saved the file. The export excludes that new event and any later events.
If denial retention changes history during the download, the export aborts rather than
silently omitting events. Discard the incomplete file and start a new download.
It reads bounded pages and rechecks authorization between them; storage errors,
cancellation or lost authority abort the response rather than completing a
misleading partial JSON file. Successful audit-feed reads do not append events,
but the UI's separate team/navigation authorization checks retain their existing audit behavior.

The administrator Policy page has six keyboard-accessible tabs: **Current State**
shows the selected policy and pretty-printed declaration;
**Labels** edits declared values, optional custom definitions and their
translations; **Moderation Policy** edits report intake and independent issuance
permissions; **Advanced** edits the complete declaration JSON;
**Publication** contains publication actions; the final **Verification** tab
checks the declaration published on the labeler's PDS against the selected policy.
Switching tabs updates the URL fragment without reloading the page or adding a
browser history entry, so refreshing restores the visible tab. This also applies
to keyboard navigation and saved-draft Publish shortcuts.
Verification does not write the remote declaration, but a successful match can
activate the policy and reopen reporting and issuance. Clicking **Verify declaration**
requires no reason field or confirmation checkbox; the shared service retains an
automatic audit reason and enforces live administrator authorization.
Its Policy ID dropdown lists all available unpublished drafts, excluding deleted
and previously selected policies, except that the currently selected policy can
be retried after publication enters a conflict state. If neither a draft nor a
retryable selected policy exists, publication is disabled until a draft is saved.

Starting publication explicitly confirms irreversible withdrawal of existing
applications of label values removed by the selected draft. The host scans and
negates them in restart-resumable batches of at most 250 history entries; it
preserves account/record URI and optional CID scope and leaves retained values
unchanged. Saving or deleting a draft alone never negates labels.
Current State and Publication display database-clock timestamps for the last
worker activity and last committed progress, retained across restarts. Activity
means a worker attempted a batch, not proof that it is still running. Progress
means a scan checkpoint advanced, more labels were observed published or
withdrawal completed; an idle
retry does not reset that timestamp. Older operations with no timestamps show
that activity or progress has not been recorded, rather than inventing times.
The Publication tab also displays removed values, history-scan checkpoints and
any authorization or maintenance pause. **Resume cleanup** requires a new explicit confirmation and
reason from a currently authorized administrator. Closing the browser does not
stop the worker, and remote CLI enablement is independent.

While cleanup is pending, new issuance and declaration verification remain
closed. All required negations must be durably published before the CLI may
write the replacement declaration. The UI only prepares publication and asks
for independent verification; it does not hold labeler PDS credentials or
perform that write. If publication fails or is abandoned, committed negations
are not automatically undone, and reintroducing a value does not reapply it.

The **Publication** tab shows **Abandon pending publication** during withdrawal
and declaration publication. Enter a reason and explicitly confirm abandonment.
The action is fenced to the displayed policy revision and requires current
administrator authority. It makes no PDS write and does not undo completed
negations; reporting and issuance remain blocked until independent verification.
A stale or rejected submission redirects to refreshed state with an error,
so reloading does not resubmit the form. After abandonment, select the interrupted
Policy ID to begin a new operation, or save and select another draft. Xenon reads
the authoritative PDS declaration and captures its CID automatically before
beginning the operation; only an explicit `RecordNotFound` permits create intent.
Lookup failures leave the policy unchanged. The post-login comparison and
conditional write still reject a declaration changed after that observation.
Updating an existing declaration requests both create and update permission for
`app.bsky.labeler.service`, as required by the PDS `putRecord` endpoint. No delete
permission is requested. The stored CID precondition still prevents creating a
replacement for a disappeared record or overwriting an unexpectedly changed one.

The editor starts from the current selected policy. **Current State** lists all
saved, undeleted versions that have never been selected for publication, with
icon-labelled **Load draft**, **Publish** and **Delete draft** buttons on each row.
**Publish** opens the Publication tab with that saved Policy ID selected and the
current revision filled in. It does not start publication: enter an audit reason
and explicitly confirm the irreversible withdrawals before submitting.
Previously published
versions are not presented as drafts. **Load current policy** restores the selected definition; **Clear all**
starts an empty editor without deleting any retained version or changing the
publication gate. Enter a unique **Policy ID** for the new saved snapshot.
This internal identifier is not published in the declaration. Loading or clearing
leaves the editable ID blank; failed saves retain the entered ID for retries. Saving requires an audit
reason and submission, without a confirmation checkbox.

**Delete draft** opens an **Are you sure?** confirmation with an audit reason and a
Cancel action, including without JavaScript. Confirmed deletion prevents future
loading or publication and hides the draft from available-version lists. Its
definition, original operation receipts, deletion receipt and audit history remain
retained for accountability. A new unpublished draft can reuse the deleted draft's
identifier; the latest save makes it available for editing and publication again.
Deletion and publication are fenced in the same provider transaction; selected
and previously published definitions cannot be deleted.

Valid Advanced edits immediately update the corresponding label and report-intake
controls. Structured edits update the JSON while retaining unknown extension
fields, including label and translation extensions. Invalid JSON remains visible
with an error and blocks saving and structured declaration edits until corrected;
the last valid control values are retained. Issuance permissions and operator
guidance are separate versioned settings, not public declaration fields.
Operator guidance is human-readable instructions for moderators, not executable
rules or automatic decisions. Without JavaScript, sections remain visible and
labels can be edited in Advanced; report-intake controls take precedence over their
JSON fields on save.
Report intake and issuance have separate all-collections checkboxes and NSID lists.
An unchecked all-collections option with an empty list permits no collections,
preserving the distinction between an omitted restriction and an empty array.

The Moderation Policy tab provides grouped report-reason checkboxes with
readable names, an all-reasons option and a custom-identifier field. Choosing only
selected reasons with none checked accepts no reasons. Ozone and legacy AT Protocol
identifiers remain distinct. Report controls replace `reasonTypes`, `subjectTypes`
and `subjectCollections` in the draft declaration, preserving other fields;
restrictions become active only after
publication and independent verification. Authenticated reports outside the
selected reasons are retained as handled with reason `Not Applicable`, without
changing labels or existing case workflow. Automatic audit entries show the
labeler's identity and an Automatic caption; the original reporter is retained
separately.

## CLI downloads

The **CLI Downloads** page, under the user menu, lists the labeler administration CLI builds that
were packaged into the container image as standalone executables, not ZIP archives.
Responsive operating-system panels show each architecture and download size; collapsible
checksums are expanded by default and contain the SHA-256 and SHA-512 values without overflowing the page.
Each download's **Verify download** section includes Linux `sha256sum`/`sha512sum` or
Windows PowerShell `Get-FileHash` commands and expected checksum values. Release downloads also
show GitHub CLI setup guidance and the exact `gh attestation verify` command for that binary.
Windows release executables are Authenticode signed and use the Xenon icon. Each Linux download includes
its exact `chmod +x` command so the downloaded binary can be run without extracting an archive.
The page reads
`cli-downloads.json` from the directory named by the `Labeler:CliDownloadsDirectory`
configuration value (default `/opt/labeler-downloads`) and serves only files listed in that
manifest. Locally built entries can set `localBuild` to `true` to omit release-signing and
attestation claims. The page is empty when the host is not running from the canonical image.

## Running the isolated manual-test host

`tools/Xenon.TestHost` is a runnable development application, not an automated test
runner or a production labeler. It uses real Bluesky browser OAuth, real team
authorization and the same administration services as the CLI, backed by its own
SQLite database. It supplies fictional reports, cases, an appeal, account and
record targets, and a fixed fixture policy; no labeler account, DID publication,
public label queries/subscriptions or public report intake is required.

From the repository root, configure the stable HTTPS origin of a tunnel forwarding
to `http://127.0.0.1:5187`, and the actual DID of the Bluesky account you will use:

```powershell
$env:TestHost__PublicOrigin = "https://your-tunnel-host.example"
$env:TestHost__AdministratorDid = "did:plc:your-actual-did"
$env:Labeler__TrustedProxies__0 = "127.0.0.1"
$env:Labeler__TrustedProxies__1 = "::ffff:127.0.0.1"
dotnet run --project tools\Xenon.TestHost -- --seed
```

Replace the example origin and DID before running. Allow anonymous access through
the tunnel: the PDS must be able to fetch both `/oauth-client-metadata.json` and
`/native-client-metadata.json` without a tunnel authentication interstitial.
Browse to `https://your-tunnel-host.example/Xenon` and sign in with that account.
Do not expose an unrelated production host or grant the tunnel access to other
local services.

Forwarded scheme and client IP are trusted only from the exact addresses in
`Labeler:TrustedProxies`; configure the actual tunnel proxy addresses, not arbitrary
networks. Forwarding runs before the explicit host-filtering middleware, metadata
and authentication. Allowed hostnames are the configured public hostname,
`localhost` and `127.0.0.1`; other hosts receive HTTP 400. `X-Forwarded-Host` is not
used to select the OAuth origin, and metadata always uses the configured origin.
Ensure the proxy preserves the public Host header or forwards a permitted loopback
host. `TestHost:Port` changes the loopback listening port if needed.

The explicit `--seed` step verifies the administrator DID, grants the current OS
user protected local CLI administration, and creates the fictional fixture state.
Subsequent starts omit `--seed`; repeating it with the same administrator safely
reuses the setup operations instead of duplicating reports. It does not reset
changes made during manual testing. A different administrator requires the normal
team administration workflow or a fresh test directory.

State defaults to the current user's local application-data directory under
`idunno.Bluesky/Xenon.TestHost`. To start a fresh test environment, set
`TestHost__DataDirectory` to a new, dedicated directory and run with `--seed`.
Never point it at production state or an existing general-purpose directory:
the host restricts directory permissions and stores a development signing key,
authentication data-protection keys and its database there. Retain the directory
to resume testing across restarts. A missing signing key with an existing database
is an error, not permission to silently replace the signing identity.

Browser authentication also persists in `xenon.db`: an internal SQLite
`IXmlRepository` retains the Data Protection key ring, and the existing SQLite
authentication providers retain encrypted OAuth identities, refresh locks and
single-use login state. Windows protects keys with DPAPI. The certificate
settings are not used on Windows: its key ring can only be
decrypted under the same Windows user profile, including that profile's DPAPI
master keys. Copying the data directory to another account or machine is not
sufficient for recovery. On other platforms, configure
`TestHost:DataProtection:Certificate` as a base64-encoded PKCS#12
bundle containing a dedicated RSA private key, and optionally set
`TestHost:DataProtection:CertificatePassword`. For rotation, configure
`TestHost:DataProtection:PreviousCertificates:<index>` with certificates that
can decrypt existing keys. Keep these secrets outside the database and test data
directory, and use a certificate distinct from the test label-signing key.
Normal cookie expiry, sign-out, token revocation and live team authorization
still apply.

On the first start after this change, the repository imports existing XML
Data Protection keys and revocation records from the test data directory in one
transaction. Any unencrypted key is then deleted from both the database and the
legacy XML files; when any are found, all stored identities, login state and
refresh locks are cleared, and users must sign in again. Encrypted keys and
revocation records are retained. Subsequent starts use the database key ring and
do not reimport those files. Back up the private data directory. On non-Windows
systems, retain the certificate secret separately so the key ring can be
decrypted after restoration; on Windows, restore under the same Windows user
profile.
No additional database server or NuGet dependency is required.

### CLI access

While the host is running, use the protected local endpoint from the same OS user:

```powershell
dotnet run --project src\idunno.Bluesky.Labeler.Cli -- team list --local-endpoint xenon-test-admin
dotnet run --project src\idunno.Bluesky.Labeler.Cli -- status --local-endpoint xenon-test-admin
```

On Linux, use the `admin.sock` path printed at startup instead of the Windows pipe
name. `TestHost:LocalEndpoint` overrides the endpoint on either platform.

To exercise remote CLI OAuth through the tunnel:

```powershell
dotnet run --project src\idunno.Bluesky.Labeler.Cli -- team list `
  --labeler-url https://your-tunnel-host.example `
  --admin-service "did:web:labeler.xenon.invalid#labeler_admin" `
  --admin-handle your-actual-handle.bsky.social `
  --oauth-client-id https://your-tunnel-host.example/native-client-metadata.json
```

The CLI's native metadata is separate from the website's web metadata, but both
are served by this host. Browser/remote CLI sign-in still requires a reachable
tunnel and a real Bluesky account; the host does not replace those authentication
paths with a fake login.

### Fixtures and boundaries

The header's UTC/Local text and clock form one clickable control with the same
background styling in both modes; the text does not show a time zone identifier.

Account targets are `did:web:subject-01.xenon.invalid` through
`did:web:subject-40.xenon.invalid`. Fictional seeding creates 46 reports across 40 cases.
Cases for subjects 01, 02 and 04 have two, three and four reports respectively,
demonstrating multiple submissions grouped under the same exact-subject case.
The cases include one resolved case, so the fictional unresolved queue spans three pages
(16, 16 and 7 cases). Rerun with `--seed` to add missing fixtures to an existing
test environment without resetting prior work. Each subject has a fictional record at
`at://<subject-did>/app.bsky.feed.post/example`, with optional CID
`bafyreihdwdcefgh4dqkjv67uzcmw7ojee6xedzdetojuzjevtenxquvyku`.
The fixed policy allows `spam` and `scam` labels on accounts and records.
Report intake accepts Spam, Other and Appeal reasons, including their legacy
AT Protocol identifiers. Explicit `--seed` upgrades the original unrestricted
fixture policy to this version, without overwriting custom policies.
It also submits one fictional out-of-scope report, handled as `Not Applicable`,
with an automatic system audit entry. This example is idempotent and changes no
labels or pending review work.
Fixture identity/record reads are resolved locally; other identity reads use the
canonical host's HTTPS client, which checks resolved IP addresses at connection
time, rejects loopback, link-local and private destinations, and disables
automatic redirects. Use these fictional targets for manual
labeling and decisions. Fixture identities also resolve to matching handles, such
as `subject-01.xenon.invalid`, so the test host exercises verified handle displays
without sending those identity reads to real services.

Explicit seeding also adds six fictional team members, with handles
`team-administrator.xenon.invalid`, `team-moderator.xenon.invalid`,
`team-viewer.xenon.invalid`, `team-suspended.xenon.invalid`,
`team-removed.xenon.invalid` and `team-local.xenon.invalid`.
The suspended member is a moderator; the removed member retains a viewer tombstone.
The local example is a viewer bound to the fictional Unix identity `uid:4294967294`,
not your OS account. These identities resolve locally and do not provide fake
browser sign-in or replace your administrator's real CLI binding.
Repeated seeding retains subsequent role, suspension, removal and binding changes.

Two unpublished policies, `xenon-draft-accounts` and `xenon-draft-records`, demonstrate
account/record and records-only issuance rules. They can be inspected through the
shared policy administration commands and selected by version in the Policy form;
seeding does not select them. A fresh database also records an earlier independently
verified `xenon-history-v1` publication before selecting `test-v2`. Existing databases
retain their actual publication history rather than receiving fabricated past events.
These fixtures never publish to a PDS or replace a custom selected policy.

The `--seed` option is available only in Debug builds. Other builds reject it
before host initialization or any test-data changes.
The explicit `--seed` command also adds six local-only test reports against
approved public records by `bot.idunno.blue` (verified against its expected DID):
`3myawvej4uk2z` (text), `3mtmey2zsf32p` and `3mpjmw6imdy2k` (videos), and
`3mnzf3lvwvq2t` (image gallery), the Test moderation list
(`app.bsky.graph.list/3lnxvrbetf32n`) and the profile (`app.bsky.actor.profile/self`).
Their current record CIDs are captured from the
author's PDS; the reports explicitly say they are test data, not allegations.
This step requires network access and resumes missing additions on repeated
`--seed` runs. It neither labels those posts nor reports them to another service.
Normal starts do not seed or reset reports; previewing these real subjects
requires their public PDS to remain available.

The harness deliberately does not publish to a PDS or PLC, register a public
labeler, distribute labels, or accept public reports. The initial fixed policy
declaration is supplied locally, so publishing a different policy remotely is not
a supported end-to-end scenario. Team roles, suspension/removal, moderation and
manual label issuance use the real provider. Lifecycle pages expose shared
backend state, but this single-process harness without distribution hosts does
not demonstrate coordinated multi-host key activation, drains or public delivery.
