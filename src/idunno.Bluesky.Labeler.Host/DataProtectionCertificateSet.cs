// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;

namespace idunno.Bluesky.Labeler.Host;

/// <summary>Loads and retains the certificates that encrypt and decrypt the host's Data Protection key ring.</summary>
internal sealed class DataProtectionCertificateSet : IDisposable
{
    private readonly List<X509Certificate2> _certificates;

    private DataProtectionCertificateSet(List<X509Certificate2> certificates)
    {
        _certificates = certificates;
        Current = certificates[0];
    }

    /// <summary>Gets the certificate used to encrypt newly persisted keys.</summary>
    internal X509Certificate2 Current { get; }

    /// <summary>Gets the current and previous certificates used to decrypt persisted keys.</summary>
    internal IReadOnlyCollection<X509Certificate2> All => _certificates.AsReadOnly();

    /// <summary>Configures certificate encryption and decryption from the selected configuration section.</summary>
    /// <param name="services">The host service collection.</param>
    /// <param name="configuration">The host configuration.</param>
    /// <param name="sectionPath">The configuration path containing the certificate settings.</param>
    [SuppressMessage("Reliability", "CA2000", Justification = "The registered singleton owns and disposes the certificate set with the host service provider.")]
    internal static void Configure(IServiceCollection services, IConfiguration configuration, string sectionPath)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionPath);

        string? password = configuration[$"{sectionPath}:CertificatePassword"];
        List<X509Certificate2> certificates = [];
        try
        {
            certificates.Add(LoadCertificate(
                configuration[$"{sectionPath}:Certificate"]
                    ?? throw new InvalidOperationException($"Configure {sectionPath}:Certificate with a base64-encoded PKCS#12 certificate."),
                password,
                $"{sectionPath}:Certificate"));

            foreach (IConfigurationSection previous in configuration.GetSection($"{sectionPath}:PreviousCertificates").GetChildren())
            {
                if (string.IsNullOrWhiteSpace(previous.Value))
                {
                    throw new InvalidOperationException($"Configure {previous.Path} with a base64-encoded PKCS#12 certificate.");
                }

                X509Certificate2 certificate = LoadCertificate(previous.Value, password, previous.Path);
                if (certificates.Any(existing => StringComparer.OrdinalIgnoreCase.Equals(existing.Thumbprint, certificate.Thumbprint)))
                {
                    certificate.Dispose();
                    throw new InvalidOperationException($"{previous.Path} duplicates another configured Data Protection certificate.");
                }
                certificates.Add(certificate);
            }

            DataProtectionCertificateSet certificateSet = new(certificates);
            services.AddSingleton<DataProtectionCertificateSet>(_ => certificateSet);
            services.AddDataProtection()
                .UnprotectKeysWithAnyCertificate([.. certificateSet.All]);
            services.AddOptions<KeyManagementOptions>()
                .Configure<DataProtectionCertificateSet, ILoggerFactory>((options, set, loggerFactory) =>
                    options.XmlEncryptor = new CertificateXmlEncryptor(set.Current, loggerFactory));
        }
        catch
        {
            foreach (X509Certificate2 certificate in certificates)
            {
                certificate.Dispose();
            }

            throw;
        }
    }

    /// <summary>Releases the private keys retained for Data Protection.</summary>
    public void Dispose()
    {
        foreach (X509Certificate2 certificate in _certificates)
        {
            certificate.Dispose();
        }
    }

    /// <summary>Loads a private-key PKCS#12 certificate and requires RSA for the Data Protection XML encryptor.</summary>
    private static X509Certificate2 LoadCertificate(string encoded, string? password, string setting)
    {
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(encoded);
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException($"{setting} must contain a base64-encoded PKCS#12 certificate.", exception);
        }

        X509Certificate2 certificate;
        try
        {
            certificate = X509CertificateLoader.LoadPkcs12(bytes, password, X509KeyStorageFlags.EphemeralKeySet);
        }
        catch (CryptographicException exception)
        {
            throw new InvalidOperationException($"{setting} must contain a readable PKCS#12 certificate.", exception);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }

        if (!certificate.HasPrivateKey)
        {
            certificate.Dispose();
            throw new InvalidOperationException($"{setting} must include its private key.");
        }

        using RSA? privateKey = certificate.GetRSAPrivateKey();
        if (privateKey is null)
        {
            certificate.Dispose();
            throw new InvalidOperationException($"{setting} must contain an RSA private key.");
        }

        return certificate;
    }
}
