// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

using idunno.AtProto;
using idunno.Bluesky.Labeler.Moderation;

namespace idunno.Bluesky.Labeler.Cli.Test;

public sealed class SetupDeclarationTests
{
    private static readonly DateTimeOffset s_createdAt = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    [Theory]
    [InlineData("labels.example", true)]
    [InlineData("Labels.Example", true)]
    [InlineData("did:plc:labeler", true)]
    [InlineData("admin.example", false)]
    [InlineData("did:plc:admin", false)]
    public void WizardRecognizesTheLabelerAccountAsTheAdministrator(string administrator, bool expected)
    {
        Assert.Equal(expected, Program.SetupWizard.IsLabelerAccount(new Handle("labels.example"), new Did("did:plc:labeler"), administrator));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WizardConvertsAChosenCaCertificateFileToSingleLineDer(bool pem)
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 authority = new CertificateRequest("CN=Database CA", key, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        byte[] file = pem ? Encoding.ASCII.GetBytes(authority.ExportCertificatePem()) : authority.RawData;

        Assert.True(Program.SetupWizard.TryReadCertificateAuthority(Convert.ToBase64String(file), out string? certificate));
        Assert.Equal(Convert.ToBase64String(authority.RawData), certificate);
    }

    [Theory]
    [InlineData("not base64!")]
    [InlineData("AAECAwQF")]
    [InlineData("LS0tLS1CRUdJTiBDRVJUSUZJQ0FURS0tLS0tCm5vdAotLS0tLUVORCBDRVJUSUZJQ0FURS0tLS0t")]
    public void WizardRejectsAFileThatIsNotACertificate(string uploaded)
    {
        Assert.False(Program.SetupWizard.TryReadCertificateAuthority(uploaded, out string? certificate));
        Assert.Null(certificate);
    }

    [Fact]
    public async Task WizardDeclarationIncludesDefinitionsAndIsAcceptedByDeclarationPublication()
    {
        string json = Program.SetupWizard.CreateLabelerDeclaration(
            [
                new("beans", "Beans", "Posts that discuss beans.", "hide", Blurs: "content"),
                new("not-beans", "Not beans", "Posts that are not about beans.", "ignore", Severity: "alert")
            ],
            s_createdAt);

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        Assert.Equal("app.bsky.labeler.service", root.GetProperty("$type").GetString());
        Assert.Equal("2026-01-02T03:04:05.000Z", root.GetProperty("createdAt").GetString());
        Assert.Empty(root.GetProperty("subjectTypes").EnumerateArray());
        JsonElement policies = root.GetProperty("policies");
        Assert.Equal(["beans", "not-beans"], policies.GetProperty("labelValues").EnumerateArray().Select(value => value.GetString()));
        JsonElement definition = policies.GetProperty("labelValueDefinitions")[0];
        Assert.Equal("beans", definition.GetProperty("identifier").GetString());
        Assert.Equal("hide", definition.GetProperty("defaultSetting").GetString());
        Assert.Equal("inform", definition.GetProperty("severity").GetString());
        Assert.Equal("content", definition.GetProperty("blurs").GetString());
        JsonElement locale = definition.GetProperty("locales")[0];
        Assert.Equal("Beans", locale.GetProperty("name").GetString());
        Assert.Equal("Posts that discuss beans.", locale.GetProperty("description").GetString());
        JsonElement informational = policies.GetProperty("labelValueDefinitions")[1];
        Assert.Equal("ignore", informational.GetProperty("defaultSetting").GetString());
        Assert.Equal("alert", informational.GetProperty("severity").GetString());
        Assert.Equal("none", informational.GetProperty("blurs").GetString());

        string path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, json, TestContext.Current.CancellationToken);
            LabelPolicyDefinition? read = await Program.ReadDeclarationFileAsync(new FileInfo(path), TestContext.Current.CancellationToken);
            Assert.NotNull(read);
            Assert.Equal(["beans", "not-beans"], read.Issuance.DeclaredValues);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void EnvironmentFileWritesEveryValueLiterallyOnItsOwnLine()
    {
        string file = Program.SetupWizard.CreateEnvironmentFile(
            [
                new("Labeler__IssuerDid", "did:plc:abcdefghijklmnopqrstuvwx", false),
                new("Labeler__ConnectionString", "Host=db;Password=a=b;c #d \"e\"", true)
            ]);

        Assert.Equal(
            "Labeler__IssuerDid=did:plc:abcdefghijklmnopqrstuvwx\nLabeler__ConnectionString=Host=db;Password=a=b;c #d \"e\"\n",
            file);
    }

    [Theory]
    [InlineData("Labeler__ConnectionString", "Host=db\nInjected=true")]
    [InlineData("Labeler__ConnectionString", "Host=db\r")]
    [InlineData("Labeler=Name", "value")]
    [InlineData("", "value")]
    public void EnvironmentFileRejectsSettingsThatWouldCorruptIt(string name, string value) =>
        Assert.Throws<ArgumentException>(() => Program.SetupWizard.CreateEnvironmentFile([new(name, value, false)]));

    [Theory]
    [InlineData("""{"$type":"app.bsky.labeler.service","createdAt":"2026-01-01T00:00:00Z","policies":{"labelValues":["beans","beans"]},"subjectTypes":[]}""")]
    [InlineData("""{"$type":"app.bsky.labeler.service","createdAt":"2026-01-01T00:00:00Z","policies":{"labelValues":["Beans"],"labelValueDefinitions":[{"identifier":"Beans","severity":"alert","blurs":"content","locales":[{"lang":"en","name":"Beans","description":"Beans."}]}]},"subjectTypes":[]}""")]
    [InlineData("""{"$type":"app.bsky.feed.post","createdAt":"2026-01-01T00:00:00Z","policies":{"labelValues":["beans"]},"subjectTypes":[]}""")]
    [InlineData("not json")]
    public async Task DeclarationPublicationRejectsInvalidFiles(string content)
    {
        string path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, content, TestContext.Current.CancellationToken);
            Assert.Null(await Program.ReadDeclarationFileAsync(new FileInfo(path), TestContext.Current.CancellationToken));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
