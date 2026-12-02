// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

#pragma warning disable IDE0130
namespace idunno.AtProto;
#pragma warning restore IDE0130

/// <summary>
/// Represents an error indicating that the caller is not authorized to perform the requested space operation.
/// </summary>
/// <remarks>
/// <para>This is a generic refusal, and may be returned in place of <see cref="AccountNotAuthorized"/> or <see cref="AppNotAuthorized"/>.</para>
/// <para>This error is defined by the <c>com.atproto.space</c> and <c>com.atproto.memberspace</c> lexicons.</para>
/// </remarks>
public sealed class NotAuthorized : AtProtoError
{
    /// <summary>
    /// Initializes a new instance of the <see cref="NotAuthorized"/> class.
    /// </summary>
    /// <param name="atErrorDetail">The error details to copy.</param>
    /// <exception cref="ArgumentNullException"><paramref name="atErrorDetail"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="atErrorDetail"/> does not have the expected error title.</exception>
    public NotAuthorized(AtErrorDetail atErrorDetail) : base(atErrorDetail)
    {
        ArgumentNullException.ThrowIfNull(atErrorDetail);

        if (!string.Equals(atErrorDetail.Error, ErrorTitle, StringComparison.Ordinal))
        {
            throw new ArgumentException($"The provided AtErrorDetail does not have the expected title '{ErrorTitle}'.", nameof(atErrorDetail));
        }
    }

    internal const string ErrorTitle = "NotAuthorized";
}
