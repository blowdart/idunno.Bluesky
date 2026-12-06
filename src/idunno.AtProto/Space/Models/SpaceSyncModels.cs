// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space.Models;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Receives the current commit from an authenticated space synchronization endpoint.</summary>
internal sealed record SpaceLatestCommitResponse([property: JsonRequired] SpaceCommit Commit);
