// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

using idunno.AtProto;
using idunno.Bluesky.Labeler.Administration;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;

namespace idunno.Bluesky.AspNet.Labeler.UI.Areas.Xenon.Pages.Audit;

/// <summary>Displays a bounded page of provider-backed administrative audit events.</summary>
public sealed class IndexModel : PageModel
{
    private const string AtUriScheme = "at://";

    /// <summary>Gets the exclusive sequence cursor.</summary>
    [BindProperty(SupportsGet = true)]
    public long AfterSequence { get; set; }

    /// <summary>Gets the audit response.</summary>
    internal JsonElement Data { get; private set; }

    /// <summary>Gets counted audit navigation with time ordering and a stable internal sequence tie-breaker.</summary>
    internal TableNavigation? Table { get; private set; }

    /// <summary>Loads the next bounded audit page.</summary>
    public async Task OnGetAsync()
    {
        Table = TableNavigation.Read(Request, new(LabelTableKind.Audit, Sort: LabelTableSort.Received));
        if (Table is null)
        {
            ViewData["Error"] = "Check the filters. The start time must not be after the end time. Local times must occur exactly once in the selected time zone; use UTC for times skipped or repeated when the clocks change.";
            return;
        }

        if (Table.Query.AuditActor is { } actor)
        {
            AdministrationResponse resolved = await HttpContext.RequestServices.GetRequiredService<LabelerUiAdministration>()
                .ResolveTableIdentityAsync(
                    principal: User,
                    actor: actor,
                    kind: LabelTableKind.Audit,
                    token: HttpContext.RequestAborted).ConfigureAwait(false);
            if (!resolved.Succeeded)
            {
                ViewData["Error"] = resolved.Message ?? "The account for that handle could not be found.";
                return;
            }

            Table = new(Table.Query with { AuditActor = resolved.Target }, Request);
        }

        if (Table.Query.AuditTarget is { } target && AuditTargetHandle(target) is { } handle)
        {
            string? requested = RequestedTargetText(target);
            AdministrationResponse resolved = await HttpContext.RequestServices.GetRequiredService<LabelerUiAdministration>()
                .ResolveTableIdentityAsync(
                    principal: User,
                    actor: handle,
                    kind: LabelTableKind.Audit,
                    token: HttpContext.RequestAborted).ConfigureAwait(false);
            if (!resolved.Succeeded || resolved.Target is null)
            {
                if (requested is null)
                {
                    ViewData["Error"] = resolved.Message ?? "The account for that handle could not be found.";
                    return;
                }

                ViewData["TargetNotice"] = "That handle could not be verified, so only denied requests that used it are shown.";
                Table = new(Table.Query with { AuditTarget = null, AuditRequestedTarget = requested }, Request);
            }
            else
            {
                string did = resolved.Target;
                string resolvedTarget = target.StartsWith(AtUriScheme, StringComparison.Ordinal)
                    ? AtUriScheme + did + target[(AtUriScheme.Length + handle.Length)..]
                    : did;
                Table = new(Table.Query with { AuditTarget = resolvedTarget, AuditRequestedTarget = requested }, Request);
            }
        }

        Data = await UiPageHelpers.ReadTableAsync(this, Table).ConfigureAwait(false);
    }

    /// <summary>Formats a handle-based target filter the way a denied request records its unresolved target.</summary>
    /// <returns>The recorded form, or <see langword="null"/> when the filter is not a valid account or record identifier.</returns>
    private static string? RequestedTargetText(string target)
    {
        if (target.StartsWith(AtUriScheme, StringComparison.Ordinal))
        {
            return AtUri.TryParse(target, out AtUri? uri) ? uri.ToString() : null;
        }

        return AtIdentifier.TryParse(target.TrimStart('@'), out AtIdentifier? identifier) ? identifier.Value : null;
    }

    /// <summary>Gets the handle in a target filter, because targets are recorded with DIDs and never with handles.</summary>
    /// <returns>The account or record URI handle, or <see langword="null"/> when the filter already names a DID.</returns>
    private static string? AuditTargetHandle(string target)
    {
        string authority = target;
        if (target.StartsWith(AtUriScheme, StringComparison.Ordinal))
        {
            authority = target[AtUriScheme.Length..];
            int end = authority.IndexOf('/', StringComparison.Ordinal);
            authority = end < 0 ? authority : authority[..end];
        }

        return authority.StartsWith("did:", StringComparison.Ordinal) || authority.Length == 0 ? null : authority;
    }

    /// <summary>Exports all matching events with a fixed sequence cutoff and repeated live authorization.</summary>
    /// <returns>A streamed JSON download, or the audit page displaying invalid filter feedback.</returns>
    public async Task<IActionResult> OnPostDownloadAsync()
    {
        await OnGetAsync().ConfigureAwait(false);
        if (Table is null || ViewData["Error"] is not null)
        {
            return Page();
        }

        return new AuditDownloadResult(Table.Query);
    }
}
