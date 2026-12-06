// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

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
    /// <param name="options">Optional authorization, schema and notification registration settings.</param>
    /// <returns>A session that lazily obtains, caches and renews a credential for the space.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="space"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="space"/> addresses a record, or both authorization and client-attestation providers are configured.</exception>
    /// <exception cref="ObjectDisposedException">The agent has been disposed.</exception>
    /// <remarks>
    /// <para>When the agent is authenticated, its account must have an OAuth grant that allows requesting a space
    /// delegation unless an external authorization provider is configured. An unauthenticated agent can use an external
    /// provider or create a session for spaces that allow public reads. Credentials are
    /// acquired on the first read, not when this method is called. The returned session owns and renews its space credential.</para>
    /// </remarks>
    public SpaceSession BeginSpaceSession(SpaceAtUri space, SpaceSessionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(space);
        if (space.IsRecord)
        {
            throw new ArgumentException("A space reference is required.", nameof(space));
        }

        lock (_spaceSessionsGate)
        {
            ObjectDisposedException.ThrowIf(_atProtoAgentDisposed, this);
            SpaceSessionOptions sessionOptions = options ?? new SpaceSessionOptions();
            if (sessionOptions.AuthorizationProvider is not null && sessionOptions.ClientAttestationProvider is not null)
            {
                throw new ArgumentException("An authorization provider must supply its own client attestation.", nameof(options));
            }

            Did? accountDid = sessionOptions.AuthorizationProvider is null && sessionOptions.UseAccountDelegation && IsAuthenticated ? Did : null;

            SpaceSession session = new(
                agent: this,
                space: space,
                accountDid: accountDid,
                options: sessionOptions,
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
