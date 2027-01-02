// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

#pragma warning disable CS0618 // New event names derive from deprecated names to preserve old type patterns.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace idunno.AtProto.Jetstream;

/// <summary>
/// Encapsulates a decoded Jetstream event.
/// </summary>
public record JetstreamEvent : AtJetstreamEvent;

/// <summary>
/// Encapsulates a decoded record change or sync backfill assertion.
/// </summary>
public sealed record JetstreamCommitEvent : AtJetstreamCommitEvent
{
    /// <summary>
    /// Gets the space the record belongs to, or <see langword="null"/> for a public record.
    /// </summary>
    /// <remarks>
    /// <para>A record in a space is identified by the space, the author in <see cref="AtJetstreamEvent.Did"/>, the
    /// collection and the record key. Records with the same collection and key in different spaces, or from different
    /// authors in one space, are different records.</para>
    /// </remarks>
    public SpaceAtUri? Space { get; init; }
}

/// <summary>
/// Encapsulates an account state change.
/// </summary>
public sealed record JetstreamAccountEvent : AtJetstreamAccountEvent;

/// <summary>
/// Encapsulates an identity change.
/// </summary>
public sealed record JetstreamIdentityEvent : AtJetstreamIdentityEvent;

/// <summary>
/// Encapsulates a repository sync marker.
/// </summary>
public sealed record JetstreamSyncEvent : AtJetstreamSyncEvent
{
    /// <summary>
    /// Gets the space whose copy of the author's repository was reset, or <see langword="null"/> when the public repository was reset.
    /// </summary>
    /// <remarks>
    /// <para>A sync event for a space resets only that author's records in that space, before replacement records arrive.
    /// It does not affect the author's records in other spaces or in the public repository.</para>
    /// </remarks>
    public SpaceAtUri? Space { get; init; }
}

/// <summary>
/// Encapsulates a service-owned lifecycle statement about a space.
/// </summary>
/// <remarks>
/// <para>A scope event is not an authored deletion or revision. Apply <see cref="Operation"/> in sequence order:</para>
/// <list type="bullet">
/// <item><description><see cref="JetstreamScopeOperation.RepoRemoved"/> removes the author in <see cref="AtJetstreamEvent.Did"/> from
/// <see cref="Space"/>, without affecting that author's records in other spaces.</description></item>
/// <item><description><see cref="JetstreamScopeOperation.SpaceDeleted"/> removes the whole space. It has no author, so
/// <see cref="AtJetstreamEvent.Did"/> is <see langword="null"/>.</description></item>
/// </list>
/// <para>Use <see cref="Cause"/> for context only, and accept causes this library does not document.</para>
/// </remarks>
public sealed record JetstreamScopeEvent : JetstreamEvent
{
    /// <summary>
    /// Gets the space the statement is about.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when the value being set is <see langword="null"/>.</exception>
    public required SpaceAtUri Space
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    }

    /// <summary>
    /// Gets the lifecycle operation.
    /// </summary>
    public required JetstreamScopeOperation Operation { get; init; }

    /// <summary>
    /// Gets why the operation happened, if the server said.
    /// </summary>
    /// <remarks>
    /// <para>Known causes include <c>catalogueWithdrawn</c> and <c>authorityInventoryWithdrawn</c> for
    /// <see cref="JetstreamScopeOperation.RepoRemoved"/>, and <c>authenticatedAuthority</c> for
    /// <see cref="JetstreamScopeOperation.SpaceDeleted"/>. Other values can appear.</para>
    /// </remarks>
    public string? Cause { get; init; }

    /// <summary>
    /// Gets the last source revision the server observed, if any.
    /// </summary>
    /// <remarks>
    /// <para>This is historical source state, never an authored removal revision.</para>
    /// </remarks>
    public string? LastKnownRev { get; init; }
}

/// <summary>
/// Parses the coordinates of events about spaces.
/// </summary>
internal static class JetstreamSpaceCoordinates
{
    /// <summary>
    /// Parses a space reference carried by an event.
    /// </summary>
    /// <param name="value">The remote value.</param>
    /// <returns>The space.</returns>
    /// <exception cref="JsonException">Thrown when <paramref name="value"/> is not a space URI with a DID authority, or addresses a record rather than a space.</exception>
    /// <remarks>
    /// <para>An invalid value is rejected rather than ignored, because ignoring it would present a private record as public.</para>
    /// </remarks>
    internal static SpaceAtUri ParseSpace(string value) =>
        SpaceAtUri.TryParse(value, out SpaceAtUri? space) && !space.IsRecord && space.Authority is Did
            ? space
            : throw new JsonException("The event space is not a valid space reference.");

    /// <summary>
    /// Parses a scope operation carried by an event.
    /// </summary>
    /// <param name="value">The remote value.</param>
    /// <returns>The operation, or <see cref="JetstreamScopeOperation.Unknown"/> for an operation this library does not know.</returns>
    internal static JetstreamScopeOperation ParseOperation(string? value) => value switch
    {
        "repoRemoved" => JetstreamScopeOperation.RepoRemoved,
        "spaceDeleted" => JetstreamScopeOperation.SpaceDeleted,
        _ => JetstreamScopeOperation.Unknown
    };

    /// <summary>
    /// Checks the author of a scope event agrees with its operation.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <param name="did">The author, if any.</param>
    /// <exception cref="JsonException">Thrown when a removal has no author, or a space deletion has one.</exception>
    internal static void ValidateScopeAuthor(JetstreamScopeOperation operation, Did? did)
    {
        if ((operation == JetstreamScopeOperation.RepoRemoved && did is null) ||
            (operation == JetstreamScopeOperation.SpaceDeleted && did is not null))
        {
            throw new JsonException("The scope event author does not match its operation.");
        }
    }
}

/// <summary>
/// Encapsulates a record operation in a commit event.
/// </summary>
public sealed record JetstreamCommit
{
    /// <summary>Gets the commit operation.</summary>
    [JsonInclude]
    [JsonRequired]
    public required JetstreamCommitOperation Operation { get; init; }

    /// <summary>Gets the collection of the committed record.</summary>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    [JsonInclude]
    [JsonRequired]
    public required Nsid Collection
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    }

    /// <summary>Gets the commit revision.</summary>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    [JsonInclude]
    [JsonRequired]
    public required string Rev
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    }

    /// <summary>Gets the record key.</summary>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    [JsonPropertyName("rkey")]
    [JsonInclude]
    [JsonRequired]
    public required RecordKey RKey
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    }

    /// <summary>Gets the record value, if available.</summary>
    public JsonElement? Record { get; init; }

    /// <summary>Gets the record CID, if available.</summary>
    public Cid? Cid
    {
        get => ExplicitCid ?? DeferredCid?.Value;
        init => ExplicitCid = value;
    }

    internal Cid? ExplicitCid { get; init; }

    internal Lazy<Cid>? DeferredCid { get; set; }

    internal void SetDagCborPayload(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        byte[] ownedPayload = (byte[])payload.Clone();
        DeferredCid = new Lazy<Cid>(() => Cid.FromDagCbor(ownedPayload));
    }

    /// <summary>
    /// Converts a legacy commit into the preferred Jetstream commit type.
    /// </summary>
    /// <param name="commit">The legacy commit to convert.</param>
    /// <returns>A commit with the same record data and deferred CID.</returns>
    /// <exception cref="ArgumentNullException">The legacy commit is <see langword="null"/>.</exception>
    public static implicit operator JetstreamCommit(AtJetstreamCommit commit)
    {
        ArgumentNullException.ThrowIfNull(commit);

        return new JetstreamCommit
        {
            Operation = commit.Operation,
            Collection = commit.Collection,
            Rev = commit.Rev,
            RKey = commit.RKey,
            Record = commit.Record,
            Cid = commit.ExplicitCid,
            DeferredCid = commit.DeferredCid
        };
    }

    /// <summary>
    /// Converts a legacy commit into a Jetstream commit.
    /// </summary>
    /// <param name="commit">The legacy commit to convert.</param>
    /// <returns>A commit with the same record data and deferred CID.</returns>
    /// <exception cref="ArgumentNullException">The legacy commit is <see langword="null"/>.</exception>
    public static JetstreamCommit FromAtJetstreamCommit(AtJetstreamCommit commit) => commit;

    /// <summary>
    /// Converts a Jetstream commit into a legacy commit for compatibility with legacy event properties.
    /// </summary>
    /// <param name="commit">The commit to convert.</param>
    /// <returns>A legacy commit with the same record data and deferred CID.</returns>
    /// <exception cref="ArgumentNullException">The commit is <see langword="null"/>.</exception>
    public static implicit operator AtJetstreamCommit(JetstreamCommit commit)
    {
        ArgumentNullException.ThrowIfNull(commit);

        return new AtJetstreamCommit
        {
            Operation = commit.Operation,
            Collection = commit.Collection,
            Rev = commit.Rev,
            RKey = commit.RKey,
            Record = commit.Record,
            Cid = commit.ExplicitCid,
            DeferredCid = commit.DeferredCid
        };
    }

    /// <summary>
    /// Converts a Jetstream commit into a legacy commit.
    /// </summary>
    /// <returns>A legacy commit with the same record data and deferred CID.</returns>
    public AtJetstreamCommit ToAtJetstreamCommit() => this;
}

/// <summary>
/// Encapsulates an account operation.
/// </summary>
[SuppressMessage("Major Code Smell", "S2094", Justification = "Compatibility inheritance shares the existing record fields.")]
public sealed record JetstreamAccount : AtJetstreamAccount;

/// <summary>
/// Encapsulates an identity operation.
/// </summary>
[SuppressMessage("Major Code Smell", "S2094", Justification = "Compatibility inheritance shares the existing record fields.")]
public sealed record JetstreamIdentity : AtJetStreamIdentity;

/// <summary>
/// Encapsulates a repository sync operation.
/// </summary>
[SuppressMessage("Major Code Smell", "S2094", Justification = "Compatibility inheritance shares the existing record fields.")]
public sealed record JetstreamSync : AtJetstreamSync;

#pragma warning restore CS0618
