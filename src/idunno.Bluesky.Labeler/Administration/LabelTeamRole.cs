// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.Bluesky.Labeler.Administration;

/// <summary>Identifies a labeler team member's authority.</summary>
/// <remarks>
/// <para><see cref="Issuer"/> is not part of the ordered Viewer, Moderator and Administrator hierarchy. Its value sorts
/// below <see cref="Viewer"/> so that any ordered role comparison denies it.</para>
/// </remarks>
public enum LabelTeamRole
{
    /// <summary>
    /// Permits only automated label issuance: issuing labels, negating labels that an issuer applied, listing
    /// available labels, reading issuance status and recovering its own operation receipts.
    /// </summary>
    /// <remarks>
    /// <para>An issuer cannot inspect reports, cases, appeals or the team, cannot use Xenon or Ozone, and cannot change
    /// a label whose current decision was made by a moderator, an administrator, a case decision or maintenance.</para>
    /// </remarks>
    Issuer = -1,
    /// <summary>Permits administrative inspection.</summary>
    Viewer,
    /// <summary>Also permits issuing and withdrawing labels.</summary>
    Moderator,
    /// <summary>Also permits team, credential and maintenance administration.</summary>
    Administrator
}
