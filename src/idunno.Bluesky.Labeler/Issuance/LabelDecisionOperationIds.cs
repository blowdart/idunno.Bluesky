// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Cryptography;
using System.Text;

using idunno.AtProto;

namespace idunno.Bluesky.Labeler.Issuance;

/// <summary>Derives stable internal operation identifiers for additional version decisions.</summary>
internal static class LabelDecisionOperationIds
{
    /// <summary>Creates a bounded identifier from the parent operation and exact label slot.</summary>
    internal static string ForVersion(string operationId, Cid? cid, long sequence)
    {
        string identity = string.Concat(operationId, "\n", cid?.ToString() ?? string.Empty, "\n", sequence.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return "version-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }
}
