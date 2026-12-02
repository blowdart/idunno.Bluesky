// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;

using idunno.AtProto;
using idunno.AtProto.Authentication;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Samples.AspNetCalendar.Pages;

/// <summary>Displays verified events and authorizes every state-changing handler independently.</summary>
/// <param name="calendar">The current account's calendar operations.</param>
/// <param name="authorization">The live policy evaluator.</param>
[Authorize(Policy = CalendarPolicies.Read)]
public sealed class CalendarModel(CalendarService calendar, IAuthorizationService authorization) : PageModel
{
    /// <summary>Gets the fully verified events for this response.</summary>
    public IReadOnlyList<CalendarEntry> Events { get; private set; } = [];

    /// <summary>Gets a value indicating whether the current account can write its own records.</summary>
    public bool CanEdit { get; private set; }

    /// <summary>Gets the signed-in author's DID.</summary>
    public string? Author => User.FindFirstValue(AtProtoClaims.Did);

    /// <summary>Gets or sets the event input shared by the create and update forms.</summary>
    [BindProperty]
    public EventInput Input { get; set; } = new();

    /// <summary>Gets or sets a confirmed operation notification.</summary>
    [TempData]
    public string? Message { get; set; }

    /// <summary>Loads all event snapshots without writing data on a GET.</summary>
    /// <returns>A task representing the read.</returns>
    public async Task OnGetAsync()
    {
        CanEdit = (await authorization.AuthorizeAsync(User, CalendarPolicies.Edit)).Succeeded;
        Events = await calendar.ReadAsync(HttpContext.RequestAborted);
    }

    /// <summary>Creates an event only after the current editor grant is checked.</summary>
    /// <returns>The calendar redirect or an explicit failure.</returns>
    public async Task<IActionResult> OnPostCreateAsync()
    {
        if (!(await authorization.AuthorizeAsync(User, CalendarPolicies.Edit)).Succeeded)
        {
            return Forbid();
        }

        if (!TryReadStart(out DateTimeOffset start))
        {
            await OnGetAsync();
            return Page();
        }

        await calendar.CreateAsync(Input.Name, start, HttpContext.RequestAborted);
        Message = "Your event was created.";
        return RedirectToPage();
    }

    /// <summary>Updates a key only in the signed-in editor's own repository.</summary>
    /// <param name="recordKey">The record key, never an author selected by the browser.</param>
    /// <returns>The calendar redirect or an explicit failure.</returns>
    public async Task<IActionResult> OnPostUpdateAsync(string recordKey)
    {
        if (!(await authorization.AuthorizeAsync(User, CalendarPolicies.Edit)).Succeeded)
        {
            return Forbid();
        }

        if (!RecordKey.TryParse(recordKey, out RecordKey? key) || key is null)
        {
            return BadRequest("Invalid event record key.");
        }

        if (!TryReadStart(out DateTimeOffset start))
        {
            await OnGetAsync();
            return Page();
        }

        await calendar.UpdateAsync(
            key: key,
            name: Input.Name,
            startsAt: start,
            cancellationToken: HttpContext.RequestAborted);
        Message = "Your event was updated.";
        return RedirectToPage();
    }

    /// <summary>Deletes only from the current author's repository, even for an owner.</summary>
    /// <param name="recordKey">The record key within that repository.</param>
    /// <returns>The calendar redirect or an explicit failure.</returns>
    public async Task<IActionResult> OnPostDeleteAsync(string recordKey)
    {
        if (!(await authorization.AuthorizeAsync(User, CalendarPolicies.Edit)).Succeeded)
        {
            return Forbid();
        }

        if (!RecordKey.TryParse(recordKey, out RecordKey? key) || key is null)
        {
            return BadRequest("Invalid event record key.");
        }

        await calendar.DeleteAsync(key, HttpContext.RequestAborted);
        Message = "Your event was deleted.";
        return RedirectToPage();
    }

    /// <summary>Requires an explicit UTC or numeric offset instead of assuming the web server's time zone.</summary>
    /// <param name="start">The parsed start instant.</param>
    /// <returns><see langword="true"/> if both submitted fields are valid; otherwise, <see langword="false"/>.</returns>
    private bool TryReadStart(out DateTimeOffset start)
    {
        string[] formats = ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mmzzz", "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm'Z'"];
        if (!DateTimeOffset.TryParseExact(Input.StartsAt, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out start))
        {
            ModelState.AddModelError("Input.StartsAt", "Use an ISO timestamp with an offset, for example 2026-12-01T10:00:00-08:00.");
        }

        return ModelState.IsValid;
    }
}

/// <summary>Validates the deliberately small subset of calendar fields edited by this sample.</summary>
public sealed class EventInput
{
    /// <summary>Gets or sets the event name.</summary>
    [Required]
    [StringLength(200)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets a start timestamp that includes its UTC or numeric offset.</summary>
    [Required]
    public string StartsAt { get; set; } = string.Empty;
}
