// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

using idunno.Bluesky.Labeler.Administration;

namespace idunno.Bluesky.Labeler.Storage;

/// <summary>Persists the bounded team aggregate under the existing issuer lock.</summary>
internal sealed class AdministrationState
{
    public bool Bootstrapped { get; set; }
    public string? OwnerDid { get; set; }
    public long Sequence { get; set; }
    /// <summary>Gets or sets the latest audit sequence at which boundary-denial retention removed history.</summary>
    public long DenialRetentionSequence { get; set; }
    public bool RemoteAdministrationEnabled { get; set; }
    public Dictionary<string, AdministrationMember> Members { get; set; } = [with(StringComparer.Ordinal)];
    public Dictionary<string, AdministrationBinding> Bindings { get; set; } = [with(StringComparer.Ordinal)];
    public bool PolicyVerificationFailureActive { get; set; }
    public PolicyFailureAlert? PendingPolicyAlert { get; set; }
    public long ChangeNotificationThrough { get; set; }
    public bool NotificationsInitialized { get; set; }
    public AdministrationChangeAlert? PendingChangeAlert { get; set; }
}

/// <summary>Retains generation tombstones so re-enrollment cannot revive old credentials.</summary>
internal sealed record AdministrationMember(
    LabelTeamRole Role,
    bool Active,
    bool Removed,
    long Generation,
    string? NotificationEmail = null,
    LabelMediaPreferences? MediaPreferences = null);

/// <summary>Identifies an explicit OS delegation and its unique binding generation.</summary>
internal sealed record AdministrationBinding(string Did, string Credential);

/// <summary>Retains one coalesced policy-verification alert and its recoverable SMTP lease.</summary>
internal sealed record PolicyFailureAlert(
    string Id,
    string Category,
    DateTimeOffset OccurredAt,
    string? LeaseId = null,
    DateTimeOffset? LeaseUntil = null);

/// <summary>Retains one audit-backed change notification and its recoverable SMTP lease.</summary>
internal sealed record AdministrationChangeAlert(
    long Sequence,
    string Description,
    DateTimeOffset OccurredAt,
    string? LeaseId = null,
    DateTimeOffset? LeaseUntil = null);

/// <summary>Stores audit metadata without serializing authentication secrets or public DID internals.</summary>
internal sealed record AdministrationAudit(
    long Sequence,
    string OperationId,
    string? Actor,
    string? LocalIdentity,
    string Action,
    string Reason,
    bool Succeeded)
{
    /// <summary>Gets the audited action, with legacy permission-check names read as their current <c>Check</c> names.</summary>
    /// <remarks><para>Permission checks were once recorded under the bare permission name, such as <c>Moderate</c>. Only
    /// permission checks ever used those names, so they are mapped when read and stored events are never rewritten.</para></remarks>
    public string Action { get; init; } = Action is "Inspect" or "Moderate" or "ManageTeam" or "Maintain" or "ManagePolicy"
        ? Action + "Check"
        : Action;

    /// <summary>Gets the original database timestamp, absent from legacy persisted events.</summary>
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>Gets the credential-free change description, present only for eligible notification events.</summary>
    public string? ChangeDescription { get; init; }

    /// <summary>Gets the denial-retention fence captured when an export starts.</summary>
    public long DenialRetentionSequence { get; init; }

    /// <summary>Gets the single account or record target when the event records one.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Target { get; init; }

    /// <summary>Gets the record version of the single target, when pinned.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetCid { get; init; }

    /// <summary>Gets a value that indicates whether the single target is the caller's unresolved input.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TargetRequested { get; init; }

    /// <summary>Gets the label value of the single target.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LabelValue { get; init; }

    /// <summary>Gets whether a single-target event appended a label, absent when the outcome was not recorded.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Changed { get; init; }

    /// <summary>Gets the label sequence the single-target event created or matched.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? LabelSequence { get; init; }

    /// <summary>Gets the number of labels a batch event recorded in <c>label_audit_targets</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TargetCount { get; init; }

    /// <summary>Gets the first label sequence a batch event appended.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? FirstLabelSequence { get; init; }

    /// <summary>Gets the last label sequence a batch event appended.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? LastLabelSequence { get; init; }

    /// <summary>Gets the policy version a policy event concerned.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PolicyVersion { get; init; }

    /// <summary>Gets the identifier of the label operation that recorded the event, absent when none was recorded.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Invocation { get; init; }

    internal LabelAdministrationReceipt ToReceipt() => new(
        Sequence,
        OperationId,
        Actor is null ? null : new(Actor),
        LocalIdentity,
        Action,
        Reason,
        Succeeded)
    {
        CreatedAt = CreatedAt,
        Target = Target,
        TargetCid = TargetCid,
        TargetRequested = TargetRequested,
        LabelValue = LabelValue,
        Changed = Changed,
        LabelSequence = LabelSequence,
        TargetCount = TargetCount,
        FirstLabelSequence = FirstLabelSequence,
        LastLabelSequence = LastLabelSequence,
        PolicyVersion = PolicyVersion,
        Invocation = Invocation
    };
}

/// <summary>Supplies trimming-safe metadata for the provider's administration formats.</summary>
[JsonSerializable(typeof(AdministrationState))]
[JsonSerializable(typeof(AdministrationAudit))]
[JsonSerializable(typeof(PolicyFailureAlert))]
[JsonSerializable(typeof(AdministrationChangeAlert))]
[JsonSerializable(typeof(string[]))]
internal sealed partial class AdministrationJsonContext : JsonSerializerContext;
