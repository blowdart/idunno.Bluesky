// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;

using idunno.Bluesky.Labeler.Cli;
using idunno.Bluesky.Labeler.Host;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace idunno.Bluesky.Labeler.Cli.Test;

/// <summary>Verifies fail-closed certificate configuration and key-ring certificate rotation.</summary>
public class DataProtectionCertificateSetTests
{
    private const string SectionPath = "Labeler:DataProtection";

    [Fact]
    public void MissingCertificateFailsClosed()
    {
        IConfiguration configuration = new ConfigurationBuilder().Build();

        Assert.Throws<InvalidOperationException>(() =>
            DataProtectionCertificateSet.Configure(new ServiceCollection(), configuration, SectionPath));
    }

    [Theory]
    [InlineData("not-base64")]
    [InlineData("AQID")]
    public void UnusableCertificateFailsClosed(string encodedCertificate)
    {
        IConfiguration configuration = DataProtectionTestCertificates.CreateConfiguration(SectionPath, encodedCertificate);

        Assert.Throws<InvalidOperationException>(() =>
            DataProtectionCertificateSet.Configure(new ServiceCollection(), configuration, SectionPath));
    }

    [Fact]
    public void CertificateSetIsDisposedWithServiceProvider()
    {
        ServiceCollection services = new();
        services.AddLogging();
        DataProtectionCertificateSet.Configure(
            services,
            DataProtectionTestCertificates.CreateConfiguration(SectionPath),
            SectionPath);
        X509Certificate2 certificate;

        using (ServiceProvider provider = services.BuildServiceProvider())
        {
            Assert.NotNull(provider.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlEncryptor);
            certificate = provider.GetRequiredService<DataProtectionCertificateSet>().Current;
        }

        Assert.Throws<CryptographicException>(() => certificate.GetRSAPrivateKey());
    }

    [Fact]
    public void SetupWizardCreatesUsableDataProtectionCertificate()
    {
        ServiceCollection services = new();
        services.AddLogging();
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{SectionPath}:Certificate"] = Program.SetupWizard.CreateDataProtectionCertificate()
            })
            .Build();

        DataProtectionCertificateSet.Configure(services, configuration, SectionPath);
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlEncryptor);
    }

    [Fact]
    public void PreviousCertificateDecryptsExistingKeyRingAfterRotation()
    {
        string directory = Path.Combine(Path.GetTempPath(), "data_protection_rotation_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string previousCertificate = DataProtectionTestCertificates.CreateEncodedCertificate();
            string currentCertificate = DataProtectionTestCertificates.CreateEncodedCertificate();
            string protectedValue;
            using (ServiceProvider first = CreateServices(
                directory,
                DataProtectionTestCertificates.CreateConfiguration(SectionPath, previousCertificate)))
            {
                protectedValue = first.GetRequiredService<IDataProtectionProvider>()
                    .CreateProtector("certificate-rotation")
                    .Protect("retained");
            }

            XElement storedKey = Assert.Single(
                new FileSystemXmlRepository(new DirectoryInfo(directory), NullLoggerFactory.Instance).GetAllElements(),
                element => element.Name.LocalName == "key");
            Assert.Contains(storedKey.Descendants(), element => element.Name.LocalName == "encryptedSecret");
            Assert.DoesNotContain(storedKey.Descendants(), element => element.Name.LocalName == "masterKey");

            using ServiceProvider second = CreateServices(
                directory,
                DataProtectionTestCertificates.CreateConfiguration(SectionPath, currentCertificate, previousCertificate));
            Assert.Equal(
                "retained",
                second.GetRequiredService<IDataProtectionProvider>()
                    .CreateProtector("certificate-rotation")
                    .Unprotect(protectedValue));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Creates independent Data Protection services using a shared persistent key-ring directory.</summary>
    private static ServiceProvider CreateServices(string directory, IConfiguration configuration)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddDataProtection()
            .SetApplicationName("certificate-rotation")
            .PersistKeysToFileSystem(new DirectoryInfo(directory));
        DataProtectionCertificateSet.Configure(services, configuration, SectionPath);
        services.AddOptions<KeyManagementOptions>()
            .Configure(options => options.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(directory), NullLoggerFactory.Instance));

        return services.BuildServiceProvider();
    }
}
