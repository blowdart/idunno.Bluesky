// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.Bluesky.AspNet.Labeler;

using TeamPage = idunno.Bluesky.AspNet.Labeler.UI.Areas.Xenon.Pages.Team.IndexModel;

namespace idunno.Bluesky.Labeler.Cli.Test;

/// <summary>Checks that the owner switch's status names only the surfaces it controls.</summary>
public class OwnerSwitchStatusTests
{
    [Theory]
    [InlineData(RemoteAdministrationMode.WebUiControlled, RemoteAdministrationMode.WebUiControlled, true, "Remote administration and bot issuance enabled.")]
    [InlineData(RemoteAdministrationMode.WebUiControlled, RemoteAdministrationMode.Enabled, false, "Remote administration disabled.")]
    [InlineData(RemoteAdministrationMode.WebUiControlled, RemoteAdministrationMode.Disabled, true, "Remote administration enabled.")]
    [InlineData(RemoteAdministrationMode.Disabled, RemoteAdministrationMode.WebUiControlled, true, "Bot issuance enabled.")]
    [InlineData(RemoteAdministrationMode.Enabled, RemoteAdministrationMode.WebUiControlled, false, "Bot issuance disabled.")]
    public void OwnerSwitchStatusNamesOnlyWebUiControlledSurfaces(
        RemoteAdministrationMode remoteMode,
        RemoteAdministrationMode issuanceMode,
        bool enabled,
        string expected)
    {
        Assert.Equal(expected, TeamPage.OwnerSwitchChangedStatus(remoteMode, issuanceMode, enabled));
    }
}
