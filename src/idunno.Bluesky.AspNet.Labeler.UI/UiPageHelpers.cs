// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Globalization;
using System.Text;
using System.Text.Json;

using idunno.AtProto;
using idunno.Bluesky.Labeler.Administration;

using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;

namespace idunno.Bluesky.AspNet.Labeler.UI;

/// <summary>Shares bounded dispatch, feedback and source-generated response projection across pages.</summary>
internal static class UiPageHelpers
{
    /// <summary>Invokes the common dispatcher and stores a safe user-facing outcome.</summary>
    internal static async Task<AdministrationResponse> DispatchAsync(
        PageModel page,
        AdministrationCommand command)
    {
        if (!string.IsNullOrEmpty(command.OperationId))
        {
            page.ViewData["OperationId"] = command.OperationId;
        }

        AdministrationResponse response = await page.HttpContext.RequestServices
            .GetRequiredService<LabelerUiAdministration>()
            .DispatchAsync(page.User, command, page.HttpContext.RequestAborted).ConfigureAwait(false);
        if (!response.Succeeded)
        {
            page.ViewData["Error"] = response.Message ?? response.Error ?? "The request did not complete.";
        }
        else if (ShouldShowOperationCompletion(command.Method, response.OperationId))
        {
            page.ViewData["Status"] = $"Operation {response.OperationId} completed.";
        }

        await WarmIdentitiesAsync(page, response).ConfigureAwait(false);
        return response;
    }

    /// <summary>Excludes inspections whose response may contain an ID belonging to retained state.</summary>
    internal static bool ShouldShowOperationCompletion(string method, string? operationId) =>
        !string.IsNullOrWhiteSpace(operationId) &&
        method is not ("getTeam" or "getAudit" or "getAuditTargets" or "getOperation" or "getPublicationState" or
            "getMaintenanceState" or "getRetirementState" or "getCase" or "getCaseActivity" or
            "getCaseLabels" or "getReports" or "getReport" or "getAppeals" or "getAppeal" or
            "getManualLabelChoices" or "searchModeration" or "getPolicy" or "getPolicyHistory" or
            "getPolicyVersion" or "getPolicyVersions" or "getMutes");

    /// <summary>Names administrative actions without hiding their original identifiers from callers.</summary>
    internal static string FormatAuditAction(string? action)
    {
        string label = AuditActionLabel(action);
        return label.Length == 0 ? label : char.ToUpperInvariant(label[0]) + label[1..];
    }

    /// <summary>Describes an audit event's outcome, distinguishing a created label from one that matched an existing label.</summary>
    /// <param name="entry">One <c>getAudit</c> event.</param>
    /// <returns>The operator-facing outcome; events recorded before outcomes were tracked show only success or failure.</returns>
    internal static string FormatAuditOutcome(JsonElement entry)
    {
        string? action = entry.TryGetProperty("action", out JsonElement actionValue) ? actionValue.GetString() : null;
        if (IsPermissionCheckAction(action))
        {
            return entry.GetProperty("succeeded").GetBoolean() ? "Allowed" : "Denied";
        }

        if (!entry.GetProperty("succeeded").GetBoolean())
        {
            return "Denied/failed";
        }

        long? sequence = OptionalInt64(entry, "labelSequence");
        if (OptionalInt64(entry, "targetCount") is { } count)
        {
            string labels = FormatAuditTargetCount(action, count);
            return (OptionalInt64(entry, "firstLabelSequence"), OptionalInt64(entry, "lastLabelSequence")) switch
            {
                ({ } first, { } last) when first == last => string.Create(CultureInfo.InvariantCulture, $"Created {labels} (#{first})"),
                ({ } first, { } last) => string.Create(CultureInfo.InvariantCulture, $"Created {labels} (#{first}–#{last})"),
                _ when action == "automatic-assignment" => string.Create(CultureInfo.InvariantCulture, $"Assigned {labels}"),
                _ => string.Create(CultureInfo.InvariantCulture, $"Recorded {labels}")
            };
        }

        return (entry.TryGetProperty("changed", out JsonElement changed) ? changed.ValueKind : JsonValueKind.Undefined, sequence) switch
        {
            (JsonValueKind.True, { } created) => string.Create(CultureInfo.InvariantCulture, $"Created label #{created}"),
            (JsonValueKind.False, { } existing) => string.Create(CultureInfo.InvariantCulture, $"Matched existing label #{existing} (no change)"),
            (JsonValueKind.False, null) => "No change: nothing to withdraw",
            _ => "Succeeded"
        };
    }

    /// <summary>Reads an optional numeric property that JSON serialization omits when it is null.</summary>
    private static long? OptionalInt64(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : null;

    /// <summary>Counts the targets a batch audit event recorded, naming them as cases or labels according to the action.</summary>
    /// <param name="action">The audit action identifier.</param>
    /// <param name="count">The number of recorded targets.</param>
    /// <returns>A phrase such as <c>1 label</c> or <c>3 cases</c>.</returns>
    internal static string FormatAuditTargetCount(string? action, long count)
    {
        string noun = action == "automatic-assignment" ? "case" : "label";
        return count == 1 ? $"1 {noun}" : string.Create(CultureInfo.InvariantCulture, $"{count} {noun}s");
    }

    /// <summary>Identifies label decisions, the actions whose missing target means it was not recorded rather than not applicable.</summary>
    internal static bool IsLabelAuditAction(string? action) => action is "Issue" or "Negate";

    /// <summary>Identifies permission-check events, which are recorded under the name of the permission checked.</summary>
    internal static bool IsPermissionCheckAction(string? action) =>
        action is "Inspect" or "Moderate" or "ManageTeam" or "Maintain" or "ManagePolicy";

    /// <summary>Determines whether an audit page keeps every event of each attempt it shows, so permission checks can be grouped.</summary>
    /// <param name="query">The query that produced the page.</param>
    /// <returns><see langword="true"/> when the page is ordered by time or number and no filter can omit an attempt's admission check;
    /// otherwise, <see langword="false"/>.</returns>
    /// <remarks><para>Target and unchanged-label filters omit admission checks, which record no target. Showing only failed events leaves no
    /// decisions to group, while showing only successful events omits denied checks, which end their own attempt anyway. Date, sequence,
    /// actor, tracking ID and view filters keep or drop every event of a caller and tracking ID together, or cut a range at its edges.
    /// Sorting by any other column can interleave events from different times, splitting an attempt across pages.</para></remarks>
    internal static bool IsContiguousAuditPage(LabelTableQuery query) =>
        query is { AuditTarget: null, AuditRequestedTarget: null, AuditUnchanged: false, AuditSucceeded: null or true, Sort: LabelTableSort.Received or LabelTableSort.Number };

    /// <summary>Groups one page of audit events so permission checks appear under the action they guarded.</summary>
    /// <param name="events">The page's <c>getAudit</c> events, in display order.</param>
    /// <param name="contiguous"><see langword="true"/> when, for each caller and tracking ID, the page contains every event between the
    /// first and last shown, as <see cref="IsContiguousAuditPage"/> determines; otherwise, <see langword="false"/> and no checks are collapsed.</param>
    /// <returns>The rows to display, in the original order of their primary events.</returns>
    /// <remarks><para>Only label decisions record their permission checks under a tracking ID. A caller can reuse one tracking ID across
    /// several attempts, such as a denied request, the request that succeeded and later retries that only recover its result, and only
    /// the successful attempt records an <c>Issue</c> or <c>Negate</c> event. So events with the same tracking ID, actor and local identity
    /// are split into attempts in sequence order: each attempt starts with the allowed admission check, which records no target, and a
    /// denied check ends the attempt it belongs to. Allowed <c>Moderate</c> checks are collapsed only under the label decision within
    /// their own attempt.</para>
    /// <para>Attempt boundaries are only known when no event between them is missing. A target filter omits admission checks, and sorting
    /// by another column can split one attempt across pages, so a later retry's checks would look like part of an earlier attempt; such
    /// pages are not grouped. On a contiguous page only its first and last attempts can be cut by the page boundary, so an attempt is
    /// grouped only when its admission check is on the page. Denied checks, checks from attempts with no decision on the page, and
    /// checks whose attempt cannot be determined remain rows of their own so nothing is misattributed or hidden.</para></remarks>
    internal static IReadOnlyList<AuditRow> GroupAuditEvents(JsonElement events, bool contiguous)
    {
        List<JsonElement> entries = [.. events.EnumerateArray()];
        Dictionary<(string Operation, string? Actor, string? LocalIdentity), List<int>> operations = [];
        for (int index = 0; contiguous && index < entries.Count; index++)
        {
            string? action = Property(entries[index], "action");
            if ((action == "Moderate" || IsLabelAuditAction(action)) &&
                Key(entries[index]) is { } key &&
                entries[index].TryGetProperty("sequence", out JsonElement sequence) &&
                sequence.ValueKind == JsonValueKind.Number)
            {
                if (!operations.TryGetValue(key, out List<int>? indexes))
                {
                    operations[key] = indexes = [];
                }

                indexes.Add(index);
            }
        }

        List<JsonElement>?[] checks = new List<JsonElement>?[entries.Count];
        bool[] attached = new bool[entries.Count];
        foreach (List<int> indexes in operations.Values)
        {
            indexes.Sort((left, right) => Sequence(entries[left]).CompareTo(Sequence(entries[right])));
            List<int> attempt = [];
            int? decision = null;
            bool started = false;
            foreach (int index in indexes)
            {
                JsonElement entry = entries[index];
                bool check = Property(entry, "action") == "Moderate";
                bool allowed = entry.TryGetProperty("succeeded", out JsonElement succeeded) && succeeded.ValueKind == JsonValueKind.True;
                bool admission = check && allowed && Property(entry, "target") is null;
                if (admission || !check && decision is not null)
                {
                    Attach(attempt, decision, started);
                    (attempt, decision, started) = ([], null, admission);
                }

                if (!check)
                {
                    decision = index;
                }
                else if (allowed)
                {
                    attempt.Add(index);
                }
                else
                {
                    Attach(attempt, decision, started);
                    (attempt, decision, started) = ([], null, false);
                }
            }

            Attach(attempt, decision, started);
        }

        List<AuditRow> rows = [];
        for (int index = 0; index < entries.Count; index++)
        {
            if (!attached[index])
            {
                rows.Add(new(entries[index], checks[index]?.AsReadOnly() ?? (IReadOnlyList<JsonElement>)[]));
            }
        }

        return rows.AsReadOnly();

        void Attach(List<int> attempt, int? decision, bool started)
        {
            if (!started || decision is not { } primary || attempt.Count == 0)
            {
                return;
            }

            checks[primary] = [.. attempt.Select(index => entries[index])];
            foreach (int index in attempt)
            {
                attached[index] = true;
            }
        }

        static long Sequence(JsonElement entry) => entry.GetProperty("sequence").GetInt64();

        static string? Property(JsonElement entry, string name) =>
            entry.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        static (string Operation, string? Actor, string? LocalIdentity)? Key(JsonElement entry) =>
            Property(entry, "operationId") is { Length: > 0 } operation
                ? (operation, Property(entry, "actor"), Property(entry, "localIdentity"))
                : null;
    }

    /// <summary>Abbreviates a record version for display; the full value remains available to the caller.</summary>
    internal static string ShortCid(string? cid) =>
        cid is { Length: > 16 } ? cid[..8] + "…" + cid[^6..] : cid ?? string.Empty;

    /// <summary>Resolves known action descriptions and separates words in unknown identifiers.</summary>
    private static string AuditActionLabel(string? action) => action switch
    {
        null => string.Empty,
        "bootstrap" => "Initial setup",
        "authenticate" => "Account sign-in",
        "authenticate-browser" => "Browser sign-in",
        "authenticate-local" => "Local administrator sign-in",
        "invocation-denied" => "Request denied",
        "audit-export-started" => "Audit download started",
        "audit-read" => "Audit log viewed",
        "audit-targets-read" => "Audit event targets viewed",
        "team-read" => "Team viewed",
        "set-team-notification-email" => "Policy alert email updated",
        "policy-observation" => "Public policy checked",
        "policy-verification-failed" => "Public policy check failed",
        "policy-issuance-denied" => "Label change blocked by policy",
        "policy-withdrawal-paused" => "Policy label withdrawals paused",
        "report-intake" => "Report received",
        "appeal-intake" => "Appeal received",
        "report-policy-verified" => "Report checked against policy",
        "report-policy-not-applicable" or "report-not-applicable" => "Report outside policy",
        "automatic-assignment" => "Case assigned automatically",
        "moderation-case" => "Case action",
        "case-open" => "Case opened",
        "case-start-review" => "Case review started",
        "case-assign" => "Case assignment changed",
        "case-note" => "Case note added",
        "case-resolve" => "Case resolved",
        "case-reopen" => "Case reopened",
        "case-decide" => "Case decided",
        "case-open-appeal" => "Appeal review opened",
        "case-escalate" => "Case escalated",
        "case-decision" => "Case decision",
        "case-inspection" => "Case viewed",
        "case-decision-inspection" => "Case decision viewed",
        "case-activity" => "Case activity viewed",
        "record-resolution" => "Reported record version resolved",
        "policy-inspection" => "Policy viewed",
        "Inspect" => "Permission check: inspect",
        "Moderate" => "Permission check: moderate",
        "ManageTeam" => "Permission check: manage team",
        "Maintain" => "Permission check: maintain",
        "ManagePolicy" => "Permission check: manage policy",
        "post-deleted" => "Deleted post review",
        "publication" => "Policy publication",
        "deleteDraft" => "Draft deletion",
        "retirement-inspection" => "Retirement status viewed",
        "retirement-paused" => "Retirement paused",
        "retirement-purge-batch" => "Retained label history deletion batch",
        _ => FormatEnumLabel(action.Replace('-', ' '))
    };

    /// <summary>Names retirement actions consistently in review headings and confirmation buttons.</summary>
    internal static string FormatRetirementAction(string method) => method switch
    {
        "beginRetirement" => "permanent retirement",
        "pauseRetirement" => "pausing retirement",
        "resumeRetirement" => "resuming retirement",
        "beginGracePeriod" => "starting the waiting period",
        "extendGracePeriod" => "extending the waiting period",
        "completeRetirement" => "finishing retirement",
        "purgeRetiredData" => "deleting retained label history",
        "requestKeyRemoval" => "starting signing-key removal",
        "attestKeyRemoval" => "recording signing-key removal",
        "confirmRetirementHostStopped" => "recording that this server process has stopped",
        _ => FormatEnumLabel(method)
    };

    /// <summary>Separates PascalCase words for readable enum labels.</summary>
    internal static string FormatEnumLabel(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        StringBuilder label = new(value.Length + 8);
        for (int index = 0; index < value.Length; index++)
        {
            char current = value[index];
            bool beginsWord = index > 0 &&
                char.IsUpper(current) &&
                (char.IsLower(value[index - 1]) || char.IsDigit(value[index - 1]) ||
                    char.IsUpper(value[index - 1]) && index + 1 < value.Length && char.IsLower(value[index + 1]));
            if (beginsWord)
            {
                label.Append(' ');
            }

            label.Append(current);
        }

        return label.ToString();
    }

    /// <summary>Reads one counted, sorted page through the same browser caller and provider authorization boundaries.</summary>
    internal static async Task<JsonElement> ReadTableAsync(PageModel page, TableNavigation? navigation)
    {
        if (navigation is null || !page.ModelState.IsValid)
        {
            page.ViewData["Error"] = "Choose an available page, sort order and filter.";
            return default;
        }

        AdministrationResponse response = await page.HttpContext.RequestServices.GetRequiredService<LabelerUiAdministration>()
            .ReadTableAsync(page.User, navigation.Query, page.HttpContext.RequestAborted).ConfigureAwait(false);
        if (!response.Succeeded)
        {
            page.ViewData["Error"] = response.Message ?? response.Error ?? "The table could not be loaded.";
        }
        else
        {
            navigation.Page = response.PageNumber!.Value;
            navigation.Total = response.TotalCount!.Value;
            await WarmIdentitiesAsync(page, response).ConfigureAwait(false);
        }

        return ToElement(response);
    }

    /// <summary>Resolves a bounded page's distinct identities concurrently before rendering its individual cells.</summary>
    private static async Task WarmIdentitiesAsync(PageModel page, AdministrationResponse response)
    {
        if (response.Succeeded)
        {
            HashSet<Did> identities = [];
            CollectIdentities(ToElement(response), identities);
            IDidHandleResolver handles = page.HttpContext.RequestServices.GetRequiredService<IDidHandleResolver>();
            await Task.WhenAll(identities.Select(did =>
                handles.ResolveHandleAsync(did, page.HttpContext.RequestAborted).AsTask())).ConfigureAwait(false);
        }

    }

    /// <summary>Warms only structured identity fields concurrently so a table does not serialize network waits.</summary>
    internal static void CollectIdentities(JsonElement element, HashSet<Did> identities)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                CollectIdentities(item, identities);
            }
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            bool requestedTarget = IsTrue(element, "targetRequested") || IsTrue(element, "requested");
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String &&
                    property.Name is "did" or "assignee" or "actor" or "initiator" or "issuer" or "src" or "uri" or "target")
                {
                    if (!(requestedTarget && property.Name == "target") &&
                        new IdentityDisplayModel(property.Value.GetString()).Did is Did did)
                    {
                        identities.Add(did);
                    }
                }
                else if (property.Name != "declaration")
                {
                    CollectIdentities(property.Value, identities);
                }
            }
        }
    }

    /// <summary>
    /// Checks a boolean marker on an audit projection. Requested targets were never verified and render as raw text,
    /// so warming their identities would only add network waits.
    /// </summary>
    private static bool IsTrue(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    /// <summary>Creates a source-generated JSON projection for server-rendered tables and details.</summary>
    internal static JsonElement ToElement(AdministrationResponse response) =>
        JsonSerializer.SerializeToElement(response, AdministrationJsonContext.Default.AdministrationResponse);

    /// <summary>Reads one bounded text form value after Razor Pages antiforgery validation.</summary>
    internal static async Task<string> FormValueAsync(PageModel page, string key, int maximumLength)
    {
        Microsoft.AspNetCore.Http.IFormCollection form = await page.Request.ReadFormAsync(page.HttpContext.RequestAborted).ConfigureAwait(false);
        string value = form[key].ToString().Trim();
        return value.Length <= maximumLength ? value : string.Empty;
    }

    /// <summary>Checks an explicit confirmation field before a sensitive browser mutation.</summary>
    internal static async Task<bool> ConfirmedAsync(PageModel page)
    {
        Microsoft.AspNetCore.Http.IFormCollection form = await page.Request.ReadFormAsync(page.HttpContext.RequestAborted).ConfigureAwait(false);
        return form["confirmed"] == "true";
    }

    /// <summary>Reads a checkbox value from the antiforgery-validated form.</summary>
    internal static async Task<bool> ConfirmedFieldAsync(PageModel page, string key)
    {
        Microsoft.AspNetCore.Http.IFormCollection form = await page.Request.ReadFormAsync(page.HttpContext.RequestAborted).ConfigureAwait(false);
        return form[key] == "true";
    }
}

/// <summary>Contains one displayed audit event and the permission checks recorded for it under the same tracking ID.</summary>
/// <param name="Entry">The audit event shown as the row.</param>
/// <param name="PermissionChecks">The permission checks that guarded it, in display order.</param>
internal sealed record AuditRow(JsonElement Entry, IReadOnlyList<JsonElement> PermissionChecks);
