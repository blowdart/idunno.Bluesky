// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.Bluesky.Labeler.Moderation;
using idunno.Bluesky.Labeler.Storage;

namespace idunno.Bluesky.Labeler.Administration;

/// <summary>Reads counted, globally ordered administrative tables under the same live authority as other inspections.</summary>
internal interface ILabelTableStore
{
    /// <summary>Reads only the authenticated caller's private media display preferences.</summary>
    Task<LabelServiceResult<LabelMediaPreferences>> ReadMediaPreferencesAsync(
        LabelAdministrationCaller caller,
        CancellationToken cancellationToken);

    /// <summary>Updates only the authenticated caller's private media display preferences.</summary>
    Task<LabelServiceResult<LabelMediaPreferences>> SaveMediaPreferencesAsync(
        LabelAdministrationCaller caller,
        LabelMediaPreferences preferences,
        CancellationToken cancellationToken);

    /// <summary>Deletes an unpublished draft under live policy authority while retaining immutable history and retry receipts.</summary>
    Task<LabelServiceResult<LabelPolicyDefinition>> DeletePolicyDraftAsync(
        LabelAdministrationCaller caller,
        string operationId,
        string version,
        string reason,
        CancellationToken cancellationToken);

    /// <summary>Records an authorized export start and captures its exclusive audit-event cutoff in the same transaction.</summary>
    Task<LabelServiceResult<LabelAdministrationReceipt>> BeginAuditExportAsync(
        LabelAdministrationCaller caller,
        LabelTableQuery query,
        CancellationToken cancellationToken);

    /// <summary>Reads one sequence-bounded export page without recounting the remaining trail.</summary>
    Task<LabelServiceResult<IReadOnlyList<LabelAdministrationReceipt>>> ReadAuditExportPageAsync(
        LabelAdministrationCaller caller,
        LabelTableQuery query,
        CancellationToken cancellationToken);

    /// <summary>Reads active labels for a manual target across record versions, including retired policy values.</summary>
    Task<LabelServiceResult<StoredLabel[]>> ReadTargetLabelsAsync(
        LabelAdministrationCaller caller,
        LabelTarget target,
        CancellationToken cancellationToken);
    /// <summary>Reads all active version labels and their common store revision under live inspection authority.</summary>
    /// <param name="caller">The authenticated caller.</param>
    /// <param name="target">The account or record target.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <param name="permission">The permission to authorize; issuers use <see cref="LabelAdministrationPermission.Issue"/>.</param>
    Task<LabelServiceResult<LabelTargetLabelsSnapshot>> ReadTargetLabelsSnapshotAsync(
        LabelAdministrationCaller caller,
        LabelTarget target,
        CancellationToken cancellationToken,
        LabelAdministrationPermission permission = LabelAdministrationPermission.Inspect);
    /// <summary>Reads the caller's current role without auditing, so a transport can choose which permission to authorize.</summary>
    Task<LabelServiceResult<LabelTeamRoleView>> ReadCallerRoleAsync(
        LabelAdministrationCaller caller,
        CancellationToken cancellationToken);
    /// <summary>Reads a newest-first, bounded page of case events and its original report submissions.</summary>
    Task<LabelServiceResult<LabelCaseActivityPage>> ReadCaseActivityAsync(
        LabelAdministrationCaller caller,
        long caseId,
        long page,
        CancellationToken cancellationToken);
    /// <summary>Reads all active exact-version labels, including values removed from the current declaration.</summary>
    Task<LabelServiceResult<StoredLabel[]>> ReadSubjectLabelsAsync(
        LabelAdministrationCaller caller,
        LabelReportSubject subject,
        CancellationToken cancellationToken);
    /// <summary>Reads open workflow totals under live inspection authority in one transaction.</summary>
    Task<LabelServiceResult<LabelNavigationCounts>> ReadNavigationCountsAsync(
        LabelAdministrationCaller caller,
        CancellationToken cancellationToken);
    /// <summary>Counts and reads one page within a single provider transaction, never loading an entire table into the UI.</summary>
    Task<LabelServiceResult<LabelTablePage>> ReadTableAsync(
        LabelAdministrationCaller caller,
        LabelTableQuery query,
        CancellationToken cancellationToken);
}

/// <summary>Defines composable personal display filters, without changing label or moderation state.</summary>
[Flags]
internal enum LabelMediaFilter
{
    None = 0,
    Blur = 1,
    Grayscale = 2,
    Translucent = 4
}

/// <summary>Retains the five built-in media label preferences; existing members keep the previous blur-only behavior.</summary>
internal sealed record LabelMediaPreferences(
    LabelMediaFilter GraphicMedia = LabelMediaFilter.Blur,
    LabelMediaFilter Porn = LabelMediaFilter.Blur,
    LabelMediaFilter Nudity = LabelMediaFilter.Blur,
    LabelMediaFilter Sexual = LabelMediaFilter.Blur,
    LabelMediaFilter SelfHarm = LabelMediaFilter.Blur)
{
    /// <summary>Selects a known label's filters, retaining blur for nonconfigurable content warnings.</summary>
    internal LabelMediaFilter ForLabel(string label) => label switch
    {
        "graphic-media" => GraphicMedia,
        "porn" => Porn,
        "nudity" => Nudity,
        "sexual" => Sexual,
        "self-harm" => SelfHarm,
        _ => LabelMediaFilter.Blur
    };

    /// <summary>Rejects bits that do not identify a supported display filter.</summary>
    internal void Validate()
    {
        if ((GraphicMedia | Porn | Nudity | Sexual | SelfHarm) is < LabelMediaFilter.None or > (LabelMediaFilter)7)
        {
            throw new ArgumentOutOfRangeException(nameof(GraphicMedia), "Only blur, grayscale and translucent filters are supported.");
        }
    }
}

/// <summary>Identifies the authorized dataset being inspected.</summary>
internal enum LabelTableKind
{
    Cases,
    Reports,
    PendingReports,
    Appeals,
    Audit,
    Team
}

/// <summary>Defines the fixed, parameter-independent set of sortable table fields.</summary>
internal enum LabelTableSort
{
    Number,
    Received,
    Subject,
    Actor,
    Role,
    Status,
    Action,
    Outcome,
    Case,
    Assignee
}

/// <summary>Retains validated sorting, paging and workflow filters without accepting SQL expressions.</summary>
internal sealed record LabelTableQuery(
    LabelTableKind Kind,
    long Page = 1,
    LabelTableSort Sort = LabelTableSort.Received,
    bool Ascending = false,
    LabelCaseWorkflow Queue = LabelCaseWorkflow.Unresolved,
    LabelAppealStatus? AppealStatus = null,
    bool? ReportHandled = null,
    string? AuditActor = null,
    bool? AuditSucceeded = null,
    DateTimeOffset? AuditFrom = null,
    DateTimeOffset? AuditTo = null,
    long AuditAfterSequence = 0,
    long? AuditThroughSequence = null,
    string? TeamMember = null,
    LabelCaseWorkflow? Workflow = null,
    string? AuditTarget = null,
    bool AuditIncludeRecords = false,
    bool AuditUnchanged = false,
    string? AuditRequestedTarget = null,
    string? AuditOperation = null,
    bool AuditExcludeViews = false)
{
    internal const int PageSize = 16;

    /// <summary>Gets the longest target filter accepted, matching the largest stored label subject.</summary>
    internal const int MaximumAuditTargetLength = 8192;

    /// <summary>Gets the longest tracking ID filter accepted, matching the longest operation ID callers may supply.</summary>
    internal const int MaximumAuditOperationLength = 256;

    /// <summary>Gets the sortable columns supported by this dataset.</summary>
    internal LabelTableSort[] Columns => Kind switch
    {
        LabelTableKind.Cases => [LabelTableSort.Number, LabelTableSort.Subject, LabelTableSort.Received, LabelTableSort.Status, LabelTableSort.Assignee],
        LabelTableKind.Reports => [LabelTableSort.Number, LabelTableSort.Case, LabelTableSort.Subject, LabelTableSort.Received, LabelTableSort.Status],
        LabelTableKind.PendingReports => [LabelTableSort.Number, LabelTableSort.Subject, LabelTableSort.Received, LabelTableSort.Status],
        LabelTableKind.Appeals => [LabelTableSort.Number, LabelTableSort.Case, LabelTableSort.Subject, LabelTableSort.Actor, LabelTableSort.Received, LabelTableSort.Status],
        LabelTableKind.Audit => [LabelTableSort.Number, LabelTableSort.Received, LabelTableSort.Actor, LabelTableSort.Action, LabelTableSort.Outcome],
        LabelTableKind.Team => [LabelTableSort.Subject, LabelTableSort.Role, LabelTableSort.Status],
        _ => []
    };

    /// <summary>Rejects unsupported fields, malformed filters and invalid page numbers before storage access.</summary>
    internal void Validate()
    {
        if (Page <= 0 || !Columns.Contains(Sort) || !Enum.IsDefined(Queue) ||
            Workflow is { } workflow && workflow is not (LabelCaseWorkflow.Unresolved or LabelCaseWorkflow.InReview or LabelCaseWorkflow.Escalated or LabelCaseWorkflow.Resolved or LabelCaseWorkflow.All) ||
            AuditActor is { Length: > 2048 } ||
            AuditTarget is { Length: 0 or > MaximumAuditTargetLength } ||
            AuditRequestedTarget is { Length: 0 or > MaximumAuditTargetLength } ||
            AuditOperation is { Length: 0 or > MaximumAuditOperationLength } ||
            AuditIncludeRecords && AuditTarget is null && AuditRequestedTarget is null ||
            AuditUnchanged && AuditSucceeded is not null ||
            TeamMember is not null && !idunno.AtProto.Did.TryParse(TeamMember, out _) ||
            AuditAfterSequence < 0 || AuditThroughSequence is < 0 ||
            AuditFrom is { } from && AuditTo is { } to && from > to ||
            AppealStatus is { } status && !Enum.IsDefined(status))
        {
            throw new ArgumentException("Choose a valid page, sort column and filter.");
        }
    }
}

/// <summary>Contains one bounded page and a count from the same authorized database snapshot.</summary>
internal sealed record LabelTablePage(
    long Total,
    long Page,
    IReadOnlyList<LabelModerationCase>? Cases = null,
    IReadOnlyList<LabelModerationReport>? Reports = null,
    IReadOnlyList<LabelAppeal>? Appeals = null,
    IReadOnlyList<LabelAdministrationReceipt>? Audit = null,
    IReadOnlyList<LabelTeamMember>? Team = null,
    IReadOnlyList<LabelAuthorReportSummary>? AuthorSummaries = null,
    IReadOnlyList<long>? PendingAppealCaseIds = null,
    IReadOnlyList<LabelPendingModerationReport>? PendingReports = null,
    IReadOnlyList<long>? EscalatedCaseIds = null);

/// <summary>Contains a confidential report retained without a case because of policy verification, scope or a reporter mute.</summary>
internal sealed record LabelPendingModerationReport(
    long Id,
    LabelReportSubmission Submission,
    idunno.AtProto.Did ReportedBy,
    DateTimeOffset CreatedAt,
    bool PendingVerification,
    string? PolicyVersion,
    DateTimeOffset? ProcessedAt,
    string? ResolutionReason,
    bool ReporterMuted = false);

/// <summary>Contains live unresolved-case, unhandled-report and pending-appeal totals.</summary>
internal sealed record LabelNavigationCounts(long Cases, long Reports, long Appeals);

/// <summary>Contains the caller's current, credential-checked team role.</summary>
internal sealed record LabelTeamRoleView(LabelTeamRole Role);

/// <summary>Contains one chronological case event or report, with original decision provenance when applicable.</summary>
internal sealed record LabelCaseActivity(LabelCaseReceipt? Event = null, LabelModerationReport? Report = null, LabelCaseDecisionReceipt? Decision = null);

/// <summary>Contains a counted page of case and report activity, without claiming to include independent manual labeling.</summary>
internal sealed record LabelCaseActivityPage(long Page, long Total, IReadOnlyList<LabelCaseActivity> Entries);

/// <summary>Contains issuer-local all-time report volume, counting record URIs independently of their reported CIDs.</summary>
internal sealed record LabelAuthorReportSummary(string Did, long Reports, long Records, IReadOnlyDictionary<string, long> ReportKinds);
