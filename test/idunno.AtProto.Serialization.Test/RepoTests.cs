// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

using idunno.AtProto.Repo.Models;
using idunno.AtProto.Space;
using idunno.AtProto.Sync;

namespace idunno.AtProto.Serialization.Test;

[ExcludeFromCodeCoverage]
public class RepoTests
{
    [Fact]
    public void StatusEnumsRemainAvailableAsDirectSerializerRoots()
    {
        JsonSerializerOptions options = AtProtoJsonSerializerOptions.Default;
        Assert.Equal(AccountStatus.Takendown, JsonSerializer.Deserialize<AccountStatus>(""" "takendown" """, options));
        Assert.Equal(AccountStatus.Unknown, JsonSerializer.Deserialize<AccountStatus>(""" "future" """, options));
        Assert.Null(JsonSerializer.Deserialize<AccountStatus?>("null", options));
        Assert.Equal(RepoStatus.Unknown, JsonSerializer.Deserialize<RepoStatus>(""" "future" """, options));
        Assert.Null(JsonSerializer.Deserialize<RepoStatus?>("null", options));
        Assert.Equal(HostStatus.Unknown, JsonSerializer.Deserialize<HostStatus>(""" "future" """, options));
        Assert.Null(JsonSerializer.Deserialize<HostStatus?>("null", options));
    }

    [Theory]
    [InlineData("""{"rev":"3k4duaz5vfs2b","collection":"app.bsky.bookmark","rkey":"record","cid":null,"prev":"bafyreidefdycgbfy3oglcb6ism3eqhyp5llsrpzxjsuac2gsy4mtrtx244"}""", "cid")]
    [InlineData("""{"rev":"3k4duaz5vfs2b","collection":"app.bsky.bookmark","rkey":"record","cid":"bafyreidefdycgbfy3oglcb6ism3eqhyp5llsrpzxjsuac2gsy4mtrtx244","prev":null}""", "prev")]
    public void SpaceRepoOperationsRoundTripRequiredNulls(string json, string nullProperty)
    {
        JsonSerializerOptions[] writeOptions =
        [
            AtProtoJsonSerializerOptions.Default,
            AtProtoJsonSerializerOptions.CreateWriteOptions(_ => { })
        ];
        SpaceRepoOp operation = JsonSerializer.Deserialize<SpaceRepoOp>(json, AtProtoJsonSerializerOptions.Default)!;

        foreach (JsonSerializerOptions options in writeOptions)
        {
            string serialized = JsonSerializer.Serialize(operation, options);
            using JsonDocument document = JsonDocument.Parse(serialized);
            Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty(nullProperty).ValueKind);
            Assert.NotNull(JsonSerializer.Deserialize<SpaceRepoOp>(serialized, AtProtoJsonSerializerOptions.Default));
        }
    }

    [Theory]
    [InlineData("takendown", RepoStatus.Takendown)]
    [InlineData("future-status", RepoStatus.Unknown)]
    [InlineData(null, null)]
    public void RepositoryStatusesPreserveWireValues(string? wireValue, RepoStatus? expected)
    {
        string status = wireValue is null ? "null" : JsonSerializer.Serialize(wireValue);
        string hostingJson = $$"""{"did":"did:plc:abcdefghijklmnopqrstuvwx","active":false,"status":{{status}}}""";
        string hostedJson = $$"""{"did":"did:plc:abcdefghijklmnopqrstuvwx","head":"bafyreifeaujt3xylpukpmz6uzw3imishgeqatbtdbdqa5ywoj3ydznz4sm","rev":"3l2k4j5h6g7f8","status":{{status}}}""";
        RepoHostingStatus hosting = JsonSerializer.Deserialize<RepoHostingStatus>(hostingJson, AtProtoServer.AtProtoJsonSerializerOptions)!;
        HostedRepository hosted = JsonSerializer.Deserialize<HostedRepository>(hostedJson, AtProtoServer.AtProtoJsonSerializerOptions)!;

        Assert.Equal(expected, hosting.Status);
        Assert.Equal(wireValue, hosting.StatusValue);
        Assert.Equal(expected, hosted.Status);
        Assert.Equal(wireValue, hosted.StatusValue);
        Assert.Equal(wireValue, JsonSerializer.Deserialize<RepoHostingStatus>(
            JsonSerializer.Serialize(hosting, AtProtoServer.AtProtoJsonSerializerOptions), AtProtoServer.AtProtoJsonSerializerOptions)!.StatusValue);
        Assert.Equal(wireValue, JsonSerializer.Deserialize<HostedRepository>(
            JsonSerializer.Serialize(hosted, AtProtoServer.AtProtoJsonSerializerOptions), AtProtoServer.AtProtoJsonSerializerOptions)!.StatusValue);

        RepoHostingStatus changed = hosting with { Status = RepoStatus.Suspended };
        Assert.Equal("suspended", changed.StatusValue);
        Assert.Equal(wireValue, hosting.StatusValue);
        Assert.Equal(RepoStatus.Unknown, (hosted with { StatusValue = "another-status" }).Status);
        Assert.Throws<JsonException>(() => hosting with { Status = RepoStatus.Unknown });
    }

    [Theory]
    [InlineData("active", HostStatus.Active)]
    [InlineData("future-status", HostStatus.Unknown)]
    [InlineData(null, null)]
    public void HostStatusesPreserveWireValues(string? wireValue, HostStatus? expected)
    {
        string status = wireValue is null ? "null" : JsonSerializer.Serialize(wireValue);
        string json = $$"""{"hostname":"example.test","status":{{status}}}""";
        HostDescription host = JsonSerializer.Deserialize<HostDescription>(json, AtProtoServer.AtProtoJsonSerializerOptions)!;

        Assert.Equal(expected, host.Status);
        Assert.Equal(wireValue, host.StatusValue);
        Assert.Equal(wireValue, JsonSerializer.Deserialize<HostDescription>(
            JsonSerializer.Serialize(host, AtProtoServer.AtProtoJsonSerializerOptions), AtProtoServer.AtProtoJsonSerializerOptions)!.StatusValue);
        Assert.Equal("idle", (host with { Status = HostStatus.Idle }).StatusValue);
        Assert.Equal(wireValue, host.StatusValue);
        Assert.Equal(HostStatus.Unknown, (host with { StatusValue = "another-status" }).Status);
        Assert.Throws<JsonException>(() => host with { Status = HostStatus.Unknown });
    }

    [Fact]
    public void CreateRecordResponseDeserializesCorrectlyWithNoValidationStatusAndSourceGeneratedContext()
    {
        string json = """
        {
            "uri": "at://did:plc:ec72yg6n2sydzjvtovvdlxrk/app.bsky.graph.verification/3lngovulx4e2k",
            "cid": "bafyreifeaujt3xylpukpmz6uzw3imishgeqatbtdbdqa5ywoj3ydznz4sm",
            "commit": {
                "cid": "bafyreibgvuzm2gea6gxg5gzr4w737dlstdp5a2nur2boiaqumrk23kt5qq",
                "rev": "3lngovum7vm2k"
            }
        }
        """;

        CreateRecordResponse? actual = JsonSerializer.Deserialize<CreateRecordResponse>(json, AtProtoServer.AtProtoJsonSerializerOptions);

        Assert.NotNull(actual);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"uri":"at://did:plc:ec72yg6n2sydzjvtovvdlxrk/app.bsky.graph.verification/3lngovulx4e2k"}""")]
    public void CreateRecordResponseRejectsMissingRequiredIdentity(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CreateRecordResponse>(json, AtProtoServer.AtProtoJsonSerializerOptions));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"uri":"at://did:plc:ec72yg6n2sydzjvtovvdlxrk/app.bsky.graph.verification/3lngovulx4e2k"}""")]
    [InlineData("""{"cid":"bafyreifeaujt3xylpukpmz6uzw3imishgeqatbtdbdqa5ywoj3ydznz4sm"}""")]
    [InlineData("""{"uri":null,"cid":"bafyreifeaujt3xylpukpmz6uzw3imishgeqatbtdbdqa5ywoj3ydznz4sm"}""")]
    [InlineData("""{"uri":"at://did:plc:ec72yg6n2sydzjvtovvdlxrk/app.bsky.graph.verification/3lngovulx4e2k","cid":null}""")]
    public void PutRecordResponseRejectsMissingRequiredIdentity(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<PutRecordResponse>(json, AtProtoServer.AtProtoJsonSerializerOptions));
    }

    [Fact]
    public void ListRecordsResponseRejectsMissingOrNullRecordsAndAcceptsAnEmptyArray()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ListRecordsResponse>("{}", AtProtoServer.AtProtoJsonSerializerOptions));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ListRecordsResponse>("""{"records":null}""", AtProtoServer.AtProtoJsonSerializerOptions));
        Assert.Empty(JsonSerializer.Deserialize<ListRecordsResponse>("""{"records":[]}""", AtProtoServer.AtProtoJsonSerializerOptions)!.Records);
    }

    [Fact]
    public void ApplyWritesCreateAndUpdateResponsesRejectMissingRequiredIdentity()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ApplyWritesCreateResponse>(
            """{"uri":"at://did:plc:ec72yg6n2sydzjvtovvdlxrk/app.bsky.graph.verification/3lngovulx4e2k"}""",
            AtProtoServer.AtProtoJsonSerializerOptions));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ApplyWritesUpdateResponse>(
            """{"uri":"at://did:plc:ec72yg6n2sydzjvtovvdlxrk/app.bsky.graph.verification/3lngovulx4e2k"}""",
            AtProtoServer.AtProtoJsonSerializerOptions));
    }
}