// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.Bluesky.Labeler.Issuance;

namespace idunno.Bluesky.Labeler.Administration;

/// <summary>Connects authenticated administration evidence to the shared label issuance boundary.</summary>
/// <param name="store">The transaction-capable team provider.</param>
/// <param name="caller">The authenticated invocation evidence.</param>
/// <exception cref="ArgumentNullException">A required dependency is <see langword="null"/>.</exception>
public sealed class LabelTeamAuthorizer(ILabelAdministrationStore store, LabelAdministrationCaller caller) : ILabelIssuanceAuthorizer
{
    private readonly ILabelAdministrationStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly LabelAdministrationCaller _caller = caller ?? throw new ArgumentNullException(nameof(caller));

    /// <inheritdoc/>
    /// <remarks><para>An Issuer may inspect only operations it submitted: it is authorized with
    /// <see cref="LabelAdministrationPermission.Issue"/>, and another member's receipt is reported as
    /// <see cref="LabelServiceErrorCode.OperationNotFound"/>, as the remote receipt method does. Issuers can't inspect publication state.</para></remarks>
    public async Task<LabelServiceResult<LabelAuthorizationGrant>> AuthorizeAsync(
        LabelAuthorizationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Issuer != _caller.Issuer || request.Context.Actor != _caller.Actor)
        {
            return LabelServiceResult<LabelAuthorizationGrant>.Failure(new(
                code: LabelServiceErrorCode.Unauthorized,
                message: "The supplied actor or issuer differs from the authenticated invocation."));
        }

        bool issuerInspectingOperation = request.Action is LabelAuthorizationAction.InspectOperation &&
            await IsIssuerAsync(cancellationToken).ConfigureAwait(false);
        LabelAdministrationPermission permission =
            request.Action is LabelAuthorizationAction.Issue or LabelAuthorizationAction.Negate || issuerInspectingOperation
                ? LabelAdministrationPermission.Issue : LabelAdministrationPermission.Inspect;
        if (_store is ILabelAuditTargetStore targets &&
            request.Action is LabelAuthorizationAction.Issue or LabelAuthorizationAction.Negate)
        {
            LabelTarget? target = request.ResolvedTarget ?? request.RequestedTarget;
            return await targets.AuthorizeAsync(
                caller: _caller,
                permission: permission,
                reason: request.Context.Reason,
                target: target is null ? null : LabelAuditTarget.From(
                    target: target,
                    value: request.Value,
                    labelSequence: null,
                    changed: false,
                    requested: request.ResolvedTarget is null),
                operationId: request.OperationId,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        LabelServiceResult<LabelAuthorizationGrant> grant = await _store.AuthorizeAsync(
            caller: _caller,
            permission: permission,
            reason: request.Context.Reason,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (grant.Succeeded && issuerInspectingOperation && !request.IsAdmissionCheck && request.OperationActor != _caller.Actor)
        {
            return LabelServiceResult<LabelAuthorizationGrant>.Failure(new(
                code: LabelServiceErrorCode.OperationNotFound,
                message: "No retained service receipt exists for this operation."));
        }

        return grant;
    }

    /// <summary>Determines whether the caller currently holds the Issuer role, without auditing the lookup.</summary>
    /// <remarks><para>Only selects the permission to check; the subsequent store authorization is the decision.
    /// A store without role lookup, or an unreadable role, falls back to inspection permission.</para></remarks>
    private async Task<bool> IsIssuerAsync(CancellationToken cancellationToken) =>
        _store is ILabelTableStore table &&
        await table.ReadCallerRoleAsync(_caller, cancellationToken).ConfigureAwait(false) is { Succeeded: true } role &&
        role.Result.Role == LabelTeamRole.Issuer;
}
