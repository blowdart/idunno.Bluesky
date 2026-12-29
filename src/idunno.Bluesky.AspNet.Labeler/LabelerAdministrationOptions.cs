// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.Bluesky.AspNet.Labeler;

/// <summary>Configures how authenticated remote labeler administration and bot issuance are controlled.</summary>
/// <remarks>
/// <para><see cref="RemoteMode"/> controls native remote administration and authenticated Ozone methods. It takes precedence when
/// configured; if it is <see langword="null"/>, the legacy <see cref="RemoteEnabled"/> setting is used.
/// <see cref="IssuanceMode"/> controls the <c>dev.idunno.labeler.issuance</c> methods used by bots; if it is
/// <see langword="null"/>, issuance follows the effective remote administration mode. Both are disabled by default.
/// Protected local administration is independent and remains available.</para>
/// </remarks>
public sealed class LabelerAdministrationOptions
{
    /// <summary>Gets or sets the configured remote administration control mode.</summary>
    /// <value>A configured mode, or <see langword="null"/> to use <see cref="RemoteEnabled"/> for compatibility. The effective default is disabled.</value>
    /// <remarks><para>This mode controls the <c>dev.idunno.labeler.admin</c> methods and authenticated Ozone methods. It also controls
    /// bot issuance when <see cref="IssuanceMode"/> is <see langword="null"/>.</para></remarks>
    public RemoteAdministrationMode? RemoteMode { get; set; }

    /// <summary>Gets or sets the configured control mode for bot label issuance.</summary>
    /// <value>A configured mode, or <see langword="null"/> to follow the effective remote administration mode. The effective default is disabled.</value>
    /// <remarks><para>This mode controls only the <c>dev.idunno.labeler.issuance</c> methods. Callers still need an active team member's
    /// method-bound service token, and each request is limited to that member's role and the active issuance policy.
    /// <see cref="RemoteAdministrationMode.WebUiControlled"/> uses the same owner-controlled switch as remote administration.</para></remarks>
    public RemoteAdministrationMode? IssuanceMode { get; set; }

    /// <summary>Gets the private networks from which bot issuance requests may use unencrypted HTTP.</summary>
    /// <value>
    /// CIDR networks, such as <c>10.110.0.0/20</c>. The list is initially empty, so every remote request requires HTTPS.
    /// </value>
    /// <remarks>
    /// <para>An unencrypted <c>dev.idunno.labeler.issuance</c> request is accepted only when the directly connected peer address is in one
    /// of these networks and the request carries no forwarding headers. Administration and Ozone methods always require HTTPS.
    /// Service tokens and label requests sent over unencrypted HTTP can be read or altered by anything on the network path, so list only
    /// private networks you control, such as a cloud provider's virtual private network.</para>
    /// </remarks>
    public IList<string> PlainHttpIssuanceNetworks { get; } = [];

    /// <summary>Gets or sets a value indicating whether remote administration routes are enabled when no mode is configured.</summary>
    /// <value><see langword="true"/> if the legacy setting enables authenticated remote routes; otherwise, <see langword="false"/>. The default is <see langword="false"/>.</value>
    public bool RemoteEnabled { get; set; }

    /// <summary>Gets or sets the per-peer request allowance in each one-minute admission window.</summary>
    /// <value>The per-process limit, initially 120, from one through 100,000, shared by native, issuance and Ozone routes, including admitted authentication and transport denials.</value>
    public int RequestsPerMinutePerPeer { get; set; } = 120;

    /// <summary>Gets or sets the maximum concurrent remote requests from one peer.</summary>
    /// <value>The per-process limit, initially 16, from one through 1,024, enforced before authentication and auditing.</value>
    public int MaximumConcurrentRequestsPerPeer { get; set; } = 16;

    /// <summary>Gets or sets the maximum number of peer addresses retained for admission.</summary>
    /// <value>The per-process limit, initially 1,024, from one through 65,536. Additional peers are rejected until unused entries expire.</value>
    public int MaximumTrackedPeers { get; set; } = 1024;

    /// <summary>Gets or sets the maximum number of unauthenticated <c>invocation-denied</c> audit rows written per one-minute window across all peers.</summary>
    /// <value>
    /// The per-process limit, initially 600, from one through 1,000,000. Denials beyond the limit are still rejected, but their
    /// individual audit rows are suppressed. The first suppression in a window logs a warning; no suppressed count is reported or persisted.
    /// Failed service authentication after token verification is audited separately and does not use this budget.
    /// </value>
    public int MaximumDenialAuditsPerMinute { get; set; } = 600;

    /// <summary>Resolves the remote administration mode from <see cref="RemoteMode"/> and the legacy <see cref="RemoteEnabled"/> setting.</summary>
    /// <returns>The mode that gates native administration and Ozone methods.</returns>
    internal RemoteAdministrationMode EffectiveRemoteMode() =>
        RemoteMode ?? (RemoteEnabled ? RemoteAdministrationMode.Enabled : RemoteAdministrationMode.Disabled);

    /// <summary>Resolves the bot issuance mode, falling back to the remote administration mode when none is configured.</summary>
    /// <returns>The mode that gates the issuance methods.</returns>
    internal RemoteAdministrationMode EffectiveIssuanceMode() => IssuanceMode ?? EffectiveRemoteMode();

    /// <summary>Determines whether every configured plain-HTTP issuance network is valid CIDR notation.</summary>
    /// <returns><see langword="true"/> if every entry parses as a network with a prefix length; otherwise, <see langword="false"/>.</returns>
    internal bool HasValidPlainHttpIssuanceNetworks() =>
        PlainHttpIssuanceNetworks.All(network => network is not null &&
            network.Contains('/', StringComparison.Ordinal) &&
            System.Net.IPNetwork.TryParse(network, out _));

    /// <summary>Determines whether an unencrypted request comes directly from a configured private network.</summary>
    /// <param name="address">The directly connected peer address.</param>
    /// <returns><see langword="true"/> if the address is inside a configured network; otherwise, <see langword="false"/>.</returns>
    internal bool AllowsPlainHttpIssuanceFrom(System.Net.IPAddress? address)
    {
        if (address is null || PlainHttpIssuanceNetworks.Count == 0)
        {
            return false;
        }

        System.Net.IPAddress normalized = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return PlainHttpIssuanceNetworks.Any(network =>
            System.Net.IPNetwork.TryParse(network, out System.Net.IPNetwork parsed) && parsed.Contains(normalized));
    }
}

/// <summary>Specifies which authority controls authenticated remote labeler administration or bot issuance.</summary>
public enum RemoteAdministrationMode
{
    /// <summary>Keeps the authenticated remote methods unavailable.</summary>
    Disabled,
    /// <summary>Keeps the authenticated remote methods available.</summary>
    Enabled,
    /// <summary>Lets the labeler owner enable or disable the authenticated remote methods in Xenon.</summary>
    WebUiControlled
}
