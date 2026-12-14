// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Security;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

using idunno.AtProto.Authentication;
using idunno.AtProto.Events;
using idunno.AtProto.Server;
using idunno.Security;

using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;

namespace idunno.AtProto;

// Credential storage, refresh, and the notifications and events which report them.
//
// This describes private machinery, so it is a plain comment rather than a documentation comment; none of it belongs
// in the published API documentation. A longer walkthrough, with diagrams, is in
// devnotes/credential-lifecycle-and-locking.md.
//
// Why any of this is serialised.
//
// A subscriber typically persists what it is given, so the order it is told things in decides what ends up in durable
// storage. The last write wins, and the agent has several things which can change credentials at once: a background
// refresh, a manual refresh, a DPoP nonce rotation forced by the server, a login, and a logout. Left unordered, a
// handler which started first can finish last and leave storage holding a refresh token the server has already spent,
// or a session which has ended, with nothing following it to repair the damage. On the next start the agent restores
// those credentials and cannot authenticate.
//
// The four pieces of state.
//
//   _credentialLock guards the agent credentials and everything which describes them, and is only ever held for
//   straight line work. Never await, raise an event, or call a handler while holding it.
//
//   _credentialRefreshSemaphore allows one credential exchange at a time, so two refreshes cannot both present the
//   same refresh token, and a logout cannot revoke tokens a refresh is part way through replacing.
//
//   The notification queue allows one notification or session event at a time, which is what gives a subscriber a
//   single ordered view of the session. Places in it are handed out as numbered turns by TakeNotificationTurn, and
//   served strictly in number order.
//
//   _credentialGeneration counts every change to the credentials, so work which started against one set can tell,
//   when it finishes, that it is looking at history.
//
// Lock ordering.
//
// A place in the notification queue may be taken whilst the refresh semaphore is held, because taking one does not
// wait. Waiting for the turn must not be: a handler running in the turn ahead is free to log in or out, which needs
// the refresh semaphore, so a caller holding it whilst waiting for a turn would deadlock against that handler. Either
// semaphore may be taken before _credentialLock, never the other way around. In practice a notification or session
// event is raised after the refresh semaphore has been released.
//
// How a change reaches a subscriber.
//
// A caller which is about to change the credentials takes a numbered turn first, then publishes under _credentialLock,
// by TryPublishRefreshedCredentials for a refresh or directly for a login or logout, then raises everything the change
// produced in that one turn. Taking the turn before the commit is what makes delivery order match commit order:
// committing first and queueing afterwards lets another caller commit and queue in between, so a session which ended
// before another began is reported as ending after it, and a subscriber which discards its stored credentials when a
// session ends discards the live ones.
//
// Whatever made the change calls RaiseCredentialsUpdatedAsync, or RaiseAuthenticatedAsync or RaiseUnauthenticatedAsync
// for a session starting or ending, passing the turn it took. Each waits for that turn, and a notification is dropped
// rather than raised if the agent no longer holds the credentials it carries, because whatever replaced them is
// raising a notification of its own. A raise with no turn of its own, such as a DPoP nonce rotation, takes one as it
// queues.
//
// Every turn taken must be given up exactly once, by FinishNotificationTurn from a finally, whether it was ever
// entered or not. A turn which is never given up stops the queue for the lifetime of the agent.
//
// Reentrancy.
//
// A handler may call straight back into the agent, and a login, logout or refresh it performs produces something else
// to raise while the notification which triggered it still holds its turn. Waiting would deadlock, and raising it
// inline would put it ahead of the handler which caused it, letting that handler finish afterwards and persist what it
// was already holding. So a reentrant raise is parked, in _deferredCredentialNotification or _deferredSessionEvents,
// and drained by the notification which is already running once its handler returns. Reentrancy is detected with
// _raisingCredentialNotification. A reentrant commit still takes a turn of its own, exactly as a non-reentrant one
// does, and that turn is what the parked raise is tagged with; it is only ever stepped over, by
// EarliestGenuinelyWaitingNotificationTurn, never skipped entirely — the reentrant call simply never waits for it
// itself, deferring instead.
//
// Committed credentials.
//
// Once an exchange has happened the refresh token the agent was holding may be spent, whatever happens next. A
// notification for credentials in that state is marked committed, cannot be cancelled, and is drained even if the
// handler which triggered it throws, because it is the only opportunity to persist tokens which actually work.
//
// Adding code here.
//
// Anything which changes the credentials should take a notification turn, publish under _credentialLock, and then
// raise through the helpers above rather than calling OnCredentialsUpdatedAsync, OnAuthenticated or OnUnauthenticated
// directly. Raising one of those directly bypasses the ordering and is how every bug this machinery exists to prevent
// gets reintroduced. A path
// which ends a session because something failed should use ClearCredentialsAndRaiseUnauthenticatedAsync, so the
// credentials are not discarded silently.
public partial class AtProtoAgent
{
#if NET9_0_OR_GREATER
    /// <summary>
    /// Guards the agent credentials, the generation which tracks changes to them, and the deferred notification state.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   Held only for straight line work. Nothing awaits, raises an event or calls a handler whilst holding it, as a
    ///   handler is free to call back into the agent and would deadlock against itself.
    /// </para>
    /// <para>
    ///   Checks made against the credentials are only meaningful if the decision they lead to happens under the same
    ///   acquisition. Reading the credentials, releasing the lock and then acting on what was read allows the thing
    ///   which was checked to change in between.
    /// </para>
    /// </remarks>
    private readonly Lock _credentialLock = new();

    /// <summary>
    /// Guards the background credential refresh timer. Unrelated to <see cref="_credentialLock"/>, and may be taken
    /// whilst holding it.
    /// </summary>
    private readonly Lock _timerLock = new();
#else
    /// <summary>
    /// Guards the agent credentials, the generation which tracks changes to them, and the deferred notification state.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   Held only for straight line work. Nothing awaits, raises an event or calls a handler whilst holding it, as a
    ///   handler is free to call back into the agent and would deadlock against itself.
    /// </para>
    /// <para>
    ///   Checks made against the credentials are only meaningful if the decision they lead to happens under the same
    ///   acquisition. Reading the credentials, releasing the lock and then acting on what was read allows the thing
    ///   which was checked to change in between.
    /// </para>
    /// </remarks>
    private readonly object _credentialLock = new();

    /// <summary>
    /// Guards the background credential refresh timer. Unrelated to <see cref="_credentialLock"/>, and may be taken
    /// whilst holding it.
    /// </summary>
    private readonly object _timerLock = new();
#endif

    /// <summary>
    /// Serialises credential refreshes.
    /// </summary>
    /// <remarks>
    /// <para>Deliberately not disposed. Disposing it whilst a refresh holds it makes the release which ends that refresh
    /// throw, turning a disposal which races a refresh into an exception out of <see cref="RefreshCredentials(CancellationToken)"/>.
    /// Nothing here uses <see cref="SemaphoreSlim.AvailableWaitHandle"/>, which is the only thing its disposal frees.</para>
    /// </remarks>
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Disposing it whilst a refresh holds it makes the release which ends that refresh throw.")]
    private readonly SemaphoreSlim _credentialRefreshSemaphore = new(1, 1);

    /// <summary>
    /// The number to give to the next notification turn handed out.
    /// </summary>
    /// <remarks><para>Guarded by <see cref="_credentialLock"/>.</para></remarks>
    private long _nextNotificationTurn;

    /// <summary>
    /// The number of the notification turn which may run now.
    /// </summary>
    /// <remarks><para>Guarded by <see cref="_credentialLock"/>.</para></remarks>
    private long _notificationTurnNowServing;

    /// <summary>
    /// Whether a notification turn is currently being taken.
    /// </summary>
    /// <remarks><para>Guarded by <see cref="_credentialLock"/>.</para></remarks>
    private bool _notificationTurnInProgress;

    /// <summary>
    /// The turns waiting to run, by number.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   Guarded by <see cref="_credentialLock"/>. A <see langword="null"/> value marks a turn which was taken out but
    ///   will never be run, so that the queue steps over it rather than stopping on it.
    /// </para>
    /// </remarks>
    private readonly Dictionary<long, TaskCompletionSource?> _notificationTurnWaiters = [];

    /// <summary>
    /// Every turn number currently taken out and not yet given up, whether it has started waiting yet or not.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   Guarded by <see cref="_credentialLock"/>. Added to by <see cref="TakeNotificationTurn"/> and removed from by
    ///   <see cref="FinishNotificationTurn(NotificationTurn?)"/>. A turn is not added to
    ///   <see cref="_notificationTurnWaiters"/> until it either has to wait or is given up without ever running, so
    ///   that dictionary alone cannot tell a genuinely pending turn from one nothing has reserved. This set can: see
    ///   <see cref="EarliestGenuinelyWaitingNotificationTurn"/>.
    /// </para>
    /// </remarks>
    private readonly SortedSet<long> _reservedNotificationTurns = [];

    /// <summary>
    /// Set whilst a credential update notification is being raised on the current asynchronous flow.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   A handler is free to call back into the agent, and a call which refreshes credentials or rotates the DPoP
    ///   nonce raises another notification. Waiting for a notification turn from inside one which already holds it
    ///   would deadlock the agent, so a reentrant notification is handed
    ///   to <see cref="_deferredCredentialNotification"/> instead.
    /// </para>
    /// <para>
    ///   The value is a scope rather than a flag because an <see cref="AsyncLocal{T}"/> flows into any work a handler
    ///   starts, including work it does not await. Such work can run after the notification it was started from has
    ///   finished, when there is no longer anything holding a turn to drain a deferred notification, so the
    ///   scope is marked inactive as the notification finishes and a reentrant notification is only deferred while
    ///   the scope it flowed from is still active.
    /// </para>
    /// </remarks>
    private readonly AsyncLocal<CredentialNotificationScope?> _raisingCredentialNotification = new();

    /// <summary>
    /// Marks the extent of a credential update notification, so that work which flowed out of it can tell whether it
    /// is still running.
    /// </summary>
    private sealed class CredentialNotificationScope(long turnNumber)
    {

        /// <summary>
        /// Gets or sets a value indicating whether the notification this scope was created for is still running.
        /// </summary>
        /// <remarks><para>Guarded by <see cref="_credentialLock"/>.</para></remarks>
        public bool Active { get; set; } = true;

        /// <summary>
        /// Gets the number of the notification turn this scope was opened for.
        /// </summary>
        /// <remarks>
        /// <para>
        ///   Used to tag anything a reentrant caller running under this scope defers, so it is only later raised by
        ///   the turn which deferred it, or one before it, rather than leapfrogging a turn already reserved and
        ///   waiting in between. See <see cref="EarliestGenuinelyWaitingNotificationTurn"/>.
        /// </para>
        /// </remarks>
        public long TurnNumber { get; } = turnNumber;
    }

    /// <summary>
    /// Credentials raised from inside a notification which is still running, to be notified once it has finished.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   Guarded by <see cref="_credentialLock"/>. Only the newest credentials are held: an older reentrant update is
    ///   of no interest to a handler which is about to be given a newer one.
    /// </para>
    /// </remarks>
    private AccessCredentials? _deferredCredentialNotification;

    /// <summary>
    /// Whether <see cref="_deferredCredentialNotification"/> holds credentials the agent has already published, whose
    /// notification is the only opportunity to persist them.
    /// </summary>
    /// <remarks>
    /// <para>Guarded by <see cref="_credentialLock"/>.</para>
    /// </remarks>
    private bool _deferredCredentialNotificationCommitted;

    /// <summary>
    /// The number of the notification turn which deferred <see cref="_deferredCredentialNotification"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   Guarded by <see cref="_credentialLock"/>. Meaningless whilst <see cref="_deferredCredentialNotification"/> is
    ///   <see langword="null"/>. Compared against <see cref="EarliestGenuinelyWaitingNotificationTurn"/> so that a
    ///   deferral made by a turn at, or after, one already reserved and waiting is left for that earlier turn's own
    ///   drain to find, rather than being raised out of turn order.
    /// </para>
    /// </remarks>
    private long _deferredCredentialNotificationTurnNumber;

    /// <summary>
    /// The position <see cref="_deferredCredentialNotification"/> was last (re)deferred at, relative to
    /// <see cref="_deferredSessionEvents"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   Guarded by <see cref="_credentialLock"/>. Meaningless whilst <see cref="_deferredCredentialNotification"/> is
    ///   <see langword="null"/>. Drawn from the same counter as each entry in <see cref="_deferredSessionEvents"/>, so
    ///   the two can be compared to raise whichever was actually deferred first: see
    ///   <see cref="TakeNextDeferredNotification"/>.
    /// </para>
    /// </remarks>
    private long _deferredCredentialNotificationSequence;

    /// <summary>
    /// The source of the values handed out by <see cref="NextDeferredNotificationSequence"/>.
    /// </summary>
    /// <remarks><para>Guarded by <see cref="_credentialLock"/>.</para></remarks>
    private long _nextDeferredNotificationSequence;

    /// <summary>
    /// Hands out the next value distinguishing the order a credential notification or session event was deferred in.
    /// </summary>
    /// <returns>The next sequence value.</returns>
    /// <remarks>
    /// <para>
    ///   Must be called whilst <see cref="_credentialLock"/> is held. A single, shared counter, rather than one per
    ///   channel, is what lets a credential notification and a session event deferred from the same call be compared
    ///   against each other and drained in the order they actually happened: see
    ///   <see cref="TakeNextDeferredNotification"/>.
    /// </para>
    /// </remarks>
    private long NextDeferredNotificationSequence() => _nextDeferredNotificationSequence++;

    /// <summary>
    /// A session start or end event deferred from inside a credential update notification which is still running,
    /// tagged with the notification turn which deferred it.
    /// </summary>
    /// <param name="TurnNumber">
    /// The number of the notification turn which deferred <paramref name="Raise"/>; see
    /// <see cref="EarliestGenuinelyWaitingNotificationTurn"/>.
    /// </param>
    /// <param name="Sequence">
    /// The position this entry was deferred at, from the same counter as <see cref="_deferredCredentialNotificationSequence"/>;
    /// see <see cref="TakeNextDeferredNotification"/>.
    /// </param>
    /// <param name="Raise">The action which raises the event.</param>
    private readonly record struct DeferredSessionEvent(long TurnNumber, long Sequence, Action Raise);

    /// <summary>
    /// Session start and end events raised from inside a credential update notification which is still running, to be
    /// raised once that notification, and everything queued behind it, has finished.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   Guarded by <see cref="_credentialLock"/>. Held as a list, in the order deferred, rather than a single event
    ///   because a handler can end one session and start another, and a subscriber which is told they happened in the
    ///   other order would discard the credentials for the session which is actually current. Each entry is tagged
    ///   with the notification turn which deferred it, so one deferred by a turn already reserved and waiting is left
    ///   in place for that turn's own drain, instead of being raised ahead of it.
    /// </para>
    /// </remarks>
    private readonly List<DeferredSessionEvent> _deferredSessionEvents = [];

    /// <summary>
    /// Called when a credential update notification is about to wait its turn behind any notification already being
    /// raised, so that a test can synchronise on the notification queue rather than on elapsed time.
    /// </summary>
    internal Action<AccessCredentials>? CredentialNotificationQueueing { get; set; }

    /// <summary>
    /// Called when a session event is about to wait its turn, so that a test can hold one turn open whilst another
    /// change commits behind it and check they reach a subscriber in the order they were committed in.
    /// </summary>
    internal Func<Task>? SessionEventQueueing { get; set; }

    /// <summary>
    /// Called by <see cref="Logout(CancellationToken)"/> once it holds <see cref="_credentialRefreshSemaphore"/>, so
    /// that a test can drive something which needs that semaphore at the point a logout is holding it.
    /// </summary>
    internal Func<Task>? LogoutHoldingCredentialRefreshSemaphore { get; set; }

    /// <summary>
    /// Gets or sets the observer of a logout's pending credential semaphore acquisition.
    /// </summary>
    internal Action<Task>? LogoutCredentialRefreshWaiting { get; set; }

    /// <summary>
    /// Gets or sets the observer of a login's pending credential semaphore acquisition.
    /// </summary>
    internal Action<Task>? LoginCredentialRefreshWaiting { get; set; }

    /// <summary>
    /// Called by a refresh once it has decided to proceed but before it waits for
    /// <see cref="_credentialRefreshSemaphore"/>, so that a test can commit a change whilst the refresh is queued for
    /// it and check what the refresh does when it is finally granted.
    /// </summary>
    internal Func<Task>? CredentialRefreshQueueing { get; set; }

    /// <summary>
    /// Called by <see cref="ClearCredentialsAndRaiseUnauthenticatedAsync"/> once it has taken its notification turn
    /// and still holds <see cref="_credentialRefreshSemaphore"/>, so that a test can start a concurrent login or
    /// refresh and check that it cannot commit, and be read by the clear, until the semaphore is released.
    /// </summary>
    internal Func<Task>? FailedLoginClearingCredentialsQueueing { get; set; }

    private AccessCredentials? _credentials;

    /// <summary>
    /// Incremented every time the agent credentials are published or cleared, so an operation which started against one
    /// set of credentials can tell that they have been replaced whilst it was running.
    /// </summary>
    /// <remarks>
    /// <para>Guarded by <see cref="_credentialLock"/>.</para>
    /// </remarks>
    private long _credentialGeneration;

    /// <summary>
    /// The credential generation for which a sent refresh must not be retried by the background timer.
    /// </summary>
    /// <remarks><para>Guarded by <see cref="_credentialLock"/>.</para></remarks>
    private long _backgroundRefreshSuppressedGeneration = -1;

    /// <summary>
    /// The number of recently exchanged refresh tokens remembered by <see cref="HasRefreshTokenAlreadyBeenExchanged"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   Remembering only the most recently exchanged token would let a caller holding an older credential present a
    ///   token which has already been spent, which is exactly what the check exists to prevent.
    /// </para>
    /// </remarks>
    private const int MaximumRememberedRefreshTokens = 4;

    private readonly Queue<ExchangedRefreshToken> _exchangedRefreshTokens = new(MaximumRememberedRefreshTokens);

    /// <summary>
    /// Identifies a spent refresh token together with its issuer and proof-key binding.
    /// </summary>
    private sealed record ExchangedRefreshToken(Uri Service, AuthenticationType AuthenticationType, string Token, string? ProofKeyHash);

    /// <summary>
    /// Recently replaced credentials belonging to the current session, guarded by <see cref="_credentialLock"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Weak references do not retain old credential objects, and access-token hashes distinguish a request sent before
    /// a mutable credential was changed from one sent with the token which was actually refreshed.
    /// </para>
    /// </remarks>
    private readonly Queue<RefreshedCredentialHistoryEntry> _refreshedCredentialHistory = new(MaximumRememberedRefreshTokens);

    /// <summary>
    /// Identifies a refresh without retaining its old credentials and tracks notification of the credentials it published.
    /// </summary>
    private sealed class RefreshedCredentialHistoryEntry(AccessCredentials previous, AccessCredentials published)
    {
        public WeakReference<AccessCredentials> Previous { get; } = new(previous);
        public WeakReference<AccessCredentials> Published { get; } = new(published);
        public string AccessTokenHash { get; } = HashToken(previous.AccessToken);
        public string RefreshTokenHash { get; } = HashToken(previous.RefreshToken);
        public Uri Service { get; } = previous.Service;
        public AuthenticationType AuthenticationType { get; } = previous.AuthenticationType;
        public Did? Did { get; } = previous.Did;
        public string? ProofKeyHash { get; } = previous is IDPoPBoundCredential dPoP ? HashToken(dPoP.DPoPProofKey) : null;
        public TaskCompletionSource<Exception?> NotificationCompleted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

#if NET9_0_OR_GREATER
    private readonly Lock _exchangedRefreshTokenLock = new();
#else
    private readonly object _exchangedRefreshTokenLock = new();
#endif

    internal readonly bool _enableTokenRefresh = true;

    /// <summary>
    /// The delay used when an access token is already at or close to expiry when the refresh timer is started.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   The refresh is scheduled rather than run inline because <see cref="StartTokenRefreshTimer"/> is itself called
    ///   from inside a refresh, whilst the refresh semaphore is still held. Running it inline would recurse, and a server
    ///   issuing short lived access tokens would drive an unbounded chain of immediate refreshes with no delay between them.
    /// </para>
    /// </remarks>
    private readonly TimeSpan _immediateRefreshInterval = new(0, 0, 1);

    private ITimer? _credentialRefreshTimer;
    private long _credentialRefreshTimerScheduledAt;
    private TimeSpan _credentialRefreshTimerDueTime;
    private int _backgroundRefreshAttempts;

    internal double CredentialRefreshTimerInterval { get; private set; }

    internal bool CredentialRefreshTimerEnabled { get; private set; }

    /// <summary>
    /// Gets the current credentials for the agent, if any.
    /// </summary>
    /// <exception cref="ObjectDisposedException">Thrown when setting the credentials on a disposed agent.</exception>
    /// <remarks>
    /// <para>
    ///   Setting this property replaces the agent credentials and nothing else. It raises no <see cref="Authenticated"/>,
    ///   <see cref="Unauthenticated"/> or credentials updated notification, and it is not ordered against a notification
    ///   which is already running, so a subscriber persisting credentials is not told about the change and can write the
    ///   credentials it was already holding afterwards.
    /// </para>
    /// <para>
    ///   Prefer <see cref="Login(string, string, string?, Uri?, CancellationToken)"/>, <see cref="Logout(CancellationToken)"/>
    ///   and <see cref="RefreshCredentials(AtProtoCredential, CancellationToken)"/>, which raise the matching events and
    ///   order them behind any notification in flight. Credentials assigned here are still published under the same lock,
    ///   so an in flight refresh which started before the assignment is discarded rather than allowed to overwrite it.
    /// </para>
    /// </remarks>
    public AccessCredentials? Credentials
    {
        get
        {
            if (_atProtoAgentDisposed)
            {
                return null;
            }

            lock (_credentialLock)
            {
                return _credentials;
            }
        }

        set
        {
            ObjectDisposedException.ThrowIf(_atProtoAgentDisposed, this);

            lock (_credentialLock)
            {
                if (_credentials is not AccessCredentials current ||
                    value is null ||
                    current.Did != value.Did ||
                    !IsMatchingRefreshCredential(current, value))
                {
                    ForgetExchangedRefreshTokens();
                }

                _credentials = value;
                _credentialGeneration++;
                ClearRefreshedCredentialHistory();

                if (_credentials is not null)
                {
                    Service = _credentials.Service;
                }
                else
                {
                    Service = OriginalService;
                }
            }

            InvalidateSpaceSessions();
        }
    }

    /// <summary>
    /// Gets the generation of the agent credentials, which changes every time they are published or cleared.
    /// </summary>
    private long CredentialGeneration
    {
        get
        {
            lock (_credentialLock)
            {
                return _credentialGeneration;
            }
        }
    }

    /// <summary>
    /// Publishes <paramref name="refreshedCredentials"/> as the agent credentials, but only if the agent credentials have
    /// not been replaced since <paramref name="expectedGeneration"/> was read.
    /// </summary>
    /// <param name="refreshedCredentials">The credentials a refresh produced.</param>
    /// <param name="refreshCredential">The credential exchanged to produce the refreshed credentials.</param>
    /// <param name="expectedGeneration">The <see cref="CredentialGeneration"/> read when the refresh started.</param>
    /// <param name="sessionStarted">
    /// Whether the credentials started a session on an agent which did not have one, as a refresh of stored credentials
    /// on a newly created agent does.
    /// </param>
    /// <returns><see langword="true"/> if the credentials were published, otherwise <see langword="false"/>.</returns>
    /// <remarks>
    /// <para>
    ///   A refresh spans a call to the authorization server, and a logout or a login can complete whilst it is in flight.
    ///   Publishing unconditionally would let a refresh which started before a logout re-establish the session the logout
    ///   ended, with tokens the revocation never saw, or overwrite the credentials a login had just installed, leaving the
    ///   agent running as the previous account.
    /// </para>
    /// <para>
    ///   The check and the write happen under the same lock the generation is incremented under, so a refresh cannot
    ///   observe an unchanged generation and then publish over a change made immediately afterwards.
    /// </para>
    /// <para>
    ///   Credentials for a different actor to the one the agent is authenticated as are never published. A refresh of a
    ///   credential the caller supplied is not necessarily a refresh of the agent's own session, and re-pointing the
    ///   agent, and everything built on it, at another account as a side effect of refreshing a stored credential would
    ///   be silent.
    /// </para>
    /// </remarks>
    private bool TryPublishRefreshedCredentials(
        AccessCredentials refreshedCredentials,
        RefreshCredential refreshCredential,
        long expectedGeneration,
        out bool sessionStarted)
    {
        ArgumentNullException.ThrowIfNull(refreshedCredentials);
        Did refreshedDid = refreshedCredentials.Did ??
            throw new SecurityTokenValidationException("The refreshed credentials did not identify an account.");

        sessionStarted = false;

        lock (_credentialLock)
        {
            // The generation moved, so a login, a logout or another refresh landed while this one was talking to the
            // server. Whatever did that is more recent than this, so these credentials are history and are dropped.
            // The refresh token they replaced may be spent either way, which is why the caller treats this as a failure
            // and ends the session rather than retrying.
            if (_atProtoAgentDisposed || _credentialGeneration != expectedGeneration)
            {
                return false;
            }

            // Refreshing a credential the caller supplied is not necessarily refreshing the agent's own session, so
            // the result is only published if it belongs to the account the agent is authenticated as.
            if (_credentials is AccessCredentials currentCredentials &&
                currentCredentials.Did is Did currentDid &&
                currentDid != refreshedDid)
            {
                Logger.RefreshedCredentialsDiscardedAsTheyAreForADifferentActor(
                    _logger,
                    refreshedDid,
                    currentDid);

                return false;
            }

            // Reported so the caller can raise Authenticated. Refreshing a stored credential on a fresh agent is how
            // a session is restored across a restart, and that starts a session just as a login does.
            sessionStarted = _credentials is null;

            // Legacy DPoP credentials expose only one nonce. Origin-bound credentials share their nonce store with a
            // matching active refresh snapshot before the exchange, avoiding a read-then-write merge that could roll
            // back a nonce rotated while the refresh response was being processed.
            if (_credentials is IDPoPBoundCredential currentDPoPCredentials &&
                refreshedCredentials is IDPoPBoundCredential refreshedDPoPCredentials &&
                _credentials.Service == refreshedCredentials.Service &&
                string.Equals(currentDPoPCredentials.DPoPProofKey, refreshedDPoPCredentials.DPoPProofKey, StringComparison.Ordinal) &&
                (_credentials is not IOriginBoundDPoPCredential || refreshedCredentials is not IOriginBoundDPoPCredential))
            {
                refreshedDPoPCredentials.DPoPNonce = currentDPoPCredentials.DPoPNonce;
            }

            if (_credentials is AccessCredentials previousCredentials && IsMatchingRefreshCredential(previousCredentials, refreshCredential))
            {
                _refreshedCredentialHistory.Enqueue(new RefreshedCredentialHistoryEntry(previousCredentials, refreshedCredentials));
                while (_refreshedCredentialHistory.Count > MaximumRememberedRefreshTokens)
                {
                    _refreshedCredentialHistory.Dequeue().NotificationCompleted.TrySetResult(null);
                }
            }
            else
            {
                ClearRefreshedCredentialHistory();
            }

            _credentials = refreshedCredentials;
            _credentialGeneration++;
            Service = refreshedCredentials.Service;

            return true;
        }
    }

    /// <summary>
    /// Determines whether an exchange used the active session's refresh credential.
    /// </summary>
    private static bool IsMatchingRefreshCredential(AccessCredentials current, RefreshCredential refresh) =>
        HasMatchingCredentialBinding(current, refresh) &&
        string.Equals(current.RefreshToken, refresh.RefreshToken, StringComparison.Ordinal);

    /// <summary>
    /// Determines whether credentials have the same issuer, authentication type, and proof-key binding.
    /// </summary>
    private static bool HasMatchingCredentialBinding(AccessCredentials current, RefreshCredential refresh) =>
        current.Service == refresh.Service &&
        current.AuthenticationType == refresh.AuthenticationType &&
        (refresh is IDPoPBoundCredential refreshDPoP
            ? current is IDPoPBoundCredential currentDPoP &&
              string.Equals(currentDPoP.DPoPProofKey, refreshDPoP.DPoPProofKey, StringComparison.Ordinal)
            : current is not IDPoPBoundCredential);

    /// <summary>
    /// Finds a refresh published for a particular credential and access token in the current session.
    /// </summary>
    private RefreshedCredentialHistoryEntry? FindPublishedRefreshOf(AccessCredentials credentials, string? accessToken)
    {
        string? tokenHash = accessToken is null ? null : HashToken(accessToken);

        lock (_credentialLock)
        {
            if (_atProtoAgentDisposed || _credentials is null)
            {
                return null;
            }

            return _refreshedCredentialHistory.FirstOrDefault(entry =>
                    entry.Previous.TryGetTarget(out AccessCredentials? prior) &&
                    ReferenceEquals(prior, credentials) &&
                    (tokenHash is null || string.Equals(entry.AccessTokenHash, tokenHash, StringComparison.Ordinal)));
        }
    }

    /// <summary>
    /// Finds a refresh published for an equivalent refresh credential in the current session.
    /// </summary>
    private RefreshedCredentialHistoryEntry? FindPublishedRefreshOf(RefreshCredential credentials, Did? expectedDid)
    {
        string tokenHash = HashToken(credentials.RefreshToken);
        string? proofKeyHash = credentials is IDPoPBoundCredential dPoP ? HashToken(dPoP.DPoPProofKey) : null;

        lock (_credentialLock)
        {
            if (_atProtoAgentDisposed || _credentials is null)
            {
                return null;
            }

            return _refreshedCredentialHistory.FirstOrDefault(entry =>
                entry.Service == credentials.Service &&
                entry.AuthenticationType == credentials.AuthenticationType &&
                (expectedDid is null || entry.Did == expectedDid) &&
                string.Equals(entry.RefreshTokenHash, tokenHash, StringComparison.Ordinal) &&
                string.Equals(entry.ProofKeyHash, proofKeyHash, StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// Waits for the current session's latest refresh notification without holding the refresh semaphore.
    /// </summary>
    private async Task<CredentialRefreshResult> AwaitPublishedRefreshNotification(
        RefreshedCredentialHistoryEntry entry,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            RefreshedCredentialHistoryEntry latest;

            lock (_credentialLock)
            {
                if (_atProtoAgentDisposed || !_refreshedCredentialHistory.Contains(entry))
                {
                    return new CredentialRefreshResult(CredentialRefreshStatus.Superseded);
                }

                // A notification handler cannot wait for the notification that it is itself preventing from running.
                if (_raisingCredentialNotification.Value is { Active: true })
                {
                    return new CredentialRefreshResult(CredentialRefreshStatus.Succeeded);
                }

                latest = _refreshedCredentialHistory.Last();
            }

            Exception? exception = await latest.NotificationCompleted.Task.WaitAsync(cancellationToken).ConfigureAwait(false);

            lock (_credentialLock)
            {
                if (_atProtoAgentDisposed || !_refreshedCredentialHistory.Contains(entry))
                {
                    return new CredentialRefreshResult(CredentialRefreshStatus.Superseded);
                }

                if (!ReferenceEquals(latest, _refreshedCredentialHistory.Last()))
                {
                    continue;
                }
            }

            if (exception is not null)
            {
                ExceptionDispatchInfo.Capture(exception).Throw();
            }

            return new CredentialRefreshResult(CredentialRefreshStatus.Succeeded);
        }
    }

    /// <summary>
    /// Forgets the old session's refreshes and releases callers waiting for their notifications.
    /// </summary>
    /// <remarks><para>Must be called while holding <see cref="_credentialLock"/>.</para></remarks>
    private void ClearRefreshedCredentialHistory()
    {
        foreach (RefreshedCredentialHistoryEntry entry in _refreshedCredentialHistory)
        {
            entry.NotificationCompleted.TrySetResult(null);
        }

        _refreshedCredentialHistory.Clear();
    }

    /// <summary>
    /// Computes a SHA-256 identifier for an opaque token.
    /// </summary>
    private static string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>
    /// Gets the current <see cref="Did"/> of the agent's authenticated session, if any, otherwise returns <see langword="null"/>.
    /// </summary>
    public Did? Did
    {
        get
        {
            if (_atProtoAgentDisposed)
            {
                return null;
            }

            Did? did = null;
            lock (_credentialLock)
            {
                if (_credentials is AccessCredentials accessCredentials)
                {
                    did = accessCredentials.Did;
                }
            }

            return did;
        }
    }

    /// <summary>
    /// Gets a flag indicating whether the agent has access credentials.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   The value is a snapshot. Another thread can log the agent out, or a background refresh can replace the
    ///   credentials, between this being read and <see cref="Credentials"/> being read. Callers which need both must
    ///   read <see cref="Credentials"/> into a local and test that, rather than relying on the guarantee this
    ///   property gives the compiler.
    /// </para>
    /// <para>
    ///   This indicates only that credentials are present locally. It does not imply that they identify an account,
    ///   have not expired, or will be accepted by the service.
    /// </para>
    /// </remarks>
    [MemberNotNullWhen(true, nameof(Credentials))]
    public override bool HasCredentials
    {
        get
        {
            if (_atProtoAgentDisposed)
            {
                return false;
            }

            lock (_credentialLock)
            {
                return _credentials is not null;
            }
        }
    }

    /// <summary>
    /// Called internally by an <see cref="AtProtoHttpClient{TResult}"/> if the credentials were updated.
    /// </summary>
    /// <param name="credentials">The new credentials</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="credentials"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    ///   In practice this reports a DPoP nonce rotation. The server hands back a new nonce on a request made with an
    ///   old one, and the agent has to record it so the retry, and everything after it, is accepted.
    /// </para>
    /// <para>
    ///   The nonce is the only part which changes, so it is written into the credentials the agent already holds rather
    ///   than replacing them. Replacing them with the snapshot the request was made with is what
    ///   <see href="https://github.com/blowdart/idunno.Bluesky/issues/559">issue 559</see> was: a request which started
    ///   before a refresh carries the tokens from before it, so publishing that snapshot restored a spent refresh
    ///   token and changed the generation, which in turn made the refresh discard the credentials it had just been
    ///   issued. The session then had no usable tokens at all.
    /// </para>
    /// </remarks>
    protected internal virtual async Task InternalOnCredentialsUpdatedCallBack(AtProtoCredential credentials, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credentials);

        if (credentials is AccessCredentials updatedAccessCredentials && credentials is IDPoPBoundCredential updatedDPoPCredential)
        {
            AccessCredentials credentialsToNotify;

            lock (_credentialLock)
            {
                // The request this nonce came from was made with a snapshot of the credentials taken when it started,
                // and a refresh or a logout can have happened since. Everything except the nonce therefore has to still
                // match what the agent holds. If any of it does not, the nonce belongs to a session, or a set of tokens,
                // which is over, and applying it would corrupt the current ones. The agent is left alone, and the
                // request is left to fail and retry, which will collect a nonce for the credentials in use.
                if (_atProtoAgentDisposed ||
                    _credentials is not AccessCredentials currentCredentials ||
                    currentCredentials is not IDPoPBoundCredential currentDPoPCredential ||
                    !string.Equals(currentCredentials.AccessToken, updatedAccessCredentials.AccessToken, StringComparison.Ordinal) ||
                    !string.Equals(currentCredentials.RefreshToken, updatedAccessCredentials.RefreshToken, StringComparison.Ordinal) ||
                    !string.Equals(currentDPoPCredential.DPoPProofKey, updatedDPoPCredential.DPoPProofKey, StringComparison.Ordinal) ||
                    currentCredentials.Service != updatedAccessCredentials.Service)
                {
                    return;
                }

                // Mutated in place rather than published, so the generation does not change and a refresh which is in
                // flight is not made to think its credentials have been superseded. A handler already holding this
                // instance sees the new nonce without being told anything.
                if (!ReferenceEquals(currentCredentials, updatedAccessCredentials))
                {
                    if (currentCredentials is IOriginBoundDPoPCredential currentOriginCredential &&
                        updatedAccessCredentials is IOriginBoundDPoPCredential updatedOriginCredential)
                    {
                        if (!ReferenceEquals(currentOriginCredential.NonceStore, updatedOriginCredential.NonceStore))
                        {
                            currentOriginCredential.NonceStore.Restore(updatedOriginCredential.NonceStore.Snapshot);
                        }
                    }
                    else if (!string.Equals(currentDPoPCredential.DPoPNonce, updatedDPoPCredential.DPoPNonce, StringComparison.Ordinal))
                    {
                        currentDPoPCredential.DPoPNonce = updatedDPoPCredential.DPoPNonce;
                    }
                }

                credentialsToNotify = currentCredentials;
            }

            Logger.OnCredentialUpdatedCallbackCalled(_logger);

            // Not committed: nothing has been exchanged, so if this notification is dropped or cancelled the agent's
            // credentials still work and the nonce is simply collected again on the next request.
            await RaiseCredentialsUpdatedAsync(credentialsToNotify, credentialsCommitted: false, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // Anything else is rejected rather than published. Only a DPoP bound access credential drives this
            // callback, and publishing a shape which is not one would mean assigning the caller's snapshot without the
            // freshness check above, which is exactly the stale assignment issue 559 was.
            Logger.OnCredentialUpdatedCallbackCalledWithUnexpectedCredentialType(_logger);
        }
    }

    /// <summary>
    /// Marks a place in the notification queue.
    /// </summary>
    internal sealed class NotificationTurn
    {
        /// <summary>
        /// Gets or sets the number of this turn.
        /// </summary>
        public long Number { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether this turn is the one running now.
        /// </summary>
        public bool Entered { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether this turn has been given up.
        /// </summary>
        public bool Finished { get; set; }
    }

    /// <summary>
    /// Takes a place in the notification queue for a caller which is about to change the agent credentials, so the
    /// order notifications reach a subscriber in is the order the changes were committed in.
    /// </summary>
    /// <returns>The turn taken, or <see langword="null"/> if the caller does not need one.</returns>
    /// <remarks>
    /// <para>
    ///   Taken <b>before</b> the change is committed, not afterwards. Committing first and queueing afterwards leaves a
    ///   window in which another caller commits and queues ahead of this one, so a subscriber is told about the changes
    ///   in the opposite order to the one they happened in. A session which ended before another began is then reported
    ///   as ending after it, and a subscriber which discards its stored credentials when a session ends discards the
    ///   live ones with them.
    /// </para>
    /// <para>
    ///   Taking a place does not wait for it, so it is safe to do whilst <see cref="_credentialRefreshSemaphore"/> is
    ///   held. Waiting for the turn must not be: a handler running in the turn ahead is free to log in or out, which
    ///   needs that semaphore, and a caller holding it whilst waiting for a turn would deadlock against such a handler.
    ///   Callers therefore take their place at the commit, release the refresh semaphore, and only then wait.
    /// </para>
    /// <para>
    ///   A turn is taken whether the caller is running inside a notification or not. A reentrant caller does not queue
    ///   behind itself: its raises are deferred by the notification which is running, and return without ever waiting
    ///   for the turn, which is then simply stepped over when it is given up. Deciding at the commit not to take one,
    ///   because a notification happened to be running, is not safe. Work a handler started but did not await carries
    ///   that handler's scope, so it can see the scope running when it commits and find it closed by the time it
    ///   raises, leaving it to take its place in the queue after a change which was committed later than its own.
    /// </para>
    /// <para>
    ///   Every turn taken must be given up exactly once, with <see cref="FinishNotificationTurn(NotificationTurn?)"/>
    ///   from a <see langword="finally"/>, whether it was ever entered or not. A turn which is never given up stops
    ///   the queue for the lifetime of the agent.
    /// </para>
    /// </remarks>
    private NotificationTurn? TakeNotificationTurn()
    {
        lock (_credentialLock)
        {
            NotificationTurn turn = new() { Number = _nextNotificationTurn++ };

            _reservedNotificationTurns.Add(turn.Number);

            return turn;
        }
    }

    /// <summary>
    /// Waits for <paramref name="turn"/> to be the turn which may run.
    /// </summary>
    /// <param name="turn">The turn to wait for.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <remarks>
    /// <para>
    ///   Must not be called whilst <see cref="_credentialRefreshSemaphore"/> is held. See
    ///   <see cref="TakeNotificationTurn"/>.
    /// </para>
    /// </remarks>
    private async Task EnterNotificationTurnAsync(NotificationTurn turn, CancellationToken cancellationToken)
    {
        TaskCompletionSource waiter;

        lock (_credentialLock)
        {
            if (!_notificationTurnInProgress && _notificationTurnNowServing == turn.Number)
            {
                _notificationTurnInProgress = true;
                turn.Entered = true;

                return;
            }

            waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _notificationTurnWaiters[turn.Number] = waiter;
        }

        try
        {
            await waiter.Task.WaitAsync(cancellationToken).ConfigureAwait(false);

            turn.Entered = true;
        }
        catch (OperationCanceledException)
        {
            // The turn can be granted between the cancellation and this point, in which case it is owned here and has
            // to be handed on rather than abandoned, otherwise the queue stops. TrySetCanceled failing is what says so.
            if (!waiter.TrySetCanceled(CancellationToken.None))
            {
                turn.Entered = true;
            }

            throw;
        }
    }

    /// <summary>
    /// Gives up <paramref name="turn"/>, letting the turn behind it run.
    /// </summary>
    /// <param name="turn">The turn to give up, or <see langword="null"/> if the caller never took one.</param>
    private void FinishNotificationTurn(NotificationTurn? turn)
    {
        if (turn is null || turn.Finished)
        {
            return;
        }

        turn.Finished = true;

        lock (_credentialLock)
        {
            // Removed regardless of how the turn is given up below, since none of those paths leave it reserved.
            _reservedNotificationTurns.Remove(turn.Number);

            if (turn.Entered)
            {
                _notificationTurnInProgress = false;
                _notificationTurnNowServing = turn.Number + 1;
            }
            else if (_notificationTurnNowServing == turn.Number && !_notificationTurnInProgress)
            {
                // Never entered, and at the head of the queue, so it is stepped over immediately.
                _notificationTurnNowServing = turn.Number + 1;
            }
            else if (_notificationTurnNowServing < turn.Number)
            {
                // Never entered, and not yet at the head, so it is marked as one to step over when it gets there.
                _notificationTurnWaiters[turn.Number] = null;

                return;
            }
            else
            {
                // Never entered, and already behind the head, so the queue has stepped over it: a waiter cancelled
                // whilst the turn ahead was running is dropped and stepped over by whoever finished that turn, before
                // the cancelled call unwinds to here. Marking it now would add an entry for a turn the queue will
                // never look at again, which is a leak rather than a tombstone.
                return;
            }

            GrantNextNotificationTurn();
        }
    }

    /// <summary>
    /// Grants the queue to the turn which may now run, stepping over any which will never run.
    /// </summary>
    /// <remarks><para>Must be called whilst <see cref="_credentialLock"/> is held.</para></remarks>
    private void GrantNextNotificationTurn()
    {
        while (!_notificationTurnInProgress &&
               _notificationTurnWaiters.TryGetValue(_notificationTurnNowServing, out TaskCompletionSource? waiter))
        {
            _notificationTurnWaiters.Remove(_notificationTurnNowServing);

            // A waiter which has already been cancelled gives up its own turn, so it is stepped over here as if it had
            // never queued at all.
            if (waiter is not null && waiter.TrySetResult())
            {
                _notificationTurnInProgress = true;

                return;
            }

            _notificationTurnNowServing++;
        }
    }

    /// <summary>
    /// Finds the smallest notification turn number which is genuinely still waiting for its own place in the queue.
    /// </summary>
    /// <returns>
    /// The smallest such turn number, or <see cref="long.MaxValue"/> if nothing is currently waiting.
    /// </returns>
    /// <remarks>
    /// <para>
    ///   Must be called whilst <see cref="_credentialLock"/> is held. Checked against
    ///   <see cref="_reservedNotificationTurns"/> rather than <see cref="_notificationTurnWaiters"/>: a turn is
    ///   reserved from the moment it is taken, but is not added to the waiters dictionary until it either has to wait
    ///   or is given up without ever running, so the waiters dictionary alone cannot be trusted to hold every turn
    ///   which may still turn out to run. A reservation is skipped only once it is positively known to never run — a
    ///   <see langword="null"/> entry in <see cref="_notificationTurnWaiters"/> — so a turn still deciding its own
    ///   fate is always assumed to be one this call needs to hold back for.
    /// </para>
    /// <para>
    ///   The turn currently entered and running is also skipped. It is always the caller of this method, directly or
    ///   through the notification it owns, so counting it would make every later turn look unsafe against itself and
    ///   nothing would ever be found safe to raise.
    /// </para>
    /// <para>
    ///   Turn numbers are handed out in strictly increasing order under the same lock, so the value returned here
    ///   can only stay the same or grow as more turns are taken or resolved. A notification once found safe to raise
    ///   against a given result therefore stays safe, which is what lets a drain reuse a value from earlier in the
    ///   same pass rather than having to recompute it after every raise.
    /// </para>
    /// </remarks>
    private long EarliestGenuinelyWaitingNotificationTurn()
    {
        foreach (long turnNumber in _reservedNotificationTurns)
        {
            // The turn currently running is reserved but has already been entered, so it is not something anything
            // else needs to wait behind: it is what is asking, not what it is asking about.
            if (_notificationTurnInProgress && turnNumber == _notificationTurnNowServing)
            {
                continue;
            }

            if (_notificationTurnWaiters.TryGetValue(turnNumber, out TaskCompletionSource? waiter) && waiter is null)
            {
                // Positively known to never run: skip it and keep looking.
                continue;
            }

            return turnNumber;
        }

        return long.MaxValue;
    }

    /// <summary>
    /// Raises <see cref="AtProtoAgent.CredentialsUpdated"/> and awaits <see cref="AtProtoAgent.CredentialsUpdatedAsync"/> for
    /// <paramref name="credentials"/>, provided the agent still holds them.
    /// </summary>
    /// <param name="credentials">The credentials the notification is being raised for.</param>
    /// <param name="credentialsCommitted">
    ///   <see langword="true"/> if <paramref name="credentials"/> have already been published as the agent's credentials
    ///   and a handler is the only opportunity to persist them, otherwise <see langword="false"/>.
    /// </param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <param name="notificationTurn">The place in the notification queue taken by the caller when it committed its change, if any.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <remarks>
    /// <para>
    ///   A handler which persists what it is given must never write an older set of credentials over a newer set. A DPoP
    ///   nonce update and a credential refresh can be notified concurrently, so without serialisation a nonce notification
    ///   which started first can finish last and write a refresh token the server has already spent over the one which
    ///   replaced it, leaving a restart with unusable credentials.
    /// </para>
    /// <para>
    ///   Notifications are therefore raised one at a time, and one whose credentials the agent has since replaced is
    ///   dropped rather than raised: whatever replaced them has its own notification, and the credentials in hand no
    ///   longer describe the session.
    /// </para>
    /// <para>
    ///   Once credentials have been committed their notification cannot be cancelled. Dropping it would leave an older
    ///   notification queued ahead of it free to persist credentials the server has already replaced, with nothing left
    ///   to follow and repair them.
    /// </para>
    /// <para>
    ///   A handler is free to call back into the agent, and a call which refreshes credentials raises a notification of
    ///   its own. Raising that inline would let the outer handler, holding the credentials which have just been
    ///   replaced, finish last and persist them, so a reentrant notification is deferred and raised once the handler it
    ///   came from has finished. A deferred notification for committed credentials is raised even if the handler it was
    ///   deferred from fails, as the refresh token it replaced has already been spent.
    /// </para>
    /// <para>
    ///   Internal rather than private so that a test can raise a notification directly, bypassing the freshness check
    ///   the DPoP nonce callback applies.
    /// </para>
    /// </remarks>
    internal async Task RaiseCredentialsUpdatedAsync(AccessCredentials credentials, bool credentialsCommitted, CancellationToken cancellationToken, NotificationTurn? notificationTurn = null)
    {
        if (credentialsCommitted)
        {
            cancellationToken = CancellationToken.None;
        }

        if (_raisingCredentialNotification.Value is CredentialNotificationScope scope)
        {
            bool deferred = false;

            lock (_credentialLock)
            {
                // Work a handler started but did not await keeps the scope it flowed from, so the notification it
                // raises has to be checked against that scope still running. Deferring to a notification which has
                // already finished would leave nothing to raise it.
                //
                // The credentials also have to still be the agent's. The slot holds only the newest deferral, and a
                // notification can reach it later than one for credentials which replaced it, so without this a stale
                // set could overwrite a newer one and be dropped as stale when the drain raised it, losing both.
                if (scope.Active && ReferenceEquals(_credentials, credentials))
                {
                    _deferredCredentialNotification = credentials;
                    _deferredCredentialNotificationCommitted = _deferredCredentialNotificationCommitted || credentialsCommitted;

                    // Tagged with the caller's own turn if it took one at commit, otherwise with the turn of the
                    // notification it is deferring into: a caller without a turn of its own, a DPoP nonce rotation for
                    // example, has no place of its own in the queue to be leapfrogged out of.
                    _deferredCredentialNotificationTurnNumber = notificationTurn?.Number ?? scope.TurnNumber;

                    // Re-stamped on every redeferral, not just the first, so that a slot which keeps being overwritten
                    // by a newer set of credentials is compared against _deferredSessionEvents using the order the
                    // credentials actually in the slot were deferred in, not the order the slot was first used.
                    _deferredCredentialNotificationSequence = NextDeferredNotificationSequence();
                    deferred = true;
                }
                else if (scope.Active)
                {
                    // Nothing to raise, but the deferral is still accounted for: whatever replaced these credentials
                    // has a notification of its own, so returning here drops only the superseded set.
                    deferred = true;
                }
            }

            if (deferred)
            {
                return;
            }
        }

        CredentialNotificationQueueing?.Invoke(credentials);

        // Cancellation is checked here, before the queue, rather than inside it. A notification which has waited its
        // turn is raised to completion, because abandoning it part way would leave the subscriber holding whatever the
        // notification ahead of it wrote.
        //
        // A caller which took a turn before committing its change passes it in, and everything it raises runs in that
        // one turn, so its changes reach a subscriber in the order they were committed in.
        NotificationTurn? ownedTurn = null;

        if (notificationTurn is null)
        {
            notificationTurn = ownedTurn = new NotificationTurn();

            lock (_credentialLock)
            {
                ownedTurn.Number = _nextNotificationTurn++;
            }
        }

        try
        {
            if (!notificationTurn.Entered)
            {
                await EnterNotificationTurnAsync(notificationTurn, cancellationToken).ConfigureAwait(false);
            }

            // From here this call owns the queue, and is responsible for raising anything a handler defers into it
            // before it gives the turn up. Nothing else can drain those deferrals: a later caller is still waiting for
            // its turn, and the handler which parked them has, by definition, already returned.
            CredentialNotificationScope notificationScope = new(notificationTurn.Number);

            _raisingCredentialNotification.Value = notificationScope;

            try
            {
                AccessCredentials? credentialsToRaise = credentials;

                try
                {
                    // Raise, then take whatever the handler deferred and raise that too, until nothing is left. A handler
                    // which refreshes before it persists therefore sees the refreshed credentials last, which is what a
                    // subscriber ends up storing.
                    while (credentialsToRaise is not null)
                    {
                        AccessCredentials raising = credentialsToRaise;

                        await RaiseCredentialsUpdatedIfCurrent(raising, cancellationToken).ConfigureAwait(false);

                        // The scope is not closed here even on the last, empty, iteration: a session event raised below
                        // still has to run whilst it is active, so a login or refresh it triggers defers instead of
                        // waiting for a turn this call is still holding. See DrainDeferredNotificationsAsync.
                        credentialsToRaise = TakeDeferredCredentialNotification(raising, committedOnly: false);
                    }

                    // Raised last, after everything a handler queued, so a handler which ended or replaced the session
                    // cannot persist it afterwards. A subscriber which discards its stored credentials therefore discards
                    // the last thing written for the session which is over. Looped with any committed notification a
                    // session-event subscriber's own login or refresh defers, until both are simultaneously empty, so a
                    // subscriber reached only by that second pass is not left deferring to a scope which has already closed.
                    await DrainDeferredNotificationsAsync(notificationScope, justRaised: null, swallowSessionEventExceptions: false).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    // A handler which failed may have already triggered a refresh, spending the refresh token the agent
                    // was holding. Whatever replaced it has to reach a handler, otherwise nothing is left which can
                    // persist it and durable storage keeps a token the server will not honour. The session has already
                    // started or ended too, so a subscriber is told even though the notification failed, looped the same
                    // way as the success path above until nothing further is deferred by either drain.
                    await DrainDeferredNotificationsAsync(notificationScope, credentialsToRaise, swallowSessionEventExceptions: true).ConfigureAwait(false);

                    throw;
                }
            }
            finally
            {
                _raisingCredentialNotification.Value = null;

                lock (_credentialLock)
                {
                    // Closing the scope makes any later reentrant raise take a turn instead of deferring here. What is
                    // still deferred is dropped only if nothing else is left to raise it: see
                    // DropOrphanedDeferredNotifications.
                    notificationScope.Active = false;
                    DropOrphanedDeferredNotifications();
                }
            }
        }
        finally
        {
            FinishNotificationTurn(ownedTurn);
        }
    }

    /// <summary>
    /// Raises the credential update notification for <paramref name="credentials"/>, provided the agent still holds them.
    /// </summary>
    /// <param name="credentials">The credentials the notification is being raised for.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    private async Task RaiseCredentialsUpdatedIfCurrent(AccessCredentials credentials, CancellationToken cancellationToken)
    {
        bool agentStillHoldsCredentials;
        RefreshedCredentialHistoryEntry? refreshEntry;

        lock (_credentialLock)
        {
            // The deferral slot is deliberately left alone. The drain loop empties it before each raise, and work
            // which outlived a handler can fill it at any point, so clearing it here would discard a notification
            // which nothing else is going to raise.
            agentStillHoldsCredentials = !_atProtoAgentDisposed && ReferenceEquals(_credentials, credentials);
            refreshEntry = _refreshedCredentialHistory.FirstOrDefault(entry =>
                entry.Published.TryGetTarget(out AccessCredentials? published) && ReferenceEquals(published, credentials));
        }

        try
        {
            if (agentStillHoldsCredentials)
            {
                Did did = credentials.Did ??
                    throw new AuthenticationRequiredException("The updated credentials do not identify an account.");

                await OnCredentialsUpdatedAsync(
                    new CredentialsUpdatedEventArgs(did, credentials.Service, credentials),
                    cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            refreshEntry?.NotificationCompleted.TrySetResult(exception);
            throw;
        }

        refreshEntry?.NotificationCompleted.TrySetResult(null);
    }

    /// <summary>
    /// Takes the credentials deferred by a notification raised from inside the one for <paramref name="justRaised"/>, if
    /// any which is safe to raise now.
    /// </summary>
    /// <param name="justRaised">The credentials whose notification has just finished.</param>
    /// <param name="committedOnly">Whether to take the deferred credentials only if the agent has already published them.</param>
    /// <returns>
    /// The credentials to raise a notification for, or <see langword="null"/> if there are none safe to take yet.
    /// </returns>
    /// <remarks>
    /// <para>
    ///   Not taken, and left untouched, if it was deferred by a turn at, or after, the earliest one which is genuinely
    ///   still waiting for its own place in the queue: see <see cref="EarliestGenuinelyWaitingNotificationTurn"/>.
    ///   Raising it here would let a reentrant login or refresh leapfrog a turn already reserved and waiting ahead of
    ///   it. Left in place, it stays for that earlier turn's own drain to find once it starts running.
    /// </para>
    /// </remarks>
    private AccessCredentials? TakeDeferredCredentialNotification(AccessCredentials? justRaised, bool committedOnly)
    {
        lock (_credentialLock)
        {
            if (_deferredCredentialNotification is null ||
                _deferredCredentialNotificationTurnNumber >= EarliestGenuinelyWaitingNotificationTurn())
            {
                return null;
            }

            AccessCredentials deferred = _deferredCredentialNotification;

            _deferredCredentialNotification = null;

            bool committed = _deferredCredentialNotificationCommitted;

            _deferredCredentialNotificationCommitted = false;

            // A handler is given the credentials themselves, so a reentrant update to the instance it has just been
            // handed, a DPoP nonce rotation for example, needs no notification of its own.
            if (ReferenceEquals(deferred, justRaised) || (committedOnly && !committed))
            {
                return null;
            }

            return deferred;
        }
    }

    /// <summary>
    /// Takes whichever of a committed credential notification or a deferred session event, safe to raise now, was
    /// actually deferred first.
    /// </summary>
    /// <param name="justRaisedCredentials">The credentials whose notification has just finished or failed, if any.</param>
    /// <returns>
    /// The credentials to raise a notification for with a <see langword="null"/> action, the action to raise a
    /// session event for with <see langword="null"/> credentials, or both <see langword="null"/> if neither has
    /// anything safe to take yet.
    /// </returns>
    /// <remarks>
    /// <para>
    ///   The channel with the lower turn number always wins: turn number is the actual commit order, and a credential
    ///   notification and a session event which carry different turns were deferred by two different calls, so
    ///   nothing about when either was actually deferred can override which one committed first.
    /// </para>
    /// <para>
    ///   Only when both carry the <em>same</em> turn number — meaning both were deferred by one reentrant call, the
    ///   two raises <see cref="RaiseSessionStartAndCredentialsUpdatedAsync"/> makes, for example — does
    ///   <see cref="_deferredCredentialNotificationSequence"/> and <see cref="DeferredSessionEvent.Sequence"/> decide
    ///   between them, breaking the tie by the order the two were actually deferred in. A caller which relies on
    ///   raising one before the other therefore keeps that ordering even once a reentrant handler defers both.
    /// </para>
    /// <para>
    ///   Among deferred session events, "the lower turn number" means the lowest <see cref="DeferredSessionEvent.TurnNumber"/>
    ///   currently safe to raise, not the earliest entry in <see cref="_deferredSessionEvents"/> by insertion order. Two
    ///   reentrant callers can commit turns out of scheduling order and so append their deferred events in the reverse
    ///   of turn order; scanning for the first safe entry, rather than the safe entry with the lowest turn number, would
    ///   then deliver the later commit's session event ahead of the earlier commit's.
    /// </para>
    /// <para>
    ///   Neither is taken, and both are left untouched, if deferred by a turn at, or after, the earliest one which is
    ///   genuinely still waiting for its own place in the queue: see
    ///   <see cref="EarliestGenuinelyWaitingNotificationTurn"/>. Taking either here would let a reentrant login or
    ///   refresh leapfrog a turn already reserved and waiting ahead of it. Left in place, each stays for that earlier
    ///   turn's own drain to find once it starts running.
    /// </para>
    /// <para>
    ///   Only a committed credential notification is considered: an uncommitted one, a DPoP nonce rotation for
    ///   example, has no durable write to recover and is either raised inline by the notification it flowed from, or
    ///   dropped along with it: see <see cref="DropOrphanedDeferredNotifications"/>. <see cref="HasNotificationSafeToRaise"/>
    ///   must agree with this, or the drain loop this feeds spins forever on an uncommitted leftover neither method
    ///   will take.
    /// </para>
    /// </remarks>
    private (AccessCredentials? Credentials, Action? RaiseSessionEvent) TakeNextDeferredNotification(AccessCredentials? justRaisedCredentials)
    {
        lock (_credentialLock)
        {
            long earliestWaiting = EarliestGenuinelyWaitingNotificationTurn();

            bool credentialAvailable =
                _deferredCredentialNotification is not null &&
                _deferredCredentialNotificationTurnNumber < earliestWaiting &&
                _deferredCredentialNotificationCommitted &&
                !ReferenceEquals(_deferredCredentialNotification, justRaisedCredentials);

            int sessionEventIndex = -1;
            long sessionEventTurnNumber = long.MaxValue;

            for (int index = 0; index < _deferredSessionEvents.Count; index++)
            {
                DeferredSessionEvent candidate = _deferredSessionEvents[index];

                if (candidate.TurnNumber < earliestWaiting && candidate.TurnNumber < sessionEventTurnNumber)
                {
                    sessionEventIndex = index;
                    sessionEventTurnNumber = candidate.TurnNumber;
                }
            }

            if (!credentialAvailable && sessionEventIndex < 0)
            {
                return (null, null);
            }

            // Turn number decides which was committed first, and must win whenever the two differ: a credential
            // notification and a session event tagged with different turns were never deferred by the same call, so
            // there is no ordering between them for a sequence number to preserve, only the commit order the turn
            // numbers already encode. Sequence only ever breaks a tie between the two channels when they carry the
            // same turn number — meaning both were deferred by the one reentrant call which produced them, such as
            // RaiseSessionStartAndCredentialsUpdatedAsync's own two raises.
            bool takeCredentialFirst = credentialAvailable &&
                (sessionEventIndex < 0 ||
                 _deferredCredentialNotificationTurnNumber < sessionEventTurnNumber ||
                 (_deferredCredentialNotificationTurnNumber == sessionEventTurnNumber &&
                  _deferredCredentialNotificationSequence < _deferredSessionEvents[sessionEventIndex].Sequence));

            if (takeCredentialFirst)
            {
                AccessCredentials deferred = _deferredCredentialNotification!;

                _deferredCredentialNotification = null;
                _deferredCredentialNotificationCommitted = false;

                return (deferred, null);
            }

            Action raise = _deferredSessionEvents[sessionEventIndex].Raise;

            _deferredSessionEvents.RemoveAt(sessionEventIndex);

            return (null, raise);
        }
    }

    /// <summary>
    /// Drains committed credential notifications and deferred session events, safe to raise now, one at a time in the
    /// order they were actually deferred in, until neither remain, then closes <paramref name="scope"/>.
    /// </summary>
    /// <param name="scope">The scope to drain and then close.</param>
    /// <param name="justRaised">The credentials whose notification has just finished or failed, if any.</param>
    /// <param name="swallowSessionEventExceptions">
    /// Whether to swallow an exception thrown by a session event subscriber, so that a failure which is already
    /// propagating stays the one which reaches the caller.
    /// </param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <remarks>
    /// <para>
    ///   Raising everything of one kind before starting on the other is not enough: a call such as
    ///   <see cref="RaiseSessionStartAndCredentialsUpdatedAsync"/> can defer a session event and a credential
    ///   notification from the same reentrant commit, relying on the two being raised in the order it made them in.
    ///   Each is therefore taken one at a time from <see cref="TakeNextDeferredNotification"/>, which picks whichever
    ///   of the two was actually deferred first, rather than draining one channel to empty before looking at the
    ///   other.
    /// </para>
    /// <para>
    ///   A session event subscriber is free to log in or refresh, deferring a committed credential notification, and a
    ///   credential notification subscriber is equally free to log in or out, deferring a session event. Either can
    ///   therefore leave more to raise after the one just taken, so the scope is only closed once a single check, made
    ///   under <see cref="_credentialLock"/>, finds nothing safe left at the same instant. That check is the same
    ///   atomic handover the take relies on: a notification which reaches the check first is deferred into it and
    ///   picked up by another iteration of this loop, and one which reaches it afterwards finds the scope already
    ///   closed and takes a turn of its own.
    /// </para>
    /// <para>
    ///   Something deferred by a turn already reserved and waiting is left behind rather than raised: see
    ///   <see cref="EarliestGenuinelyWaitingNotificationTurn"/>. Its presence therefore does not keep this loop
    ///   running, and the scope is closed leaving it in place, for that turn's own drain to find once it starts
    ///   running.
    /// </para>
    /// </remarks>
    private async Task DrainDeferredNotificationsAsync(CredentialNotificationScope scope, AccessCredentials? justRaised, bool swallowSessionEventExceptions)
    {
        while (true)
        {
            (AccessCredentials? credentials, Action? raiseSessionEvent) = TakeNextDeferredNotification(justRaised);

            if (credentials is not null)
            {
                try
                {
                    await RaiseCredentialsUpdatedIfCurrent(credentials, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    Logger.CommittedCredentialsNotificationThrew(_logger, exception);
                }

                // Deduplicates against the instance a handler was just given, so a reentrant raise for the exact same
                // credentials, still the newest the agent holds, needs no notification of its own.
                justRaised = credentials;

                continue;
            }

            if (raiseSessionEvent is not null)
            {
                if (swallowSessionEventExceptions)
                {
                    try
                    {
                        raiseSessionEvent();
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        Logger.DeferredSessionEventThrew(_logger, exception);
                    }
                }
                else
                {
                    raiseSessionEvent();
                }

                continue;
            }

            lock (_credentialLock)
            {
                if (!HasNotificationSafeToRaise())
                {
                    scope.Active = false;

                    return;
                }
            }
        }
    }

    /// <summary>
    /// Whether a deferred credential notification or session event is currently safe to raise.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> if a <em>committed</em> <see cref="_deferredCredentialNotification"/> or an entry in
    /// <see cref="_deferredSessionEvents"/> was deferred by a turn earlier than the earliest genuinely waiting one,
    /// otherwise <see langword="false"/>.
    /// </returns>
    /// <remarks>
    /// <para>Must be called whilst <see cref="_credentialLock"/> is held.</para>
    /// <para>
    ///   Must agree with <see cref="TakeNextDeferredNotification(AccessCredentials?)"/> on what counts as safe to
    ///   take, or the drain loop spins forever: <see cref="TakeNextDeferredNotification(AccessCredentials?)"/> never
    ///   takes an uncommitted <see cref="_deferredCredentialNotification"/> — a DPoP nonce rotation, for example, has
    ///   no durable write to recover and is dropped by <see cref="DropOrphanedDeferredNotifications"/> instead — so
    ///   this check must not report one as safe either. Doing so would make the loop take nothing, ask this method
    ///   again, be told there is still something safe, and repeat forever whilst still holding the notification turn.
    /// </para>
    /// </remarks>
    private bool HasNotificationSafeToRaise()
    {
        long earliestWaiting = EarliestGenuinelyWaitingNotificationTurn();

        if (_deferredCredentialNotification is not null &&
            _deferredCredentialNotificationTurnNumber < earliestWaiting &&
            _deferredCredentialNotificationCommitted)
        {
            return true;
        }

        foreach (DeferredSessionEvent deferredSessionEvent in _deferredSessionEvents)
        {
            if (deferredSessionEvent.TurnNumber < earliestWaiting)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Drops anything left deferred in <see cref="_deferredCredentialNotification"/> or
    /// <see cref="_deferredSessionEvents"/>, provided nothing else is left to raise it.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   Must be called whilst <see cref="_credentialLock"/> is held, as the notification turn which held the queue is
    ///   about to give it up.
    /// </para>
    /// <para>
    ///   If some other turn is still reserved and genuinely waiting, whatever is left here was deferred by a turn at,
    ///   or before, that one, so it belongs to it: see <see cref="EarliestGenuinelyWaitingNotificationTurn"/>. That
    ///   turn's own drain finds and raises it once it starts running. Clearing it here would lose it outright.
    /// </para>
    /// <para>
    ///   Otherwise nothing else is coming to look. In the normal case both slots are already empty; anything still
    ///   present was parked by work which outlived its handler and arrived after the loop had stopped looking, and is
    ///   dropped in preference to being raised out of order or never raised at all.
    /// </para>
    /// </remarks>
    private void DropOrphanedDeferredNotifications()
    {
        if (EarliestGenuinelyWaitingNotificationTurn() == long.MaxValue)
        {
            _deferredCredentialNotification = null;
            _deferredCredentialNotificationCommitted = false;
            _deferredSessionEvents.Clear();
        }
    }

    /// <summary>
    /// Raises <see cref="Unauthenticated"/> for a session which has ended, ordered behind any credential update
    /// notification which is still running.
    /// </summary>
    /// <param name="e">The event arguments describing the session which has ended.</param>
    /// <param name="notificationTurn">The place in the notification queue taken by the caller when it committed its change, if any.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    private Task RaiseUnauthenticatedAsync(UnauthenticatedEventArgs e, NotificationTurn? notificationTurn = null) =>
        RaiseSessionEventAsync(() => OnUnauthenticated(e), notificationTurn);

    /// <summary>
    /// Raises <see cref="Authenticated"/> for a session which has started, ordered behind any credential update
    /// notification which is still running.
    /// </summary>
    /// <param name="e">The event arguments describing the session which has started.</param>
    /// <param name="notificationTurn">The place in the notification queue taken by the caller when it committed its change, if any.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    private Task RaiseAuthenticatedAsync(AuthenticatedEventArgs e, NotificationTurn? notificationTurn = null) =>
        RaiseSessionEventAsync(() => OnAuthenticated(e), notificationTurn);

    /// <summary>
    /// Raises a session starting or ending, ordered behind any credential update notification which is still running.
    /// </summary>
    /// <param name="raise">The action which raises the event.</param>
    /// <param name="notificationTurn">The place in the notification queue taken by the caller when it committed its change, if any.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <remarks>
    /// <para>
    ///   The credentials a notification carries are checked against the agent before the handler is given them, but a
    ///   handler which suspends can still be running when the session it was told about is replaced or ends. Raising
    ///   the event immediately would let that handler finish afterwards and write credentials for a session which is no
    ///   longer current back to durable storage, with nothing following it to repair them. Ordering the event behind
    ///   the notification queue makes it the last thing a handler sees, so a subscriber which discards or replaces its
    ///   stored credentials discards the stale write with them.
    /// </para>
    /// <para>
    ///   A session started or ended from inside a handler is deferred rather than raised inline, so that the handler
    ///   which caused it, and anything it queued, still runs first. It cannot be waited on either, as the notification
    ///   it came from holds the semaphore it would wait for.
    /// </para>
    /// <para>
    ///   Whilst the event is raised a notification scope is opened, exactly as a credential update notification opens
    ///   one, so that a subscriber which logs in or out from inside the handler defers its raises rather than waiting
    ///   for a queue this call is already holding. Anything it defers is drained before the queue is given up.
    /// </para>
    /// </remarks>
    private async Task RaiseSessionEventAsync(Action raise, NotificationTurn? notificationTurn = null)
    {
        // Invoked before the reentrancy check so that a test can hold a session event in the window between the change
        // being committed and it being raised, which is where ordering against a concurrent change is decided.
        if (SessionEventQueueing is Func<Task> sessionEventQueueing)
        {
            await sessionEventQueueing().ConfigureAwait(false);
        }

        bool deferred = false;

        lock (_credentialLock)
        {
            if (_raisingCredentialNotification.Value is { Active: true } activeScope)
            {
                // Tagged with the caller's own turn if it took one at commit, otherwise with the turn of the
                // notification it is deferring into: see the equivalent deferral in RaiseCredentialsUpdatedAsync.
                // The sequence is what lets this be drained ahead of, or behind, a credential notification deferred
                // from the same call, in the order the two were actually deferred in.
                _deferredSessionEvents.Add(new DeferredSessionEvent(
                    notificationTurn?.Number ?? activeScope.TurnNumber,
                    NextDeferredNotificationSequence(),
                    raise));
                deferred = true;
            }
        }

        if (deferred)
        {
            return;
        }

        NotificationTurn? ownedTurn = null;

        if (notificationTurn is null)
        {
            notificationTurn = ownedTurn = new NotificationTurn();

            lock (_credentialLock)
            {
                ownedTurn.Number = _nextNotificationTurn++;
            }
        }

        try
        {
            if (!notificationTurn.Entered)
            {
                await EnterNotificationTurnAsync(notificationTurn, CancellationToken.None).ConfigureAwait(false);
            }

            CredentialNotificationScope notificationScope = new(notificationTurn.Number);

            _raisingCredentialNotification.Value = notificationScope;

            try
            {
                raise();

                // A subscriber is free to refresh the agent, and the notification for the credentials that published
                // was deferred into this scope, or to log in or out again itself, deferring a session event of its
                // own. Nothing else can raise either: this call owns the turn, and anything left deferred is drained,
                // or left for a turn already reserved and waiting, when the scope closes.
                await DrainDeferredNotificationsAsync(notificationScope, justRaised: null, swallowSessionEventExceptions: false).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // The session has already started or ended, so anything the failing subscriber queued is still raised
                // rather than being dropped along with it.
                await DrainDeferredNotificationsAsync(notificationScope, justRaised: null, swallowSessionEventExceptions: true).ConfigureAwait(false);

                throw;
            }
            finally
            {
                _raisingCredentialNotification.Value = null;

                lock (_credentialLock)
                {
                    notificationScope.Active = false;
                    DropOrphanedDeferredNotifications();
                }
            }
        }
        finally
        {
            FinishNotificationTurn(ownedTurn);
        }
    }

    /// <summary>
    /// Clears the agent credentials and raises <see cref="Unauthenticated"/> for the session they belonged to, if any.
    /// </summary>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <remarks>
    /// <para>
    ///   Used by the paths which end a session because an operation failed. The credentials are discarded either way,
    ///   as an agent which kept them would report itself as authenticated against a session it can no longer use, but
    ///   discarding them silently leaves a subscriber holding them in durable storage with nothing to say they are
    ///   finished with, so the next start restores a session the server has already rejected.
    /// </para>
    /// <para>
    ///   The turn is taken and the credentials cleared whilst <see cref="_credentialRefreshSemaphore"/> is held, and
    ///   the semaphore is released before raising. None of the callers of this method hold the semaphore themselves,
    ///   unlike the other callers of <see cref="ClearCredentialsAndRecordSessionEnd"/>. Taking the turn and clearing
    ///   without it would leave a gap, between reserving the turn and reading the credentials to clear, in which a
    ///   login or refresh which takes a later turn under the semaphore could commit its own credentials and have them
    ///   read and cleared here instead of whatever this call actually started against. Delivery would then raise this
    ///   call's earlier <see cref="Unauthenticated"/> before that login's later, and by then stale, <see cref="Authenticated"/>,
    ///   leaving a subscriber believing the session this call just cleared is still live.
    /// </para>
    /// </remarks>
    private async Task ClearCredentialsAndRaiseUnauthenticatedAsync()
    {
        PendingSessionEnd pendingSessionEnd = new();

        try
        {
            await _credentialRefreshSemaphore.WaitAsync().ConfigureAwait(false);

            try
            {
                pendingSessionEnd.NotificationTurn = TakeNotificationTurn();

                if (FailedLoginClearingCredentialsQueueing is Func<Task> failedLoginClearingCredentialsQueueing)
                {
                    await failedLoginClearingCredentialsQueueing().ConfigureAwait(false);
                }

                ClearCredentialsAndRecordSessionEnd(pendingSessionEnd);
            }
            finally
            {
                _credentialRefreshSemaphore.Release();
            }

            await RaisePendingSessionEndAsync(pendingSessionEnd).ConfigureAwait(false);
        }
        finally
        {
            FinishNotificationTurn(pendingSessionEnd.NotificationTurn);
        }
    }

    /// <summary>
    /// The end of a session whose credentials have been cleared, held until the notification for it can be raised.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   Clearing the credentials and telling a subscriber about it are separate steps because a caller which is
    ///   holding <see cref="_credentialRefreshSemaphore"/> must not wait for a notification turn. Such a caller clears
    ///   into one of these, releases the semaphore, and raises afterwards.
    /// </para>
    /// </remarks>
    private sealed class PendingSessionEnd
    {
        /// <summary>
        /// Gets or sets the place in the notification queue taken when the credentials were cleared.
        /// </summary>
        public NotificationTurn? NotificationTurn { get; set; }

        /// <summary>
        /// Gets or sets the arguments describing the session which ended, or <see langword="null"/> if there was no
        /// session to end or it has already been raised.
        /// </summary>
        public UnauthenticatedEventArgs? EventArgs { get; set; }
    }

    /// <summary>
    /// Clears the agent credentials, recording the session they belonged to in <paramref name="pendingSessionEnd"/>
    /// without raising anything for it.
    /// </summary>
    /// <param name="pendingSessionEnd">The pending session end to record what has to be raised in.</param>
    /// <remarks>
    /// <para>
    ///   The notification turn is taken here, before the credentials are cleared, so that a login which commits after
    ///   this point is reported after this session ends rather than the end of this session arriving after it and
    ///   taking the new session with it. Taking a turn does not wait, so this is safe to call whilst
    ///   <see cref="_credentialRefreshSemaphore"/> is held. Raising is not.
    /// </para>
    /// </remarks>
    private void ClearCredentialsAndRecordSessionEnd(PendingSessionEnd pendingSessionEnd)
    {
        pendingSessionEnd.NotificationTurn ??= TakeNotificationTurn();

        UnauthenticatedEventArgs? endedSession;

        lock (_credentialLock)
        {
            endedSession = _credentials is AccessCredentials ended && ended.Did is Did did
                ? new UnauthenticatedEventArgs(did, ended.Service)
                : null;

            _credentials = null;
            _credentialGeneration++;
            ClearRefreshedCredentialHistory();
            Service = OriginalService;
        }

        ForgetExchangedRefreshTokens();
        InvalidateSpaceSessions();

        // Kept if something has already been recorded, so that a path which clears twice still reports the session
        // which was actually ended rather than the empty agent the second clear saw.
        pendingSessionEnd.EventArgs ??= endedSession;
    }

    /// <summary>
    /// Raises <see cref="Unauthenticated"/> for the session recorded in <paramref name="pendingSessionEnd"/>, if any.
    /// </summary>
    /// <param name="pendingSessionEnd">The pending session end to raise.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <remarks>
    /// <para>
    ///   The session end is taken rather than read, so a caller which raises on both its success and its failure path
    ///   reports it exactly once.
    /// </para>
    /// <para>
    ///   Must not be called whilst <see cref="_credentialRefreshSemaphore"/> is held.
    /// </para>
    /// </remarks>
    private async Task RaisePendingSessionEndAsync(PendingSessionEnd pendingSessionEnd)
    {
        UnauthenticatedEventArgs? endedSession = pendingSessionEnd.EventArgs;

        pendingSessionEnd.EventArgs = null;

        if (endedSession is not null)
        {
            await RaiseUnauthenticatedAsync(endedSession, pendingSessionEnd.NotificationTurn).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Clears the agent credentials if it is still holding <paramref name="refreshCredential"/>, which the server may have spent
    /// without the agent receiving anything in return.
    /// </summary>
    /// <param name="refreshCredential">The credential which has already been exchanged.</param>
    /// <param name="expectedDid">The expected account, if known.</param>
    /// <param name="unauthenticatedEventArgs">The event args to raise for the session which has ended, if any.</param>
    /// <returns><see langword="true"/> if the credentials were cleared, otherwise <see langword="false"/>.</returns>
    private bool TryClearCredentialsForSpentRefreshToken(
        RefreshCredential refreshCredential,
        Did? expectedDid,
        out UnauthenticatedEventArgs? unauthenticatedEventArgs)
    {
        bool cleared;

        lock (_credentialLock)
        {
            if (_credentials is not AccessCredentials currentCredentials ||
                (expectedDid is not null && currentCredentials.Did != expectedDid) ||
                !IsMatchingRefreshCredential(currentCredentials, refreshCredential))
            {
                unauthenticatedEventArgs = null;
                return false;
            }

            _credentials = null;
            _credentialGeneration++;
            ClearRefreshedCredentialHistory();
            Service = OriginalService;

            unauthenticatedEventArgs = currentCredentials.Did is Did did
                ? new UnauthenticatedEventArgs(did, currentCredentials.Service)
                : null;

            cleared = true;
        }

        // The remembered tokens record exchanges made by the session which has just ended, so they say nothing about
        // whatever session comes next. Left in place, a later login whose refresh token happened to match one of them
        // would have its first refresh treated as already spent and be cleared immediately.
        ForgetExchangedRefreshTokens();
        InvalidateSpaceSessions();

        return cleared;
    }

    /// <summary>
    /// Gets a value indicating whether a refresh of a credential issued to <paramref name="expectedDid"/> would be a refresh
    /// of an account other than the one the agent is currently authenticated as.
    /// </summary>
    /// <param name="expectedDid">The <see cref="Did"/> the credential being refreshed was issued to, if it is known.</param>
    /// <param name="currentDid">The <see cref="Did"/> the agent is currently authenticated as, when the actors differ.</param>
    /// <returns><see langword="true"/> if the actors are known to differ, otherwise <see langword="false"/>.</returns>
    /// <remarks>
    /// <para>
    ///   Checked before the token endpoint is called, and not only afterwards in
    ///   <see cref="TryPublishRefreshedCredentials(AccessCredentials, RefreshCredential, long, out bool)"/>. By the time the result comes back
    ///   the refresh token has been exchanged and recorded as spent, so rejecting only at that point would leave the
    ///   caller's stored session destroyed rather than untouched: the old token no longer works and its replacement has
    ///   been discarded. Declining up front leaves the supplied credential exactly as it was and still usable elsewhere.
    /// </para>
    /// <para>
    ///   The check is unavoidably advisory. A credential which carries no <see cref="Did"/> cannot be attributed to an
    ///   actor without exchanging it, so the post-response check remains as the backstop for that, for a racing login and
    ///   for an authorization server which answers with a token for the wrong subject.
    /// </para>
    /// </remarks>
    private bool IsRefreshForADifferentActor(Did? expectedDid, [NotNullWhen(true)] out Did? currentDid)
    {
        currentDid = null;

        if (expectedDid is null)
        {
            return false;
        }

        lock (_credentialLock)
        {
            if (_credentials is AccessCredentials currentCredentials &&
                currentCredentials.Did is Did agentDid &&
                agentDid != expectedDid)
            {
                currentDid = agentDid;
                return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Announces credentials a refresh has already committed to the agent, raising <see cref="Authenticated"/> first when
    /// the refresh started a session.
    /// </summary>
    /// <param name="credentials">The credentials the agent is now holding.</param>
    /// <param name="sessionStarted">Whether the refresh started a session, rather than replacing the credentials of one.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <param name="notificationTurn">The place in the notification queue taken by the caller when it committed its change, if any.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <remarks>
    /// <para>
    ///   The credentials are live in the agent before either event is raised, and the refresh token they replaced has
    ///   already been spent, so the credentials notification is the only thing which can bring durable storage back into
    ///   step. It therefore runs even when an <see cref="Authenticated"/> subscriber throws; without that a subscriber
    ///   failing on the session start would leave storage holding a refresh token the server will no longer honour.
    /// </para>
    /// <para>
    ///   The original subscriber exception is propagated once the notification has been made. A failure of the
    ///   notification itself is logged rather than thrown, so it cannot displace the exception the caller needs to see.
    /// </para>
    /// </remarks>
    private async Task RaiseSessionStartAndCredentialsUpdatedAsync(AccessCredentials credentials, bool sessionStarted, CancellationToken cancellationToken, NotificationTurn? notificationTurn = null)
    {
        try
        {
            if (sessionStarted)
            {
                Did did = credentials.Did ??
                    throw new AuthenticationRequiredException("The authenticated credentials do not identify an account.");

                await RaiseAuthenticatedAsync(new AuthenticatedEventArgs(
                    did,
                    credentials.Service,
                    credentials), notificationTurn).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            try
            {
                await RaiseCredentialsUpdatedAsync(credentials, credentialsCommitted: true, CancellationToken.None, notificationTurn).ConfigureAwait(false);
            }
            catch (Exception notificationException) when (notificationException is not OutOfMemoryException)
            {
                Logger.CommittedCredentialsNotificationThrew(_logger, notificationException);
            }

            throw;
        }

        await RaiseCredentialsUpdatedAsync(credentials, credentialsCommitted: true, cancellationToken, notificationTurn).ConfigureAwait(false);
    }

    /// <summary>
    /// Creates a new instance of <see cref="OAuthClient"/>.
    /// </summary>
    /// <returns>The new <see cref="OAuthClient"/> instance.</returns>
    /// <remarks>
    /// <para>
    ///   This is the single place the agent builds the client it talks to an authorization server with, so overriding it
    ///   replaces the transport for every OAuth exchange the agent performs, including the background credential refresh.
    /// </para>
    /// </remarks>
    public virtual OAuthClient CreateOAuthClient()
    {
        return new OAuthClient(ConfigureHttpClient, OAuthProxyHttpMessageHandlerBuilder, LoggerFactory, Options?.OAuthOptions, Clock)
        {
            MaximumResponseSize = MaximumResponseSize
        };
    }

    /// <summary>
    /// Creates a new instance of <see cref="OAuthClient"/>.
    /// </summary>
    /// <param name="state">The state to restore in the <see cref="OAuthClient"/>.</param>
    /// <returns>The new <see cref="OAuthClient"/> instance, with the state restored from <paramref name="state"/>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="state"/> is <see langword="null"/>.</exception>
    public OAuthClient CreateOAuthClient(OAuthLoginState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        var oAuthClient = new OAuthClient(ConfigureHttpClient, OAuthProxyHttpMessageHandlerBuilder, LoggerFactory, Options?.OAuthOptions, Clock)
        {
            State = state,
            MaximumResponseSize = MaximumResponseSize
        };

        return oAuthClient;
    }

    /// <summary>
    /// Builds a preconfigured <see cref="HttpMessageHandler"/> to use for making requests during the OAuth flow, with SSRF protections in place.
    /// If a proxy is configured in <see cref="Options"/>, the handler will be configured to route requests through the proxy while still applying SSRF protections
    /// to the ultimate endpoints being called.
    /// If <see cref="OAuthOptions.AllowInsecureProtocols"/> or <see cref="OAuthOptions.AllowLoopback"/> is set, or the OAuth return URI configured in
    /// <see cref="Options"/> is using HTTP or is a loopback address, the handler will be configured to allow insecure protocols or
    /// loopback addresses respectively, but will still apply SSRF protections to all other endpoints.
    /// </summary>
    /// <returns>A preconfigured <see cref="HttpMessageHandler"/> instance.</returns>
    internal HttpMessageHandler OAuthProxyHttpMessageHandlerBuilder()
    {
        SslClientAuthenticationOptions? sslOptions = null;

        if (_httpClientOptions?.CheckCertificateRevocationList == false)
        {
            sslOptions = new SslClientAuthenticationOptions
            {
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            };
        }

        bool allowInsecureProtocols = Options?.OAuthOptions?.AllowInsecureProtocolsOnTheWire == true;
        bool allowLoopback = Options?.OAuthOptions?.AllowLoopbackOnTheWire == true;

        if (_httpClientOptions is not null && _httpClientOptions.ProxyUri is not null)
        {
            ProxiedSsrfOptions options = new()
            {
                ConnectTimeout = _httpClientOptions.Timeout,
                AllowedSchemes = allowInsecureProtocols ? ["https", "http"] : ["https"],
                AllowLoopback = allowLoopback,
                AutomaticDecompression = DecompressionMethods.All,
                SslOptions = sslOptions,
                Proxy = new WebProxy(_httpClientOptions.ProxyUri)
            };

            return new ProxiedSsrfDelegatingHandler(
                options: options,
                loggerFactory: LoggerFactory);
        }
        else
        {
            SsrfOptions options = new()
            {
                ConnectTimeout = _httpClientOptions?.Timeout,
                AllowedSchemes = allowInsecureProtocols ? ["https", "http"] : ["https"],
                AllowLoopback = allowLoopback,
                AutomaticDecompression = DecompressionMethods.All,
                SslOptions = sslOptions
            };


            return SsrfSocketsHttpHandlerFactory.Create(
                options: options,
                loggerFactory: LoggerFactory);
        }
    }

    /// <summary>
    /// Builds an OAuth authorization URI for starting the OAuth flow.
    /// </summary>
    /// <param name="oAuthClient">An instance of <paramref name="oAuthClient"/> to build the URI in.</param>
    /// <param name="handle">The handle to authorize for.</param>
    /// <param name="scopes">A collection of scopes to request. Defaults to "atproto".</param>
    /// <param name="returnUri">The URI the OAuth server should post back to when it has authorized the application.</param>
    /// <param name="uriExtraParameters">Any extra parameters to attach to the URI.</param>
    /// <param name="stateExtraProperties">Any extra properties to save in state.</param>
    /// <param name="validateDiscoveredEndpoints">Flag indicating whether to validate discovered endpoints.</param>
    /// <param name="validatePds">A callback to validate the PDS URI discovered for <paramref name="handle"/>. If <paramref name="validateDiscoveredEndpoints" /> is <see langword="true"/> and this parameter is not specified, a default validation callback will be used that implements simple SSRF protections.</param>
    /// <param name="validateAuthorizationServer">A callback to validate the authorization server discovered for the PDS for <paramref name="handle"/>. If <paramref name="validateDiscoveredEndpoints" /> is <see langword="true"/> and this parameter is not specified, a default validation callback will be used that implements simple SSRF protections.</param>
    /// <param name="allowInsecureProtocols">Flag indicating whether HTTP is allowed for authorization servers and personal data servers.</param>
    /// <param name="allowLoopback">Flag indicating whether loopback addresses are allowed for authorization servers and personal data servers.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="oAuthClient"/> or <paramref name="handle"/> is <see langword="null"/>, or
    /// <paramref name="scopes"/> or <paramref name="returnUri"/>is not specified and is not configured on the agent options.
    /// </exception>
    /// <exception cref="OAuthException">
    /// Thrown when the OAuth options on the agent have not been configured, or
    /// the specified <paramref name="handle"/> cannot be resolved, or
    /// the PDS for the specified <paramref name="handle"/> cannot be resolved, or
    /// the authorization server for <paramref name="handle"/> cannot be discovered.
    /// </exception>
    /// <remarks>
    /// <para>
    ///   <paramref name="allowInsecureProtocols"/> and <paramref name="allowLoopback"/> apply to the validation of the endpoints
    ///   discovered for <paramref name="handle"/>, and are combined with <see cref="OAuthOptions.AllowInsecureProtocols"/> and
    ///   <see cref="OAuthOptions.AllowLoopback"/>, which apply to both that validation and the transport the requests are then
    ///   made over. Setting either option is therefore enough to reach an authorization server or personal data server over HTTP
    ///   or on the loopback interface, as the localhost client development setup at
    ///   <see href="https://atproto.com/specs/oauth#clients">atproto.com</see> needs.
    /// </para>
    /// <para>
    ///   Passing these parameters alone relaxes only the validation, so an endpoint the agent will then refuse to connect to can
    ///   still be admitted, unless the configured OAuth return uri already allows it. A return uri which itself uses HTTP or is a
    ///   loopback address relaxes the transport, because an application whose own callback is not served over HTTPS is by
    ///   definition not in a position to require it, but it does not relax the validation.
    /// </para>
    /// </remarks>
    public async Task<Uri> BuildOAuth2LoginUri(
        OAuthClient oAuthClient,
        Handle handle,
        IEnumerable<string>? scopes = null,
        Uri? returnUri = null,
        IEnumerable<KeyValuePair<string, string>>? uriExtraParameters = null,
        Dictionary<string, string>? stateExtraProperties = null,
        bool validateDiscoveredEndpoints = true,
        Func<Uri, bool, bool, ILoggerFactory?, CancellationToken, Task<bool>>? validatePds = null,
        Func<Uri, bool, bool, ILoggerFactory?, CancellationToken, Task<bool>>? validateAuthorizationServer = null,
        bool allowInsecureProtocols = false,
        bool allowLoopback = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(oAuthClient);
        ArgumentNullException.ThrowIfNull(handle);

        if (Options is null || Options.OAuthOptions is null)
        {
            throw new OAuthException("OAuth options are not configured.");
        }

        returnUri ??= Options.OAuthOptions.ReturnUri;
        ArgumentNullException.ThrowIfNull(returnUri);

        Options.OAuthOptions.Validate();

        scopes ??= Options.OAuthOptions.GetRequestedScopes();
        ArgumentNullException.ThrowIfNull(scopes);

        if (validateDiscoveredEndpoints)
        {
            validatePds ??= SecurityHelpers.DefaultDiscoveryUriValidator;
            validateAuthorizationServer ??= SecurityHelpers.DefaultDiscoveryUriValidator;
        }

        allowInsecureProtocols = allowInsecureProtocols || Options.OAuthOptions.AllowInsecureProtocols;
        allowLoopback = allowLoopback || Options.OAuthOptions.AllowLoopback;

        Did? did = await ResolveHandle(handle, cancellationToken).ConfigureAwait(false) ?? throw new OAuthException("Could not resolve DID");
        Uri? pds = await ResolvePds(did, cancellationToken).ConfigureAwait(false) ?? throw new OAuthException($"Could not resolve PDS for {did}.");

        if (validatePds is not null &&
            !await validatePds.Invoke(pds, allowInsecureProtocols, allowLoopback, LoggerFactory, cancellationToken).ConfigureAwait(false))
        {
            throw new OAuthException($"The discovered PDS {pds} did not pass validation.");
        }

        Uri? authorizationServer = await ResolveAuthorizationServer(pds, cancellationToken).ConfigureAwait(false) ?? throw new OAuthException($"Could not discover authorization server for {handle}.");

        if (validateAuthorizationServer is not null &&
            !await validateAuthorizationServer.Invoke(authorizationServer, allowInsecureProtocols, allowLoopback, LoggerFactory, cancellationToken).ConfigureAwait(false))
        {
            throw new OAuthException($"The discovered authorization server {authorizationServer} did not pass validation.");
        }

        return await oAuthClient.BuildOAuth2LoginUri(
            service: pds,
            returnUri: returnUri,
            authority: authorizationServer,
            scopes: scopes,
            handle: handle,
            uriExtraParameters: uriExtraParameters,
            stateExtraProperties: stateExtraProperties,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Builds an OAuth logout URI.
    /// </summary>
    /// <param name="oAuthClient">An instance of <paramref name="oAuthClient"/> to build the URI in.</param>
    /// <param name="returnUri">The URI the oauth server should post back to when it has authorized the application.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="returnUri"/>is not specified and is not configured on the agent.<see cref="Options"/>.
    /// </exception>
    /// <exception cref="OAuthException">
    /// Thrown when the OAuth options on the agent have not been configured, or
    /// the current agent credentials are not OAuth credentials.
    /// </exception>

    internal async Task<Uri> BuildOAuth2LogoutUri(
        OAuthClient oAuthClient,
        Uri? returnUri = null,
        CancellationToken cancellationToken = default)
    {
        if (!HasCredentials)
        {
            throw new AuthenticationRequiredException();
        }

        if (Credentials is not DPoPAccessCredentials credentials)
        {
            throw new OAuthException("Session credentials are not DPoP access credentials.");
        }

        ArgumentNullException.ThrowIfNull(oAuthClient);
        if (Options is null || Options.OAuthOptions is null)
        {
            throw new OAuthException("OAuth options are not configured.");
        }

        Did did = Did ?? throw new AuthenticationRequiredException();
        Uri? pds = await ResolvePds(did, cancellationToken).ConfigureAwait(false) ?? throw new OAuthException($"Could not resolve PDS for {did}.");
        Uri? authorizationServer = await ResolveAuthorizationServer(pds, cancellationToken).ConfigureAwait(false) ?? throw new OAuthException($"Could not discover authorization server for {did}.");

        returnUri ??= Options.OAuthOptions.ReturnUri;
        ArgumentNullException.ThrowIfNull(returnUri);

        Options.OAuthOptions.Validate();

        return await oAuthClient.BuildOAuth2LogoutUri(
            credentials,
            authority: authorizationServer,
            returnUri: returnUri,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Processes the login response received from the client URI generated from CreateOAuth2StartUri() and sets the agent credentials if successful.
    /// </summary>
    /// <param name="oAuthClient">An instance of <paramref name="oAuthClient"/> to build the URI in.</param>
    /// <param name="callbackData">The data returned to the callback URI</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="OAuthException">Thrown when the internal state of this instance is faulty.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="oAuthClient"/> is <see langword="null"/>.</exception>
    [SuppressMessage("ApiDesign", "RS0027:API with optional parameter(s) should have the most parameters amongst its public overloads", Justification = "The expected-DID overload requires all four arguments, preserving existing calls including a three-argument default literal.")]
    public Task<bool> ProcessOAuth2LoginResponse(OAuthClient oAuthClient, string callbackData, CancellationToken cancellationToken = default) =>
        ProcessOAuth2LoginResponseCore(oAuthClient, callbackData, expectedDid: null, cancellationToken);

    /// <summary>
    /// Processes an OAuth login response and sets the agent credentials only when the authorized DID matches the expected DID.
    /// </summary>
    /// <param name="oAuthClient">The OAuth client containing the saved login state.</param>
    /// <param name="callbackData">The data returned to the callback URI.</param>
    /// <param name="expectedDid">The DID the authorization must identify.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>A value indicating whether the agent authenticated successfully.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="oAuthClient"/> or <paramref name="expectedDid"/> is <see langword="null"/>.</exception>
    /// <exception cref="OAuthException">The login response fails OAuth validation or identifies a DID other than <paramref name="expectedDid"/>.</exception>
    /// <remarks>
    /// <para>The DID is checked after validating the returned credentials and before replacing the agent's session.
    /// A DID mismatch leaves any existing session unchanged.</para>
    /// <para>For progressive scope requests, supply the original session's DID.
    /// See <see href="https://atproto.com/specs/oauth#identity-authentication">OAuth identity authentication</see>.</para>
    /// </remarks>
    public Task<bool> ProcessOAuth2LoginResponse(
        OAuthClient oAuthClient,
        string callbackData,
        Did expectedDid,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expectedDid);

        return ProcessOAuth2LoginResponseCore(oAuthClient, callbackData, expectedDid, cancellationToken);
    }

    private async Task<bool> ProcessOAuth2LoginResponseCore(
        OAuthClient oAuthClient,
        string callbackData,
        Did? expectedDid,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(oAuthClient);
        DPoPAccessCredentials? accessCredentials = await oAuthClient.ProcessOAuth2LoginResponse(callbackData, cancellationToken: cancellationToken).ConfigureAwait(false);

        if (accessCredentials is not null)
        {
            if (expectedDid is not null && accessCredentials.Did != expectedDid)
            {
                throw new OAuthException($"The authorized DID {accessCredentials.Did} does not match the expected DID {expectedDid}.");
            }

            return await Login(accessCredentials, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            return false;
        }
    }

    /// <summary>
    /// Get a <see cref="ServiceCredential"/> on behalf of the requesting DID for the specified <paramref name="service"/>.
    /// </summary>
    /// <param name="service">The server to request the service authentication from.</param>
    /// <param name="lxm">Lexicon (XRPC) method to bind the requested token to</param>
    /// <param name="expiry">The requested token lifetime. The default is 14 minutes 55 seconds, leaving five seconds of clock-skew headroom below a 15-minute verifier maximum.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">
    ///   Thrown when any of <paramref name="service"/> or <paramref name="lxm"/> are <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="expiry"/> is specified but is zero or negative.</exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the agent is not authenticated.</exception>
    /// <exception cref="AccessTokenException">The agent's credentials were issued for a different service.</exception>
    public async Task<AtProtoHttpResult<ServiceCredential>> GetServiceAuth(
        Uri service,
        Nsid lxm,
        TimeSpan? expiry = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(lxm);

        // Get the server description so we can get the DID of the server.
        AtProtoHttpResult<ServerDescription> serverDescriptionResult = await DescribeServer(service, cancellationToken).ConfigureAwait(false);
        if (serverDescriptionResult.Succeeded)
        {
            return await GetServiceAuth(service, serverDescriptionResult.Result.Did, lxm, expiry, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            Logger.GetServiceAuthCannotGetServiceDescription(_logger, service);
            return new AtProtoHttpResult<ServiceCredential>(
                null,
                serverDescriptionResult.StatusCode,
                serverDescriptionResult.HttpResponseHeaders,
                serverDescriptionResult.AtErrorDetail,
                serverDescriptionResult.RateLimit);
        }
    }

    /// <summary>
    /// Get a <see cref="ServiceCredential"/> on behalf of the requesting DID for the requested <paramref name="audience"/>.
    /// </summary>
    /// <param name="service">The server to request the service authentication from.</param>
    /// <param name="audience">The DID of the service that the token will be used to authenticate with.</param>
    /// <param name="lxm">Lexicon (XRPC) method to bind the requested token to</param>
    /// <param name="expiry">The requested token lifetime. The default is 14 minutes 55 seconds, leaving five seconds of clock-skew headroom below a 15-minute verifier maximum.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">
    ///   Thrown when any of <paramref name="service"/>, <paramref name="audience"/> or <paramref name="lxm"/> are <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="expiry"/> is specified but is zero or negative.</exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the agent is not authenticated.</exception>
    /// <exception cref="AccessTokenException">The agent's credentials were issued for a different service.</exception>
    public async Task<AtProtoHttpResult<ServiceCredential>> GetServiceAuth(
        Uri service,
        Did audience,
        Nsid lxm,
        TimeSpan? expiry = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(audience);
        ArgumentNullException.ThrowIfNull(lxm);

        if (expiry is not null)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(expiry.Value.TotalSeconds, 0);
        }

        using (_logger.BeginScope($"GetServiceAuth()"))
        {
            TimeSpan requestedExpiry = expiry ?? AtProtoServer.s_defaultServiceAuthExpiry;
            Logger.RequestingServiceAuthToken(_logger, Service, audience, requestedExpiry.ToString("c"), lxm);

            if (!HasCredentials)
            {
                Logger.GetServiceAuthFailedAsSessionIsAnonymous(_logger, Service);

                throw new AuthenticationRequiredException();
            }

            AtProtoHttpResult<ServiceCredential> serviceCredentialResult = await AtProtoServer.GetServiceAuthWithTimeProvider(
                timeProvider: Clock,
                audience: audience,
                expiry: expiry,
                lxm: lxm,
                service: service,
                accessCredentials: Credentials,
                httpClient: HttpClient,
                loggerFactory: LoggerFactory,
                credentialsUpdated: InternalOnCredentialsUpdatedCallBack,
                maximumResponseSize: MaximumResponseSize,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (serviceCredentialResult.Succeeded && serviceCredentialResult.Result.AccessToken is not null)
            {
                Logger.ServiceAuthTokenAcquired(_logger, service, audience, requestedExpiry.ToString("c"), lxm);
            }
            else
            {
                Logger.ServiceAuthTokenAcquisitionFailed(
                    _logger,
                    service,
                    Did,
                    audience,
                    lxm,
                    serviceCredentialResult.StatusCode,
                    serviceCredentialResult.AtErrorDetail?.Error,
                    serviceCredentialResult.AtErrorDetail?.Message);
            }

            return serviceCredentialResult;
        }
    }

    /// <summary>
    /// Gets information about the session associated with the access token provided.
    /// </summary>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="AuthenticationRequiredException">Thrown when the agent is not authenticated.</exception>
    public async Task<AtProtoHttpResult<Session>> GetSession(
        CancellationToken cancellationToken = default)
    {
        if (!HasCredentials)
        {
            Logger.GetSessionFailedAsSessionIsAnonymous(_logger, Service);

            throw new AuthenticationRequiredException();
        }

        return await GetSession(Credentials, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets information about the session associated with the access token provided.
    /// </summary>
    /// <param name="accessCredentials">The access credentials to authenticate with.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentException">Thrown when the <paramref name="accessCredentials"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException">Thrown when the <paramref name="accessCredentials"/>'s access token is <see langword="null"/> or empty.</exception>
    public async Task<AtProtoHttpResult<Session>> GetSession(
        AccessCredentials accessCredentials,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accessCredentials);
        ArgumentException.ThrowIfNullOrEmpty(accessCredentials.AccessToken);

        ShareNonceStoreWithMatchingCredentials(accessCredentials);

        return await AtProtoServer.GetSession(accessCredentials, HttpClient, InternalOnCredentialsUpdatedCallBack, LoggerFactory, MaximumResponseSize, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Shares the current OAuth session's nonce store with a matching credential snapshot before it can receive updates.
    /// </summary>
    private void ShareNonceStoreWithMatchingCredentials(AccessCredentials accessCredentials)
    {
        if (accessCredentials is not IOriginBoundDPoPCredential updatedOriginCredential ||
            accessCredentials is not IDPoPBoundCredential updatedDPoPCredential)
        {
            return;
        }

        lock (_credentialLock)
        {
            if (_credentials is AccessCredentials currentCredentials &&
                currentCredentials is IOriginBoundDPoPCredential currentOriginCredential &&
                currentCredentials is IDPoPBoundCredential currentDPoPCredential &&
                currentCredentials.Service == accessCredentials.Service &&
                string.Equals(currentCredentials.AccessToken, accessCredentials.AccessToken, StringComparison.Ordinal) &&
                string.Equals(currentCredentials.RefreshToken, accessCredentials.RefreshToken, StringComparison.Ordinal) &&
                string.Equals(currentDPoPCredential.DPoPProofKey, updatedDPoPCredential.DPoPProofKey, StringComparison.Ordinal))
            {
                updatedOriginCredential.NonceStore = currentOriginCredential.NonceStore;
            }
        }
    }

    /// <summary>
    /// Resolves the token endpoint <see cref="Uri"/> for the specified <paramref name="authorizationServer"/>.
    /// </summary>
    /// <param name="authorizationServer">The <see cref="Uri"/> of the the authorization server whose token endpoint uri should be retrieved.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="authorizationServer"/> is <see langword="null"/>.</exception>
    public async Task<Uri?> GetTokenEndpoint(Uri authorizationServer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(authorizationServer);

        Uri? tokenEndpoint = null;

        if (!cancellationToken.IsCancellationRequested)
        {
            using (Stream responseStream = await HttpClient.GetStreamAsync(new Uri($"https://{authorizationServer.Host}/.well-known/oauth-authorization-server"), cancellationToken).ConfigureAwait(false))
            using (JsonDocument protectedResultMetadata = await JsonDocument.ParseAsync(responseStream, cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                if (!cancellationToken.IsCancellationRequested && protectedResultMetadata is not null)
                {
                    string? tokenEndpointValue = protectedResultMetadata.RootElement.GetProperty("token_endpoint").GetString();

                    if (!cancellationToken.IsCancellationRequested && !string.IsNullOrWhiteSpace(tokenEndpointValue))
                    {
                        tokenEndpoint = new Uri(tokenEndpointValue);
                    }
                }
            }
        }

        return tokenEndpoint;
    }

    /// <summary>
    /// Resolves the revocation endpoint <see cref="Uri"/> for the specified <paramref name="authorizationServer"/>.
    /// </summary>
    /// <param name="authorizationServer">The <see cref="Uri"/> of the the authorization server whose token endpoint uri should be retrieved.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="authorizationServer"/> is <see langword="null"/>.</exception>
    public async Task<Uri?> GetRevocationEndpoint(Uri authorizationServer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(authorizationServer);

        Uri? tokenEndpoint = null;

        if (!cancellationToken.IsCancellationRequested)
        {
            using (Stream responseStream = await HttpClient.GetStreamAsync(new Uri($"https://{authorizationServer.Host}/.well-known/oauth-authorization-server"), cancellationToken).ConfigureAwait(false))
            using (JsonDocument protectedResultMetadata = await JsonDocument.ParseAsync(responseStream, cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                if (!cancellationToken.IsCancellationRequested && protectedResultMetadata is not null)
                {
                    string? tokenEndpointValue = protectedResultMetadata.RootElement.GetProperty("revocation_endpoint").GetString();

                    if (!cancellationToken.IsCancellationRequested && !string.IsNullOrWhiteSpace(tokenEndpointValue))
                    {
                        tokenEndpoint = new Uri(tokenEndpointValue);
                    }
                }
            }
        }

        return tokenEndpoint;
    }

    /// <summary>
    /// Authenticates to and creates a session on the <paramref name="service"/> with the specified <paramref name="identifier"/> and <paramref name="password"/>.
    /// </summary>
    /// <param name="identifier">The identifier used to authenticate.</param>
    /// <param name="password">The password used to authenticated.</param>
    /// <param name="authFactorToken">An optional multi factory authentication code.</param>
    /// <param name="service">The service to authenticate to.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="identifier" /> or <paramref name="password"/> is empty.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="identifier" /> or <paramref name="password"/> is <see langword="null"/> or empty.</exception>
    public async Task<AtProtoHttpResult<bool>> Login(
        string identifier,
        string password,
        string? authFactorToken = null,
        Uri? service = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        AtIdentifier atIdentifier = AtIdentifier.Create(identifier);

        Handle? handle = atIdentifier as Handle;
        if (handle is not null)
        {
            return await Login(
                handle: handle,
                password: password,
                authFactorToken: authFactorToken,
                service: service,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        Did? did = atIdentifier as Did;
        if (did is not null)
        {
            return await Login(
                did: did,
                password: password,
                authFactorToken: authFactorToken,
                service: service,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        throw new ArgumentException($"{identifier} is not a valid handle or did", nameof(identifier));
    }

    /// <summary>
    /// Authenticates to and creates a session on the <paramref name="service"/> with the specified <paramref name="handle"/> and <paramref name="password"/>.
    /// </summary>
    /// <param name="handle">The handle used to authenticate.</param>
    /// <param name="password">The password used to authenticated.</param>
    /// <param name="authFactorToken">An optional multi factory authentication code.</param>
    /// <param name="service">The service to authenticate to.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="handle" /> or <paramref name="password"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="password"/> is empty.</exception>
    /// <exception cref="SecurityTokenValidationException">Thrown when the token returned from the server is invalid.</exception>
    public async Task<AtProtoHttpResult<bool>> Login(
        Handle handle,
        string password,
        string? authFactorToken = null,
        Uri? service = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        using (_logger.BeginScope($"Handle/Password login for {handle}"))
        {
            bool succeeded = false;

            StopTokenRefreshTimer();

            try
            {
                if (service is null)
                {
                    Did? userDid = await ResolveHandle(handle, cancellationToken: cancellationToken).ConfigureAwait(false);

                    if (userDid is null || cancellationToken.IsCancellationRequested)
                    {
                        return new AtProtoHttpResult<bool>(
                            false,
                            HttpStatusCode.NotFound,
                            null,
                            new AtErrorDetail() { Error = "HandleNotResolvable", Message = "Handle could not be resolved to a DID." });
                    }

                    Uri? pds = null;

                    if (!cancellationToken.IsCancellationRequested)
                    {
                        pds = await ResolvePds(userDid, cancellationToken).ConfigureAwait(false);
                    }

                    if (pds is null || cancellationToken.IsCancellationRequested)
                    {
                        return new AtProtoHttpResult<bool>(
                            false,
                            HttpStatusCode.NotFound,
                            null,
                            new AtErrorDetail() { Error = "PdsNotResolvable", Message = $"Could not resolve a PDS for {userDid}." });
                    }

                    service = pds;
                }

                Logger.CreateSessionCalled(_logger, handle.ToString(), service);

                AtProtoHttpResult<Session> createSessionResult =
                    await AtProtoServer.CreateSession(
                        handle.ToString(),
                        password,
                        authFactorToken,
                        service,
                        httpClient: HttpClient,
                        loggerFactory: LoggerFactory,
                        maximumResponseSize: MaximumResponseSize,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                Logger.CreateSessionReturned(_logger, createSessionResult.StatusCode);

                if (createSessionResult.Succeeded)
                {
                    AuthenticationType authenticationType = AuthenticationType.UsernamePassword;
                    if (!string.IsNullOrWhiteSpace(authFactorToken))
                    {
                        authenticationType = AuthenticationType.UsernamePasswordAuthFactorToken;
                    }

                    AccessCredentials accessCredentials = new(
                            service,
                            authenticationType,
                            createSessionResult.Result.AccessJwt,
                            createSessionResult.Result.RefreshJwt,
                            createSessionResult.Result.Did);

                    await InternalLogin(accessCredentials).ConfigureAwait(false);

                    succeeded = true;

                    return new AtProtoHttpResult<bool>()
                    {
                        Result = true,
                        StatusCode = createSessionResult.StatusCode,
                        AtErrorDetail = createSessionResult.AtErrorDetail,
                        RateLimit = createSessionResult.RateLimit
                    };
                }
                else
                {
                    Logger.CreateSessionFailed(_logger, createSessionResult.StatusCode);

                    StopTokenRefreshTimer();

                    await ClearCredentialsAndRaiseUnauthenticatedAsync().ConfigureAwait(false);

                    return new AtProtoHttpResult<bool>
                    {
                        Result = false,
                        StatusCode = createSessionResult.StatusCode,
                        AtErrorDetail = createSessionResult.AtErrorDetail,
                        RateLimit = createSessionResult.RateLimit
                    };
                }
            }
            finally
            {
                RestoreTokenRefreshTimerAfterFailure(succeeded);
            }
        }
    }

    /// <summary>
    /// Authenticates to and creates a session on the <paramref name="service"/> with the specified <paramref name="did"/> and <paramref name="password"/>.
    /// </summary>
    /// <param name="did">The identifier used to authenticate.</param>
    /// <param name="password">The password used to authenticated.</param>
    /// <param name="authFactorToken">An optional multi factory authentication code.</param>
    /// <param name="service">The service to authenticate to.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="did" /> or <paramref name="password"/> is <see langword="null"/> or empty.</exception>
    /// <exception cref="SecurityTokenValidationException">Thrown when the token returned from the server is invalid.</exception>
    public async Task<AtProtoHttpResult<bool>> Login(
        Did did,
        string password,
        string? authFactorToken = null,
        Uri? service = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(did);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        using (_logger.BeginScope($"Did/Password login for {did}"))
        {
            bool succeeded = false;

            StopTokenRefreshTimer();

            try
            {
                if (service is null)
                {
                    Uri? pds = null;

                    if (!cancellationToken.IsCancellationRequested)
                    {
                        pds = await ResolvePds(did, cancellationToken).ConfigureAwait(false);
                    }

                    if (pds is null || cancellationToken.IsCancellationRequested)
                    {
                        return new AtProtoHttpResult<bool>(
                            false,
                            HttpStatusCode.NotFound,
                            null,
                            new AtErrorDetail() { Error = "PdsNotResolvable", Message = $"Could not resolve a PDS for {did}." });
                    }

                    service = pds;
                }

                Logger.CreateSessionCalled(_logger, did.ToString(), service);

                AtProtoHttpResult<Session> createSessionResult =
                    await AtProtoServer.CreateSession(
                        did,
                        password,
                        authFactorToken,
                        service,
                        httpClient: HttpClient,
                        loggerFactory: LoggerFactory,
                        maximumResponseSize: MaximumResponseSize,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                Logger.CreateSessionReturned(_logger, createSessionResult.StatusCode);

                if (createSessionResult.Succeeded)
                {
                    AuthenticationType authenticationType = AuthenticationType.UsernamePassword;
                    if (!string.IsNullOrWhiteSpace(authFactorToken))
                    {
                        authenticationType = AuthenticationType.UsernamePasswordAuthFactorToken;
                    }

                    AccessCredentials accessCredentials = new(
                            service,
                            authenticationType,
                            createSessionResult.Result.AccessJwt,
                            createSessionResult.Result.RefreshJwt,
                            createSessionResult.Result.Did);

                    await InternalLogin(accessCredentials).ConfigureAwait(false);

                    succeeded = true;

                    return new AtProtoHttpResult<bool>()
                    {
                        Result = true,
                        StatusCode = createSessionResult.StatusCode,
                        AtErrorDetail = createSessionResult.AtErrorDetail,
                        RateLimit = createSessionResult.RateLimit
                    };
                }
                else
                {
                    Logger.CreateSessionFailed(_logger, createSessionResult.StatusCode);

                    StopTokenRefreshTimer();

                    await ClearCredentialsAndRaiseUnauthenticatedAsync().ConfigureAwait(false);

                    return new AtProtoHttpResult<bool>
                    {
                        Result = false,
                        StatusCode = createSessionResult.StatusCode,
                        AtErrorDetail = createSessionResult.AtErrorDetail,
                        RateLimit = createSessionResult.RateLimit
                    };
                }
            }
            finally
            {
                RestoreTokenRefreshTimerAfterFailure(succeeded);
            }
        }
    }


    /// <summary>
    /// Sets the agent credentials to the specified <paramref name="accessCredentials"/>.
    /// </summary>
    /// <param name="accessCredentials"><see cref="AccessCredentials"/> to use when authenticating to the service.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="accessCredentials"/> or any of its properties are <see langword="null"/>.</exception>
    [SuppressMessage("Style", "IDE0060:Remove unused parameter", Justification = "Matching other login methods, so keeping cancellationToken for ease of use.")]
    public async Task<bool> Login(
        AccessCredentials accessCredentials,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accessCredentials);
        ArgumentNullException.ThrowIfNull(accessCredentials.AccessToken);
        ArgumentNullException.ThrowIfNull(accessCredentials.Did);
        ArgumentNullException.ThrowIfNull(accessCredentials.RefreshToken);
        ArgumentNullException.ThrowIfNull(accessCredentials.Service);

        if (accessCredentials is DPoPAccessCredentials dPoPAccessCredentials)
        {
            return await Login(dPoPAccessCredentials, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        Logger.AgentAuthenticatedWithOAuthCredentials(_logger, accessCredentials.Did, accessCredentials.Service);

        await InternalLogin(accessCredentials).ConfigureAwait(false);

        return true;
    }

    /// <summary>
    /// Sets the agent credentials to the specified <paramref name="dPoPAccessCredentials"/>.
    /// </summary>
    /// <param name="dPoPAccessCredentials"><see cref="DPoPAccessCredentials"/> to use when authenticating to the service.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="dPoPAccessCredentials"/> or any of its properties are <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>Credentials saved without a granted scope are refreshed before they are installed.</para>
    /// </remarks>
    public async Task<bool> Login(
        DPoPAccessCredentials dPoPAccessCredentials,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dPoPAccessCredentials);
        ArgumentNullException.ThrowIfNull(dPoPAccessCredentials.AccessToken);
        ArgumentNullException.ThrowIfNull(dPoPAccessCredentials.Did);
        ArgumentNullException.ThrowIfNull(dPoPAccessCredentials.RefreshToken);
        ArgumentNullException.ThrowIfNull(dPoPAccessCredentials.Service);
        ArgumentNullException.ThrowIfNull(dPoPAccessCredentials.DPoPProofKey);
        ArgumentNullException.ThrowIfNull(dPoPAccessCredentials.DPoPNonce);

        if (string.IsNullOrWhiteSpace(dPoPAccessCredentials.GrantedScope))
        {
            CredentialRefreshResult refresh = await RefreshOAuthIssuedCredentials(
                new DPoPRefreshCredential(dPoPAccessCredentials),
                dPoPAccessCredentials.Did,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            return refresh.Succeeded;
        }

        Logger.AgentAuthenticatedWithDPoPOAuthCredentials(_logger, dPoPAccessCredentials.Did, dPoPAccessCredentials.Service);

        await InternalLogin(dPoPAccessCredentials).ConfigureAwait(false);

        return true;
    }

    /// <summary>
    /// Clears the internal session state used by the agent and tells the service for this agent's current session to cancel the session.
    /// </summary>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <exception cref="CredentialException">Thrown when the current agent authentication state does not have enough information to call the DeleteSession API.</exception>
    /// <exception cref="LogoutException">Thrown when the DeleteSession API call fails.</exception>
    /// <exception cref="OAuthException">Thrown if the OAuth configuration on the agent is not specified or is not configured on the agent options.</exception>
    /// <remarks>
    /// <para>
    ///   The logout runs whilst the refresh semaphore is held, so a credential refresh cannot revoke one set of tokens and
    ///   then have another set published over the cleared credentials, leaving the agent authenticated against a session the
    ///   logout ended. A refresh which is already in flight when the logout starts finds the credentials have moved on and
    ///   discards what it was issued.
    /// </para>
    /// </remarks>
    public async Task Logout(CancellationToken cancellationToken = default)
    {
        // The session ending is raised after the refresh semaphore has been released, never whilst it is held.
        // Waiting for a notification turn under that semaphore deadlocks: a credential update handler which calls back
        // into the agent owns the turn and waits for the semaphore, whilst the logout holding the semaphore waits for
        // the turn. Clearing the credentials does not wait, so that part stays where it is.
        PendingSessionEnd pendingSessionEnd = new();

        try
        {
            Task credentialWait = _credentialRefreshSemaphore.WaitAsync(cancellationToken);
            LogoutCredentialRefreshWaiting?.Invoke(credentialWait);
            await credentialWait.ConfigureAwait(false);

            try
            {
                if (LogoutHoldingCredentialRefreshSemaphore is Func<Task> logoutHoldingSemaphore)
                {
                    await logoutHoldingSemaphore().ConfigureAwait(false);
                }

                await InternalLogout(pendingSessionEnd, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _credentialRefreshSemaphore.Release();
            }

            await RaisePendingSessionEndAsync(pendingSessionEnd).ConfigureAwait(false);
        }
        finally
        {
            // A logout which failed still discarded the credentials, so the session ending is reported rather than
            // being lost along with the failure. Nothing is raised twice: the session end is taken by whichever call
            // reaches it first, so this does nothing once the call above has made it. A subscriber which throws here
            // is logged rather than allowed to displace the failure the caller needs to see.
            try
            {
                await RaisePendingSessionEndAsync(pendingSessionEnd).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Logger.SessionEndedNotificationThrew(_logger, exception);
            }

            FinishNotificationTurn(pendingSessionEnd.NotificationTurn);
        }
    }

    /// <summary>
    /// Builds the form fields for a token revocation request.
    /// </summary>
    /// <param name="token">The token to revoke.</param>
    /// <param name="tokenTypeHint">The type of <paramref name="token"/>.</param>
    /// <param name="clientId">The client ID.</param>
    /// <param name="authorizationServer">The authorization server the request is sent to.</param>
    /// <param name="signingKey">The confidential client signing key, if one is configured.</param>
    /// <returns>The revocation request form fields.</returns>
    /// <remarks>
    /// <para>
    ///   A confidential client authenticates revocation requests with a client assertion, as it does every other request
    ///   to the authorization server. Localhost development client IDs are always public clients.
    /// </para>
    /// </remarks>
    internal KeyValuePair<string, string>[] BuildRevocationForm(
        string token,
        string tokenTypeHint,
        string clientId,
        Uri authorizationServer,
        OAuthClientSigningKey? signingKey)
    {
        List<KeyValuePair<string, string>> form =
        [
            new("token", token),
            new("token_type_hint", tokenTypeHint),
            new("client_id", clientId),
        ];

        if (signingKey is not null && !clientId.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase))
        {
            form.Add(new("client_assertion_type", OAuthClientSigningKey.JwtBearerClientAssertionType));
            form.Add(new("client_assertion", signingKey.CreateClientAssertion(
                clientId,
                authorizationServer,
                Clock.GetUtcNow(),
                Options?.OAuthOptions?.ClientAssertionClockSkew ?? OAuthOptions.DefaultClientAssertionClockSkew)));
        }

        return [.. form];
    }

    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    private async Task InternalLogout(PendingSessionEnd pendingSessionEnd, CancellationToken cancellationToken = default)
    {
        // Clears into pendingSessionEnd rather than raising, because this runs with _credentialRefreshSemaphore held.
        // The caller raises what is recorded here once it has released it.

        // The agent credentials are read once. Logout spans several awaits, and re-reading the property would let a
        // concurrent logout, or a background refresh landing part way through, revoke one credential having checked
        // another, or null the property and leave the later reads throwing a NullReferenceException.
        AccessCredentials? credentials = Credentials;

        if (credentials is null)
        {
            return;
        }

        if (credentials.AuthenticationType != AuthenticationType.UsernamePassword &&
            credentials.AuthenticationType != AuthenticationType.UsernamePasswordAuthFactorToken)
        {
            // Call revocation openid-connect endpoint
            if (credentials is not DPoPAccessCredentials accessCredentials)
            {
                throw new CredentialException("Credential type is OAuth but it cannot be converted to DPoPAccessCredentials.");
            }

            Uri? authorizationService = await ResolveAuthorizationServer(accessCredentials.Service, cancellationToken).ConfigureAwait(false) ??
                throw new CredentialException($"Could not resolve authorization server for {accessCredentials.Service}");

            Uri? revocationEndpoint = await GetRevocationEndpoint(authorizationService, cancellationToken).ConfigureAwait(false) ??
                throw new CredentialException($"Could not resolve revocation endpoint for {authorizationService}");

            if (Options is null || Options.OAuthOptions is null)
            {
                throw new OAuthException("OAuth options are not configured.");
            }

            Options.OAuthOptions.Validate();

            string scopeString = string.Join(" ", Options.OAuthOptions.GetRequestedScopes().Where(s => !string.IsNullOrEmpty(s)));

            string clientId = (credentials as DPoPAccessCredentials)?.OAuthClientId ?? Options.OAuthOptions.ClientId;

            // Special case the client ID if it matches localhost to add the desired scope as query string parameters.
            // See Localhost Client Development at https://atproto.com/specs/oauth#clients.
            if (clientId == "http://localhost")
            {
                clientId = QueryHelpers.AddQueryString(clientId, "scope", scopeString);
            }

            OAuthClientSigningKey? revocationSigningKey = Options.OAuthOptions.GetClientSigningKey(accessCredentials.ClientSigningKeyId, out bool signingKeyFound);
            if (!signingKeyFound)
            {
                throw new OAuthException("The signing key used to start this session is no longer configured.");
            }

            Logger.LogoutCalled(_logger, credentials.Did, credentials.Service);

            bool succeeded = false;

            StopTokenRefreshTimer();

            try
            {
                AtProtoHttpClient<EmptyResponse> revokeRequest = new(LoggerFactory) { MaximumResponseSize = MaximumResponseSize };

                DPoPRevokeCredentials dPoPRevokeCredentials = new(
                    accessCredentials.Service,
                    accessCredentials.RefreshToken,
                    accessCredentials.DPoPProofKey,
                    string.Empty)
                {
                    NonceStore = ((IOriginBoundDPoPCredential)accessCredentials).NonceStore
                };

                // Revocation credential specific callback to update the DPoP nonce in credentials if the nonce needs updating ,
                // so that automatic retry in AtProtoHttpClient will have the updated nonce for the retry attempt.
                Task logoutCredentialsUpdated(AtProtoCredential credentials, CancellationToken token)
                {
                    ArgumentNullException.ThrowIfNull(credentials);

                    if (credentials is DPoPRevokeCredentials refreshedCredentials)
                    {
                        dPoPRevokeCredentials.NonceStore = refreshedCredentials.NonceStore;

                        Logger.OnCredentialUpdatedCallbackCalled(_logger);
                    }
                    else
                    {
                        throw new CredentialException("Logout credentials updated callback was called with credentials of an unexpected type.");
                    }

                    return Task.CompletedTask;
                }

                // First revoke the refresh token, then revoke the access token.
                AtProtoHttpResult<EmptyResponse> refreshTokenRevokeResponse = await revokeRequest.Post(
                    service: authorizationService,
                    endpoint: revocationEndpoint.AbsolutePath,
                    contentFactory: () => new FormUrlEncodedContent(
                        BuildRevocationForm(accessCredentials.RefreshToken, "refresh_token", clientId, authorizationService, revocationSigningKey)),
                    requestHeaders: null,
                    jsonSerializerOptions: AtProtoServer.AtProtoJsonSerializerOptions,
                    credentials: dPoPRevokeCredentials,
                    onCredentialsUpdated: logoutCredentialsUpdated,
                    httpClient: HttpClient,
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                if (!refreshTokenRevokeResponse.Succeeded)
                {
                    Logger.RevokeFailed(_logger, credentials.Did, credentials.Service, refreshTokenRevokeResponse.StatusCode, "refresh_token");

                    // The credentials are discarded even though the revocation failed, so that a failed logout does not
                    // leave an agent which still reports itself as authenticated. This matches the behaviour of a failed
                    // DeleteSession() below.
                    ClearCredentialsAndRecordSessionEnd(pendingSessionEnd);

                    throw new LogoutException()
                    {
                        StatusCode = refreshTokenRevokeResponse.StatusCode,
                        Error = refreshTokenRevokeResponse.AtErrorDetail
                    };
                }

                // Now revoke the access token.
                // Some authorization servers may not require this second call if revoking the refresh token also invalidates the access token,
                // but some may require both to be revoked to ensure the session is fully revoked, so calling both to be safe.
                dPoPRevokeCredentials.Token = accessCredentials.AccessToken;

                AtProtoHttpResult<EmptyResponse> accessTokenRevokeResponse = await revokeRequest.Post(
                    service: authorizationService,
                    endpoint: revocationEndpoint.AbsolutePath,
                    contentFactory: () => new FormUrlEncodedContent(
                        BuildRevocationForm(accessCredentials.AccessToken, "access_token", clientId, authorizationService, revocationSigningKey)),
                    requestHeaders: null,
                    jsonSerializerOptions: AtProtoServer.AtProtoJsonSerializerOptions,
                    credentials: dPoPRevokeCredentials,
                    onCredentialsUpdated: logoutCredentialsUpdated,
                    httpClient: HttpClient,
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                if (!accessTokenRevokeResponse.Succeeded)
                {
                    Logger.RevokeFailed(_logger, credentials.Did, credentials.Service, accessTokenRevokeResponse.StatusCode, "access_token");

                    // The refresh token has already been revoked by this point, so the session is over whatever happens
                    // to the access token. Holding on to the credentials would leave the agent reporting itself as
                    // authenticated against a session which no longer exists.
                    ClearCredentialsAndRecordSessionEnd(pendingSessionEnd);

                    throw new LogoutException()
                    {
                        StatusCode = accessTokenRevokeResponse.StatusCode,
                        Error = accessTokenRevokeResponse.AtErrorDetail
                    };
                }

                succeeded = true;

                ClearCredentialsAndRecordSessionEnd(pendingSessionEnd);
            }
            finally
            {
                RestoreTokenRefreshTimerAfterFailure(succeeded);
            }
        }
        else
        {
            if (credentials.Did is null || credentials.Service is null || credentials.RefreshToken is null)
            {
                throw new CredentialException("agent.Credentials is missing information needed to call DeleteSession");
            }

            Logger.LogoutCalled(_logger, credentials.Did, credentials.Service);

            bool succeeded = false;

            StopTokenRefreshTimer();

            try
            {
                // Take the refresh token value from credentials and make it a specific refresh token.
                RefreshCredential refreshCredential = new(credentials);

                AtProtoHttpResult<EmptyResponse> deleteSessionResult =
                    await AtProtoServer.DeleteSession(refreshCredential, HttpClient, LoggerFactory, MaximumResponseSize, cancellationToken).ConfigureAwait(false);

                if (deleteSessionResult.Succeeded)
                {
                    succeeded = true;

                    ClearCredentialsAndRecordSessionEnd(pendingSessionEnd);
                }
                else
                {
                    Logger.LogoutFailed(_logger, credentials.Did, credentials.Service, deleteSessionResult.StatusCode);

                    ClearCredentialsAndRecordSessionEnd(pendingSessionEnd);

                    throw new LogoutException()
                    {
                        StatusCode = deleteSessionResult.StatusCode,
                        Error = deleteSessionResult.AtErrorDetail
                    };
                }
            }
            finally
            {
                RestoreTokenRefreshTimerAfterFailure(succeeded);
            }
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <summary>
    /// Acquires a new access and refresh token for the agent, and updates the agent <see cref="Credentials"/>.
    /// </summary>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The outcome and any available failure details.</returns>
    /// <exception cref="AuthenticationRequiredException">Thrown when agent is not authenticated.</exception>
    /// <exception cref="CredentialException">Thrown when agent credentials are not valid for refreshing.</exception>
    /// <remarks>
    /// <para>
    ///   The agent <see cref="Credentials"/> are read once. Reading them repeatedly would allow a background refresh
    ///   landing part way through to have the type checked on one credential and the refresh performed with another.
    /// </para>
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "The overloads preserve the existing refresh entry points.")]
    public Task<CredentialRefreshResult> RefreshCredentials(CancellationToken cancellationToken = default)
    {
        return RefreshCurrentCredentials(
            background: false,
            credentials: null,
            requiredAccessToken: null,
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Acquires a new access and refresh token for the specified <paramref name="credential"/>, and updates the agent <see cref="Credentials"/>.
    /// </summary>
    /// <param name="credential">The credential to refresh.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The outcome and any available failure details.</returns>
    /// <exception cref="AuthenticationRequiredException">Thrown when agent is not authenticated.</exception>
    /// <exception cref="CredentialException">Thrown when agent credentials are not valid for refreshing.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="credential"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    ///   Built-in refresh credentials are captured for the exchange. A custom <see cref="RefreshCredential"/> subclass
    ///   retains its authentication-header behavior and must not be changed while a refresh is in progress.
    /// </para>
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "The overloads preserve the existing refresh entry points.")]
    public async Task<CredentialRefreshResult> RefreshCredentials(AtProtoCredential credential, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credential);

        // The DID the credential was issued for, where the caller supplied something which carries one, so that the tokens
        // the refresh token is exchanged for can be checked to belong to the same actor.
        return await RefreshSuppliedCredential(credential, (credential as AccessCredentials)?.Did, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Acquires a new access and refresh token for the specified <paramref name="credential"/>, requiring them to be issued
    /// for <paramref name="expectedDid"/>, and updates the agent <see cref="Credentials"/>.
    /// </summary>
    /// <param name="credential">The credential to refresh.</param>
    /// <param name="expectedDid">The DID of the account the credential was issued to, as saved alongside it.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The outcome and any available failure details.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="credential"/> or <paramref name="expectedDid"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="credential"/> is an <see cref="AccessCredentials"/> issued to a DID other than <paramref name="expectedDid"/>.</exception>
    /// <exception cref="CredentialException">Thrown when <paramref name="credential"/> is not valid for refreshing.</exception>
    /// <remarks>
    /// <para>
    ///   Use this overload when restoring a session from a saved <see cref="RefreshCredential"/> or <see cref="DPoPRefreshCredential"/>.
    ///   A refresh-only credential does not carry a DID, and its tokens are opaque, so without <paramref name="expectedDid"/> the
    ///   refresh accepts whichever account the server identifies. Save the DID returned with the credentials, for example
    ///   <see cref="AccessCredentials.Did"/> when <see cref="CredentialsUpdatedAsync"/> is invoked, and supply it here.
    /// </para>
    /// <para>
    ///   If the agent already holds credentials for a different DID, the refresh is declined before the refresh token is sent and the
    ///   result is <see cref="CredentialRefreshStatus.Superseded"/>. If the server issues credentials for a different DID, or does not
    ///   identify the account, the result is <see cref="CredentialRefreshStatus.InvalidResponse"/>. In either case the agent
    ///   <see cref="Credentials"/> are not replaced and <see cref="CredentialsUpdatedAsync"/> is not invoked.
    /// </para>
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "The overloads preserve the existing refresh entry points.")]
    public async Task<CredentialRefreshResult> RefreshCredentials(AtProtoCredential credential, Did expectedDid, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(expectedDid);

        if (credential is AccessCredentials accessCredentials && accessCredentials.Did != expectedDid)
        {
            throw new ArgumentException($"The credential was issued to {accessCredentials.Did}, not {expectedDid}.", nameof(expectedDid));
        }

        return await RefreshSuppliedCredential(credential, expectedDid, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Refreshes a caller supplied credential, requiring the refreshed credentials to be issued to <paramref name="expectedDid"/> when it is known.
    /// </summary>
    /// <param name="credential">The credential to refresh.</param>
    /// <param name="expectedDid">The DID the credential was issued to, if known.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The outcome and any available failure details.</returns>
    private async Task<CredentialRefreshResult> RefreshSuppliedCredential(AtProtoCredential credential, Did? expectedDid, CancellationToken cancellationToken)
    {
        // Create refresh credentials if passed access credentials.
        if (credential is DPoPAccessCredentials dPoPAccessCredentials)
        {
            credential = new DPoPRefreshCredential(dPoPAccessCredentials);
        }
        else if (credential is AccessCredentials accessCredentials)
        {
            credential = new RefreshCredential(accessCredentials);
        }
        else if (credential is DPoPRefreshCredential dPoPRefreshCredential)
        {
            DPoPRefreshCredential snapshot = new(
                service: dPoPRefreshCredential.Service,
                refreshToken: dPoPRefreshCredential.RefreshToken,
                dPoPProofKey: dPoPRefreshCredential.DPoPProofKey,
                dPoPNonce: dPoPRefreshCredential.DPoPNonce)
            {
                OAuthClientId = dPoPRefreshCredential.OAuthClientId,
                RequestedScope = dPoPRefreshCredential.RequestedScope,
                ClientSigningKeyId = dPoPRefreshCredential.ClientSigningKeyId
            };
            ((IOriginBoundDPoPCredential)snapshot).NonceStore = ((IOriginBoundDPoPCredential)dPoPRefreshCredential).NonceStore;
            credential = snapshot;
        }
        else if (credential is RefreshCredential refreshCredential && credential.GetType() == typeof(RefreshCredential))
        {
            // Custom subclasses may override how authentication headers are added.
            credential = new RefreshCredential(refreshCredential.Service, refreshCredential.AuthenticationType, refreshCredential.RefreshToken);
        }

        CredentialRefreshResult result = credential switch
        {
            DPoPRefreshCredential dPoPRefreshCredential => await RefreshOAuthIssuedCredentials(dPoPRefreshCredential, expectedDid, cancellationToken: cancellationToken).ConfigureAwait(false),
            RefreshCredential refreshCredential => await RefreshSessionIssuedCredentials(refreshCredential, expectedDid, cancellationToken: cancellationToken).ConfigureAwait(false),
            _ => throw new CredentialException(credential, "Cannot refresh credentials of this type."),
        };

        if (result.Succeeded &&
            credential is RefreshCredential exchanged &&
            FindPublishedRefreshOf(exchanged, expectedDid) is RefreshedCredentialHistoryEntry entry)
        {
            return await AwaitPublishedRefreshNotification(entry, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// Refreshes the credentials currently held by the agent.
    /// </summary>
    private async Task<CredentialRefreshResult> RefreshCurrentCredentials(
        bool background,
        AccessCredentials? credentials,
        string? requiredAccessToken,
        CancellationToken cancellationToken)
    {
        credentials ??= Credentials;

        if (credentials is null || credentials.RefreshToken is null)
        {
            Logger.RefreshCredentialsFailedNoSession(_logger);
            throw new AuthenticationRequiredException();
        }

        CredentialRefreshResult result;

        if (credentials.AuthenticationType == AuthenticationType.UsernamePassword ||
            credentials.AuthenticationType == AuthenticationType.UsernamePasswordAuthFactorToken)
        {
            result = await RefreshSessionIssuedCredentials(
                refreshCredential: credentials,
                expectedDid: credentials.Did,
                background: background,
                requiredCurrentCredentials: credentials,
                requiredAccessToken: requiredAccessToken,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        else if (credentials.AuthenticationType == AuthenticationType.OAuth)
        {
            if (credentials is not DPoPAccessCredentials accessCredentials)
            {
                throw new CredentialException("Credential type is OAuth but it cannot be converted to DPoPAccessCredentials.");
            }

            DPoPRefreshCredential refreshCredential = new(accessCredentials);

            result = await RefreshOAuthIssuedCredentials(
                refreshCredential: refreshCredential,
                expectedDid: accessCredentials.Did,
                background: background,
                requiredCurrentCredentials: credentials,
                requiredAccessToken: requiredAccessToken,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        else
        {
            throw new CredentialException(credentials);
        }

        if (result.Succeeded &&
            FindPublishedRefreshOf(credentials, requiredAccessToken) is RefreshedCredentialHistoryEntry entry)
        {
            return await AwaitPublishedRefreshNotification(entry, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// Refreshes the current credentials only if they are the credentials rejected by a resource request.
    /// </summary>
    internal Task<CredentialRefreshResult> RefreshRejectedCredentials(
        AtProtoCredential rejectedCredential,
        string? accessToken,
        CancellationToken cancellationToken)
    {
        if (rejectedCredential is not AccessCredentials rejected || string.IsNullOrEmpty(accessToken))
        {
            return Task.FromResult(new CredentialRefreshResult(CredentialRefreshStatus.Superseded));
        }

        if (FindPublishedRefreshOf(rejected, accessToken) is RefreshedCredentialHistoryEntry entry)
        {
            return AwaitPublishedRefreshNotification(entry, cancellationToken);
        }

        AccessCredentials? current = Credentials;

        if (current is null ||
            rejected.Service != current.Service ||
            rejected.AuthenticationType != current.AuthenticationType ||
            rejected.Did != current.Did ||
            !string.Equals(rejected.RefreshToken, current.RefreshToken, StringComparison.Ordinal) ||
            (rejected is IDPoPBoundCredential rejectedDPoP &&
             (current is not IDPoPBoundCredential currentDPoP ||
              !string.Equals(rejectedDPoP.DPoPProofKey, currentDPoP.DPoPProofKey, StringComparison.Ordinal))) ||
            (rejected is not IDPoPBoundCredential && current is IDPoPBoundCredential) ||
            !string.Equals(current.AccessToken, accessToken, StringComparison.Ordinal))
        {
            RefreshedCredentialHistoryEntry? published = FindPublishedRefreshOf(rejected, accessToken);
            return published is null
                ? Task.FromResult(new CredentialRefreshResult(CredentialRefreshStatus.Superseded))
                : AwaitPublishedRefreshNotification(published, cancellationToken);
        }

        return RefreshCurrentCredentials(
            background: false,
            credentials: current,
            requiredAccessToken: accessToken,
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Resolves the authorization server <see cref="Uri"/> for the specified <paramref name="handle"/>.
    /// </summary>
    /// <param name="handle">The handle of the account to resolve the authorization server for.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="handle"/> is <see langword="null"/> or white space.</exception>
    public async Task<Uri?> ResolveAuthorizationServer(string handle, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(handle);

        Did? did = await ResolveHandle(handle, cancellationToken).ConfigureAwait(false) ?? throw new ArgumentException($"{handle} cannot be resolved to a DID", nameof(handle));
        Uri? pds = await ResolvePds(did, cancellationToken).ConfigureAwait(false) ?? throw new ArgumentException($"PDS cannot be discovered for {handle}.", nameof(handle));
        Logger.ResolveAuthorizationServerCalled(_logger, pds);

        return await ResolveAuthorizationServer(pds, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Resolves the authorization server <see cref="Uri"/> for the specified <paramref name="pds"/>.
    /// </summary>
    /// <param name="pds">The <see cref="Uri"/> of the PDS to resolve the authorization server for.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="pds"/> is <see langword="null"/>.</exception>
    public async Task<Uri?> ResolveAuthorizationServer(Uri pds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pds);

        Logger.ResolveAuthorizationServerCalled(_logger, pds);

        Uri? authorizationServer = null;

        if (!cancellationToken.IsCancellationRequested)
        {
            // The PDS port, if any, must be preserved, otherwise discovery is performed against the wrong endpoint.
            Uri protectedResourceMetadataUri = new UriBuilder(
                Uri.UriSchemeHttps,
                pds.Host,
                pds.IsDefaultPort ? -1 : pds.Port,
                "/.well-known/oauth-protected-resource").Uri;

            bool allowInsecureProtocols = Options?.OAuthOptions?.ReturnUri is not null && Options.OAuthOptions.ReturnUri.Scheme == Uri.UriSchemeHttp;

            using (Stream responseStream = await HttpClient.GetStreamAsync(protectedResourceMetadataUri, cancellationToken).ConfigureAwait(false))
            using (JsonDocument protectedResultMetadata = await JsonDocument.ParseAsync(responseStream, cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                if (!cancellationToken.IsCancellationRequested &&
                    protectedResultMetadata is not null &&
                    protectedResultMetadata.RootElement.TryGetProperty("authorization_servers", out JsonElement authorizationServers) &&
                    authorizationServers.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement authorizationServerElement in authorizationServers.EnumerateArray())
                    {
                        string? serverUri = authorizationServerElement.ValueKind == JsonValueKind.String ? authorizationServerElement.GetString() : null;

                        // The metadata comes from the PDS, so an entry which is not a usable, appropriately secured
                        // absolute URI is skipped rather than being turned into an exception or an insecure endpoint.
                        if (!string.IsNullOrEmpty(serverUri) &&
                            Uri.TryCreate(serverUri, UriKind.Absolute, out Uri? candidateAuthorizationServer) &&
                            (candidateAuthorizationServer.Scheme == Uri.UriSchemeHttps ||
                             (allowInsecureProtocols && candidateAuthorizationServer.Scheme == Uri.UriSchemeHttp)))
                        {
                            authorizationServer = candidateAuthorizationServer;
                            break;
                        }

                        Logger.ResolveAuthorizationServerSkippedEntry(_logger, pds, serverUri ?? string.Empty);
                    }
                }
            }
        }

        if (authorizationServer is not null)
        {
            Logger.ResolveAuthorizationServerDiscovered(_logger, pds, authorizationServer);
        }
        else
        {
            Logger.ResolveAuthorizationServerFailed(_logger, pds);
        }

        return authorizationServer;
    }

    /// <summary>
    /// Publishes <paramref name="accessCredentials"/> as the agent credentials and starts background refresh for them.
    /// </summary>
    /// <param name="accessCredentials">The credentials the agent has just been authenticated with.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="accessCredentials"/>, or any of the properties it is read for, is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    ///   The credentials are published whilst the refresh semaphore is held, so a refresh of the previous credentials
    ///   cannot land between them being installed and the refresh timer being started for them. A refresh which is
    ///   already past that point when this runs is discarded when it finds the credentials have moved on.
    /// </para>
    /// </remarks>
    private async Task InternalLogin(AccessCredentials accessCredentials)
    {
        ArgumentNullException.ThrowIfNull(accessCredentials);
        ArgumentNullException.ThrowIfNull(accessCredentials.AccessToken);
        ArgumentNullException.ThrowIfNull(accessCredentials.Did);
        ArgumentNullException.ThrowIfNull(accessCredentials.RefreshToken);
        ArgumentNullException.ThrowIfNull(accessCredentials.Service);

        UnauthenticatedEventArgs? replacedSession;

        Task credentialWait = _credentialRefreshSemaphore.WaitAsync();
        LoginCredentialRefreshWaiting?.Invoke(credentialWait);
        await credentialWait.ConfigureAwait(false);

        // Taken before the credentials are published, and without waiting, so the refresh semaphore is not held across
        // a wait for a turn. A login which published first and queued afterwards could be overtaken by a refresh which
        // ended the previous session, so a subscriber would be told this session had started and then that the one
        // before it had ended, and would discard the credentials it had just been given.
        NotificationTurn? notificationTurn = TakeNotificationTurn();

        try
        {
            try
            {
                lock (_credentialLock)
                {
                    ObjectDisposedException.ThrowIf(_atProtoAgentDisposed, this);

                    // Read and replaced in one step so that the session being displaced is described exactly as it was
                    // when it was displaced, and cannot be reported twice by two logins racing each other.
                    replacedSession = _credentials is AccessCredentials replaced && replaced.Did is Did replacedDid
                        ? new UnauthenticatedEventArgs(replacedDid, replaced.Service)
                        : null;

                    _credentials = accessCredentials;
                    _credentialGeneration++;
                    ClearRefreshedCredentialHistory();
                    Service = accessCredentials.Service;
                }

                InvalidateSpaceSessions();

                // Any remembered token records an exchange made by a session which is not the one being started, whether
                // this login displaced that session or it had already ended, so none of them describe the new session.
                // Retaining them would let a refresh token matching one be treated as already spent on its first use.
                ForgetExchangedRefreshTokens();

                StartTokenRefreshTimer();
            }
            finally
            {
                _credentialRefreshSemaphore.Release();
            }

            // Raised outside the refresh semaphore so that a handler which calls back into the agent cannot deadlock it,
            // and ordered behind any credential update notification still running so that a handler suspended part way
            // through persisting the previous session cannot finish afterwards and write it over this one.
            ExceptionDispatchInfo? replacedSessionFailure = null;

            if (replacedSession is not null)
            {
                try
                {
                    await RaiseUnauthenticatedAsync(replacedSession, notificationTurn).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    // The new credentials are already live, so the session which started is still reported rather than
                    // being lost along with the failure to report the one it replaced. A subscriber which never hears
                    // that this session started would go on holding the credentials for the previous one. The failure
                    // is rethrown once it has been told.
                    replacedSessionFailure = ExceptionDispatchInfo.Capture(exception);
                }
            }

            // The subscriber for the replaced session is free to log in or out itself, and anything it did has already
            // been raised by the time that returns. Announcing this session afterwards would describe credentials the
            // agent no longer holds, putting a stale session start last, so it is announced only if it is still the
            // live one. Whatever replaced it has announced itself.
            bool sessionIsStillLive;

            lock (_credentialLock)
            {
                sessionIsStillLive = ReferenceEquals(_credentials, accessCredentials);
            }

            try
            {
                if (sessionIsStillLive)
                {
                    await RaiseAuthenticatedAsync(new AuthenticatedEventArgs(
                        accessCredentials.Did,
                        accessCredentials.Service,
                        accessCredentials), notificationTurn).ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException && replacedSessionFailure is not null)
            {
                // Both notifications failed. The one for the session which started is the one the caller sees, as it
                // describes the state the agent is actually in, so the earlier failure is logged rather than lost.
                Logger.SessionEndedNotificationThrew(_logger, replacedSessionFailure.SourceException);

                throw;
            }

            replacedSessionFailure?.Throw();
        }
        finally
        {
            FinishNotificationTurn(notificationTurn);
        }
    }

    internal async Task<CredentialRefreshResult> RefreshOAuthIssuedCredentials(
        DPoPRefreshCredential refreshCredential,
        Did? expectedDid = null,
        bool background = false,
        AccessCredentials? requiredCurrentCredentials = null,
        string? requiredAccessToken = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(refreshCredential);
        ArgumentNullException.ThrowIfNull(refreshCredential.Service);

        ArgumentException.ThrowIfNullOrWhiteSpace(refreshCredential.RefreshToken);

        if (Options is null || Options.OAuthOptions is null)
        {
            throw new OAuthException("OAuthOptions have not been configured.");
        }

        Options.OAuthOptions.Validate();

        if (refreshCredential.AuthenticationType != AuthenticationType.OAuth)
        {
            throw new CredentialException(refreshCredential);
        }

        // Declined before anything is sent to the token endpoint, so the supplied credential is left unspent and still
        // usable. Rejecting only after the exchange would destroy it.
        if (IsRefreshForADifferentActor(expectedDid, out Did? agentDid))
        {
            Logger.RefreshedCredentialsDiscardedAsTheyAreForADifferentActor(_logger, expectedDid!, agentDid);

            return new CredentialRefreshResult(CredentialRefreshStatus.Superseded);
        }

        string tokenHash = HashToken(refreshCredential.RefreshToken);

        AccessCredentials? credentialsToNotify = null;
        bool sessionStartedByRefresh = false;
        TokenRefreshFailedEventArgs? tokenRefreshFailedEventArgs = null;
        UnauthenticatedEventArgs? unauthenticatedEventArgs = null;
        bool succeeded = false;
        TokenResponseCapture tokenResponse = new()
        {
            OnTokenRequestSending = () => StopTokenRefreshTimer()
        };

        // Taken at whichever commit this refresh makes, so that what it publishes reaches a subscriber in the order it
        // was committed in rather than the order the raises happen to be reached in. Given up in the outer finally,
        // including when nothing was ever committed, because a turn which is never given up stops the queue.
        NotificationTurn? notificationTurn = null;

        if (CredentialRefreshQueueing is Func<Task> credentialRefreshQueueing)
        {
            await credentialRefreshQueueing().ConfigureAwait(false);
        }

        await _credentialRefreshSemaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

        long credentialGeneration = CredentialGeneration;

        try
        {
            try
            {
                using (_logger.BeginScope($"RefreshOAuthIssuedCredentials() with refresh token #{tokenHash}"))
                {
                    Logger.RefreshOAuthIssuedCredentialsCalled(_logger, refreshCredential.Service, tokenHash);

                    // Rechecked under the refresh semaphore. The check made before waiting for it can be stale by the
                    // time it is granted: a login or a refresh which was already holding it can have re-pointed the
                    // agent at another account whilst this call queued. Exchanging on a stale check would spend the
                    // caller's refresh token and leave only the post-response guard to reject the result, destroying
                    // the stored session this call was asked to refresh.
                    if (IsRefreshForADifferentActor(expectedDid, out Did? currentActor))
                    {
                        Logger.RefreshedCredentialsDiscardedAsTheyAreForADifferentActor(_logger, expectedDid!, currentActor);

                        return new CredentialRefreshResult(CredentialRefreshStatus.Superseded);
                    }

                    if ((background && IsBackgroundRefreshSuppressed(credentialGeneration)) ||
                        (requiredCurrentCredentials is not null &&
                         (!ReferenceEquals(Credentials, requiredCurrentCredentials) ||
                          (requiredAccessToken is not null && !string.Equals(requiredCurrentCredentials.AccessToken, requiredAccessToken, StringComparison.Ordinal)))))
                    {
                        bool exchanged = requiredCurrentCredentials is not null &&
                            FindPublishedRefreshOf(requiredCurrentCredentials, requiredAccessToken) is not null;

                        return new CredentialRefreshResult(exchanged
                            ? CredentialRefreshStatus.Succeeded
                            : CredentialRefreshStatus.Superseded);
                    }

                    ShareNonceStoreWithMatchingRefreshCredential(refreshCredential, expectedDid);

                    if (HasRefreshTokenAlreadyBeenExchanged(refreshCredential, tokenHash))
                    {
                        succeeded = HasExchangeOfRefreshTokenProducedNewCredentials(refreshCredential, expectedDid, tokenHash);

                        if (!succeeded)
                        {
                            tokenRefreshFailedEventArgs = CreateTokenRefreshFailedEventArgs(refreshCredential, null, null);

                            notificationTurn = TakeNotificationTurn();

                            if (TryClearCredentialsForSpentRefreshToken(refreshCredential, expectedDid, out unauthenticatedEventArgs))
                            {
                                StopTokenRefreshTimer();
                            }
                        }

                        return new CredentialRefreshResult(succeeded
                            ? CredentialRefreshStatus.Succeeded
                            : CredentialRefreshStatus.Superseded);
                    }

                    Uri? authorizationServer;
                    try
                    {
                        authorizationServer = await ResolveAuthorizationServer(refreshCredential.Service, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (IsRefreshPreparationFailure(exception, cancellationToken))
                    {
                        tokenRefreshFailedEventArgs = CreateTokenRefreshFailedEventArgs(refreshCredential, null, null);
                        return new CredentialRefreshResult(CredentialRefreshStatus.NotSent, exception: exception);
                    }

                    if (authorizationServer is null)
                    {
                        AtErrorDetail error = new("AuthorizationServerNotFound", "The authorization server could not be discovered.");
                        tokenRefreshFailedEventArgs = CreateTokenRefreshFailedEventArgs(refreshCredential, null, error);
                        return new CredentialRefreshResult(CredentialRefreshStatus.NotSent, error: error);
                    }

                    OAuthClient oAuthClient = CreateOAuthClient();

                    DPoPAccessCredentials? refreshedCredentials;
                    try
                    {
                        refreshedCredentials = await oAuthClient.RefreshCredentialsCore(
                            refreshCredential: refreshCredential,
                            authority: authorizationServer,
                            tokenResponse: tokenResponse,
                            cancellationToken: cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (exception is OAuthException || IsRefreshPreparationFailure(exception, cancellationToken))
                    {
                        if (IsSuccessfulTokenResponse(tokenResponse.StatusCode))
                        {
                            RememberExchangedRefreshToken(refreshCredential, expectedDid, credentialGeneration);
                        }

                        tokenRefreshFailedEventArgs = CreateTokenRefreshFailedEventArgs(refreshCredential, tokenResponse.StatusCode, null);
                        return CreateOAuthRefreshFailure(tokenResponse, exception);
                    }

                    if (IsSuccessfulTokenResponse(tokenResponse.StatusCode))
                    {
                        // A successful token response may have consumed the old token even if its body is unusable.
                        RememberExchangedRefreshToken(refreshCredential, expectedDid, credentialGeneration);
                    }

                    if (refreshedCredentials is null)
                    {
                        CredentialRefreshResult failure = CreateOAuthRefreshFailure(tokenResponse);
                        tokenRefreshFailedEventArgs = CreateTokenRefreshFailedEventArgs(refreshCredential, failure.StatusCode, failure.Error);

                        return failure;
                    }

                    // The refresh token was issued to one actor, so the tokens it is exchanged for must belong to that same actor.
                    // Without this an authorization server which answered with a token for a different subject would silently
                    // re-point the agent, and everything built on it, at another account.
                    Did? refreshedDid = refreshedCredentials.Did;

                    if (refreshedDid is null || (expectedDid is not null && refreshedDid != expectedDid))
                    {
                        if (expectedDid is not null && refreshedDid is not null)
                        {
                            Logger.RefreshOAuthIssuedCredentialsReturnedUnexpectedDid(_logger, expectedDid, refreshedDid, refreshCredential.Service);
                        }

                        tokenRefreshFailedEventArgs = CreateTokenRefreshFailedEventArgs(refreshCredential, null, null);

                        return new CredentialRefreshResult(
                            CredentialRefreshStatus.InvalidResponse,
                            tokenResponse.StatusCode,
                            exception: new SecurityTokenValidationException("The token response did not identify the account being refreshed."));
                    }

                    Logger.RefreshOAuthIssuedCredentialsSucceeded(_logger, refreshedDid, refreshedCredentials.Service);

                    notificationTurn = TakeNotificationTurn();

                    if (!TryPublishRefreshedCredentials(
                        refreshedCredentials: refreshedCredentials,
                        refreshCredential: refreshCredential,
                        expectedGeneration: credentialGeneration,
                        sessionStarted: out bool sessionStarted))
                    {
                        Logger.RefreshedCredentialsDiscardedAsAgentCredentialsChanged(_logger, refreshedDid, refreshedCredentials.Service);

                        return new CredentialRefreshResult(CredentialRefreshStatus.Superseded);
                    }

                    StartTokenRefreshTimer();
                    succeeded = true;

                    credentialsToNotify = refreshedCredentials;
                    sessionStartedByRefresh = sessionStarted;
                }
            }
            finally
            {
                // Once sent, the old token may have been spent. A queued timer callback must not present it again.
                if (tokenResponse.RequestStarted && !succeeded)
                {
                    SuppressBackgroundRefresh(credentialGeneration);
                }

                _credentialRefreshSemaphore.Release();

                // Raised outside the refresh semaphore so that a handler which calls back into the agent cannot deadlock it.
                // The session ending is raised first: the credentials have already been cleared, so a failure subscriber
                // which throws must not be able to suppress it, and one which reauthenticates must not be able to make it
                // arrive after the new session's Authenticated.
                if (unauthenticatedEventArgs is not null)
                {
                    await RaiseUnauthenticatedAsync(unauthenticatedEventArgs, notificationTurn).ConfigureAwait(false);
                }

                if (tokenRefreshFailedEventArgs is not null)
                {
                    // The turn is given up before the failure is raised. TokenRefreshFailed is synchronous, so a
                    // handler which reauthenticates does so on this thread, and a login which had to wait for a turn
                    // this call was still holding would block the only thread able to give it up. Everything this call
                    // had to order has been raised by the time it gets here, so the turn has nothing left to keep.
                    FinishNotificationTurn(notificationTurn);

                    OnTokenRefreshFailed(tokenRefreshFailedEventArgs);
                }
            }

            // Raised outside the refresh semaphore so that a handler which calls back into the agent cannot deadlock it.
            if (credentialsToNotify is not null)
            {
                // A refresh of stored credentials on an agent which had no session starts one, so it is announced as a
                // session starting before the credentials for it are notified. The notification is made even if that
                // announcement fails, because the credentials are already live and the token they replaced may be spent.
                await RaiseSessionStartAndCredentialsUpdatedAsync(credentialsToNotify, sessionStartedByRefresh, cancellationToken, notificationTurn).ConfigureAwait(false);
            }

            return new CredentialRefreshResult(CredentialRefreshStatus.Succeeded);
        }
        finally
        {
            FinishNotificationTurn(notificationTurn);
        }
    }

    /// <summary>
    /// Shares the active session's nonce store with a matching refresh snapshot before the token exchange starts.
    /// </summary>
    private void ShareNonceStoreWithMatchingRefreshCredential(DPoPRefreshCredential refreshCredential, Did? expectedDid)
    {
        if (refreshCredential is not IOriginBoundDPoPCredential refreshOriginCredential ||
            refreshCredential is not IDPoPBoundCredential refreshDPoPCredential)
        {
            return;
        }

        lock (_credentialLock)
        {
            if (_credentials is DPoPAccessCredentials currentCredentials &&
                _credentials is IOriginBoundDPoPCredential currentOriginCredential &&
                _credentials is IDPoPBoundCredential currentDPoPCredential &&
                currentCredentials.Service == refreshCredential.Service &&
                string.Equals(currentCredentials.RefreshToken, refreshCredential.RefreshToken, StringComparison.Ordinal) &&
                string.Equals(currentDPoPCredential.DPoPProofKey, refreshDPoPCredential.DPoPProofKey, StringComparison.Ordinal) &&
                (expectedDid is null || currentCredentials.Did == expectedDid))
            {
                refreshOriginCredential.NonceStore = currentOriginCredential.NonceStore;
            }
        }
    }

    internal async Task<CredentialRefreshResult> RefreshSessionIssuedCredentials(
        RefreshCredential refreshCredential,
        Did? expectedDid = null,
        bool background = false,
        AccessCredentials? requiredCurrentCredentials = null,
        string? requiredAccessToken = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(refreshCredential);
        ArgumentNullException.ThrowIfNull(refreshCredential.Service);

        ArgumentException.ThrowIfNullOrWhiteSpace(refreshCredential.RefreshToken);

        if (refreshCredential.AuthenticationType != AuthenticationType.UsernamePassword &&
            refreshCredential.AuthenticationType != AuthenticationType.UsernamePasswordAuthFactorToken)
        {
            throw new CredentialException(refreshCredential);
        }

        if (refreshCredential is IAccessCredential)
        {
            refreshCredential = new RefreshCredential(refreshCredential.Service, refreshCredential.AuthenticationType, refreshCredential.RefreshToken);
        }

        // Declined before anything is sent to the server, so the supplied credential is left unspent and still usable.
        // Rejecting only after the exchange would destroy it.
        if (IsRefreshForADifferentActor(expectedDid, out Did? agentDid))
        {
            Logger.RefreshedCredentialsDiscardedAsTheyAreForADifferentActor(_logger, expectedDid!, agentDid);

            return new CredentialRefreshResult(CredentialRefreshStatus.Superseded);
        }

        string tokenHash = HashToken(refreshCredential.RefreshToken);

        AccessCredentials? credentialsToNotify = null;
        bool sessionStartedByRefresh = false;
        TokenRefreshFailedEventArgs? tokenRefreshFailedEventArgs = null;
        bool requestStarted = false;
        bool succeeded = false;

        // Taken at the commit this refresh makes, so what it publishes reaches a subscriber in commit order. Given up
        // in the outer finally, including when nothing was committed, because a turn never given up stops the queue.
        NotificationTurn? notificationTurn = null;

        if (CredentialRefreshQueueing is Func<Task> credentialRefreshQueueing)
        {
            await credentialRefreshQueueing().ConfigureAwait(false);
        }

        await _credentialRefreshSemaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

        long credentialGeneration = CredentialGeneration;

        try
        {
            try
            {
                using (_logger.BeginScope($"RefreshSessionIssuedCredentials() with refresh token #{tokenHash}"))
                {
                    Logger.RefreshSessionIssuedCredentialsCalled(_logger, refreshCredential.Service, tokenHash);

                    // Rechecked under the refresh semaphore. The check made before waiting for it can be stale by the
                    // time it is granted: a login or a refresh which was already holding it can have re-pointed the
                    // agent at another account whilst this call queued. Exchanging on a stale check would spend the
                    // caller's refresh token and leave only the post-response guard to reject the result, destroying
                    // the stored session this call was asked to refresh.
                    if (IsRefreshForADifferentActor(expectedDid, out Did? currentActor))
                    {
                        Logger.RefreshedCredentialsDiscardedAsTheyAreForADifferentActor(_logger, expectedDid!, currentActor);

                        return new CredentialRefreshResult(CredentialRefreshStatus.Superseded);
                    }

                    if ((background && IsBackgroundRefreshSuppressed(credentialGeneration)) ||
                        (requiredCurrentCredentials is not null &&
                         (!ReferenceEquals(Credentials, requiredCurrentCredentials) ||
                          (requiredAccessToken is not null && !string.Equals(requiredCurrentCredentials.AccessToken, requiredAccessToken, StringComparison.Ordinal)))))
                    {
                        bool exchanged = requiredCurrentCredentials is not null &&
                            FindPublishedRefreshOf(requiredCurrentCredentials, requiredAccessToken) is not null;

                        return new CredentialRefreshResult(exchanged
                            ? CredentialRefreshStatus.Succeeded
                            : CredentialRefreshStatus.Superseded);
                    }

                    if (HasRefreshTokenAlreadyBeenExchanged(refreshCredential, tokenHash))
                    {
                        succeeded = HasExchangeOfRefreshTokenProducedNewCredentials(refreshCredential, expectedDid, tokenHash);

                        if (!succeeded)
                        {
                            tokenRefreshFailedEventArgs = CreateTokenRefreshFailedEventArgs(refreshCredential, null, null);
                        }

                        return new CredentialRefreshResult(succeeded
                            ? CredentialRefreshStatus.Succeeded
                            : CredentialRefreshStatus.Superseded);
                    }

                    AtProtoHttpResult<Session> refreshSessionResult;
                    try
                    {
                        refreshSessionResult = await AtProtoServer.RefreshSessionCore(
                            refreshCredential: refreshCredential,
                            httpClient: HttpClient,
                            credentialsUpdated: null,
                            loggerFactory: LoggerFactory,
                            maximumResponseSize: MaximumResponseSize,
                            onSending: () =>
                            {
                                StopTokenRefreshTimer();
                                requestStarted = true;
                            },
                            cancellationToken: cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (IsRefreshPreparationFailure(exception, cancellationToken))
                    {
                        Logger.TokenRefreshApiThrew(_logger, exception);
                        tokenRefreshFailedEventArgs = CreateTokenRefreshFailedEventArgs(refreshCredential, null, null);
                        return new CredentialRefreshResult(
                            requestStarted ? CredentialRefreshStatus.OutcomeUnknown : CredentialRefreshStatus.NotSent,
                            exception: exception);
                    }

                    if (IsSuccessfulTokenResponse(refreshSessionResult.StatusCode))
                    {
                        RememberExchangedRefreshToken(refreshCredential, expectedDid, credentialGeneration);
                    }

                    if (!refreshSessionResult.Succeeded ||
                        string.IsNullOrWhiteSpace(refreshSessionResult.Result.AccessJwt) ||
                        string.IsNullOrWhiteSpace(refreshSessionResult.Result.RefreshJwt))
                    {
                        Logger.RefreshSessionApiCallFailed(_logger, refreshCredential.Service, tokenHash, refreshSessionResult.StatusCode);

                        tokenRefreshFailedEventArgs = CreateTokenRefreshFailedEventArgs(
                            refreshCredential,
                            refreshSessionResult.StatusCode,
                            refreshSessionResult.AtErrorDetail);

                        return new CredentialRefreshResult(
                            GetRefreshFailureStatus(requestStarted, refreshSessionResult.StatusCode),
                            refreshSessionResult.StatusCode,
                            refreshSessionResult.AtErrorDetail);
                    }

                    // The refresh token was issued to one actor, so the session it is exchanged for must belong to that
                    // same actor. Without this a server which answered with a session for a different subject would
                    // silently re-point the agent, and everything built on it, at another account. TryPublishRefreshedCredentials
                    // cannot catch this on its own: an agent which holds no credentials, which is how a stored credential is
                    // restored, has no current actor to compare against.
                    Did? refreshedDid = refreshSessionResult.Result.Did;

                    if (refreshedDid is null || (expectedDid is not null && refreshedDid != expectedDid))
                    {
                        if (expectedDid is not null && refreshedDid is not null)
                        {
                            Logger.RefreshSessionIssuedCredentialsReturnedUnexpectedDid(_logger, expectedDid, refreshedDid, refreshCredential.Service);
                        }

                        tokenRefreshFailedEventArgs = CreateTokenRefreshFailedEventArgs(refreshCredential, null, null);

                        return new CredentialRefreshResult(
                            CredentialRefreshStatus.InvalidResponse,
                            refreshSessionResult.StatusCode,
                            exception: new SecurityTokenValidationException("The refreshed session did not identify the account being refreshed."));
                    }

                    AccessCredentials refreshedCredentials = new(
                            refreshCredential.Service,
                            refreshCredential.AuthenticationType,
                            refreshSessionResult.Result.AccessJwt,
                            refreshSessionResult.Result.RefreshJwt,
                            refreshedDid);

                    Logger.RefreshSessionIssuedCredentialsSucceeded(_logger, refreshedDid, refreshedCredentials.Service);

                    notificationTurn = TakeNotificationTurn();

                    if (!TryPublishRefreshedCredentials(
                        refreshedCredentials: refreshedCredentials,
                        refreshCredential: refreshCredential,
                        expectedGeneration: credentialGeneration,
                        sessionStarted: out bool sessionStarted))
                    {
                        Logger.RefreshedCredentialsDiscardedAsAgentCredentialsChanged(_logger, refreshedDid, refreshedCredentials.Service);

                        return new CredentialRefreshResult(CredentialRefreshStatus.Superseded);
                    }

                    StartTokenRefreshTimer();
                    succeeded = true;

                    credentialsToNotify = refreshedCredentials;
                    sessionStartedByRefresh = sessionStarted;
                }
            }
            finally
            {
                // Once sent, the old token may have been spent. A queued timer callback must not present it again.
                if (requestStarted && !succeeded)
                {
                    SuppressBackgroundRefresh(credentialGeneration);
                }

                _credentialRefreshSemaphore.Release();

                // Raised outside the refresh semaphore so that a handler which calls back into the agent cannot deadlock it.
                if (tokenRefreshFailedEventArgs is not null)
                {
                    OnTokenRefreshFailed(tokenRefreshFailedEventArgs);
                }
            }

            // Raised outside the refresh semaphore so that a handler which calls back into the agent cannot deadlock it.
            if (credentialsToNotify is not null)
            {
                // A refresh of stored credentials on an agent which had no session starts one, so it is announced as a
                // session starting before the credentials for it are notified. The notification is made even if that
                // announcement fails, because the credentials are already live and the token they replaced may be spent.
                await RaiseSessionStartAndCredentialsUpdatedAsync(credentialsToNotify, sessionStartedByRefresh, cancellationToken, notificationTurn).ConfigureAwait(false);
            }

            return new CredentialRefreshResult(CredentialRefreshStatus.Succeeded);
        }
        finally
        {
            FinishNotificationTurn(notificationTurn);
        }
    }

    /// <summary>
    /// Determines whether an exception describes a transport or discovery failure rather than a caller cancellation.
    /// </summary>
    private static bool IsRefreshPreparationFailure(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or IOException or TimeoutException or JsonException ||
        (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    /// <summary>
    /// Determines whether a token endpoint returned a successful HTTP status.
    /// </summary>
    private static bool IsSuccessfulTokenResponse(HttpStatusCode? statusCode) =>
        statusCode is not null && (int)statusCode >= 200 && (int)statusCode < 300;

    /// <summary>
    /// Classifies a failed exchange without assuming a sent request was unprocessed.
    /// </summary>
    private static CredentialRefreshStatus GetRefreshFailureStatus(bool requestStarted, HttpStatusCode? statusCode)
    {
        if (!requestStarted)
        {
            return CredentialRefreshStatus.NotSent;
        }

        if (IsSuccessfulTokenResponse(statusCode))
        {
            return CredentialRefreshStatus.InvalidResponse;
        }

        if (statusCode is not null && (int)statusCode >= 400 && (int)statusCode < 500)
        {
            return CredentialRefreshStatus.Rejected;
        }

        return CredentialRefreshStatus.OutcomeUnknown;
    }

    /// <summary>
    /// Creates a refresh failure from the OAuth client's captured exchange.
    /// </summary>
    private static CredentialRefreshResult CreateOAuthRefreshFailure(TokenResponseCapture response, Exception? exception = null)
    {
        AtErrorDetail? error = response.Error is null
            ? null
            : new AtErrorDetail(response.Error, response.ErrorDescription);

        return new CredentialRefreshResult(
            status: GetRefreshFailureStatus(response.RequestStarted, response.StatusCode),
            statusCode: response.StatusCode,
            error: error,
            exception: exception);
    }

    /// <summary>
    /// Prevents queued background work from reusing a credential whose exchange may have been sent.
    /// </summary>
    private void SuppressBackgroundRefresh(long credentialGeneration)
    {
        lock (_credentialLock)
        {
            if (_credentialGeneration == credentialGeneration)
            {
                _backgroundRefreshSuppressedGeneration = credentialGeneration;
            }
        }
    }

    /// <summary>
    /// Determines whether background refresh is suppressed for the current credential generation.
    /// </summary>
    private bool IsBackgroundRefreshSuppressed(long credentialGeneration)
    {
        lock (_credentialLock)
        {
            return _credentialGeneration == credentialGeneration &&
                _backgroundRefreshSuppressedGeneration == credentialGeneration;
        }
    }

    /// <summary>
    /// Creates the arguments describing a failed refresh of <paramref name="refreshCredential"/>, if the agent knows which
    /// account the credential belongs to.
    /// </summary>
    /// <param name="refreshCredential">The refresh credential which could not be exchanged.</param>
    /// <param name="statusCode">The <see cref="HttpStatusCode"/> returned by the API, if the failure came from an API call.</param>
    /// <param name="error">The <see cref="AtErrorDetail"/> returned by the API, if any.</param>
    /// <returns>
    ///   The event arguments, or <see langword="null"/> if the agent no longer holds credentials and so cannot say which
    ///   account failed.
    /// </returns>
    /// <remarks>
    /// <para>
    ///   A refresh credential does not carry a <see cref="Did"/>, so it has to come from the agent. It can be absent when a
    ///   logout races the refresh, and publishing a null through a property declared as non nullable would push the problem
    ///   into every handler.
    /// </para>
    /// </remarks>
    private TokenRefreshFailedEventArgs? CreateTokenRefreshFailedEventArgs(RefreshCredential refreshCredential, HttpStatusCode? statusCode, AtErrorDetail? error)
    {
        Did? did = Did;

        if (did is null)
        {
            return null;
        }

        return new TokenRefreshFailedEventArgs(
            did: did,
            service: refreshCredential.Service,
            refreshToken: refreshCredential.RefreshToken,
            statusCode: statusCode,
            error: error);
    }

    /// <summary>
    /// Returns a flag indicating whether the already recorded exchange of <paramref name="refreshCredential"/> left the agent
    /// holding refreshed credentials.
    /// </summary>
    /// <param name="refreshCredential">The credential which has already been exchanged.</param>
    /// <param name="expectedDid">The expected account, if known.</param>
    /// <param name="tokenHash">The hash of the refresh token, used for logging.</param>
    /// <returns>
    ///   <see langword="true"/> if the agent holds newer credentials for the same binding, otherwise <see langword="false"/>.
    /// </returns>
    /// <remarks>
    /// <para>
    ///   A token is recorded as exchanged before the exchange has completed, so that a failure part way through cannot let a
    ///   retry re-present a token the server has already spent. A recorded token therefore does not on its own mean the agent
    ///   has usable credentials: if the agent is still holding the spent token then the exchange did not finish, and reporting
    ///   success would tell the caller it had been refreshed when it had not, and stop the background refresh retrying.
    /// </para>
    /// </remarks>
    private bool HasExchangeOfRefreshTokenProducedNewCredentials(RefreshCredential refreshCredential, Did? expectedDid, string tokenHash)
    {
        AccessCredentials? currentCredentials = Credentials;

        if (currentCredentials is not null &&
            (expectedDid is null || currentCredentials.Did == expectedDid) &&
            HasMatchingCredentialBinding(currentCredentials, refreshCredential) &&
            !string.Equals(currentCredentials.RefreshToken, refreshCredential.RefreshToken, StringComparison.Ordinal))
        {
            return true;
        }

        Logger.RefreshTokenExchangedButCredentialsUnchanged(_logger, tokenHash);

        return false;
    }

    /// <summary>
    /// Returns a flag indicating whether <paramref name="refreshCredential"/> has already been exchanged for new credentials.
    /// </summary>
    /// <param name="refreshCredential">The credential about to be presented to the server.</param>
    /// <param name="tokenHash">The hash of the refresh token, used for logging.</param>
    /// <returns><see langword="true"/> if the credential has already been exchanged, otherwise <see langword="false"/>.</returns>
    /// <remarks>
    /// <para>
    ///   Refresh tokens can be single use. When callers race to refresh the same credentials the loser can present a token the
    ///   winner has already spent, which fails and, on servers which revoke on reuse, can end the session.
    /// </para>
    /// </remarks>
    private bool HasRefreshTokenAlreadyBeenExchanged(RefreshCredential refreshCredential, string tokenHash)
    {
        ExchangedRefreshToken exchange = DescribeRefreshCredential(refreshCredential);

        lock (_exchangedRefreshTokenLock)
        {
            if (!_exchangedRefreshTokens.Contains(exchange))
            {
                return false;
            }
        }

        Logger.RefreshTokenAlreadyExchanged(_logger, tokenHash);

        return true;
    }

    /// <summary>
    /// Identifies a refresh token without retaining its proof key in the exchange history.
    /// </summary>
    private static ExchangedRefreshToken DescribeRefreshCredential(RefreshCredential credential) =>
        new(
            credential.Service,
            credential.AuthenticationType,
            credential.RefreshToken,
            credential is IDPoPBoundCredential dPoP ? HashToken(dPoP.DPoPProofKey) : null);

    /// <summary>
    /// Records a completed exchange only for the session that sent it, so its token is not presented again.
    /// </summary>
    /// <param name="refreshCredential">The credential which has just been exchanged.</param>
    /// <param name="expectedDid">The expected account, if known.</param>
    /// <param name="expectedGeneration">The credential generation when the exchange began.</param>
    private void RememberExchangedRefreshToken(RefreshCredential refreshCredential, Did? expectedDid, long expectedGeneration)
    {
        lock (_credentialLock)
        {
            if (_atProtoAgentDisposed ||
                (_credentialGeneration != expectedGeneration &&
                 (_credentials is not AccessCredentials current ||
                  (expectedDid is not null && current.Did != expectedDid) ||
                  !IsMatchingRefreshCredential(current, refreshCredential))))
            {
                return;
            }

            lock (_exchangedRefreshTokenLock)
            {
                _exchangedRefreshTokens.Enqueue(DescribeRefreshCredential(refreshCredential));

                while (_exchangedRefreshTokens.Count > MaximumRememberedRefreshTokens)
                {
                    _exchangedRefreshTokens.Dequeue();
                }
            }
        }
    }

    /// <summary>
    /// Forgets every remembered refresh token, so spent tokens are not retained once the session they belong to has ended.
    /// </summary>
    private void ForgetExchangedRefreshTokens()
    {
        lock (_exchangedRefreshTokenLock)
        {
            _exchangedRefreshTokens.Clear();
        }
    }

    /// <summary>
    /// Clears the agent credentials without going through the <see cref="Credentials"/> property.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   Used during disposal, where the <see cref="Credentials"/> setter would throw because the agent has already been
    ///   marked as disposed. Leaving the credentials in place would keep a live access token and refresh token reachable
    ///   for as long as anything holds a reference to the disposed agent.
    /// </para>
    /// </remarks>
    private void ClearCredentials()
    {
        lock (_credentialLock)
        {
            _credentials = null;
            _credentialGeneration++;
            ClearRefreshedCredentialHistory();
        }
    }

    private void RefreshTimerElapsed(object? state)
    {
        lock (_timerLock)
        {
            if (!CredentialRefreshTimerEnabled)
            {
                return;
            }

            TimeSpan elapsed = Clock.GetElapsedTime(_credentialRefreshTimerScheduledAt);
            if (elapsed < _credentialRefreshTimerDueTime)
            {
                _credentialRefreshTimer!.Change(
                    TimeSpan.FromMilliseconds(Math.Min((_credentialRefreshTimerDueTime - elapsed).TotalMilliseconds, int.MaxValue)),
                    Timeout.InfiniteTimeSpan);
                return;
            }

            CredentialRefreshTimerEnabled = false;
        }

        Logger.BackgroundTokenRefreshFired(_logger);

        BackgroundRefreshCredentials().FireAndForget();
    }

    /// <summary>
    /// Refreshes the agent credentials on behalf of the refresh timer.
    /// </summary>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <remarks>
    /// <para>Only a failure before the token request was sent may be retried by the timer.</para>
    /// </remarks>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Background failures must be observed and logged without retrying an ambiguous exchange.")]
    private async Task BackgroundRefreshCredentials()
    {
        AccessCredentials? credentials = Credentials;
        if (credentials is null)
        {
            return;
        }

        CredentialRefreshResult result;
        try
        {
            result = await RefreshCurrentCredentials(
                background: true,
                credentials: credentials,
                requiredAccessToken: null,
                cancellationToken: CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Logger.BackgroundTokenRefreshThrew(_logger, exception);
            return;
        }

        if (result.Status == CredentialRefreshStatus.NotSent)
        {
            RestartTokenRefreshTimer(credentials, result.Exception);
        }
        else if (!result.Succeeded && result.Status != CredentialRefreshStatus.Superseded)
        {
            Logger.BackgroundTokenRefreshStopped(_logger, result.Status, result.Exception);
        }
    }

    /// <summary>
    /// Schedules a safe retry or the next normal cycle after a pre-send background failure.
    /// </summary>
    /// <param name="credentials">The credentials for which the failed attempt was started.</param>
    /// <param name="exception">The exception, if any, which caused the refresh to fail.</param>
    /// <remarks>
    /// <para>
    ///   The timer is created if it does not already exist. A refresh which runs before the timer has been created,
    ///   which is what happens when the access token issued at login is already close to expiry, would otherwise have
    ///   nothing to restart and background refresh would never run again.
    /// </para>
    /// </remarks>
    private void RestartTokenRefreshTimer(AccessCredentials credentials, Exception? exception)
    {
        lock (_credentialLock)
        {
            if (!_enableTokenRefresh || _atProtoAgentDisposed || !ReferenceEquals(_credentials, credentials))
            {
                return;
            }

            lock (_timerLock)
            {
                _backgroundRefreshAttempts++;
                int maximumAttempts = Options?.CredentialRefreshMaximumAttempts ?? 3;
                TimeSpan retryIn;
                if (_backgroundRefreshAttempts >= maximumAttempts)
                {
                    retryIn = Options?.CredentialRefreshFallbackInterval ?? AtProtoAgentOptions.s_defaultCredentialRefreshFallbackInterval;
                    _backgroundRefreshAttempts = 0;
                }
                else
                {
                    int minutes = _backgroundRefreshAttempts >= 7 ? 60 : 1 << (_backgroundRefreshAttempts - 1);
                    retryIn = TimeSpan.FromMinutes(Math.Min(minutes, 60));
                }

                ChangeRefreshTimer(retryIn);

                Logger.BackgroundTokenRefreshFailed(_logger, CredentialRefreshTimerInterval, exception);
            }
        }
    }

    /// <summary>
    /// Creates the token refresh timer if it does not already exist.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   The timer is created here, and only here, so that its callback is registered exactly once. Creating a new timer
    ///   on every start would leave multiple timers running, and every tick would then start another refresh racing to
    ///   spend the same refresh token.
    /// </para>
    /// <para>Callers must hold <see cref="_timerLock"/>.</para>
    /// </remarks>
    [MemberNotNull(nameof(_credentialRefreshTimer))]
    private void EnsureTokenRefreshTimer()
    {
        _credentialRefreshTimer ??= Clock.CreateTimer(
                RefreshTimerElapsed,
                state: null,
                dueTime: Timeout.InfiniteTimeSpan,
                period: Timeout.InfiniteTimeSpan);
    }

    private void ChangeRefreshTimer(TimeSpan dueTime)
    {
        EnsureTokenRefreshTimer();
        CredentialRefreshTimerInterval = dueTime.TotalMilliseconds;
        _credentialRefreshTimerDueTime = dueTime;
        _credentialRefreshTimerScheduledAt = Clock.GetTimestamp();
        CredentialRefreshTimerEnabled = true;
        _credentialRefreshTimer.Change(
            TimeSpan.FromMilliseconds(Math.Min(CredentialRefreshTimerInterval, int.MaxValue)),
            Timeout.InfiniteTimeSpan);
    }

    private void StartTokenRefreshTimer()
    {
        if (_enableTokenRefresh && Credentials is AccessCredentials accessCredentials && !string.IsNullOrEmpty(accessCredentials.AccessToken))
        {
            TimeSpan refreshIn = Options?.CredentialRefreshFallbackInterval ?? AtProtoAgentOptions.s_defaultCredentialRefreshFallbackInterval;
            if (accessCredentials.AuthenticationType == AuthenticationType.OAuth &&
                accessCredentials.ExpiresOn != DateTimeOffset.MaxValue)
            {
                refreshIn = accessCredentials.ExpiresOn - Clock.GetUtcNow() - TimeSpan.FromMinutes(1);

                if (refreshIn <= TimeSpan.Zero)
                {
                    // Refresh already-expired or near-expiry credentials asynchronously, outside the refresh lock.
                    ScheduleImmediateTokenRefresh();
                    return;
                }
            }

            lock (_timerLock)
            {
                if (_atProtoAgentDisposed)
                {
                    return;
                }

                _backgroundRefreshAttempts = 0;
                ChangeRefreshTimer(refreshIn);

                Logger.TokenRefreshTimerStarted(_logger, CredentialRefreshTimerInterval);
            }
        }
    }

    /// <summary>
    /// Restarts the token refresh timer when an operation which stopped it did not complete successfully.
    /// </summary>
    /// <param name="succeeded">A flag indicating whether the operation which stopped the timer succeeded.</param>
    /// <remarks>
    /// <para>
    ///   An operation which stops the timer and then fails must not leave it stopped, otherwise a single failed login or
    ///   logout silently ends background refresh for the lifetime of the agent, and the session it left in place expires.
    /// </para>
    /// <para>
    ///   Nothing is restarted when the failure also cleared the agent credentials, because <see cref="StartTokenRefreshTimer"/>
    ///   only starts the timer when there are credentials to refresh.
    /// </para>
    /// </remarks>
    private void RestoreTokenRefreshTimerAfterFailure(bool succeeded)
    {
        if (!succeeded)
        {
            StartTokenRefreshTimer();
        }
    }

    /// <summary>
    /// Schedules a token refresh to run as soon as practical, rather than running it inline.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   <see cref="StartTokenRefreshTimer"/> is called from inside a refresh, whilst the refresh semaphore is still held.
    ///   Refreshing inline from there would recurse through the refresh, and a server issuing access tokens which are already
    ///   close to expiry would drive an unbounded chain of immediate refreshes. Going through the timer breaks the recursion
    ///   and puts a floor under how often the refresh can run.
    /// </para>
    /// </remarks>
    private void ScheduleImmediateTokenRefresh()
    {
        lock (_timerLock)
        {
            if (_atProtoAgentDisposed)
            {
                return;
            }

            _backgroundRefreshAttempts = 0;
            ChangeRefreshTimer(_immediateRefreshInterval);

            Logger.TokenRefreshTimerStarted(_logger, CredentialRefreshTimerInterval);
        }
    }

    /// <summary>
    /// Stops the token refresh timer, and optionally disposes of it.
    /// </summary>
    /// <param name="dispose">A flag indicating whether the timer should be disposed of as well as stopped.</param>
    /// <remarks>
    /// <para>
    ///   Stopping the timer does not recall a callback which has already been handed to the thread pool, so a refresh
    ///   which stops the timer can still be joined by one the timer started moments earlier. The second refresh blocks on the
    ///   refresh semaphore and then finds the token it holds has already been exchanged, which is what stops it presenting a
    ///   spent token to the server.
    /// </para>
    /// </remarks>
    private void StopTokenRefreshTimer(bool dispose = false)
    {
        lock (_timerLock)
        {
            if (_credentialRefreshTimer is not null)
            {
                _credentialRefreshTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                CredentialRefreshTimerEnabled = false;
                Logger.TokenRefreshTimerStopped(_logger);

                if (dispose)
                {
                    _credentialRefreshTimer.Dispose();
                    _credentialRefreshTimer = null;
                }
            }
        }
    }

}
