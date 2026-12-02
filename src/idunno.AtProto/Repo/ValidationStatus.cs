// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.AtProto.Repo;

/// <summary>
/// Indicates the validation status of a record write.
/// </summary>
public enum ValidationStatus
{
    /// <summary>
    /// Validation status is unknown.
    /// </summary>
    Unknown,

    /// <summary>
    /// Validation status is valid.
    /// </summary>
    Valid
}

/// <summary>Maps the open-ended lexicon validation status to the public enumeration.</summary>
internal static class ValidationStatusParser
{
    /// <summary>Distinguishes an omitted status from an unknown or future status value.</summary>
    internal static ValidationStatus? Parse(string? value)
    {
        if (value is null)
        {
            return null;
        }

        return string.Equals(value, "valid", StringComparison.OrdinalIgnoreCase) ? ValidationStatus.Valid : ValidationStatus.Unknown;
    }
}