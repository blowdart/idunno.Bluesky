using idunno.AtProto;
using idunno.AtProto.Jetstream.Spaces;
using idunno.AtProto.Space;

namespace SidecarProto;

/// <summary>
/// The application side of the scenario: a catalogue held in memory, and authorization backed by the space owner's PDS session.
/// </summary>
/// <remarks>
/// <para>The policy guard covers both the catalogue and the grant, so a space cannot be withdrawn, nor the grant revoked,
/// between checking them and the sidecar receiving the delegation.</para>
/// </remarks>
internal sealed class ScenarioBackend(AtProtoAgent owner, string grantId) : IJetstreamSpacesAppBackend, IDisposable
{
    private readonly SemaphoreSlim _policyGuard = new(1, 1);
    private readonly HashSet<SpaceAtUri> _catalogue = [];
    private int _delegationsIssued;
    private int _catalogueReads;

    /// <summary>Gets the number of delegations sent to the sidecar.</summary>
    public int DelegationsIssued => Volatile.Read(ref _delegationsIssued);

    /// <summary>Gets the number of times the sidecar read the catalogue.</summary>
    public int CatalogueReads => Volatile.Read(ref _catalogueReads);

    /// <summary>Adds a space to the catalogue.</summary>
    public async Task AddAsync(SpaceAtUri space, CancellationToken cancellationToken)
    {
        await _policyGuard.WaitAsync(cancellationToken);
        try
        {
            _catalogue.Add(space);
        }
        finally
        {
            _policyGuard.Release();
        }
    }

    /// <summary>Withdraws a space from the catalogue.</summary>
    public async Task RemoveAsync(SpaceAtUri space, CancellationToken cancellationToken)
    {
        await _policyGuard.WaitAsync(cancellationToken);
        try
        {
            _catalogue.Remove(space);
        }
        finally
        {
            _policyGuard.Release();
        }
    }

    /// <inheritdoc/>
    public async ValueTask<IReadOnlyCollection<SpaceAtUri>> ListManagedSpaces(CancellationToken cancellationToken)
    {
        await _policyGuard.WaitAsync(cancellationToken);
        try
        {
            Interlocked.Increment(ref _catalogueReads);
            Log.Write("control", $"<- listManagedSpaces ({_catalogue.Count} space(s))");
            return [.. _catalogue];
        }
        finally
        {
            _policyGuard.Release();
        }
    }

    /// <inheritdoc/>
    public async ValueTask<JetstreamSpacesAuthorizationRefusal?> Authorize(JetstreamSpacesAuthorizationRequest request, CancellationToken cancellationToken)
    {
        Log.Write("control", $"<- getAuthorization space={request.Space} exclude=[{string.Join(',', request.ExcludeGrantIds)}]");

        await _policyGuard.WaitAsync(cancellationToken);
        try
        {
            if (!_catalogue.Contains(request.Space))
            {
                return JetstreamSpacesAuthorizationRefusal.SpaceNotManaged;
            }

            if (request.ExcludeGrantIds.Contains(grantId))
            {
                return JetstreamSpacesAuthorizationRefusal.NoEligibleGrant;
            }

            // A fresh, single-use delegation from the owner's PDS for each request; never cached or replayed.
            AtProtoHttpResult<SpaceDelegationToken> delegation = await owner.GetSpaceDelegationToken(request.Space, cancellationToken: cancellationToken);
            if (!delegation.Succeeded)
            {
                Log.Write("control", $"getDelegationToken failed: {delegation.StatusCode} {delegation.AtErrorDetail?.Error}");
                return JetstreamSpacesAuthorizationRefusal.Unavailable;
            }

            using SpaceDelegationToken token = delegation.Result;
            Log.Write("control", $"-> issuing delegation (issuer {token.Issuer}, expires {token.ExpiresAt:O})");

            // Still holding the policy guard: this returns only once the response has been written.
            await request.RespondAsync(token, grantId);
            Interlocked.Increment(ref _delegationsIssued);
            return null;
        }
        finally
        {
            _policyGuard.Release();
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _policyGuard.Dispose();
}
