// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging;

namespace idunno.Bluesky.AspNet.Authentication.UI.Areas.Bluesky.Pages;

/// <summary>
///   This API supports the Bluesky ASP.NET Core Authentication default UI infrastructure and is not intended to be used directly from your code.
///   This API may change or be removed in future releases.
/// </summary>
/// <remarks>
/// <para>
///   Shown when sign-in cannot work because the authentication database is not set up. The details are logged rather than shown,
///   because they describe the application's database.
/// </para>
/// </remarks>
[AllowAnonymous]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public class SignInUnavailableModel : PageModel
{
    /// <summary>
    ///   This API supports the Bluesky ASP.NET Core Authentication default UI infrastructure and is not intended to be used directly from your code.
    ///   This API may change or be removed in future releases.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   This is the ID of the request which failed, carried through the redirect, so it matches the failure's log entries.
    /// </para>
    /// </remarks>
    [TempData(Key = FailedRequestIdKey)]
    public string? RequestId { get; set; }

    internal const string FailedRequestIdKey = "idunno.Bluesky.SignInUnavailable.RequestId";

    /// <summary>
    ///   This API supports the Bluesky ASP.NET Core Authentication default UI infrastructure and is not intended to be used directly from your code.
    ///   This API may change or be removed in future releases.
    /// </summary>
    public void OnGet()
    {
        Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
    }

    /// <summary>
    /// Logs a sign-in failure caused by an incomplete authentication database, and redirects to this page.
    /// </summary>
    /// <param name="page">The page which caught the failure.</param>
    /// <param name="logger">The logger of the page which caught the failure.</param>
    /// <param name="exception">The failure.</param>
    /// <returns>A redirect to this page.</returns>
    internal static IActionResult RedirectTo(PageModel page, ILogger logger, AuthenticationStoreSchemaException exception)
    {
        string requestId = Activity.Current?.Id ?? page.HttpContext.TraceIdentifier;
        logger.SignInUnavailable(requestId, exception);
        page.TempData[FailedRequestIdKey] = requestId;

        return page.RedirectToPage("/SignInUnavailable", new { area = "Bluesky" });
    }
}
