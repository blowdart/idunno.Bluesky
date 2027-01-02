// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.AtProto.Jetstream.Spaces;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// The archive lifecycle and coverage of a <c>jetstream-spaces</c> sidecar, with its current source failures.
/// </summary>
/// <remarks>
/// <para>The status does not contain credentials, authorization proofs or record contents.</para>
/// </remarks>
public sealed record JetstreamSpacesStatus : Repo.AtProtoObject
{
    [JsonConstructor]
    internal JetstreamSpacesStatus(
        string phase,
        long knownSpaces,
        long completedSpaces,
        IReadOnlyList<JetstreamSpacesSourceStatus> sources,
        JetstreamSpacesAccountStatus account,
        string? archiveId,
        string? error,
        string? cursor)
    {
        ArgumentNullException.ThrowIfNull(phase);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(account);

        Phase = phase;
        KnownSpaces = knownSpaces;
        CompletedSpaces = completedSpaces;
        Sources = sources;
        Account = account;
        ArchiveId = archiveId;
        Error = error;
        Cursor = cursor;
    }

    /// <summary>
    /// Gets the opaque identity of the archive, if the sidecar has one.
    /// </summary>
    /// <remarks>
    /// <para>The identity is stable across restarts. An archive which has been replaced has a different identity, so a
    /// change means checkpoints taken against the previous archive are no longer valid.</para>
    /// </remarks>
    public string? ArchiveId { get; init; }

    /// <summary>
    /// Gets the sidecar's lifecycle phase.
    /// </summary>
    [JsonRequired]
    public string Phase { get; init; }

    /// <summary>
    /// Gets the sidecar's current error, if any.
    /// </summary>
    public string? Error { get; init; }

    /// <summary>
    /// Gets the number of spaces in the application's catalogue.
    /// </summary>
    [JsonRequired]
    public long KnownSpaces { get; init; }

    /// <summary>
    /// Gets the number of catalogue spaces whose source is complete.
    /// </summary>
    /// <remarks>
    /// <para>See <see cref="JetstreamSpacesSourceStatus.Complete"/> for what complete means.</para>
    /// </remarks>
    [JsonRequired]
    public long CompletedSpaces { get; init; }

    /// <summary>
    /// Gets the cursor for the next page of <see cref="Sources"/>, if there is one.
    /// </summary>
    public string? Cursor { get; init; }

    /// <summary>
    /// Gets a page of the status of each space the sidecar reads.
    /// </summary>
    [JsonRequired]
    public IReadOnlyList<JetstreamSpacesSourceStatus> Sources { get; init; }

    /// <summary>
    /// Gets the status of the sidecar's account event stream.
    /// </summary>
    [JsonRequired]
    public JetstreamSpacesAccountStatus Account { get; init; }
}

/// <summary>
/// The status of a space a <c>jetstream-spaces</c> sidecar reads.
/// </summary>
public sealed record JetstreamSpacesSourceStatus : Repo.AtProtoObject
{
    [JsonConstructor]
    internal JetstreamSpacesSourceStatus(
        SpaceAtUri space,
        bool complete,
        string? error,
        string? authorizationValue,
        DateTimeOffset? credentialExpiresAt)
    {
        ArgumentNullException.ThrowIfNull(space);

        Space = space;
        Complete = complete;
        Error = error;
        AuthorizationValue = authorizationValue;
        CredentialExpiresAt = credentialExpiresAt;
    }

    /// <summary>
    /// Gets the space.
    /// </summary>
    [JsonRequired]
    public SpaceAtUri Space { get; init; }

    /// <summary>
    /// Gets a flag indicating whether the sidecar has caught up with the space during this run.
    /// </summary>
    /// <remarks>
    /// <para>This records past progress, not current access. By default it means the current state of the space was
    /// backfilled. In the sidecar's relay-only mode, which runs no historical backfill, it means the sidecar registered for
    /// notifications with the space authority, and writers are archived from their first notified write onward. A deleted
    /// space is always complete.</para>
    /// </remarks>
    [JsonRequired]
    public bool Complete { get; init; }

    /// <summary>
    /// Gets the current error reading the space, if any.
    /// </summary>
    public string? Error { get; init; }

    /// <summary>
    /// Gets the state of the sidecar's authorization to read the space, if it reported one.
    /// </summary>
    /// <remarks>
    /// <para>Unrecognized values are represented by <see cref="JetstreamSpacesAuthorizationState.Unknown"/>; their original
    /// strings are available in <see cref="AuthorizationValue"/>.</para>
    /// </remarks>
    [JsonIgnore]
    public JetstreamSpacesAuthorizationState? Authorization =>
        AuthorizationValue is null ? null : JetstreamSpacesAuthorizationStateConverter.Parse(AuthorizationValue);

    /// <summary>
    /// Gets the sidecar's original authorization state, including unrecognized values.
    /// </summary>
    [JsonPropertyName("authorization")]
    public string? AuthorizationValue { get; init; }

    /// <summary>
    /// Gets when the sidecar's credential for the space expires, if it holds one.
    /// </summary>
    public DateTimeOffset? CredentialExpiresAt { get; init; }
}

/// <summary>
/// The status of a <c>jetstream-spaces</c> sidecar's account event stream.
/// </summary>
public sealed record JetstreamSpacesAccountStatus : Repo.AtProtoObject
{
    [JsonConstructor]
    internal JetstreamSpacesAccountStatus(
        bool connected,
        string receivedCursor,
        string appliedCursor,
        string? error,
        DateTimeOffset? replayGapAt)
    {
        ArgumentNullException.ThrowIfNull(receivedCursor);
        ArgumentNullException.ThrowIfNull(appliedCursor);

        Connected = connected;
        ReceivedCursor = receivedCursor;
        AppliedCursor = appliedCursor;
        Error = error;
        ReplayGapAt = replayGapAt;
    }

    /// <summary>
    /// Gets a flag indicating whether the account event stream is connected.
    /// </summary>
    [JsonRequired]
    public bool Connected { get; init; }

    /// <summary>
    /// Gets the cursor of the last account event received.
    /// </summary>
    [JsonRequired]
    public string ReceivedCursor { get; init; }

    /// <summary>
    /// Gets the cursor of the last account event applied.
    /// </summary>
    [JsonRequired]
    public string AppliedCursor { get; init; }

    /// <summary>
    /// Gets the current error on the account event stream, if any.
    /// </summary>
    public string? Error { get; init; }

    /// <summary>
    /// Gets when the sidecar found a gap it could not replay in the public account event stream, if it found one.
    /// </summary>
    /// <remarks>
    /// <para>Account events inside the gap were missed, so the sidecar reconciles the accounts it retains against their
    /// current state instead.</para>
    /// </remarks>
    public DateTimeOffset? ReplayGapAt { get; init; }
}
