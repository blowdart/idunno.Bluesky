using System.Globalization;
using System.Security.Claims;

using idunno.AtProto.Authentication;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Samples.AspNetProgressiveAuthentication.Pages;

[Authorize]
public class ClaimsModel : PageModel
{
    public IList<Claim> Claims { get; set; } = [];

    public DateTimeOffset? ExpiresOn { get; private set; }

    public void OnGet()
    {
        foreach (var claim in User.Claims)
        {
            if (claim.Type != AtProtoClaims.AccessToken &&
                claim.Type != AtProtoClaims.RefreshToken &&
                claim.Type != AtProtoClaims.DPoPProof &&
                claim.Type != AtProtoClaims.DPoPNonce)
            {
                Claims.Add(claim);
            }
        }

        if (DateTimeOffset.TryParse(
            User.FindFirst(AtProtoClaims.AccessTokenExpiresOn)?.Value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out DateTimeOffset expiresOn))
        {
            ExpiresOn = expiresOn;
        }
    }
}
