// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Samples.AspNetCalendar.Pages;

/// <summary>Lets only the configured owner create the managed Space after identity publication.</summary>
/// <param name="calendar">The owner's request-scoped calendar service.</param>
/// <param name="settings">The configured public identities.</param>
[Authorize(Policy = CalendarPolicies.Manage)]
public sealed class SetupModel(CalendarService calendar, CalendarSettings settings) : PageModel
{
    /// <summary>Gets the deployment identities displayed to the owner.</summary>
    public CalendarSettings Settings => settings;

    /// <summary>Gets or sets the successful setup notification.</summary>
    [TempData]
    public string? Message { get; set; }

    /// <summary>Creates or verifies the Space only through an antiforgery-protected POST.</summary>
    /// <returns>The setup page after confirmation.</returns>
    public async Task<IActionResult> OnPostAsync()
    {
        await calendar.InitializeAsync(HttpContext.RequestAborted);
        Message = "The managed calendar Space is ready.";
        return RedirectToPage();
    }
}
