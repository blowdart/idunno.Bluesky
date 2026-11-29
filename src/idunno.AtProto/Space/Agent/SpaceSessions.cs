// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

#pragma warning disable BSKYSpaces

using System.Diagnostics.CodeAnalysis;

using idunno.AtProto.Space;

namespace idunno.AtProto;

public partial class AtProtoAgent
{
#if NET9_0_OR_GREATER
    private readonly Lock _spaceSessionsGate = new();
#else
    private readonly object _spaceSessionsGate = new();
#endif
    private readonly HashSet<SpaceSession> _spaceSessions = [];

    /// <summary>Begins a session for reading records in a space.</summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <returns>A session that lazily obtains, caches and renews a credential for the space.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="space"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="space"/> addresses a record rather than a space.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent is not authenticated.</exception>
    /// <exception cref="ObjectDisposedException">The agent has been disposed.</exception>
    /// <remarks>
    /// <para>The account must have an OAuth grant that allows requesting a space delegation. Credentials are acquired
    /// on the first read, not when this method is called. The returned session owns and renews its space credential.</para>
    /// </remarks>
    [Experimental("BSKYSpaces", UrlFormat = "https://bluesky.idunno.dev/docs/spaces.html")]
    public SpaceSession BeginSpaceSession(SpaceAtUri space)
    {
        ArgumentNullException.ThrowIfNull(space);
        if (space.IsRecord)
        {
            throw new ArgumentException("A space reference is required.", nameof(space));
        }

        lock (_spaceSessionsGate)
        {
            ObjectDisposedException.ThrowIf(_atProtoAgentDisposed, this);
            if (!IsAuthenticated || Did is not Did accountDid)
            {
                throw new AuthenticationRequiredException();
            }

            SpaceSession session = new(
                agent: this,
                space: space,
                accountDid: accountDid,
                clock: Clock,
                onEnded: RemoveSpaceSession);
            _spaceSessions.Add(session);
            return session;
        }
    }

    /// <summary>Ends a session and releases its credential after active operations finish.</summary>
    /// <param name="session">The session to end.</param>
    /// <returns>A task that completes when the session's credentials have been released.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="session"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="session"/> belongs to another agent.</exception>
    /// <remarks><para>This operation is idempotent and can be used alongside <see cref="IAsyncDisposable"/>.</para></remarks>
    [Experimental("BSKYSpaces", UrlFormat = "https://bluesky.idunno.dev/docs/spaces.html")]
    public Task EndSpaceSession(SpaceSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!session.BelongsTo(this))
        {
            throw new ArgumentException("The session belongs to another agent.", nameof(session));
        }

        return session.EndAsync();
    }

    /// <summary>Invalidates all sessions when this agent's account credentials change or the agent is disposed.</summary>
    private void InvalidateSpaceSessions()
    {
        SpaceSession[] sessions;
        lock (_spaceSessionsGate)
        {
            sessions = [.. _spaceSessions];
            _spaceSessions.Clear();
        }

        foreach (SpaceSession session in sessions)
        {
            session.InvalidateFromAgent();
        }
    }

    /// <summary>Removes a session when its shutdown starts.</summary>
    private void RemoveSpaceSession(SpaceSession session)
    {
        lock (_spaceSessionsGate)
        {
            _spaceSessions.Remove(session);
        }
    }
}

#pragma warning restore BSKYSpaces
