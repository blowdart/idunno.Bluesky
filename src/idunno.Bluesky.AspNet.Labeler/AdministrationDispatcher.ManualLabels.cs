// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto;
using idunno.Bluesky.Labeler;
using idunno.Bluesky.Labeler.Administration;
using idunno.Bluesky.Labeler.Issuance;
using idunno.Bluesky.Labeler.Moderation;
using idunno.Bluesky.Labeler.Storage;

using Microsoft.Extensions.Logging.Abstractions;

namespace idunno.Bluesky.AspNet.Labeler;

internal sealed partial class AdministrationDispatcher
{
    /// <summary>Lists issuance-policy labels without requiring Xenon moderation services.</summary>
    private async Task<AdministrationResponse> ReadAvailableLabelsAsync(
        LabelAdministrationCaller caller,
        AdministrationCommand command,
        CancellationToken token)
    {
        if (command.Target.Length == 0 && command.Cid is not null)
        {
            return new(false, "InvalidRequest", "A content version requires a target.");
        }

        LabelServiceResult<LabelAuthorizationGrant> grant = await administration.AuthorizeAsync(
            caller: caller,
            permission: LabelAdministrationPermission.Inspect,
            reason: command.Reason,
            cancellationToken: token).ConfigureAwait(false);
        if (!grant.Succeeded)
        {
            return Failure(grant.Error);
        }

        LabelServiceResult<LabelIssuancePolicy> result = await policy.GetPolicyAsync(token).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return Failure(result.Error);
        }

        grant = await administration.AuthorizeAsync(
            caller: caller,
            permission: LabelAdministrationPermission.Inspect,
            reason: command.Reason,
            cancellationToken: token).ConfigureAwait(false);
        if (!grant.Succeeded)
        {
            return Failure(grant.Error);
        }

        return await ReadTargetLabelChoicesAsync(caller, command, result.Result, token).ConfigureAwait(false);
    }

    /// <summary>Loads policy choices and issuer-local label state without requiring a report or a remotely available record.</summary>
    private async Task<AdministrationResponse> ReadManualLabelChoicesAsync(
        LabelAdministrationCaller caller,
        AdministrationCommand command,
        ILabelPolicyStore policies,
        CancellationToken token)
    {
        LabelServiceResult<LabelPolicyState> gate = await policies.GetPolicyStateAsync(caller, token).ConfigureAwait(false);
        if (!gate.Succeeded)
        {
            return Failure(gate.Error);
        }

        if (gate.Result.Policy is not { } definition)
        {
            return new(false, "PolicyUnavailable", "Available labels could not be loaded.");
        }

        return await ReadTargetLabelChoicesAsync(caller, command, definition.Issuance, token).ConfigureAwait(false);
    }

    /// <summary>Projects configured label values and database-clock-filtered target state without requiring a moderation gate.</summary>
    private async Task<AdministrationResponse> ReadTargetLabelChoicesAsync(
        LabelAdministrationCaller caller,
        AdministrationCommand command,
        LabelIssuancePolicy issuance,
        CancellationToken token)
    {
        if (command.Target.Length == 0)
        {
            return new(true, Moderation: new(LabelChoices: [.. issuance.DeclaredValues
                .Order(StringComparer.Ordinal).Select(value => new ModerationLabelChoiceView(
                    Value: value,
                    Applied: false,
                    Sequence: 0,
                    OtherVersion: false))]));
        }

        if (store is not ILabelTableStore labels)
        {
            return new(false, "PolicyUnavailable", "Available labels could not be loaded.");
        }

        if (command.Target.Length > 2048 || command.Cid is { Length: > 128 } ||
            command.Cid is not null && !Cid.TryParse(command.Cid, out _))
        {
            return new(false, "InvalidRequest", "Enter a valid account or content address, and a content version (CID) if needed.");
        }

        LabelTarget target;
        if (command.Target.StartsWith("at://", StringComparison.Ordinal))
        {
            if (!AtUri.TryParse(command.Target, out AtUri? uri) || uri.Collection is null || uri.RecordKey is null)
            {
                return new(false, "InvalidRequest", "Enter a complete content address (AT URI).");
            }

            target = LabelTarget.Record(uri, command.Cid is { } cid ? new Cid(cid) : null);
        }
        else
        {
            if (!AtIdentifier.TryParse(command.Target, out AtIdentifier? account) || command.Cid is not null)
            {
                return new(false, "InvalidRequest", "Enter an account ID (DID) or handle. Do not specify a content version for an account label.");
            }

            target = LabelTarget.Account(account);
        }

        if (target.Repository is not Did)
        {
            LabelServiceResult<LabelTarget> resolved = await new LabelTargetResolver(httpClient, NullLoggerFactory.Instance)
                .ResolveAsync(LabelTarget.Account(target.Repository), token).ConfigureAwait(false);
            if (!resolved.Succeeded)
            {
                return Failure(resolved.Error);
            }

            target = target.WithRepository((Did)resolved.Result.Repository);
        }

        LabelServiceResult<StoredLabel[]> applied = await labels.ReadTargetLabelsAsync(caller, target, token).ConfigureAwait(false);
        if (!applied.Succeeded)
        {
            return Failure(applied.Error);
        }

        List<ModerationLabelChoiceView> choices = [];
        foreach (string[] values in issuance.DeclaredValues
            .Concat(applied.Result.Select(label => label.SignedLabel.Label.Value))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Chunk(400))
        {
            IReadOnlyList<LabelServiceResult<LabelDecisionSnapshot>> snapshots = await store.ReadDecisionBatchAsync(
                [.. values.Select(value => (target, value))], token).ConfigureAwait(false);
            for (int index = 0; index < values.Length; index++)
            {
                LabelServiceResult<LabelDecisionSnapshot> snapshot = snapshots[index];
                if (!snapshot.Succeeded)
                {
                    return Failure(snapshot.Error);
                }

                StoredLabel? current = snapshot.Result.CurrentLabel;
                StoredLabel[] activeVersions = [.. applied.Result
                    .Where(stored => stored.SignedLabel.Label.Value == values[index])];
                StoredLabel? latestActive = activeVersions.MaxBy(stored => stored.Sequence);
                choices.Add(new(
                    Value: values[index],
                    Applied: target.Cid is null
                        ? activeVersions.Length > 0
                        : activeVersions.Any(stored => stored.SignedLabel.Label.Cid is null ||
                            stored.SignedLabel.Label.Cid == target.Cid),
                    Sequence: latestActive?.Sequence ?? current?.Sequence ?? 0,
                    OtherVersion: target.Cid is not null && activeVersions.Any(stored =>
                        stored.SignedLabel.Label.Cid is { } versionCid && versionCid != target.Cid),
                    UriWide: target.RecordUri is not null &&
                        activeVersions.Any(stored => stored.SignedLabel.Label.Cid is null),
                    ExpiresAt: latestActive?.SignedLabel.Label.ExpiresAt,
                    AppliedCids: [.. activeVersions
                        .Select(stored => stored.SignedLabel.Label.Cid?.ToString())
                        .OfType<string>()
                        .Distinct(StringComparer.Ordinal)
                        .Order(StringComparer.Ordinal)],
                    AppliedVersions: [.. activeVersions.Select(stored => new ModerationAppliedLabelView(
                        stored.SignedLabel.Label.Cid?.ToString(),
                        stored.Sequence))],
                    RequestedTargetSequence: target.Cid is null ? null : current?.Sequence ?? 0));
            }
        }

        LabelServiceResult<LabelAuthorizationGrant> grant = await administration.AuthorizeAsync(
            caller: caller,
            permission: LabelAdministrationPermission.Inspect,
            reason: "Inspect manual target labels.",
            cancellationToken: token).ConfigureAwait(false);
        return grant.Succeeded
            ? new(true, Moderation: new(LabelChoices: [.. choices]), Target: target.Subject)
            : Failure(grant.Error);
    }
}
