// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace idunno.Bluesky.Labeler.Host;

/// <summary>Loads the optional certificate authority the canonical host trusts for its PostgreSQL or MySQL server.</summary>
/// <remarks>
/// <para>
///   <c>Labeler:DatabaseCaCertificate</c> holds the certificate itself, as PEM text or single-line base64 DER, so a hosting
///   platform can supply it as an environment variable. <c>Labeler:DatabaseCaCertificatePath</c> names a PEM or DER file
///   mounted in the container. At most one may be configured.
/// </para>
/// </remarks>
[SuppressMessage("Maintainability", "CA1515:Consider making public types internal", Justification = "The canonical provider hosts share this loader through a project reference.")]
public static class LabelerDatabaseCertificate
{
    private const string CertificateSetting = "Labeler:DatabaseCaCertificate";
    private const string PathSetting = "Labeler:DatabaseCaCertificatePath";

    /// <summary>Loads the configured database certificate authority, if any.</summary>
    /// <param name="configuration">The host configuration.</param>
    /// <returns>The certificate authority, or <see langword="null"/> when neither setting is configured.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="configuration"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// Both settings are configured, the file can't be read, or the value isn't a certificate.
    /// </exception>
    public static X509Certificate2? Load(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        string? certificate = configuration[CertificateSetting];
        string? path = configuration[PathSetting];
        bool hasCertificate = !string.IsNullOrWhiteSpace(certificate);
        bool hasPath = !string.IsNullOrWhiteSpace(path);

        if (hasCertificate && hasPath)
        {
            throw new InvalidOperationException($"Configure either {CertificateSetting} or {PathSetting}, not both.");
        }

        if (hasCertificate)
        {
            return Parse(certificate!, CertificateSetting);
        }

        if (!hasPath)
        {
            return null;
        }

        byte[] contents;
        try
        {
            contents = File.ReadAllBytes(path!);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"{PathSetting} '{path}' can't be read.", exception);
        }

        return IsPem(contents)
            ? Parse(Encoding.ASCII.GetString(contents), PathSetting)
            : Load(contents, PathSetting);
    }

    /// <summary>Parses a certificate supplied as PEM text or as single-line base64 DER.</summary>
    /// <param name="value">The configured value.</param>
    /// <param name="setting">The setting name, used in error messages.</param>
    /// <returns>The certificate.</returns>
    /// <exception cref="InvalidOperationException">The value isn't a certificate.</exception>
    internal static X509Certificate2 Parse(string value, string setting)
    {
        if (value.Contains("-----BEGIN", StringComparison.Ordinal))
        {
            try
            {
                return X509Certificate2.CreateFromPem(value);
            }
            catch (CryptographicException exception)
            {
                throw new InvalidOperationException($"{setting} doesn't contain a valid PEM certificate.", exception);
            }
        }

        byte[] der;
        try
        {
            der = Convert.FromBase64String(value.Trim());
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException($"{setting} must be a PEM certificate or base64-encoded DER certificate.", exception);
        }

        return Load(der, setting);
    }

    /// <summary>Loads a single DER-encoded certificate, rejecting PKCS#12 bundles and other formats.</summary>
    /// <param name="der">The DER bytes.</param>
    /// <param name="setting">The setting name, used in error messages.</param>
    /// <returns>The certificate.</returns>
    /// <exception cref="InvalidOperationException">The bytes aren't a DER certificate.</exception>
    private static X509Certificate2 Load(byte[] der, string setting)
    {
        try
        {
            return X509CertificateLoader.LoadCertificate(der);
        }
        catch (CryptographicException exception)
        {
            throw new InvalidOperationException($"{setting} doesn't contain a valid certificate.", exception);
        }
    }

    /// <summary>Detects PEM text by its encapsulation boundary, so binary DER files are loaded directly.</summary>
    /// <param name="contents">The file contents.</param>
    /// <returns><see langword="true"/> when the contents contain a PEM boundary.</returns>
    private static bool IsPem(byte[] contents) =>
        contents.AsSpan().IndexOf("-----BEGIN"u8) >= 0;
}
