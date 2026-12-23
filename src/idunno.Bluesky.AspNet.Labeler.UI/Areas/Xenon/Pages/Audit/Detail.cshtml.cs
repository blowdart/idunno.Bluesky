// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace idunno.Bluesky.AspNet.Labeler.UI.Areas.Xenon.Pages.Audit;

/// <summary>Displays the labels one audit event recorded, such as every label a policy withdrawal or retirement batch withdrew.</summary>
public sealed class DetailModel : PageModel
{
    /// <summary>Gets the number of targets shown on each page.</summary>
    internal const int PageSize = AdministrationCommand.DefaultAuditTargetPageSize;

    /// <summary>Gets or sets the audit event whose targets are shown.</summary>
    [BindProperty(SupportsGet = true)]
    public long Sequence { get; set; }

    /// <summary>Gets or sets the exclusive position after which targets are shown.</summary>
    [BindProperty(SupportsGet = true)]
    public int After { get; set; }

    /// <summary>Gets the targets response.</summary>
    internal JsonElement Data { get; private set; }

    /// <summary>Gets the position to continue after when another page may exist, or <see langword="null"/> on the last page.</summary>
    internal int? NextAfter { get; private set; }

    /// <summary>Loads one ordinal-ordered page of targets under live inspection authority.</summary>
    public async Task OnGetAsync()
    {
        if (Sequence < 1 || After < 0)
        {
            ViewData["Error"] = "Choose an audit event from the administration history.";
            return;
        }

        AdministrationResponse response = await UiPageHelpers.DispatchAsync(
            page: this,
            command: new AdministrationCommand(
                Method: "getAuditTargets",
                Reason: "Xenon audit event inspection.",
                Limit: PageSize,
                AuditSequence: Sequence,
                AfterOrdinal: After)).ConfigureAwait(false);
        Data = UiPageHelpers.ToElement(response);
        if (response.AuditTargets is { Length: PageSize } targets)
        {
            NextAfter = targets[^1].Ordinal;
        }
    }
}
