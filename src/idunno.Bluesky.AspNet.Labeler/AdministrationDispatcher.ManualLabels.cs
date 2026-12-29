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
    /// <summary>Reads the current caller's team role and account/record issuance policy.</summary>
    private async Task<AdministrationResponse> ReadIssuanceStatusAsync(
        LabelAdministrationCaller caller,
        CancellationToken token)
    {
        if (await ReadCallerRoleAsync(caller, token).ConfigureAwait(false) == LabelTeamRole.Issuer)
        {
            return await ReadIssuerStatusAsync(caller, token).ConfigureAwait(false);
        }

        LabelServiceResult<IReadOnlyList<LabelTeamMember>> members = await administration.GetTeamAsync(
            caller,
            token).ConfigureAwait(false);
        if (!members.Succeeded)
        {
            return Failure(members.Error);
        }

        LabelTeamMember? member = members.Result.FirstOrDefault(candidate => candidate.Did == caller.Actor);
        if (member is null || !member.Active || member.Removed)
        {
            return new(false, "Forbidden", "The authenticated caller is not an active team member.");
        }

        LabelServiceResult<LabelIssuancePolicy> result = await policy.GetPolicyAsync(token).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return Failure(result.Error);
        }

        members = await administration.GetTeamAsync(caller, token).ConfigureAwait(false);
        if (!members.Succeeded)
        {
            return Failure(members.Error);
        }

        member = members.Result.FirstOrDefault(candidate => candidate.Did == caller.Actor);
        if (member is null || !member.Active || member.Removed)
        {
            return new(false, "Forbidden", "The authenticated caller is not an active team member.");
        }

        return new(true, IssuanceStatus: new(
            Role: member.Role switch
            {
                LabelTeamRole.Viewer => "viewer",
                LabelTeamRole.Moderator => "moderator",
                LabelTeamRole.Administrator => "administrator",
                _ => throw new InvalidDataException("The caller has an unsupported team role.")
            },
            AllowAccounts: result.Result.AllowAccounts,
            AllowRecords: result.Result.AllowRecords,
            AllowedRecordCollections: result.Result.AllowedRecordCollections?.Select(collection => collection.ToString()).ToArray()));
    }

    /// <summary>Reads issuance status for an issuer, which cannot read the team, under its issuance permission.</summary>
    private async Task<AdministrationResponse> ReadIssuerStatusAsync(
        LabelAdministrationCaller caller,
        CancellationToken token)
    {
        LabelServiceResult<LabelAuthorizationGrant> grant = await administration.AuthorizeAsync(
            caller: caller,
            permission: LabelAdministrationPermission.Issue,
            reason: "Read issuance status.",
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
            permission: LabelAdministrationPermission.Issue,
            reason: "Read issuance status.",
            cancellationToken: token).ConfigureAwait(false);
        if (!grant.Succeeded)
        {
            return Failure(grant.Error);
        }

        return new(true, IssuanceStatus: new(
            Role: "issuer",
            AllowAccounts: result.Result.AllowAccounts,
            AllowRecords: result.Result.AllowRecords,
            AllowedRecordCollections: result.Result.AllowedRecordCollections?.Select(collection => collection.ToString()).ToArray()));
    }

    /// <summary>Reads the caller's current role without auditing, or <see langword="null"/> when it cannot be established.</summary>
    /// <remarks><para>Used only to choose which permission to authorize; the subsequent authorization is the decision.</para></remarks>
    private async Task<LabelTeamRole?> ReadCallerRoleAsync(LabelAdministrationCaller caller, CancellationToken token)
    {
        if (administration is not ILabelTableStore table)
        {
            return null;
        }

        LabelServiceResult<LabelTeamRoleView> role = await table.ReadCallerRoleAsync(caller, token).ConfigureAwait(false);
        return role.Succeeded ? role.Result.Role : null;
    }

    /// <summary>Selects <see cref="LabelAdministrationPermission.Issue"/> for issuers and inspection for every other role.</summary>
    private async Task<LabelAdministrationPermission> IssuanceReadPermissionAsync(
        LabelAdministrationCaller caller,
        CancellationToken token) =>
        await ReadCallerRoleAsync(caller, token).ConfigureAwait(false) == LabelTeamRole.Issuer
            ? LabelAdministrationPermission.Issue
            : LabelAdministrationPermission.Inspect;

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

        LabelAdministrationPermission permission = await IssuanceReadPermissionAsync(caller, token).ConfigureAwait(false);
        LabelServiceResult<LabelAuthorizationGrant> grant = await administration.AuthorizeAsync(
            caller: caller,
            permission: permission,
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
            permission: permission,
            reason: command.Reason,
            cancellationToken: token).ConfigureAwait(false);
        if (!grant.Succeeded)
        {
            return Failure(grant.Error);
        }

        return await ReadTargetLabelChoicesAsync(
            caller: caller,
            command: command,
            issuance: result.Result,
            token: token,
            permission: permission).ConfigureAwait(false);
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
        CancellationToken token,
        LabelAdministrationPermission permission = LabelAdministrationPermission.Inspect)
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

        LabelServiceResult<LabelTargetLabelsSnapshot> applied = await labels.ReadTargetLabelsSnapshotAsync(
            caller: caller,
            target: target,
            cancellationToken: token,
            permission: permission).ConfigureAwait(false);
        if (!applied.Succeeded)
        {
            return Failure(applied.Error);
        }

        IReadOnlyList<StoredLabel> activeLabels = applied.Result.Labels;
        List<ModerationLabelChoiceView> choices = [];
        foreach (string[] values in issuance.DeclaredValues
            .Concat(activeLabels.Select(label => label.SignedLabel.Label.Value))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Chunk(400))
        {
            for (int index = 0; index < values.Length; index++)
            {
                StoredLabel? current = applied.Result.LatestLabels
                    .Where(stored => stored.SignedLabel.Label.Value == values[index] &&
                        stored.SignedLabel.Label.Cid == target.Cid)
                    .MaxBy(stored => stored.Sequence);
                StoredLabel[] activeVersions = [.. activeLabels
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
            permission: permission,
            reason: "Inspect manual target labels.",
            cancellationToken: token).ConfigureAwait(false);
        return grant.Succeeded
            ? new(true, Moderation: new(LabelChoices: [.. choices]), Target: target.Subject)
            : Failure(grant.Error);
    }
}
