// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.ComponentModel.DataAnnotations;
using System.Security.Claims;

using idunno.AtProto;
using idunno.AtProto.Authentication;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Samples.AspNetCalendar.Pages;

/// <summary>Lets the configured owner persist editor and viewer grants.</summary>
/// <param name="grants">The durable application grant store.</param>
/// <param name="settings">The immutable owner.</param>
[Authorize(Policy = CalendarPolicies.Manage)]
public sealed class MembersModel(CalendarGrantStore grants, CalendarSettings settings) : PageModel
{
    /// <summary>Gets the immutable owner DID.</summary>
    public Did Owner => settings.Owner;

    /// <summary>Gets the currently assigned roles.</summary>
    public IReadOnlyDictionary<string, CalendarRole> Grants => grants.Grants;

    /// <summary>Gets or sets the account receiving the grant.</summary>
    [Required]
    [BindProperty]
    public string Account { get; set; } = string.Empty;

    /// <summary>Gets or sets the role to assign, or no access to revoke it.</summary>
    [BindProperty]
    public CalendarRole Role { get; set; }

    /// <summary>Gets or sets a confirmed grant-update notification.</summary>
    [TempData]
    public string? Message { get; set; }

    /// <summary>Checks the account and assignable role before changing the private grants file.</summary>
    /// <returns>The role list or explicit validation failure.</returns>
    public async Task<IActionResult> OnPostAsync()
    {
        if (!Did.TryParse(Account, out Did? account))
        {
            ModelState.AddModelError(nameof(Account), "Enter an account DID, not a handle.");
        }
        else if (account == settings.Owner)
        {
            ModelState.AddModelError(nameof(Account), "The configured owner cannot be changed here.");
        }

        if (Role is not (CalendarRole.None or CalendarRole.Viewer or CalendarRole.Editor))
        {
            ModelState.AddModelError(nameof(Role), "Choose viewer, editor or no access.");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        Did actor = new(User.FindFirstValue(AtProtoClaims.Did)!);
        if (!await grants.SetRoleAsync(
            actor: actor,
            account: account!,
            role: Role,
            cancellationToken: HttpContext.RequestAborted))
        {
            return Forbid();
        }

        Message = "The access change was saved. It applies immediately in this web app; PDS credentials and decisions may remain cached until expiry.";
        return RedirectToPage();
    }
}
