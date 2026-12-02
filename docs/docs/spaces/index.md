# AT Protocol Spaces

AT Protocol Spaces entered [public beta on December 1, 2026](https://atproto.com/blog/the-spaces-public-beta-is-now-live). Spaces APIs no longer require an experimental opt-in. The [original documentation URL](../spaces.md) remains available as a compatibility pointer.

Spaces let accounts share non-public, Lexicon-defined records without putting them on the public network. They retain AT Protocol identities and each author's own storage. Start with the concepts below, then follow a guide:

| Guide | What you will learn |
| --- | --- |
| [Getting started in .NET](getting-started.md) | Set up a test account and console project, create a personal space, and write and read a source-generated record. |
| [Data and records](data.md) | Space types, record addresses, CRUD, batches, pagination, blobs and alpha URI compatibility. |
| [Access and authentication](access.md) | Space policies versus OAuth scopes, membership, credentials, proofs and managed-space hosting. |
| [Shared ASP.NET calendar](calendar.md) | Set up an application that makes owner/editor/viewer access decisions. |
| [Synchronization](sync.md) | Writer discovery, authenticated snapshots, LtHash replay, callbacks and external services. |
| [Migration and archives](migration.md) | Move authority metadata and author repositories; understand STAR archive trust and replacement imports. |

The [calendar source sample](https://github.com/blowdart/idunno.Bluesky/tree/main/samples/Samples.AspNetCalendar) accompanies the dedicated walkthrough. The [Bulletin sample](https://github.com/blowdart/idunno.Bluesky/tree/main/samples/Samples.Bulletin) uses an existing board; it requires creating that board in Bulletin first, rather than provisioning a new one itself.

## Distributed records, one authority

A space has one **authority**, identified by a DID, that controls its access policy. Every record also has an **author**. These can be different accounts: the authority decides access, but a writer stores their records in their own space repository on their own PDS.

```mermaid
flowchart TB
    Space["One logical space: authority DID + space type + key"]
    Space --> Authority["Alice's PDS: authority policy and writer set"]
    Space --> Alice["Alice's space repository: Alice's records"]
    Space --> Bob["Bob's PDS: Bob's space repository and records"]
    Space --> Carol["Carol's PDS: Carol's space repository and records"]
    Authority -.->|Controls access, not all record storage| Bob
    Authority -.->|Controls access, not all record storage| Carol
```

In words: a space groups several authors' repositories under one access policy; it does not move everybody's records into the authority's repository. Alice's own records are still authored records, separate from her role as authority. An app can build a combined view by reading permitted repositories.

## One record, one space; access control, not encryption

A record is written into **one** space. Spaces are not a set of permission flags attached to an otherwise public record, nor a way to place the same record in several spaces. A space-record URI identifies both its space and author:

```text
at:space/{authority}/{spaceType}/{skey}/{author}/{collection}/{rkey}
```

```mermaid
flowchart LR
    Author["Author"] --> Record["One record in one space repository"]
    Record --> Space["One space boundary"]
    Policy["Authority's policy"] -->|Controls access| Space
    Space --> Reader["Admitted reader or service"]
    PDS["Hosting PDS"] --- Record
```

In words: readers need access to that space, while the hosting PDS stores and serves the record. **Spaces do not provide end-to-end encryption.** Hosts and admitted readers can see data they receive. Removing access cannot erase copies a reader already made. Credential proofs and response MACs authenticate defined parts of exchanges; they do not encrypt content.

Lexicons allow more than one app to interpret the same space's data when authorized. Permissioned does not mean bound to a single application. Equally, a service that can sync the space must not automatically expose it to every user of that service.

## Space access, app permissions and roles

The authority's policy controls admission. An account's OAuth grant limits what a particular app may do on its behalf. Application rules can add finer permissions, such as a calendar's owner/editor/viewer roles. These are separate decisions: an OAuth scope does not admit a nonmember, and broad backend access does not authorize every frontend viewer.

Choose a personal policy for private account data, a member policy for authority-managed membership, or a managed policy when an application must make the access decision. See [access and authentication](access.md) for the distinction and [the shared calendar](calendar.md) for an app-owned implementation.

## What this SDK currently supports

The current implementation supports creating, inspecting, listing, updating and deleting spaces, managing members and writers, checking managed-space access, authorizing space credentials, migrating space metadata and repositories, and creating, replacing, deleting, batch-writing, reading or listing records and blobs within a space. Authenticated repository synchronization is available through latest-commit reads, streamed STAR snapshots and operation pages; subscriptions are not yet exposed. Space reads are separate from ordinary public repository reads.

Important boundaries:

* Individual record reads authenticate their response and check record CIDs. Record listings do **not** authenticate authorship or completeness.
* A STAR snapshot is trusted only after full enumeration, the final LtHash comparison, and an authenticated or independently trusted commit. `IsIntegrityVerified` is not the same as `IsCommitAuthenticated`.
* Replaying operations can verify the final state against an authenticated commit, not that every reported historical operation really happened or happened in that order.
* Space blob bytes are checked against the requested CID only when the stream is read to the end; take that CID from a verified record's blob reference, not a blob listing. Returned streams remain caller-owned.
* Credential proofs are reusable until expiry and are not bound to request method, URL or body.
* `SpaceNotificationRegistration` supplies registration data; `SpaceNotificationHandler` receives the resulting callbacks and the application retains the updates. Existing public Jetstream client compatibility with external `jetstream-spaces` is unverified.
* `SpaceLabelRecord` models in-space moderation labels; it is separate from public signed-label tooling. The application enforces same-space targeting and moderation policy.
* Verified delegation import, one-use export and an external session authorization provider support a separate synchronization process without sharing user OAuth credentials or client signing keys. See [building a synchronization service](sync.md#building-a-net-equivalent-of-jetstream-spaces).

The guides explain the complete verification, authentication, lifetime and migration caveats. The [endpoint inventory](../endpointStatus.md) lists implemented Spaces methods and their pinned Lexicons, checked against the public-beta implementation.

## Official documentation and protocol background

These guides are a .NET companion to the published AT Protocol introduction, not a copy of its TypeScript APIs:

* [Spaces](https://atproto.com/guides/spaces)
* [Spaces data](https://atproto.com/guides/spaces-data)
* [Build a Private App](https://atproto.com/guides/private-app-tutorial)
* [Space sync](https://atproto.com/guides/space-sync)
* [Moderating Spaces](https://atproto.com/guides/moderating-spaces)

The current reference is the [Spaces public beta announcement](https://atproto.com/blog/the-spaces-public-beta-is-now-live). Historical context includes the [alpha announcement](https://atproto.com/blog/atproto-spaces-alpha), the [November 24 alpha migration guidance](https://github.com/bluesky-social/atproto/blob/permissioned-data/alpha-migrations/prompt-11-24-26.md), and the [permissioned data proposal](https://github.com/bluesky-social/proposals/tree/main/0016-permissioned-data).
