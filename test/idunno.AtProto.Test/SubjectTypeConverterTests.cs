// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using idunno.AtProto.Admin;
using idunno.AtProto.Labels;
using idunno.AtProto.Moderation;
using idunno.AtProto.Repo;
using idunno.AtProto.Space;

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

    public static TheoryData<Type, string> UnknownUnionValues => new()
    {
        { typeof(SubjectType), """{"$type":"com.example.future","value":1,"value":2,"nested":{"x":1,"x":2}}""" },
        { typeof(SelfLabels), """{"$type":"com.example.future","value":1,"value":2,"nested":{"x":1,"x":2}}""" },
        { typeof(SpacePolicy), """{"$type":"com.example.future","value":1,"value":2,"nested":{"x":1,"x":2}}""" },
        { typeof(UnknownSpacePolicy), """{"$type":"com.example.future","value":1,"value":2,"nested":{"x":1,"x":2}}""" }
    };

    public static TheoryData<Type, string> UnknownUnionNestedDuplicateValues => new()
    {
        { typeof(SubjectType), """{"$type":"com.example.future","nested":{"x":1,"x":2}}""" },
        { typeof(SelfLabels), """{"$type":"com.example.future","nested":{"x":1,"x":2}}""" },
        { typeof(SpacePolicy), """{"$type":"com.example.future","nested":{"x":1,"x":2}}""" },
        { typeof(UnknownSpacePolicy), """{"$type":"com.example.future","nested":{"x":1,"x":2}}""" }
    };

    [Theory]
    [MemberData(nameof(UnknownUnionValues))]
    public void UnknownUnionValuesKeepLastDuplicateProperties(Type type, string json)
    {
        JsonSerializerOptions options = AtProtoJsonSerializerOptions.Options;
        object value = JsonSerializer.Deserialize(json, type, options)!;

        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(value, type, options));
        JsonElement serialized = document.RootElement;
        Assert.Equal(2, serialized.GetProperty("value").GetInt32());
        Assert.Equal(2, serialized.GetProperty("nested").GetProperty("x").GetInt32());
        Assert.Equal(1, serialized.EnumerateObject().Count(property => property.NameEquals("value")));
    }

    [Fact]
    public void KnownSubjectDuplicatesPreserveLastValueWithCaseInsensitiveProperties()
    {
        JsonSerializerOptions options = AtProtoJsonSerializerOptions.Create(configured => configured.PropertyNameCaseInsensitive = true);
        const string json = """{"$type":"com.atproto.admin.defs#repoRef","did":"did:plc:aaaaaaaaaaaaaaaaaaaaaaaa","DID":"did:plc:bbbbbbbbbbbbbbbbbbbbbbbb","did":"did:plc:cccccccccccccccccccccccc"}""";

        RepoReference subject = Assert.IsType<RepoReference>(JsonSerializer.Deserialize<SubjectType>(json, options));

        Assert.Equal("did:plc:cccccccccccccccccccccccc", subject.Did.ToString());
    }

    [Fact]
    public void UnknownSubjectDuplicatesRespectConfiguredMaximumDepth()
    {
        JsonSerializerOptions options = AtProtoJsonSerializerOptions.Create(configured => configured.MaxDepth = 128);
        string nested = string.Concat(Enumerable.Repeat("[", 70)) + "0" + string.Concat(Enumerable.Repeat("]", 70));
        string json = $$"""{"$type":"com.example.future","value":1,"value":2,"nested":{{nested}}}""";

        UnknownSubject subject = Assert.IsType<UnknownSubject>(JsonSerializer.Deserialize<SubjectType>(json, options));

        Assert.Equal(2, subject.Value.GetProperty("value").GetInt32());
        Assert.Equal(nested, subject.Value.GetProperty("nested").GetRawText());
    }

#if NET10_0_OR_GREATER
    [Theory]
    [MemberData(nameof(UnknownUnionValues))]
    public void UnknownUnionValuesRejectDuplicatesWhenDisabled(Type type, string json)
    {
        JsonSerializerOptions options = AtProtoJsonSerializerOptions.Create(configured => configured.AllowDuplicateProperties = false);

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, type, options));
    }

    [Theory]
    [MemberData(nameof(UnknownUnionNestedDuplicateValues))]
    public void UnknownUnionValuesRejectNestedDuplicatesWhenDisabled(Type type, string json)
    {
        JsonSerializerOptions options = AtProtoJsonSerializerOptions.Create(configured => configured.AllowDuplicateProperties = false);

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, type, options));
    }
#endif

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
