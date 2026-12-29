// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Globalization;
using System.Text.Json;

using idunno.Bluesky.Labeler.Administration;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace idunno.Bluesky.AspNet.Labeler.UI.Areas.Xenon.Pages.Lifecycle;

/// <summary>Inspects durable lifecycle state and submits explicit resumable retirement steps.</summary>
public sealed class IndexModel : PageModel
{
    /// <summary>Gets the durable maintenance state.</summary>
    internal JsonElement Maintenance { get; private set; }

    /// <summary>Gets the durable retirement progress or action-bound preflight projection.</summary>
    internal JsonElement Retirement { get; private set; }

    /// <summary>Gets the immutable intent displayed for a separate confirmation submission.</summary>
    internal AdministrationCommand? Intent { get; private set; }

    /// <summary>Gets lifecycle-specific feedback independently of other page-filter inspection failures.</summary>
    internal string? LifecycleError { get; private set; }

    /// <summary>Gets the durable label stream boundaries.</summary>
    internal JsonElement Publication { get; private set; }

    /// <summary>Gets the stream start change displayed for a separate confirmation submission.</summary>
    internal AdministrationCommand? StreamStartIntent { get; private set; }

    /// <summary>Gets stream start feedback, shown beside the stream start form.</summary>
    internal string? StreamStartError { get; private set; }

    /// <summary>Loads durable state views independently of any browser session state.</summary>
    public async Task OnGetAsync()
    {
        AdministrationResponse maintenance = await UiPageHelpers.DispatchAsync(
            this,
            new AdministrationCommand(Method: "getMaintenanceState", Reason: "Xenon lifecycle inspection.")).ConfigureAwait(false);
        Maintenance = UiPageHelpers.ToElement(maintenance);
        AdministrationResponse retirement = await UiPageHelpers.DispatchAsync(
            this,
            new AdministrationCommand(Method: "getRetirementState", Reason: "Xenon lifecycle inspection.")).ConfigureAwait(false);
        Retirement = UiPageHelpers.ToElement(retirement);
        AdministrationResponse publication = await UiPageHelpers.DispatchAsync(
            this,
            new AdministrationCommand(Method: "getPublicationState", Reason: "Xenon lifecycle inspection.")).ConfigureAwait(false);
        Publication = UiPageHelpers.ToElement(publication);
    }

    /// <summary>Reviews, then submits, a typed-confirmation change to where an unused label stream starts.</summary>
    /// <returns>An action result that displays the review or the outcome.</returns>
    public async Task<IActionResult> OnPostStreamStartAsync()
    {
        string stage = await UiPageHelpers.FormValueAsync(this, "stage", 16).ConfigureAwait(false);
        string reason = await UiPageHelpers.FormValueAsync(this, "reason", 4096).ConfigureAwait(false);
        string operationId = await UiPageHelpers.FormValueAsync(this, "operationId", 256).ConfigureAwait(false);
        string firstText = await UiPageHelpers.FormValueAsync(this, "firstSequence", 20).ConfigureAwait(false);
        string confirmationText = await UiPageHelpers.FormValueAsync(this, "confirmationText", 20).ConfigureAwait(false);
        ViewData["OperationId"] = operationId;
        if (stage is not ("preview" or "execute") ||
            !long.TryParse(firstText, NumberStyles.None, CultureInfo.InvariantCulture, out long firstSequence) ||
            firstSequence is < 2 or > ILabelAdministrationStore.MaximumStreamStart ||
            string.IsNullOrWhiteSpace(operationId) || string.IsNullOrWhiteSpace(reason))
        {
            StreamStartError = string.Create(
                CultureInfo.InvariantCulture,
                $"Enter a first label number from 2 to {ILabelAdministrationStore.MaximumStreamStart}, a tracking ID and a reason.");
            await OnGetAsync().ConfigureAwait(false);
            return Page();
        }

        string expected = firstSequence.ToString(CultureInfo.InvariantCulture);
        AdministrationCommand intent = new(
            Method: "setStreamStart",
            OperationId: operationId,
            Reason: reason,
            Confirmation: expected,
            FirstSequence: firstSequence);
        if (stage == "preview")
        {
            await OnGetAsync().ConfigureAwait(false);
            StreamStartIntent = intent;
            ViewData["Status"] = "Ready for review. Nothing has changed yet.";
            return Page();
        }

        if (!string.Equals(confirmationText.Trim(), expected, StringComparison.Ordinal))
        {
            await OnGetAsync().ConfigureAwait(false);
            StreamStartIntent = intent;
            StreamStartError = "The confirmation didn't match. Type the first label number exactly as shown. Nothing has changed.";
            return Page();
        }

        AdministrationResponse response = await UiPageHelpers.DispatchAsync(this, intent).ConfigureAwait(false);
        if (response.Succeeded)
        {
            TempData["Status"] = $"The next label will use sequence number {expected}.";
            return RedirectToPage();
        }

        await OnGetAsync().ConfigureAwait(false);
        StreamStartError = $"{response.Message ?? response.Error} If you can't tell whether it completed, retry with the same tracking ID.";
        return Page();
    }

    /// <summary>Submits one explicitly confirmed durable lifecycle transition.</summary>
    /// <returns>An action result that displays the outcome of the lifecycle step.</returns>
    public async Task<IActionResult> OnPostAsync()
    {
        string method = await UiPageHelpers.FormValueAsync(this, "method", 32).ConfigureAwait(false);
        string stage = await UiPageHelpers.FormValueAsync(this, "stage", 16).ConfigureAwait(false);
        string reason = await UiPageHelpers.FormValueAsync(this, "reason", 4096).ConfigureAwait(false);
        string operationId = await UiPageHelpers.FormValueAsync(this, "operationId", 256).ConfigureAwait(false);
        string confirmation = await UiPageHelpers.FormValueAsync(this, "confirmation", 128).ConfigureAwait(false);
        string confirmationText = await UiPageHelpers.FormValueAsync(this, "confirmationText", 32).ConfigureAwait(false);
        string inventory = await UiPageHelpers.FormValueAsync(this, "inventory", 16384).ConfigureAwait(false);
        string attestation = await UiPageHelpers.FormValueAsync(this, "attestation", 4096).ConfigureAwait(false);
        string hostText = await UiPageHelpers.FormValueAsync(this, "hostInstanceId", 36).ConfigureAwait(false);
        bool preview = stage == "preview";
        bool grace = method is "beginGracePeriod" or "extendGracePeriod";
        bool keys = method is "requestKeyRemoval" or "attestKeyRemoval";
        bool attests = method is "completeRetirement" or "attestKeyRemoval" or "confirmRetirementHostStopped";
        Guid? hostInstanceId = null;
        if (method == "confirmRetirementHostStopped")
        {
            if (!Guid.TryParse(hostText, out Guid host) || host == Guid.Empty)
            {
                LifecycleError = "Select the server process you have checked and confirmed has stopped.";
                await OnGetAsync().ConfigureAwait(false);
                return Page();
            }

            hostInstanceId = host;
        }

        ViewData["OperationId"] = operationId;
        int graceDays = 0;
        if (grace &&
            (!int.TryParse(await UiPageHelpers.FormValueAsync(this, "graceDays", 8).ConfigureAwait(false), out graceDays) ||
                graceDays is < 1 or > 365))
        {
            LifecycleError = "Enter a waiting period between 1 and 365 days.";
            await OnGetAsync().ConfigureAwait(false);
            return Page();
        }

        if (!IsRetirementAction(method) || stage is not ("preview" or "execute") ||
            string.IsNullOrWhiteSpace(operationId) || string.IsNullOrWhiteSpace(reason) ||
            keys && string.IsNullOrWhiteSpace(inventory) ||
            attests && string.IsNullOrWhiteSpace(attestation))
        {
            LifecycleError = "Choose an available action, enter a tracking ID and reason, and complete any required key-location or checks fields.";
            await OnGetAsync().ConfigureAwait(false);
            return Page();
        }

        if (!preview && (confirmationText != method ||
            RequiresChallenge(method) && string.IsNullOrWhiteSpace(confirmation)))
        {
            LifecycleError = "Review this action first, then type its confirmation text exactly as shown. If the confirmation is missing or expired, review the action again.";
            await OnGetAsync().ConfigureAwait(false);
            return Page();
        }

        AdministrationCommand intent = new(
            Method: method,
            OperationId: operationId,
            Reason: reason,
            GracePeriodDays: graceDays,
            Confirmation: preview || confirmation.Length == 0 ? null : confirmation,
            Attestation: attests ? attestation : null,
            Inventory: keys ? inventory : null,
            HostInstanceId: hostInstanceId);
        AdministrationResponse response = await UiPageHelpers.DispatchAsync(
            this,
            preview ? intent with { Method = "prepareRetirement", Target = method } : intent).ConfigureAwait(false);
        if (preview && response.Succeeded)
        {
            await OnGetAsync().ConfigureAwait(false);
            Retirement = UiPageHelpers.ToElement(response);
            Intent = intent;
            ViewData["Status"] = "Ready for review. Nothing has changed yet.";
            return Page();
        }

        if (response.Succeeded)
        {
            TempData["Status"] = $"Request {operationId} accepted. Refresh to see the latest status. Any background work keeps its progress after a restart.";
            return RedirectToPage();
        }

        await OnGetAsync().ConfigureAwait(false);
        LifecycleError = $"{response.Message ?? response.Error} If the review expired or the labeler changed, review the same action again without changing its details. If you cannot tell whether it completed, retry with the same tracking ID; do not create a new request.";
        return Page();
    }

    /// <summary>Identifies supported actions without accepting arbitrary dispatcher methods from a form.</summary>
    private static bool IsRetirementAction(string method) =>
        method is "beginRetirement" or "advanceRetirement" or "pauseRetirement" or "resumeRetirement" or
            "beginGracePeriod" or "extendGracePeriod" or "completeRetirement" or "purgeRetiredData" or
            "requestKeyRemoval" or "attestKeyRemoval" or "confirmRetirementHostStopped";

    /// <summary>Identifies irreversible actions that require their own expiring server proof.</summary>
    private static bool RequiresChallenge(string method) =>
        method is "beginRetirement" or "completeRetirement" or "purgeRetiredData" or "requestKeyRemoval" or "attestKeyRemoval" or "confirmRetirementHostStopped";
}
