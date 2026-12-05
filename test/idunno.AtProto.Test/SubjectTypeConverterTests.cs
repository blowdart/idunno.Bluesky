// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using idunno.AtProto.Admin;
using idunno.AtProto.Moderation;
using idunno.AtProto.Repo;

namespace idunno.AtProto.Test;

[ExcludeFromCodeCoverage]
public class SubjectTypeConverterTests
{
    private const string StrongReferenceSubject =
        """{"$type":"com.atproto.repo.strongRef","uri":"at://did:plc:ec72yg6n2sydzjvtovvdlxrk/app.bsky.feed.post/3kzmmwnqk2s2b","cid":"bafyreid27zk7lbis4zw5fz4podbvbs4fc5ivwji3dmrwa6zggnj4bnd57u"}""";

    private const string RepoReferenceSubject = """{"$type":"com.atproto.admin.defs#repoRef","did":"did:plc:ec72yg6n2sydzjvtovvdlxrk"}""";

    private const string UnknownSubjectJson =
        """{"$type":"com.example.moderation#futureSubject","id":"abc","nested":{"values":[1,2,{"deep":true}]}}""";

    public static TheoryData<string> OptionsNames => ["Options", "SourceGenerationOnly"];

    [Theory]
    [MemberData(nameof(OptionsNames))]
    public void KnownSubjectsReadAsTheirConcreteTypes(string optionsName)
    {
        JsonSerializerOptions options = GetOptions(optionsName);

        StrongReference strongReference = Assert.IsType<StrongReference>(JsonSerializer.Deserialize<SubjectType>(StrongReferenceSubject, options));
        Assert.Equal("at://did:plc:ec72yg6n2sydzjvtovvdlxrk/app.bsky.feed.post/3kzmmwnqk2s2b", strongReference.Uri.ToString());
        Assert.Equal("bafyreid27zk7lbis4zw5fz4podbvbs4fc5ivwji3dmrwa6zggnj4bnd57u", strongReference.Cid.ToString());

        RepoReference repoReference = Assert.IsType<RepoReference>(JsonSerializer.Deserialize<SubjectType>(RepoReferenceSubject, options));
        Assert.Equal("did:plc:ec72yg6n2sydzjvtovvdlxrk", repoReference.Did.ToString());
    }

    [Theory]
    [MemberData(nameof(OptionsNames))]
    public void KnownSubjectsWriteTheirDiscriminatorFirst(string optionsName)
    {
        JsonSerializerOptions options = GetOptions(optionsName);

        SubjectType strongReference = JsonSerializer.Deserialize<SubjectType>(StrongReferenceSubject, options)!;
        SubjectType repoReference = JsonSerializer.Deserialize<SubjectType>(RepoReferenceSubject, options)!;

        Assert.Equal(StrongReferenceSubject, JsonSerializer.Serialize(strongReference, options));
        Assert.Equal(RepoReferenceSubject, JsonSerializer.Serialize(repoReference, options));
    }

    [Fact]
    public void ConcreteStrongReferencesAreWrittenWithoutADiscriminator()
    {
        StrongReference strongReference = Assert.IsType<StrongReference>(
            JsonSerializer.Deserialize<SubjectType>(StrongReferenceSubject, AtProtoJsonSerializerOptions.Options));

        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(strongReference, AtProtoJsonSerializerOptions.Options));

        Assert.False(document.RootElement.TryGetProperty("$type", out _));
        Assert.Equal(strongReference.Uri.ToString(), document.RootElement.GetProperty("uri").GetString());
    }

    [Fact]
    public void KnownSubjectsIgnoreOtherDollarPrefixedProperties()
    {
        string json = StrongReferenceSubject.Replace("\"uri\"", "\"$via\":\"relay\",\"uri\"", StringComparison.Ordinal);

        Assert.IsType<StrongReference>(JsonSerializer.Deserialize<SubjectType>(json, AtProtoJsonSerializerOptions.Options));
    }

    [Theory]
    [MemberData(nameof(OptionsNames))]
    public void UnknownSubjectsArePreservedAndRoundTrip(string optionsName)
    {
        JsonSerializerOptions options = GetOptions(optionsName);

        UnknownSubject subject = Assert.IsType<UnknownSubject>(JsonSerializer.Deserialize<SubjectType>(UnknownSubjectJson, options));

        Assert.Equal("com.example.moderation#futureSubject", subject.TypeDiscriminator);
        Assert.Equal("abc", subject.Value.GetProperty("id").GetString());
        Assert.Equal(UnknownSubjectJson, JsonSerializer.Serialize<SubjectType>(subject, options));
    }

    [Fact]
    public void UnknownSubjectsCompareByContent()
    {
        SubjectType first = JsonSerializer.Deserialize<SubjectType>(UnknownSubjectJson, AtProtoJsonSerializerOptions.Options)!;
        SubjectType reordered = JsonSerializer.Deserialize<SubjectType>(
            """{"nested":{"values":[1,2,{"deep":true}]},"id":"abc","$type":"com.example.moderation#futureSubject"}""",
            AtProtoJsonSerializerOptions.Options)!;
        SubjectType different = JsonSerializer.Deserialize<SubjectType>(
            UnknownSubjectJson.Replace("abc", "xyz", StringComparison.Ordinal),
            AtProtoJsonSerializerOptions.Options)!;

        Assert.Equal(first, reordered);
        Assert.Equal(first.GetHashCode(), reordered.GetHashCode());
        Assert.NotEqual(first, different);
    }

    [Theory]
    [InlineData("""{"uri":"at://did:plc:ec72yg6n2sydzjvtovvdlxrk/app.bsky.feed.post/3kzmmwnqk2s2b","cid":"bafyreid27zk7lbis4zw5fz4podbvbs4fc5ivwji3dmrwa6zggnj4bnd57u"}""")]
    [InlineData("""{"$type":42,"did":"did:plc:ec72yg6n2sydzjvtovvdlxrk"}""")]
    [InlineData("""{"$type":null,"did":"did:plc:ec72yg6n2sydzjvtovvdlxrk"}""")]
    [InlineData("""["com.atproto.admin.defs#repoRef"]""")]
    [InlineData("""{"$type":"com.atproto.admin.defs#repoRef"}""")]
    public void InvalidSubjectsAreRejected(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SubjectType>(json, AtProtoJsonSerializerOptions.Options));
    }

    [Theory]
    [InlineData(StrongReferenceSubject)]
    [InlineData(RepoReferenceSubject)]
    [InlineData(UnknownSubjectJson)]
    public void ModerationReportsRoundTripEachSubjectKind(string subjectJson)
    {
        string json = CreateReportJson(subjectJson);

        ModerationReport report = JsonSerializer.Deserialize<ModerationReport>(json, AtProtoJsonSerializerOptions.Options)!;
        ModerationReport roundTripped = JsonSerializer.Deserialize<ModerationReport>(
            JsonSerializer.Serialize(report, AtProtoJsonSerializerOptions.Options),
            AtProtoJsonSerializerOptions.Options)!;

        Assert.Equal(report, roundTripped);
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(report, AtProtoJsonSerializerOptions.Options));
        Assert.Equal(subjectJson, document.RootElement.GetProperty("subject").GetRawText());
    }

    [Theory]
    [InlineData(StrongReferenceSubject)]
    [InlineData(RepoReferenceSubject)]
    [InlineData(UnknownSubjectJson)]
    public void ReferencePreservingOptionsWriteSubjectsInline(string subjectJson)
    {
        JsonSerializerOptions options = new(AtProtoJsonSerializerOptions.Options) { ReferenceHandler = ReferenceHandler.Preserve };

        ModerationReport report = JsonSerializer.Deserialize<ModerationReport>(CreateReportJson(subjectJson), options)!;
        string written = JsonSerializer.Serialize(report, options);

        using JsonDocument document = JsonDocument.Parse(written);
        Assert.Equal(subjectJson, document.RootElement.GetProperty("subject").GetRawText());
        Assert.Equal(report, JsonSerializer.Deserialize<ModerationReport>(written, options));
    }

    [Theory]
    [InlineData("$id")]
    [InlineData("$ref")]
    [InlineData("$values")]
    public void ReferencePreservingOptionsRejectReferenceMetadataInsideSubjects(string metadataName)
    {
        JsonSerializerOptions options = new(AtProtoJsonSerializerOptions.Options) { ReferenceHandler = ReferenceHandler.Preserve };

        foreach (string subjectJson in new[] { StrongReferenceSubject, UnknownSubjectJson })
        {
            string withMetadata = subjectJson.Insert(1, $"\"{metadataName}\":\"1\",");
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ModerationReport>(CreateReportJson(withMetadata), options));
        }

        UnknownSubject unknown = Assert.IsType<UnknownSubject>(JsonSerializer.Deserialize<SubjectType>(
            UnknownSubjectJson.Insert(1, $"\"{metadataName}\":\"1\","),
            AtProtoJsonSerializerOptions.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize<SubjectType>(unknown, options));
    }

    [Fact]
    [SuppressMessage("Performance", "CA1869", Justification = "The test needs an isolated contract modifier and performs one serialization operation.")]
    public void ContractModifiersApplyToKnownSubjects()
    {
        int callbacks = 0;
        JsonSerializerOptions options = new(AtProtoJsonSerializerOptions.Options);
        options.TypeInfoResolver = options.TypeInfoResolver!.WithAddedModifier(info =>
        {
            if (info.Type == typeof(RepoReference))
            {
                info.OnDeserialized = _ => callbacks++;
            }
        });

        Assert.IsType<RepoReference>(JsonSerializer.Deserialize<SubjectType>(RepoReferenceSubject, options));
        Assert.Equal(1, callbacks);
    }

    private static string CreateReportJson(string subjectJson) =>
        $$"""{"id":42,"reasonType":"com.atproto.moderation.defs#reasonSpam","reason":"spam","subject":{{subjectJson}},"reportedBy":"did:plc:reporter","createdAt":"2024-01-02T03:04:05.000Z"}""";

    private static JsonSerializerOptions GetOptions(string name) => name switch
    {
        "Options" => AtProtoJsonSerializerOptions.Options,
        "SourceGenerationOnly" => new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            TypeInfoResolver = SourceGenerationContext.Default
        },
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };
}
