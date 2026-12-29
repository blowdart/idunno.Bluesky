// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Data.Common;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using idunno.AtProto;
using idunno.Bluesky.Labeler.Administration;
using idunno.Bluesky.Labeler.Issuance;
using idunno.Bluesky.Labeler.Maintenance;

namespace idunno.Bluesky.Labeler.Storage;

internal abstract partial class RelationalLabelStore
{
    public Task<LabelServiceResult<LabelAdministrationReceipt>> AuditMaintenanceAsync(
        LabelAdministrationCaller caller,
        string operationId,
        string reason,
        LabelMaintenanceAuditPhase phase = LabelMaintenanceAuditPhase.Intent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        LabelInput.ValidateText(operationId, nameof(operationId), 256);
        LabelInput.ValidateText(reason, nameof(reason), 4096);
        if (!Enum.IsDefined(phase))
        {
            throw new ArgumentOutOfRangeException(nameof(phase));
        }

        return AdministrationAsync(async (connection, transaction, state) =>
        {
            AdministrationState team = await ReadAdministrationAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            bool allowed = await HasPermissionAsync(
                connection: connection, transaction: transaction, state: state, administration: team,
                caller: caller, permission: LabelAdministrationPermission.Maintain, token: cancellationToken).ConfigureAwait(false);
            LabelAdministrationReceipt audit = await AuditAdministrationAsync(
                connection: connection, transaction: transaction, administration: team, actor: caller.Actor,
                localIdentity: caller.LocalIdentity, operationId: operationId, action: "maintenance-" + phase,
                reason: reason, succeeded: allowed && phase != LabelMaintenanceAuditPhase.Failed, token: cancellationToken).ConfigureAwait(false);
            return allowed ? LabelServiceResult<LabelAdministrationReceipt>.Success(audit)
                : AdminFailure<LabelAdministrationReceipt>("You no longer have permission to manage this maintenance operation.");
        }, cancellationToken);
    }

    public Task<LabelServiceResult<LabelAdministrationReceipt>> RecordAdministrationDenialAsync(
        string reason,
        LabelAdministrationCaller? caller = null,
        CancellationToken cancellationToken = default)
    {
        LabelInput.ValidateText(reason, nameof(reason), 4096);
        return AdministrationAsync(async (connection, transaction, _) =>
        {
            AdministrationState team = await ReadAdministrationAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            LabelAdministrationReceipt receipt = await AuditAdministrationAsync(
                connection: connection, transaction: transaction, administration: team, actor: caller?.Actor,
                localIdentity: caller?.LocalIdentity, operationId: string.Empty, action: "invocation-denied",
                reason: reason, succeeded: false, token: cancellationToken).ConfigureAwait(false);
            return LabelServiceResult<LabelAdministrationReceipt>.Success(receipt);
        }, cancellationToken);
    }

    /// <summary>Reads the bounded issuer-local team aggregate while holding its serialization lock.</summary>
    private static async Task<AdministrationState> ReadAdministrationAsync(DbConnection connection, DbTransaction transaction, CancellationToken token)
    {
        object? payload = await ScalarAsync(
            connection: connection,
            transaction: transaction,
            sql: "SELECT payload FROM label_team WHERE id=1",
            token: token).ConfigureAwait(false);
        return payload is byte[] bytes
            ? JsonSerializer.Deserialize(bytes, AdministrationJsonContext.Default.AdministrationState)
                ?? throw new InvalidDataException("The team aggregate is null.")
            : new();
    }

    /// <summary>Writes the bounded aggregate in the same transaction as receipts and audit.</summary>
    private static async Task SaveAdministrationAsync(
        DbConnection connection,
        DbTransaction transaction,
        AdministrationState administration,
        CancellationToken token)
    {
        await ExecuteAsync(
            connection: connection,
            transaction: transaction,
            sql: "DELETE FROM label_team WHERE id=1",
            token: token).ConfigureAwait(false);
        await ExecuteAsync(
            connection: connection,
            transaction: transaction,
            sql: "INSERT INTO label_team(id,payload) VALUES(1,@payload)",
            token: token,
            ("@payload", JsonSerializer.SerializeToUtf8Bytes(administration, AdministrationJsonContext.Default.AdministrationState))).ConfigureAwait(false);
    }

    /// <summary>Allocates an immutable administrative audit event under the issuer lock.</summary>
    /// <remarks><para>Targets are written to <c>label_audit_targets</c> in the same transaction, in the supplied order.
    /// A single non-batch target is also summarized in the event payload; a batch is summarized by its count and
    /// appended sequence range. Rows are never updated, so they record what was known when the event occurred.</para>
    /// <para>Set <paramref name="recordOutcome"/> to <see langword="false"/> when a single target only identifies what an event
    /// concerned, such as a permission check that precedes the decision, so its label value is not reported as unchanged.</para>
    /// <para>Set <paramref name="view"/> for a successful read of sensitive moderation data. It is indexed in
    /// <c>label_audit_views</c> so routine views can be hidden from the audit history without scanning payloads.</para>
    /// <para>Pass the caller's <paramref name="invocation"/> for permission checks and label decisions, so audit views can attribute
    /// each check to the decision recorded by the same request even when requests share a tracking ID.</para></remarks>
    private async Task<LabelAdministrationReceipt> AuditAdministrationAsync(
        DbConnection connection,
        DbTransaction transaction,
        AdministrationState administration,
        Did? actor,
        string? localIdentity,
        string operationId,
        string action,
        string reason,
        bool succeeded,
        CancellationToken token,
        string? changeDescription = null,
        IReadOnlyList<LabelAuditTarget>? targets = null,
        bool batch = false,
        bool recordOutcome = true,
        string? policyVersion = null,
        bool view = false,
        string? invocation = null)
    {
        administration.Sequence = checked(administration.Sequence + 1);
        if (!batch && targets is { Count: > 1 })
        {
            throw new ArgumentException("Only batch audit events can record more than one target.", nameof(targets));
        }

        if (view && !succeeded)
        {
            throw new ArgumentException("Only successful reads are recorded as views.", nameof(view));
        }

        LabelAuditTarget? single = !batch && targets is { Count: 1 } ? targets[0] : null;
        bool summarizeBatch = batch && targets is { Count: > 0 };
        AdministrationAudit audit = new(administration.Sequence, operationId, actor?.Value, localIdentity, action, reason, succeeded)
        {
            CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(
                await DatabaseTimeAsync(connection, transaction, token).ConfigureAwait(false)),
            ChangeDescription = succeeded ? changeDescription : null,
            DenialRetentionSequence = action == "audit-export-started" ? administration.DenialRetentionSequence : 0,
            Target = single?.Target,
            TargetCid = single?.Cid,
            TargetRequested = single?.Requested ?? false,
            LabelValue = single?.Value,
            Changed = succeeded && recordOutcome && single?.Value is not null ? single.Changed : null,
            LabelSequence = succeeded && recordOutcome ? single?.LabelSequence : null,
            PolicyVersion = policyVersion,
            Invocation = invocation,
            TargetCount = summarizeBatch ? targets!.Count : null,
            FirstLabelSequence = summarizeBatch ? targets!.Min(target => target.LabelSequence) : null,
            LastLabelSequence = summarizeBatch ? targets!.Max(target => target.LabelSequence) : null
        };
        await ExecuteAsync(
            connection: connection,
            transaction: transaction,
            sql: "INSERT INTO label_admin_audit(seq,payload) VALUES(@seq,@payload)",
            token: token,
            ("@seq", audit.Sequence),
            ("@payload", JsonSerializer.SerializeToUtf8Bytes(audit, AdministrationJsonContext.Default.AdministrationAudit))).ConfigureAwait(false);
        await SaveAuditQueryAsync(
            connection: connection,
            transaction: transaction,
            sequence: audit.Sequence,
            token: token).ConfigureAwait(false);
        if (targets is not null)
        {
            for (int index = 0; index < targets.Count; index++)
            {
                LabelAuditTarget target = targets[index];
                await ExecuteAsync(
                    connection: connection,
                    transaction: transaction,
                    sql: "INSERT INTO label_audit_targets(audit_seq,ordinal,target,target_hash,repository,repository_hash,cid,label_value,label_seq,changed,requested) " +
                        "VALUES(@seq,@ordinal,@target,@targetHash,@repository,@repositoryHash,@cid,@value,@labelSeq,@changed,@requested)",
                    token: token,
                    ("@seq", audit.Sequence),
                    ("@ordinal", index + 1),
                    ("@target", target.Target),
                    ("@targetHash", AuditTargetHash(target.Target)),
                    ("@repository", target.Repository),
                    ("@repositoryHash", AuditTargetHash(target.Repository)),
                    ("@cid", target.Cid),
                    ("@value", target.Value),
                    ("@labelSeq", target.LabelSequence),
                    ("@changed", target.Changed ? 1 : 0),
                    ("@requested", target.Requested ? 1 : 0)).ConfigureAwait(false);
            }
        }
        if (view)
        {
            await ExecuteAsync(
                connection: connection,
                transaction: transaction,
                sql: "INSERT INTO label_audit_views(seq) VALUES(@seq)",
                token: token,
                ("@seq", audit.Sequence)).ConfigureAwait(false);
        }
        if (!succeeded && action is "invocation-denied" or "authenticate")
        {
            await ExecuteAsync(
                connection: connection,
                transaction: transaction,
                sql: "INSERT INTO label_boundary_denials(seq) VALUES(@seq)",
                token: token,
                ("@seq", audit.Sequence)).ConfigureAwait(false);
            await RetainBoundaryDenialsAsync(connection, transaction, administration, token).ConfigureAwait(false);
        }
        await SaveAdministrationAsync(connection, transaction, administration, token).ConfigureAwait(false);
        return audit.ToReceipt();
    }

    /// <summary>Retains the latest 256 boundary denials across all callers under the issuer transaction lock.</summary>
    private static async Task RetainBoundaryDenialsAsync(
        DbConnection connection,
        DbTransaction transaction,
        AdministrationState administration,
        CancellationToken token)
    {
        object? oldestRemoved = await ScalarAsync(
            connection: connection,
            transaction: transaction,
            sql: "SELECT seq FROM label_boundary_denials ORDER BY seq DESC LIMIT 1 OFFSET 256",
            token: token).ConfigureAwait(false);
        if (oldestRemoved is null or DBNull)
        {
            return;
        }

        await ExecuteAsync(
            connection: connection,
            transaction: transaction,
            sql: "DELETE FROM label_admin_audit WHERE seq IN " +
                "(SELECT seq FROM label_boundary_denials WHERE seq<=@through)",
            token: token,
            ("@through", Integer(oldestRemoved))).ConfigureAwait(false);
        administration.DenialRetentionSequence = administration.Sequence;
    }

    /// <summary>Builds the indexed denial projection once from retained historical audit events.</summary>
    private async Task BackfillBoundaryDenialsAsync(
        DbConnection connection,
        DbTransaction? transaction,
        CancellationToken token)
    {
        const string migration = "boundary-denial-index-v1";
        if (await ScalarAsync(
            connection: connection,
            transaction: transaction,
            sql: "SELECT migration_id FROM label_schema_migrations WHERE migration_id=@id",
            token: token,
            ("@id", migration)).ConfigureAwait(false) is not null)
        {
            return;
        }

        long after = 0;
        while (true)
        {
            List<(long Sequence, byte[] Payload)> rows = [];
            DbCommand command = Command(
                connection: connection,
                transaction: transaction,
                sql: $"SELECT seq,payload FROM label_admin_audit WHERE seq>@after ORDER BY seq LIMIT {BackfillPageSize.ToString(CultureInfo.InvariantCulture)}",
                ("@after", after));
            await using (command.ConfigureAwait(false))
            {
                DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        rows.Add((Integer(reader.GetValue(0)), (byte[])reader.GetValue(1)));
                    }
                }
            }

            foreach ((long sequence, byte[] payload) in rows)
            {
                AdministrationAudit audit = JsonSerializer.Deserialize(payload, AdministrationJsonContext.Default.AdministrationAudit)
                    ?? throw new InvalidDataException("The administrative audit event is null.");
                if (!audit.Succeeded && audit.Action is "invocation-denied" or "authenticate")
                {
                    await ExecuteAsync(
                        connection: connection,
                        transaction: transaction,
                        sql: Provider == "mysql"
                            ? "INSERT IGNORE INTO label_boundary_denials(seq) VALUES(@seq)"
                            : "INSERT INTO label_boundary_denials(seq) VALUES(@seq) ON CONFLICT(seq) DO NOTHING",
                        token: token,
                        ("@seq", sequence)).ConfigureAwait(false);
                }

                after = sequence;
            }

            if (rows.Count < BackfillPageSize)
            {
                break;
            }
        }

        await ExecuteAsync(
            connection: connection,
            transaction: transaction,
            sql: "INSERT INTO label_schema_migrations(migration_id) VALUES(@id)",
            token: token,
            ("@id", migration)).ConfigureAwait(false);
    }

    /// <summary>Reads a retained same-intent receipt before applying another mutation.</summary>
    private static async Task<LabelServiceResult<LabelAdministrationReceipt>?> AdministrationReceiptAsync(
        DbConnection connection,
        DbTransaction transaction,
        string operationId,
        byte[] intent,
        CancellationToken token)
    {
        DbCommand command = Command(
            connection: connection,
            transaction: transaction,
            sql: "SELECT operation_id,intent,payload FROM label_admin_receipts WHERE operation_hash=@hash",
            ("@hash", OperationHash(operationId)));
        await using ConfiguredAsyncDisposable commandDisposal = command.ConfigureAwait(false);
        DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        await using ConfiguredAsyncDisposable readerDisposal = reader.ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
        {
            return null;
        }

        if (reader.GetString(0) != operationId || !((byte[])reader.GetValue(1)).AsSpan().SequenceEqual(intent))
        {
            return LabelServiceResult<LabelAdministrationReceipt>.Failure(new(
                code: LabelServiceErrorCode.IdempotencyConflict,
                message: "The operation ID already identifies different administrative intent."));
        }

        AdministrationAudit audit = JsonSerializer.Deserialize((byte[])reader.GetValue(2), AdministrationJsonContext.Default.AdministrationAudit)
            ?? throw new InvalidDataException("The administrative receipt is null.");
        return LabelServiceResult<LabelAdministrationReceipt>.Success(audit.ToReceipt());
    }

    /// <summary>Retains a success receipt atomically with its audit and team mutation.</summary>
    private static Task SaveAdministrationReceiptAsync(
        DbConnection connection,
        DbTransaction transaction,
        LabelAdministrationReceipt receipt,
        byte[] intent,
        CancellationToken token) =>
        ExecuteAsync(
            connection: connection,
            transaction: transaction,
            sql: "INSERT INTO label_admin_receipts(operation_hash,operation_id,intent,payload) VALUES(@hash,@id,@intent,@payload)",
            token: token,
            ("@hash", OperationHash(receipt.OperationId)),
            ("@id", receipt.OperationId),
            ("@intent", intent),
            ("@payload", JsonSerializer.SerializeToUtf8Bytes(
                new AdministrationAudit(receipt.Sequence, receipt.OperationId, receipt.Actor?.Value, receipt.LocalIdentity, receipt.Action, receipt.Reason, receipt.Succeeded)
                {
                    CreatedAt = receipt.CreatedAt,
                    Target = receipt.Target
                },
                AdministrationJsonContext.Default.AdministrationAudit)));

    /// <summary>Checks current membership, exact issuer, role and credential under the same mutation lock.</summary>
    private async Task<bool> HasPermissionAsync(
        DbConnection connection,
        DbTransaction transaction,
        LabelStoreState state,
        AdministrationState administration,
        LabelAdministrationCaller caller,
        LabelAdministrationPermission permission,
        CancellationToken token) =>
        await ActiveCallerAsync(
            connection: connection,
            transaction: transaction,
            state: state,
            administration: administration,
            caller: caller,
            token: token).ConfigureAwait(false) is { } member && Grants(member.Role, permission);

    /// <summary>Determines whether a role holds a permission.</summary>
    /// <remarks><para>Viewer, Moderator and Administrator are ordered. Issuer sorts below Viewer, so it is denied
    /// every ordered permission, and holds only <see cref="LabelAdministrationPermission.Issue"/>.</para></remarks>
    internal static bool Grants(LabelTeamRole role, LabelAdministrationPermission permission) => permission switch
    {
        LabelAdministrationPermission.Issue => role is LabelTeamRole.Issuer || role >= LabelTeamRole.Moderator,
        LabelAdministrationPermission.Inspect => role >= LabelTeamRole.Viewer,
        LabelAdministrationPermission.Moderate => role >= LabelTeamRole.Moderator,
        _ => role >= LabelTeamRole.Administrator
    };

    /// <summary>Returns the caller's live membership when its issuer, generation and credential are all current.</summary>
    private async Task<AdministrationMember?> ActiveCallerAsync(
        DbConnection connection,
        DbTransaction transaction,
        LabelStoreState state,
        AdministrationState administration,
        LabelAdministrationCaller caller,
        CancellationToken token)
    {
        if (!administration.Bootstrapped || state.Issuer != caller.Issuer.Value ||
            !administration.Members.TryGetValue(caller.Actor.Value, out AdministrationMember? member) ||
            !member.Active || member.Removed || member.Generation != caller.Generation)
        {
            return null;
        }

        if (caller.LocalIdentity is { } local)
        {
            return administration.Bindings.TryGetValue(local, out AdministrationBinding? binding) &&
                binding.Did == caller.Actor.Value && binding.Credential == caller.Credential ? member : null;
        }

        long now = await DatabaseTimeAsync(connection, transaction, token).ConfigureAwait(false);
        return caller.ExpiresAt.ToUnixTimeMilliseconds() > now &&
            Integer(await ScalarAsync(
                connection: connection,
                transaction: transaction,
                sql: "SELECT COUNT(*) FROM label_admin_tokens WHERE replay_hash=@hash AND actor=@actor AND expires_ms>@now",
                token: token,
                ("@hash", Convert.FromHexString(caller.Credential)),
                ("@actor", caller.Actor.Value),
                ("@now", now)).ConfigureAwait(false)) == 1 ? member : null;
    }

    /// <summary>Reads the caller's current role without auditing, so transports can choose the permission to authorize.</summary>
    /// <remarks><para>This is not an authorization decision; callers must still authorize the chosen permission.</para></remarks>
    Task<LabelServiceResult<LabelTeamRoleView>> ILabelTableStore.ReadCallerRoleAsync(
        LabelAdministrationCaller caller,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return AdministrationAsync(async (connection, transaction, state) =>
        {
            AdministrationState team = await ReadAdministrationAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            return await ActiveCallerAsync(
                connection: connection,
                transaction: transaction,
                state: state,
                administration: team,
                caller: caller,
                token: cancellationToken).ConfigureAwait(false) is { } member
                ? LabelServiceResult<LabelTeamRoleView>.Success(new(member.Role))
                : AdminFailure<LabelTeamRoleView>("You do not currently have permission to perform this action.");
        }, cancellationToken);
    }

    /// <summary>Classifies storage failure without retrying an ambiguously submitted administration commit.</summary>
    private async Task<LabelServiceResult<T>> AdministrationAsync<T>(
        Func<DbConnection, DbTransaction, LabelStoreState, Task<LabelServiceResult<T>>> action,
        CancellationToken token) where T : class
    {
        try
        {
            return await RunAsync(
                operation: "administration",
                action: action,
                token: token,
                decisionOperation: true).ConfigureAwait(false);
        }
        catch (DecisionCommitUncertainException exception)
        {
            return LabelServiceResult<T>.Failure(new(
                code: LabelServiceErrorCode.OutcomeUnknown,
                message: "Recover the original administrative operation ID before retrying.",
                exception: exception.InnerException));
        }
        catch (DbException exception)
        {
            return LabelServiceResult<T>.Failure(new(
                code: LabelServiceErrorCode.StorageUnavailable,
                message: "The administration database is unavailable.",
                exception: exception));
        }
    }

    public Task<LabelServiceResult<LabelAdministrationReceipt>> BootstrapAsync(
        Did administrator,
        string localIdentity,
        string operationId,
        CancellationToken cancellationToken = default)
    {
        return BootstrapCoreAsync(
            administrator: administrator,
            issuingAccount: null,
            localIdentity: localIdentity,
            operationId: operationId,
            cancellationToken: cancellationToken);
    }

    public Task<LabelServiceResult<LabelAdministrationReceipt>> BootstrapWithIssuingAccountAsync(
        Did administrator,
        Did issuingAccount,
        string localIdentity,
        string operationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(issuingAccount);
        return BootstrapCoreAsync(
            administrator: administrator,
            issuingAccount: issuingAccount,
            localIdentity: localIdentity,
            operationId: operationId,
            cancellationToken: cancellationToken);
    }

    private Task<LabelServiceResult<LabelAdministrationReceipt>> BootstrapCoreAsync(
        Did administrator,
        Did? issuingAccount,
        string localIdentity,
        string operationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(administrator);
        LabelTeamChange.ValidateLocalIdentity(localIdentity);
        LabelInput.ValidateText(operationId, nameof(operationId), 256);
        byte[] intent = issuingAccount is null || issuingAccount == administrator
            ? Intent("bootstrap", administrator.Value, localIdentity)
            : Intent("bootstrap", administrator.Value, localIdentity, issuingAccount.Value);
        return AdministrationAsync(async (connection, transaction, _) =>
        {
            LabelServiceResult<LabelAdministrationReceipt>? original = await AdministrationReceiptAsync(
                connection: connection,
                transaction: transaction,
                operationId: operationId,
                intent: intent,
                token: cancellationToken).ConfigureAwait(false);
            if (original is not null)
            {
                return original;
            }

            AdministrationState team = await ReadAdministrationAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            if (team.Bootstrapped)
            {
                await AuditAdministrationAsync(
                    connection: connection, transaction: transaction, administration: team, actor: administrator,
                    localIdentity: localIdentity, operationId: operationId, action: "bootstrap",
                    reason: "Bootstrap is already complete.", succeeded: false, token: cancellationToken).ConfigureAwait(false);
                return AdminFailure<LabelAdministrationReceipt>("Initial setup has already been completed and cannot be repeated.");
            }

            team.Bootstrapped = true;
            team.OwnerDid = administrator.Value;
            team.Members.Add(administrator.Value, new(LabelTeamRole.Administrator, true, false, 1));
            if (issuingAccount is not null && issuingAccount != administrator)
            {
                team.Members.Add(issuingAccount.Value, new(LabelTeamRole.Issuer, true, false, 1));
            }

            team.Bindings.Add(localIdentity, new(administrator.Value, Guid.NewGuid().ToString("N")));
            LabelAdministrationReceipt receipt = await AuditAdministrationAsync(
                connection: connection, transaction: transaction, administration: team, actor: administrator,
                localIdentity: localIdentity, operationId: operationId, action: "bootstrap",
                reason: issuingAccount is not null && issuingAccount != administrator
                    ? "Explicit OS-authorized initialization with an issuing account."
                    : "Explicit OS-authorized initialization.", succeeded: true, token: cancellationToken).ConfigureAwait(false);
            await SaveAdministrationReceiptAsync(connection, transaction, receipt, intent, cancellationToken).ConfigureAwait(false);
            return LabelServiceResult<LabelAdministrationReceipt>.Success(receipt);
        }, cancellationToken);
    }

    public Task<LabelServiceResult<LabelAdministrationCaller>> AuthenticateLocalAsync(
        string localIdentity,
        CancellationToken cancellationToken = default)
    {
        LabelTeamChange.ValidateLocalIdentity(localIdentity);
        return AdministrationAsync(async (connection, transaction, state) =>
        {
            AdministrationState team = await ReadAdministrationAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            if (!team.Bindings.TryGetValue(localIdentity, out AdministrationBinding? binding) ||
                !team.Members.TryGetValue(binding.Did, out AdministrationMember? member) || !member.Active || member.Removed)
            {
                await AuditAdministrationAsync(
                    connection: connection, transaction: transaction, administration: team, actor: null,
                    localIdentity: localIdentity, operationId: string.Empty, action: "authenticate-local",
                    reason: "This operating-system account is not linked to an active team member.", succeeded: false,
                    token: cancellationToken).ConfigureAwait(false);
                return AdminFailure<LabelAdministrationCaller>("This operating-system account is not linked to an active team member.");
            }

            return LabelServiceResult<LabelAdministrationCaller>.Success(new(
                issuer: new(state.Issuer),
                actor: new(binding.Did),
                generation: member.Generation,
                credential: binding.Credential,
                localIdentity: localIdentity,
                expiresAt: DateTimeOffset.MaxValue));
        }, cancellationToken);
    }

    public Task<LabelServiceResult<LabelAdministrationCaller>> AuthenticateBrowserAsync(
        Did actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return AdministrationAsync(async (connection, transaction, state) =>
        {
            AdministrationState team = await ReadAdministrationAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            if (!team.Bootstrapped ||
                !team.Members.TryGetValue(actor.Value, out AdministrationMember? member) ||
                !member.Active || member.Removed)
            {
                await AuditAdministrationAsync(
                    connection: connection, transaction: transaction, administration: team, actor: actor,
                    localIdentity: null, operationId: string.Empty, action: "authenticate-browser",
                    reason: "This account is not an active team member.", succeeded: false,
                    token: cancellationToken).ConfigureAwait(false);
                return AdminFailure<LabelAdministrationCaller>("This account is not an active team member.");
            }

            long now = await DatabaseTimeAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(
                connection: connection, transaction: transaction,
                sql: "DELETE FROM label_admin_tokens WHERE expires_ms<=@now",
                token: cancellationToken, ("@now", now)).ConfigureAwait(false);

            byte[] nonce = RandomNumberGenerator.GetBytes(32);
            byte[] replay = SHA256.HashData(nonce);
            string tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("browser\\n" + Convert.ToHexString(nonce))));
            DateTimeOffset expiresAt = DateTimeOffset.FromUnixTimeMilliseconds(checked(now + 10 * 60 * 1000));
            await ExecuteAsync(
                connection: connection, transaction: transaction,
                sql: "INSERT INTO label_admin_tokens(replay_hash,token_hash,actor,expires_ms) VALUES(@replay,@hash,@actor,@expiry)",
                token: cancellationToken,
                ("@replay", replay), ("@hash", tokenHash), ("@actor", actor.Value),
                ("@expiry", expiresAt.ToUnixTimeMilliseconds())).ConfigureAwait(false);

            return LabelServiceResult<LabelAdministrationCaller>.Success(new(
                issuer: new(state.Issuer),
                actor: actor,
                generation: member.Generation,
                credential: Convert.ToHexString(replay),
                localIdentity: null,
                expiresAt: expiresAt));
        }, cancellationToken);
    }

    public Task<LabelServiceResult<LabelAdministrationCaller>> AuthenticateServiceAsync(
        ServiceAuthenticationResult authentication,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(authentication);
        return AdministrationAsync(async (connection, transaction, state) =>
        {
            AdministrationState team = await ReadAdministrationAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            long now = await DatabaseTimeAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            byte[] replay = SHA256.HashData(Encoding.UTF8.GetBytes(authentication.Issuer.Value + "\n" + authentication.TokenId));
            long expiry = authentication.ExpiresAt.ToUnixTimeMilliseconds();
            if (!team.Bootstrapped || authentication.Audience.Did.Value != state.Issuer ||
                expiry <= now ||
                !team.Members.TryGetValue(authentication.Issuer.Value, out AdministrationMember? member) ||
                !member.Active || member.Removed ||
                await ScalarAsync(
                    connection: connection, transaction: transaction,
                    sql: "SELECT token_hash FROM label_admin_tokens WHERE replay_hash=@replay",
                    token: cancellationToken, ("@replay", replay)).ConfigureAwait(false) is not null)
            {
                await AuditAdministrationAsync(
                    connection: connection, transaction: transaction, administration: team, actor: authentication.Issuer,
                    localIdentity: null, operationId: string.Empty, action: "authenticate",
                    reason: "Invalid membership, audience or replayed credential.", succeeded: false,
                    token: cancellationToken).ConfigureAwait(false);
                return AdminFailure<LabelAdministrationCaller>("The access credential or team membership is no longer valid.");
            }

            await ExecuteAsync(
                connection: connection, transaction: transaction,
                sql: "DELETE FROM label_admin_tokens WHERE expires_ms<=@now",
                token: cancellationToken, ("@now", now)).ConfigureAwait(false);
            await ExecuteAsync(
                connection: connection, transaction: transaction,
                sql: "INSERT INTO label_admin_tokens(replay_hash,token_hash,actor,expires_ms) VALUES(@replay,@hash,@actor,@expiry)",
                token: cancellationToken, ("@replay", replay), ("@hash", authentication.TokenHash),
                ("@actor", authentication.Issuer.Value), ("@expiry", expiry)).ConfigureAwait(false);
            return LabelServiceResult<LabelAdministrationCaller>.Success(new(
                issuer: new(state.Issuer), actor: authentication.Issuer, generation: member.Generation,
                credential: Convert.ToHexString(replay), localIdentity: null, expiresAt: authentication.ExpiresAt));
        }, cancellationToken);
    }

    public Task<LabelServiceResult<LabelAuthorizationGrant>> AuthorizeAsync(
        LabelAdministrationCaller caller,
        LabelAdministrationPermission permission,
        string reason,
        CancellationToken cancellationToken = default) =>
        AuthorizeCoreAsync(caller, permission, reason, target: null, operationId: null, cancellationToken);

    /// <summary>Checks a live permission, recording the operation and label target so the audit links the check to its action.</summary>
    Task<LabelServiceResult<LabelAuthorizationGrant>> ILabelAuditTargetStore.AuthorizeAsync(
        LabelAdministrationCaller caller,
        LabelAdministrationPermission permission,
        string reason,
        LabelAuditTarget? target,
        string? operationId,
        CancellationToken cancellationToken) =>
        AuthorizeCoreAsync(caller, permission, reason, target, operationId, cancellationToken);

    /// <summary>Names the audit action recorded for a permission check.</summary>
    /// <remarks><para>Checks are recorded as the permission's name followed by <c>Check</c>, such as <c>IssueCheck</c>, so a
    /// check is never confused with a decision or another action of the same name.</para></remarks>
    internal static string PermissionAuditAction(LabelAdministrationPermission permission) => permission + "Check";

    /// <summary>Audits one permission check under the tracking ID of the action it guards, when known.</summary>
    /// <remarks><para>A successful check records a resolved <paramref name="target"/> without a label outcome, because the
    /// decision event that follows under the same tracking ID records whether a label changed. Unresolved input is recorded
    /// only on denial, so requested targets continue to identify denied requests.</para></remarks>
    private Task<LabelServiceResult<LabelAuthorizationGrant>> AuthorizeCoreAsync(
        LabelAdministrationCaller caller,
        LabelAdministrationPermission permission,
        string reason,
        LabelAuditTarget? target,
        string? operationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (!Enum.IsDefined(permission))
        {
            throw new ArgumentOutOfRangeException(nameof(permission));
        }

        LabelInput.ValidateText(reason, nameof(reason), 4096);
        return AdministrationAsync(async (connection, transaction, state) =>
        {
            AdministrationState team = await ReadAdministrationAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            bool allowed = await HasPermissionAsync(
                connection: connection, transaction: transaction, state: state, administration: team,
                caller: caller, permission: permission, token: cancellationToken).ConfigureAwait(false);
            LabelAdministrationReceipt audit = await AuditAdministrationAsync(
                connection: connection, transaction: transaction, administration: team, actor: caller.Actor,
                localIdentity: caller.LocalIdentity, operationId: operationId ?? string.Empty, action: PermissionAuditAction(permission),
                reason: reason, succeeded: allowed, token: cancellationToken,
                targets: target is null || allowed && target.Requested ? null : [target], recordOutcome: false,
                invocation: LabelAuditInvocation.Current).ConfigureAwait(false);
            return allowed ? LabelServiceResult<LabelAuthorizationGrant>.Success(new(audit.Sequence.ToString(CultureInfo.InvariantCulture))
            {
                AdministrationCaller = caller
            }) : AdminFailure<LabelAuthorizationGrant>("You do not currently have permission to perform this action.");
        }, cancellationToken);
    }

    public Task<LabelServiceResult<LabelAdministrationReceipt>> ChangeTeamAsync(
        LabelAdministrationCaller caller,
        LabelTeamChange change,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(change);
        LabelAuditTarget target = LabelAuditTarget.Account(change.Target);
        byte[] intent = Intent(
            caller.Actor.Value, change.Action.ToString(), change.Target.Value,
            change.Role.ToString(), change.Credential ?? string.Empty, change.Reason);
        return AdministrationAsync(async (connection, transaction, state) =>
        {
            AdministrationState team = await ReadAdministrationAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            bool allowed = await HasPermissionAsync(
                connection: connection, transaction: transaction, state: state, administration: team,
                caller: caller, permission: LabelAdministrationPermission.ManageTeam, token: cancellationToken).ConfigureAwait(false);
            if (!allowed)
            {
                await AuditAdministrationAsync(
                    connection: connection, transaction: transaction, administration: team, actor: caller.Actor,
                    localIdentity: caller.LocalIdentity, operationId: change.OperationId, action: change.Action.ToString(),
                    reason: change.Reason, succeeded: false, token: cancellationToken, targets: [target]).ConfigureAwait(false);
                return AdminFailure<LabelAdministrationReceipt>("You must be an active administrator to perform this action.");
            }

            LabelServiceResult<LabelAdministrationReceipt>? original = await AdministrationReceiptAsync(
                connection: connection, transaction: transaction, operationId: change.OperationId,
                intent: intent, token: cancellationToken).ConfigureAwait(false);
            if (original is not null)
            {
                return original;
            }

            team.Members.TryGetValue(change.Target.Value, out AdministrationMember? previousMember);
            string? ownerDid = await ResolveOwnerDidAsync(connection, transaction, team, cancellationToken).ConfigureAwait(false);
            string? failure = ownerDid is null
                ? "The labeler owner could not be established. No team change was made."
                : ApplyTeamChange(team, change, caller.Actor);
            string? description = change.Action switch
            {
                LabelTeamAction.Enroll => $"Team member {change.Target.Value} was added with the {change.Role} role.",
                LabelTeamAction.Remove => $"Team member {change.Target.Value} was removed.",
                LabelTeamAction.SetRole when previousMember?.Role != change.Role =>
                    $"Team member {change.Target.Value} now has the {change.Role} role.",
                LabelTeamAction.Suspend when previousMember is { Active: true } => $"Team member {change.Target.Value} was suspended.",
                LabelTeamAction.Reinstate when previousMember is { Active: false } => $"Team member {change.Target.Value} was reinstated.",
                LabelTeamAction.SetRole or LabelTeamAction.Suspend or LabelTeamAction.Reinstate =>
                    $"Access credentials for team member {change.Target.Value} were invalidated.",
                LabelTeamAction.BindLocal => $"Local CLI access for {change.Target.Value} was granted or replaced.",
                LabelTeamAction.RevokeLocal => $"Local CLI access for {change.Target.Value} was revoked.",
                LabelTeamAction.TransferOwnership => $"Labeler ownership was transferred from {caller.Actor.Value} to {change.Target.Value}.",
                _ => null
            };
            LabelAdministrationReceipt receipt = await AuditAdministrationAsync(
                connection: connection, transaction: transaction, administration: team, actor: caller.Actor,
                localIdentity: caller.LocalIdentity, operationId: change.OperationId, action: change.Action.ToString(),
                reason: change.Reason, succeeded: failure is null, token: cancellationToken,
                changeDescription: description is null ? null : $"{description} Changed by {caller.Actor.Value}.",
                targets: [target]).ConfigureAwait(false);
            if (failure is not null)
            {
                return AdminFailure<LabelAdministrationReceipt>(failure);
            }

            await ReconcileAssignmentsAsync(connection, transaction, team, caller, cancellationToken).ConfigureAwait(false);
            await SaveAdministrationReceiptAsync(connection, transaction, receipt, intent, cancellationToken).ConfigureAwait(false);
            return LabelServiceResult<LabelAdministrationReceipt>.Success(receipt);
        }, cancellationToken);
    }

    /// <summary>Changes one administrator alert address without placing it in audit records.</summary>
    public Task<LabelServiceResult<LabelAdministrationReceipt>> SetTeamNotificationEmailAsync(
        LabelAdministrationCaller caller,
        LabelTeamNotificationEmailChange change,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(change);
        LabelAuditTarget target = LabelAuditTarget.Account(change.Target);
        byte[] intent = Intent(
            caller.Actor.Value,
            change.Target.Value,
            change.NotificationEmail ?? string.Empty,
            change.Reason);
        return AdministrationAsync(async (connection, transaction, state) =>
        {
            AdministrationState team = await ReadAdministrationAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            bool allowed = await HasPermissionAsync(
                connection: connection,
                transaction: transaction,
                state: state,
                administration: team,
                caller: caller,
                permission: LabelAdministrationPermission.ManageTeam,
                token: cancellationToken).ConfigureAwait(false);
            if (!allowed)
            {
                await AuditAdministrationAsync(
                    connection: connection,
                    transaction: transaction,
                    administration: team,
                    actor: caller.Actor,
                    localIdentity: caller.LocalIdentity,
                    operationId: change.OperationId,
                    action: "set-team-notification-email",
                    reason: change.Reason,
                    succeeded: false,
                    token: cancellationToken,
                    targets: [target]).ConfigureAwait(false);
                return AdminFailure<LabelAdministrationReceipt>("You must be an active administrator to perform this action.");
            }

            LabelServiceResult<LabelAdministrationReceipt>? original = await AdministrationReceiptAsync(
                connection: connection,
                transaction: transaction,
                operationId: change.OperationId,
                intent: intent,
                token: cancellationToken).ConfigureAwait(false);
            if (original is not null)
            {
                return original;
            }

            if (!team.Members.TryGetValue(change.Target.Value, out AdministrationMember? member) ||
                member is not { Active: true, Removed: false, Role: LabelTeamRole.Administrator })
            {
                await AuditAdministrationAsync(
                    connection: connection,
                    transaction: transaction,
                    administration: team,
                    actor: caller.Actor,
                    localIdentity: caller.LocalIdentity,
                    operationId: change.OperationId,
                    action: "set-team-notification-email",
                    reason: change.Reason,
                    succeeded: false,
                    token: cancellationToken,
                    targets: [target]).ConfigureAwait(false);
                return AdminFailure<LabelAdministrationReceipt>("You must be an active administrator to add a policy-alert email address.");
            }

            team.Members[change.Target.Value] = member with { NotificationEmail = change.NotificationEmail };
            LabelAdministrationReceipt receipt = await AuditAdministrationAsync(
                connection: connection,
                transaction: transaction,
                administration: team,
                actor: caller.Actor,
                localIdentity: caller.LocalIdentity,
                operationId: change.OperationId,
                action: "set-team-notification-email",
                reason: change.Reason,
                succeeded: true,
                token: cancellationToken,
                targets: [target]).ConfigureAwait(false);
            await SaveAdministrationReceiptAsync(connection, transaction, receipt, intent, cancellationToken).ConfigureAwait(false);
            return LabelServiceResult<LabelAdministrationReceipt>.Success(receipt);
        }, cancellationToken);
    }

    /// <summary>Applies a bounded team change after all invariant checks, leaving denied state unchanged.</summary>
    private static string? ApplyTeamChange(AdministrationState team, LabelTeamChange change, Did actor)
    {
        string did = change.Target.Value;
        team.Members.TryGetValue(did, out AdministrationMember? member);
        if (actor.Value != team.OwnerDid && change.Action == LabelTeamAction.BindLocal &&
            team.Bindings.TryGetValue(change.Credential!, out AdministrationBinding? existingBinding) &&
            existingBinding.Did == team.OwnerDid)
        {
            return "Only the labeler owner can change their own access credentials.";
        }

        if (change.Action == LabelTeamAction.Enroll)
        {
            if (member is { Removed: false } || member is null && team.Members.Count >= 1000)
            {
                return "This member already exists, or the team has reached its member limit.";
            }

            team.Members[did] = new(change.Role, true, false, checked((member?.Generation ?? 0) + 1));
            return null;
        }

        if (member is null || member.Removed)
        {
            return "This account is not a team member.";
        }

        if (change.Action == LabelTeamAction.TransferOwnership)
        {
            if (team.OwnerDid != actor.Value)
            {
                return "Only the current owner can transfer labeler ownership.";
            }

            if (did == team.OwnerDid || member is not { Active: true, Role: LabelTeamRole.Administrator })
            {
                return "Choose another active administrator as the new owner.";
            }

            team.OwnerDid = did;
            return null;
        }

        if (did == team.OwnerDid)
        {
            if (change.Action is LabelTeamAction.Suspend or LabelTeamAction.Remove ||
                change.Action == LabelTeamAction.SetRole && change.Role != LabelTeamRole.Administrator)
            {
                return "The labeler owner cannot be removed, suspended or demoted. Transfer ownership first.";
            }

            if (actor.Value != team.OwnerDid &&
                change.Action is LabelTeamAction.SetRole or LabelTeamAction.Reinstate or LabelTeamAction.BindLocal or LabelTeamAction.RevokeLocal)
            {
                return "Only the labeler owner can change their own access credentials.";
            }
        }

        bool losesAdmin = member is { Active: true, Role: LabelTeamRole.Administrator } &&
            (change.Action is LabelTeamAction.Suspend or LabelTeamAction.Remove ||
             change.Action == LabelTeamAction.SetRole && change.Role != LabelTeamRole.Administrator);
        if (losesAdmin && team.Members.Values.Count(entry => entry is { Active: true, Removed: false, Role: LabelTeamRole.Administrator }) == 1)
        {
            return "You cannot remove, suspend or reduce the permissions of the last active administrator.";
        }

        if (change.Action == LabelTeamAction.BindLocal)
        {
            if (!member.Active || team.Bindings.Count >= 1000 && !team.Bindings.ContainsKey(change.Credential!))
            {
                return "Choose an active member. The service must also have room for another local-account link.";
            }

            team.Bindings[change.Credential!] = new(did, Guid.NewGuid().ToString("N"));
        }
        else if (change.Action == LabelTeamAction.RevokeLocal)
        {
            if (!team.Bindings.TryGetValue(change.Credential!, out AdministrationBinding? binding) || binding.Did != did)
            {
                return "This local-account link belongs to a different member.";
            }

            team.Bindings.Remove(change.Credential!);
        }
        else
        {
            team.Members[did] = member with
            {
                Role = change.Action == LabelTeamAction.SetRole ? change.Role : member.Role,
                Active = change.Action switch
                {
                    LabelTeamAction.Suspend or LabelTeamAction.Remove => false,
                    LabelTeamAction.Reinstate => true,
                    _ => member.Active
                },
                Removed = change.Action == LabelTeamAction.Remove,
                NotificationEmail = change.Action == LabelTeamAction.Remove ? null : member.NotificationEmail,
                Generation = checked(member.Generation + 1)
            };
            if (change.Action is LabelTeamAction.Suspend or LabelTeamAction.Remove)
            {
                foreach (string local in team.Bindings.Where(entry => entry.Value.Did == did).Select(entry => entry.Key).ToArray())
                {
                    team.Bindings.Remove(local);
                }
            }
        }

        return null;
    }

    public Task<LabelServiceResult<IReadOnlyList<LabelTeamMember>>> GetTeamAsync(
        LabelAdministrationCaller caller,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return AdministrationAsync<IReadOnlyList<LabelTeamMember>>(async (connection, transaction, state) =>
        {
            AdministrationState team = await ReadAdministrationAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            bool allowed = await HasPermissionAsync(
                connection: connection, transaction: transaction, state: state, administration: team,
                caller: caller, permission: LabelAdministrationPermission.Inspect, token: cancellationToken).ConfigureAwait(false);
            bool canManageTeam = allowed && await HasPermissionAsync(
                connection: connection,
                transaction: transaction,
                state: state,
                administration: team,
                caller: caller,
                permission: LabelAdministrationPermission.ManageTeam,
                token: cancellationToken).ConfigureAwait(false);
            if (!allowed)
            {
                await AuditAdministrationAsync(
                    connection: connection, transaction: transaction, administration: team, actor: caller.Actor,
                    localIdentity: caller.LocalIdentity, operationId: string.Empty, action: "team-read",
                    reason: "Inspect team.", succeeded: false, token: cancellationToken).ConfigureAwait(false);
            }
            if (allowed)
            {
                await ReconcileAssignmentsAsync(connection, transaction, team, caller, cancellationToken).ConfigureAwait(false);
            }
            return allowed ? LabelServiceResult<IReadOnlyList<LabelTeamMember>>.Success(
                [.. team.Members.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry =>
                    new LabelTeamMember(new(entry.Key), entry.Value.Role, entry.Value.Active, entry.Value.Removed)
                    {
                        NotificationEmail = canManageTeam ? entry.Value.NotificationEmail : null
                    })])
                : AdminFailure<IReadOnlyList<LabelTeamMember>>("Your current team permissions do not allow you to view this information.");
        }, cancellationToken);
    }

    public Task<LabelServiceResult<IReadOnlyList<LabelAdministrationReceipt>>> GetAdministrationAuditAsync(
        LabelAdministrationCaller caller,
        long afterSequence = 0,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentOutOfRangeException.ThrowIfNegative(afterSequence);
        Limit(limit);
        return AdministrationAsync<IReadOnlyList<LabelAdministrationReceipt>>(async (connection, transaction, state) =>
        {
            AdministrationState team = await ReadAdministrationAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            bool allowed = await HasPermissionAsync(
                connection: connection, transaction: transaction, state: state, administration: team,
                caller: caller, permission: LabelAdministrationPermission.Inspect, token: cancellationToken).ConfigureAwait(false);
            if (!allowed)
            {
                await AuditAdministrationAsync(
                    connection: connection, transaction: transaction, administration: team, actor: caller.Actor,
                    localIdentity: caller.LocalIdentity, operationId: string.Empty, action: "audit-read",
                    reason: "Inspect audit.", succeeded: false, token: cancellationToken).ConfigureAwait(false);
                return AdminFailure<IReadOnlyList<LabelAdministrationReceipt>>("Your current team permissions do not allow you to view this information.");
            }

            DbCommand command = Command(
                connection: connection, transaction: transaction,
                sql: "SELECT payload FROM label_admin_audit WHERE seq>@after ORDER BY seq LIMIT @limit",
                ("@after", afterSequence), ("@limit", limit));
            await using ConfiguredAsyncDisposable commandDisposal = command.ConfigureAwait(false);
            DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using ConfiguredAsyncDisposable readerDisposal = reader.ConfigureAwait(false);
            List<LabelAdministrationReceipt> page = [];
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                AdministrationAudit audit = JsonSerializer.Deserialize((byte[])reader.GetValue(0), AdministrationJsonContext.Default.AdministrationAudit)
                    ?? throw new InvalidDataException("The administrative audit is null.");
                page.Add(audit.ToReceipt());
            }

            return LabelServiceResult<IReadOnlyList<LabelAdministrationReceipt>>.Success(page);
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<LabelServiceResult<LabelRemoteAdministrationStatus>> GetRemoteAdministrationStatusAsync(
        LabelAdministrationCaller caller,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return AdministrationAsync<LabelRemoteAdministrationStatus>(async (connection, transaction, state) =>
        {
            AdministrationState team = await ReadAdministrationAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            // Issuers lack Inspect but the WebUiControlled issuance gate must still read the switch for them.
            if (await ActiveCallerAsync(
                connection: connection,
                transaction: transaction,
                state: state,
                administration: team,
                caller: caller,
                token: cancellationToken).ConfigureAwait(false) is not { } member ||
                !(Grants(member.Role, LabelAdministrationPermission.Inspect) || Grants(member.Role, LabelAdministrationPermission.Issue)))
            {
                return LabelServiceResult<LabelRemoteAdministrationStatus>.Failure(new(
                    code: LabelServiceErrorCode.Unauthorized,
                    message: "Your current team permissions do not allow you to view this information."));
            }

            if (team.OwnerDid is null && await ResolveOwnerDidAsync(connection, transaction, team, cancellationToken).ConfigureAwait(false) is not null)
            {
                await SaveAdministrationAsync(connection, transaction, team, cancellationToken).ConfigureAwait(false);
            }

            return LabelServiceResult<LabelRemoteAdministrationStatus>.Success(new(
                team.RemoteAdministrationEnabled,
                team.OwnerDid == caller.Actor.Value));
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<LabelServiceResult<LabelAdministrationReceipt>> SetRemoteAdministrationEnabledAsync(
        LabelAdministrationCaller caller,
        string operationId,
        bool enabled,
        string reason,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        LabelInput.ValidateText(operationId, nameof(operationId), 256);
        LabelInput.ValidateText(reason, nameof(reason), 4096);
        byte[] intent = Intent("remote-administration", enabled ? "enabled" : "disabled", reason);
        return AdministrationAsync(async (connection, transaction, state) =>
        {
            AdministrationState team = await ReadAdministrationAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            bool administrator = await HasPermissionAsync(
                connection: connection,
                transaction: transaction,
                state: state,
                administration: team,
                caller: caller,
                permission: LabelAdministrationPermission.ManageTeam,
                token: cancellationToken).ConfigureAwait(false);
            string? ownerDid = await ResolveOwnerDidAsync(connection, transaction, team, cancellationToken).ConfigureAwait(false);
            if (!administrator || ownerDid != caller.Actor.Value)
            {
                await AuditAdministrationAsync(
                    connection: connection,
                    transaction: transaction,
                    administration: team,
                    actor: caller.Actor,
                    localIdentity: caller.LocalIdentity,
                    operationId: operationId,
                    action: enabled ? "remote-administration-enable" : "remote-administration-disable",
                    reason: "Owner-only remote administration change denied.",
                    succeeded: false,
                    token: cancellationToken).ConfigureAwait(false);
                return AdminFailure<LabelAdministrationReceipt>("Only the current labeler owner can change remote administration.");
            }

            LabelServiceResult<LabelAdministrationReceipt>? original = await AdministrationReceiptAsync(
                connection: connection,
                transaction: transaction,
                operationId: operationId,
                intent: intent,
                token: cancellationToken).ConfigureAwait(false);
            if (original is not null)
            {
                return original;
            }

            team.OwnerDid = ownerDid;
            bool changed = team.RemoteAdministrationEnabled != enabled;
            team.RemoteAdministrationEnabled = enabled;
            string accessState = enabled ? "enabled" : "disabled";
            LabelAdministrationReceipt receipt = await AuditAdministrationAsync(
                connection: connection,
                transaction: transaction,
                administration: team,
                actor: caller.Actor,
                localIdentity: caller.LocalIdentity,
                operationId: operationId,
                action: enabled ? "remote-administration-enabled" : "remote-administration-disabled",
                reason: reason,
                succeeded: true,
                token: cancellationToken,
                changeDescription: changed
                    ? $"Remote administration and label issuance were {accessState} by {caller.Actor.Value}."
                    : null).ConfigureAwait(false);
            await SaveAdministrationReceiptAsync(connection, transaction, receipt, intent, cancellationToken).ConfigureAwait(false);
            return LabelServiceResult<LabelAdministrationReceipt>.Success(receipt);
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<LabelServiceResult<LabelAdministrationReceipt>> SetStreamStartAsync(
        LabelAdministrationCaller caller,
        string operationId,
        long firstSequence,
        string reason,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        LabelInput.ValidateText(operationId, nameof(operationId), 256);
        LabelInput.ValidateText(reason, nameof(reason), 4096);
        ArgumentOutOfRangeException.ThrowIfLessThan(firstSequence, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(firstSequence, ILabelAdministrationStore.MaximumStreamStart);
        byte[] intent = Intent("stream-start", firstSequence.ToString(CultureInfo.InvariantCulture), reason);
        return AdministrationAsync(async (connection, transaction, state) =>
        {
            AdministrationState team = await ReadAdministrationAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            if (!await HasPermissionAsync(
                connection: connection,
                transaction: transaction,
                state: state,
                administration: team,
                caller: caller,
                permission: LabelAdministrationPermission.Maintain,
                token: cancellationToken).ConfigureAwait(false))
            {
                await AuditAdministrationAsync(
                    connection: connection,
                    transaction: transaction,
                    administration: team,
                    actor: caller.Actor,
                    localIdentity: caller.LocalIdentity,
                    operationId: operationId,
                    action: "stream-start",
                    reason: "Stream start change denied.",
                    succeeded: false,
                    token: cancellationToken).ConfigureAwait(false);
                return AdminFailure<LabelAdministrationReceipt>("Only an administrator can change where the label stream starts.");
            }

            LabelServiceResult<LabelAdministrationReceipt>? original = await AdministrationReceiptAsync(
                connection: connection,
                transaction: transaction,
                operationId: operationId,
                intent: intent,
                token: cancellationToken).ConfigureAwait(false);
            if (original is not null)
            {
                return original;
            }

            if (state.Phase != LabelerLifecyclePhase.Active)
            {
                return StreamStartFailure("The label stream start can only be changed while the labeler is active.");
            }

            // Like label issuance, the stream can't change while signing-key maintenance is in progress.
            if ((await ReadMaintenanceAsync(connection, transaction, cancellationToken).ConfigureAwait(false)).IsActive)
            {
                return StreamStartFailure("The label stream start can't be changed during signing-key maintenance.");
            }

            if (state.IssuedThrough != state.PublishedThrough
                || state.ReplayFloor != state.IssuedThrough
                || Integer(await ScalarAsync(
                    connection: connection,
                    transaction: transaction,
                    sql: "SELECT COUNT(*) FROM label_issuer_entries",
                    token: cancellationToken).ConfigureAwait(false)) != 0)
            {
                return StreamStartFailure(
                    "The label stream start can only be changed before the first label is issued.");
            }

            if (firstSequence <= checked(state.IssuedThrough + 1))
            {
                return StreamStartFailure(string.Create(
                    CultureInfo.InvariantCulture,
                    $"The label stream already starts at {state.IssuedThrough + 1}. The start can only move forward."));
            }

            long through = firstSequence - 1;
            await SaveAsync(
                connection: connection,
                transaction: transaction,
                state: state with
                {
                    Revision = checked(state.Revision + 1),
                    IssuedThrough = through,
                    PublishedThrough = through,
                    ReplayFloor = through
                },
                token: cancellationToken).ConfigureAwait(false);
            LabelAdministrationReceipt receipt = await AuditAdministrationAsync(
                connection: connection,
                transaction: transaction,
                administration: team,
                actor: caller.Actor,
                localIdentity: caller.LocalIdentity,
                operationId: operationId,
                action: "stream-start",
                reason: reason,
                succeeded: true,
                token: cancellationToken,
                changeDescription: string.Create(
                    CultureInfo.InvariantCulture,
                    $"The label stream was set to start at {firstSequence} (previously {state.IssuedThrough + 1}) by {caller.Actor.Value}.")).ConfigureAwait(false);
            await SaveAdministrationReceiptAsync(connection, transaction, receipt, intent, cancellationToken).ConfigureAwait(false);
            return LabelServiceResult<LabelAdministrationReceipt>.Success(receipt);
        }, cancellationToken);
    }

    /// <summary>Returns a stream start refusal that tells the caller why the stream can't be moved.</summary>
    private static LabelServiceResult<LabelAdministrationReceipt> StreamStartFailure(string message) =>
        LabelServiceResult<LabelAdministrationReceipt>.Failure(new(code: LabelServiceErrorCode.InvalidStreamStart, message: message));

    /// <summary>Recovers the owner for installations whose team aggregate predates explicit owner storage.</summary>
    private static async Task<string?> ResolveOwnerDidAsync(
        DbConnection connection,
        DbTransaction transaction,
        AdministrationState administration,
        CancellationToken token)
    {
        if (administration.OwnerDid is not null)
        {
            return administration.OwnerDid;
        }

        long after = 0;
        while (true)
        {
            DbCommand command = Command(
                connection: connection,
                transaction: transaction,
                sql: "SELECT seq,payload FROM label_admin_audit WHERE seq>@after ORDER BY seq LIMIT 100",
                ("@after", after));
            await using ConfiguredAsyncDisposable commandDisposal = command.ConfigureAwait(false);
            DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
            await using ConfiguredAsyncDisposable readerDisposal = reader.ConfigureAwait(false);
            int count = 0;
            while (await reader.ReadAsync(token).ConfigureAwait(false))
            {
                after = reader.GetInt64(0);
                count++;
                AdministrationAudit audit = JsonSerializer.Deserialize(
                    (byte[])reader.GetValue(1), AdministrationJsonContext.Default.AdministrationAudit)
                    ?? throw new InvalidDataException("The administration audit event is null.");
                if (audit is { Action: "bootstrap", Succeeded: true, Actor: not null })
                {
                    administration.OwnerDid = audit.Actor;
                    return administration.OwnerDid;
                }
            }

            if (count < 100)
            {
                break;
            }
        }

        return administration.OwnerDid;
    }

    /// <summary>Encodes length-delimited primitive intent without culture-sensitive representations.</summary>
    private static byte[] Intent(params string[] values) =>
        JsonSerializer.SerializeToUtf8Bytes(values, AdministrationJsonContext.Default.StringArray);

    /// <summary>Returns an explicit denial without exposing identity or token diagnostics.</summary>
    private static LabelServiceResult<T> AdminFailure<T>(string message) where T : class =>
        LabelServiceResult<T>.Failure(new(code: LabelServiceErrorCode.Unauthorized, message: message));
}
