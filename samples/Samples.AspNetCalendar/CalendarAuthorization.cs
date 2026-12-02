// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Claims;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.AtProto.Space;

using Microsoft.AspNetCore.Authorization;

namespace Samples.AspNetCalendar;

/// <summary>Names the policies evaluated against live calendar grants.</summary>
public static class CalendarPolicies
{
    /// <summary>Requires permission to read the calendar.</summary>
    public const string Read = "CalendarRead";
    /// <summary>Requires permission to write one's own events.</summary>
    public const string Edit = "CalendarEdit";
    /// <summary>Requires the configured authority account.</summary>
    public const string Manage = "CalendarManage";
}

/// <summary>Requires a minimum current calendar role.</summary>
/// <param name="MinimumRole">The least privileged accepted role.</param>
public sealed record CalendarRequirement(CalendarRole MinimumRole) : IAuthorizationRequirement;

/// <summary>Rechecks grants for every protected request rather than retaining roles in a cookie.</summary>
/// <param name="grants">The application's live grant store.</param>
public sealed class CalendarAuthorizationHandler(CalendarGrantStore grants) : AuthorizationHandler<CalendarRequirement>
{
    /// <summary>Evaluates an authenticated DID against the current role snapshot.</summary>
    /// <param name="context">The authorization attempt.</param>
    /// <param name="requirement">The minimum role.</param>
    /// <returns>A completed evaluation.</returns>
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, CalendarRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated == true &&
            context.User.FindFirstValue(AtProtoClaims.Did) is string claim &&
            Did.TryParse(claim, out Did? did) &&
            grants.GetRole(did) >= requirement.MinimumRole)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

/// <summary>Supplies application decisions only after the SDK verifies the authority's service token.</summary>
/// <param name="grants">The same grant store consulted by browser authorization.</param>
public sealed class CalendarAccessDecider(CalendarGrantStore grants) : IManagedSpaceAccessDecider
{
    /// <inheritdoc/>
    public ValueTask<ManagedSpaceAccess> CheckAccess(ManagedSpaceAccessCheck check, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(grants.GetAccess(check.Space, check.Repo));
    }
}
