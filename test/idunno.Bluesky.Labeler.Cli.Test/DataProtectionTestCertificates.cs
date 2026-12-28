// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using Microsoft.Extensions.Configuration;

namespace idunno.Bluesky.Labeler.Cli.Test;

/// <summary>Provides a stable disposable test certificate for independent Data Protection service providers.</summary>
internal static class DataProtectionTestCertificates
{
    private const string Password = "test-only-password";
    private static readonly string s_encodedCertificate = CreateEncodedCertificate();

    /// <summary>Creates configuration for the certificate settings under the supplied section path.</summary>
    internal static IConfiguration CreateConfiguration(string sectionPath) =>
        CreateConfiguration(sectionPath, s_encodedCertificate);

    /// <summary>Creates configuration for a current certificate and optional previous decryption certificates.</summary>
    internal static IConfiguration CreateConfiguration(string sectionPath, string currentCertificate, params string[] previousCertificates)
    {
        Dictionary<string, string?> settings = new()
        {
            [$"{sectionPath}:Certificate"] = currentCertificate,
            [$"{sectionPath}:CertificatePassword"] = Password
        };
        for (int index = 0; index < previousCertificates.Length; index++)
        {
            settings[$"{sectionPath}:PreviousCertificates:{index}"] = previousCertificates[index];
        }

        return new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();
    }

    /// <summary>Creates a self-signed RSA certificate encoded as a password-protected PKCS#12 bundle.</summary>
    internal static string CreateEncodedCertificate()
    {
        using RSA rsa = RSA.Create(2048);
        CertificateRequest request = new("CN=Data Protection test certificate", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 certificate = request.CreateSelfSigned(
            new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2100, 1, 1, 0, 0, 0, TimeSpan.Zero));
        return Convert.ToBase64String(certificate.Export(X509ContentType.Pkcs12, Password));
    }
}
