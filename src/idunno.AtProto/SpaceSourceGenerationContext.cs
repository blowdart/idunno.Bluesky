// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

using idunno.AtProto.Repo;
using idunno.AtProto.Space;
using idunno.AtProto.Space.Models;

namespace idunno.AtProto;

/// <summary>
/// Provides source-generated JSON metadata for space API contracts.
/// </summary>
[JsonSourceGenerationOptions(
    AllowOutOfOrderMetadataProperties = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    IgnoreReadOnlyProperties = false,
    GenerationMode = JsonSourceGenerationMode.Default,
    NumberHandling = JsonNumberHandling.AllowReadingFromString,
    PropertyNameCaseInsensitive = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    WriteIndented = false)]
[JsonSerializable(typeof(SpaceAtUri))]
[JsonSerializable(typeof(SpacePolicy))]
[JsonSerializable(typeof(PersonalSpacePolicy))]
[JsonSerializable(typeof(MemberSpacePolicy))]
[JsonSerializable(typeof(ManagedSpacePolicy))]
[JsonSerializable(typeof(UnknownSpacePolicy))]
[JsonSerializable(typeof(SpaceCommit))]
[JsonSerializable(typeof(SpaceRepoOp))]
[JsonSerializable(typeof(SpaceRepoOpsPage))]
[JsonSerializable(typeof(SpaceRepoWrite))]
[JsonSerializable(typeof(SpaceRepoRemoved))]
[JsonSerializable(typeof(SpaceWriterUpdate))]
[JsonSerializable(typeof(SpaceUpdate))]
[JsonSerializable(typeof(SpaceDeletedUpdate))]
[JsonSerializable(typeof(SpaceRegistrationExpired))]
[JsonSerializable(typeof(ListSpaceWritersResponse))]
[JsonSerializable(typeof(SpaceWriterRequest))]
[JsonSerializable(typeof(SpaceDescription))]
[JsonSerializable(typeof(SpaceView))]
[JsonSerializable(typeof(SpacePolicyRecord))]
[JsonSerializable(typeof(AtProtoRepositoryRecord<SpacePolicyRecord>))]
[JsonSerializable(typeof(SpaceMemberRecord))]
[JsonSerializable(typeof(AtProtoRepositoryRecord<SpaceMemberRecord>))]
[JsonSerializable(typeof(SpaceLabelRecord))]
[JsonSerializable(typeof(AtProtoRepositoryRecord<SpaceLabelRecord>))]
[JsonSerializable(typeof(SpaceMember))]
[JsonSerializable(typeof(ManagedSpaceAccess))]
[JsonSerializable(typeof(PutSpaceMembersRequest))]
[JsonSerializable(typeof(RemoveSpaceMembersRequest))]
[JsonSerializable(typeof(ListSpaceMembersResponse))]
[JsonSerializable(typeof(CreateSpaceRequest))]
[JsonSerializable(typeof(CreateSpaceResponse))]
[JsonSerializable(typeof(GetSpaceResponse))]
[JsonSerializable(typeof(ListSpacesResponse))]
[JsonSerializable(typeof(UpdateSpaceRequest))]
[JsonSerializable(typeof(DeleteSpaceRequest))]
[JsonSerializable(typeof(SpaceRecordRequest))]
[JsonSerializable(typeof(DeleteSpaceRecordRequest))]
[JsonSerializable(typeof(SpaceApplyWritesRequest))]
[JsonSerializable(typeof(SpaceApplyWritesResponse))]
[JsonSerializable(typeof(SpaceNotificationRegistration))]
[JsonSerializable(typeof(SpaceDelegationResponse))]
[JsonSerializable(typeof(AuthorizeSpaceSyncRequest))]
[JsonSerializable(typeof(AuthorizeSpaceSyncResponse))]
[JsonSerializable(typeof(SpaceRecordResponse))]
[JsonSerializable(typeof(ListSpaceRecordsResponse))]
[JsonSerializable(typeof(SpaceLatestCommitResponse))]
internal partial class SpaceSourceGenerationContext : JsonSerializerContext
{
}
