// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.Bluesky.Labeler.Administration;

namespace idunno.Bluesky.Labeler.Agent;

/// <summary>Describes the authenticated caller's current labeler role and issuance policy.</summary>
public sealed class LabelerIssuanceStatus
{
    /// <summary>Initializes a new instance of the <see cref="LabelerIssuanceStatus"/> class.</summary>
    /// <param name="role">The caller's current team role.</param>
    /// <param name="allowAccounts"><see langword="true"/> when the active policy permits account labels.</param>
    /// <param name="allowRecords"><see langword="true"/> when the active policy permits record labels.</param>
    /// <param name="allowedRecordCollections">The optional record-collection allowlist.</param>
    internal LabelerIssuanceStatus(
        LabelTeamRole role,
        bool allowAccounts,
        bool allowRecords,
        IReadOnlyCollection<string>? allowedRecordCollections)
    {
        Role = role;
        AllowAccounts = allowAccounts;
        AllowRecords = allowRecords;
        AllowedRecordCollections = allowedRecordCollections is null
            ? null
            : Array.AsReadOnly([.. allowedRecordCollections]);
    }

    /// <summary>Gets the caller's current team role.</summary>
    /// <value>The role assigned to the authenticated caller.</value>
    public LabelTeamRole Role { get; }

    /// <summary>Gets a value that indicates whether the active policy permits account labels.</summary>
    /// <value><see langword="true"/> if account labels are permitted; otherwise, <see langword="false"/>.</value>
    public bool AllowAccounts { get; }

    /// <summary>Gets a value that indicates whether the active policy permits record labels.</summary>
    /// <value><see langword="true"/> if record labels are permitted; otherwise, <see langword="false"/>.</value>
    public bool AllowRecords { get; }

    /// <summary>Gets the optional record-collection allowlist.</summary>
    /// <value>A read-only collection, <see langword="null"/> to permit any collection, or an empty collection to permit none.</value>
    public IReadOnlyCollection<string>? AllowedRecordCollections { get; }
}
